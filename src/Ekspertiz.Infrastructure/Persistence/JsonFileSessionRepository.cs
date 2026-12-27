using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ekspertiz.Application.Interfaces;
using Ekspertiz.Domain.Models;

namespace Ekspertiz.Infrastructure.Persistence;

/// <summary>
/// Ortak veri kuralı:
/// - Her sonuçtan sonra önce geçici (.tmp) dosyaya yazar, JSON bütünlüğünü geri okuyarak doğrular ve güvenli biçimde hedef dosyayla değiştirir.
/// - Önceki geçerli kaydı (.bak) korur. Disk doluysa veya yazma izni yoksa anlamlı Türkçe hata fırlatır.
/// - USB / taşınabilir klasör yazılabilirse doğrudan uygulama yanındaki "Sessions" klasörünü, salt okunursa LocalApplicationData klasörünü seçer.
/// </summary>
public sealed class JsonFileSessionRepository : ISessionRepository
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public string StorageDirectoryPath { get; }

    public JsonFileSessionRepository(string? customStorageDirectory = null)
    {
        StorageDirectoryPath = ResolveWritableStorageDirectory(customStorageDirectory);
    }

    public async Task SaveSessionAtomicallyAsync(InspectionSession session, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(StorageDirectoryPath);

        var safeSessionId = SanitizeFileName(session.SessionId);
        var finalPath = Path.Combine(StorageDirectoryPath, $"{safeSessionId}.json");
        var tempPath = Path.Combine(StorageDirectoryPath, $"{safeSessionId}.{Guid.NewGuid():N}.tmp");
        var backupPath = Path.Combine(StorageDirectoryPath, $"{safeSessionId}.bak");

        try
        {
            var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(session, SerializerOptions);

            // 1. Geçici dosyaya tam ve diske flush edilmiş biçimde yaz
            await using (var fs = new FileStream(
                             tempPath,
                             FileMode.Create,
                             FileAccess.Write,
                             FileShare.None,
                             bufferSize: 16384,
                             FileOptions.WriteThrough | FileOptions.Asynchronous))
            {
                await fs.WriteAsync(jsonBytes, cancellationToken).ConfigureAwait(false);
                await fs.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            // 2. Yazılan geçici dosyayı geri okuyup JSON olarak bozuk olmadığını doğrula
            await using (var verifyStream = new FileStream(tempPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var verified = await JsonSerializer.DeserializeAsync<InspectionSession>(verifyStream, SerializerOptions, cancellationToken)
                    .ConfigureAwait(false);

                if (verified is null || verified.SessionId != session.SessionId)
                {
                    throw new IOException("Geçici oturum dosyası doğrulamadan geçemedi. Önceki geçerli kayıt korundu.");
                }
            }

            // 3. Atomik değiştirme (önceki geçerli kaydı koruyarak)
            if (File.Exists(finalPath))
            {
                File.Replace(tempPath, finalPath, backupPath, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(tempPath, finalPath);
            }

            // Son oturum işaretçisini de güvenli biçimde güncelle
            var latestPointerTemp = Path.Combine(StorageDirectoryPath, "latest.ptr.tmp");
            var latestPointerPath = Path.Combine(StorageDirectoryPath, "latest.ptr");
            await File.WriteAllTextAsync(latestPointerTemp, safeSessionId, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
            File.Move(latestPointerTemp, latestPointerPath, overwrite: true);
        }
        catch (IOException ioEx) when (IsDiskFull(ioEx))
        {
            TryCleanupTemp(tempPath);
            throw new IOException("Disk veya USB bellek dolu olduğu için oturum kaydı gerçekleşmedi. Önceki geçerli kaydınız korundu.", ioEx);
        }
        catch
        {
            TryCleanupTemp(tempPath);
            throw;
        }
    }

    public async Task<InspectionSession?> LoadLatestSessionAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(StorageDirectoryPath))
        {
            return null;
        }

        var pointerPath = Path.Combine(StorageDirectoryPath, "latest.ptr");
        if (File.Exists(pointerPath))
        {
            var latestId = (await File.ReadAllTextAsync(pointerPath, cancellationToken).ConfigureAwait(false)).Trim();
            if (!string.IsNullOrWhiteSpace(latestId))
            {
                var pointed = await LoadSessionByIdAsync(latestId, cancellationToken).ConfigureAwait(false);
                if (pointed is not null)
                {
                    return pointed;
                }
            }
        }

        var latestFile = new DirectoryInfo(StorageDirectoryPath)
            .EnumerateFiles("SES-*.json")
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .FirstOrDefault();

        return latestFile is null
            ? null
            : await TryReadWithBackupFallbackAsync(latestFile.FullName, cancellationToken).ConfigureAwait(false);
    }

    public async Task<InspectionSession?> LoadSessionByIdAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        var safeId = SanitizeFileName(sessionId);
        var path = Path.Combine(StorageDirectoryPath, $"{safeId}.json");
        return await TryReadWithBackupFallbackAsync(path, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<InspectionSession>> ListRecentSessionsAsync(int maxCount = 10, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(StorageDirectoryPath))
        {
            return Array.Empty<InspectionSession>();
        }

        var files = new DirectoryInfo(StorageDirectoryPath)
            .EnumerateFiles("SES-*.json")
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Take(maxCount)
            .ToList();

        var sessions = new List<InspectionSession>();
        foreach (var file in files)
        {
            var loaded = await TryReadWithBackupFallbackAsync(file.FullName, cancellationToken).ConfigureAwait(false);
            if (loaded is not null)
            {
                sessions.Add(loaded);
            }
        }

        return sessions;
    }

    /// <summary>
    /// E04 — Seri numarası, bilgisayar/kullanıcı adı, özel not ve kişisel fotoğrafları ayıklanmış
    /// paylaşım JSON veri dosyasını atomik olarak dışa aktarır.
    /// </summary>
    public async Task ExportRedactedShareableSessionJsonAsync(
        InspectionSession redactedCopy,
        string targetJsonPath,
        CancellationToken cancellationToken = default)
    {
        var dir = Path.GetDirectoryName(targetJsonPath);
        if (string.IsNullOrWhiteSpace(dir))
        {
            throw new IOException("Geçersiz paylaşım veri dosyası dizini.");
        }

        Directory.CreateDirectory(dir);
        var tempPath = Path.Combine(dir, $".share_{Guid.NewGuid():N}.tmp");

        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(redactedCopy, SerializerOptions);
            await File.WriteAllBytesAsync(tempPath, bytes, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, targetJsonPath, overwrite: true);
        }
        catch
        {
            TryCleanupTemp(tempPath);
            throw;
        }
    }

    private static async Task<InspectionSession?> TryReadWithBackupFallbackAsync(string jsonPath, CancellationToken cancellationToken)
    {
        if (File.Exists(jsonPath))
        {
            try
            {
                await using var fs = new FileStream(jsonPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                var session = await JsonSerializer.DeserializeAsync<InspectionSession>(fs, SerializerOptions, cancellationToken)
                    .ConfigureAwait(false);
                if (session is not null)
                {
                    return session;
                }
            }
            catch (JsonException)
            {
                // Ana dosya bozulmuşsa .bak yedeğine düş
            }
        }

        var bakPath = Path.ChangeExtension(jsonPath, ".bak");
        if (File.Exists(bakPath))
        {
            try
            {
                await using var bakStream = new FileStream(bakPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                return await JsonSerializer.DeserializeAsync<InspectionSession>(bakStream, SerializerOptions, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch
            {
                return null;
            }
        }

        return null;
    }

    private static string ResolveWritableStorageDirectory(string? customDirectory)
    {
        if (!string.IsNullOrWhiteSpace(customDirectory))
        {
            Directory.CreateDirectory(customDirectory);
            return customDirectory;
        }

        // Önce taşınabilir USB / uygulama klasörü yanındaki "Sessions" dizinini dene
        var portableCandidate = Path.Combine(AppContext.BaseDirectory, "Sessions");
        if (CanWriteToDirectory(portableCandidate))
        {
            return portableCandidate;
        }

        // USB salt okunursa kullanıcının yerel uygulama klasörüne düş
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var fallback = Path.Combine(localAppData, "Ekspertiz", "Sessions");
        Directory.CreateDirectory(fallback);
        return fallback;
    }

    private static bool CanWriteToDirectory(string directoryPath)
    {
        try
        {
            Directory.CreateDirectory(directoryPath);
            var probeFile = Path.Combine(directoryPath, $".write_probe_{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probeFile, "ok");
            File.Delete(probeFile);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsDiskFull(IOException ex)
    {
        const int HrErrorHandleDiskFull = unchecked((int)0x80070027);
        const int HrErrorDiskFull = unchecked((int)0x80070070);
        return ex.HResult == HrErrorHandleDiskFull || ex.HResult == HrErrorDiskFull;
    }

    private static void TryCleanupTemp(string tempPath)
    {
        try
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
        catch
        {
        }
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
    }
}
