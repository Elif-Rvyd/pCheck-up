using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ekspertiz.Infrastructure.Updates;

/// <summary>Yayın adresindeki guncelleme.json dosyasının içeriği; kurulum-olustur.ps1 üretir.</summary>
public sealed record UpdateInfo(
    [property: JsonPropertyName("surum")] string Version,
    [property: JsonPropertyName("sha256")] string Sha256,
    [property: JsonPropertyName("boyut")] long Size);

/// <summary>
/// Yayın adresinde daha yeni sürüm olup olmadığına bakar ve kurulum dosyasını indirir.
/// Yalnızca iki sabit dosya istenir; bilgisayara ait bilgi gönderilmez.
/// </summary>
public sealed class UpdateClient
{
    public const string InfoFile = "guncelleme.json", SetupFile = "pCheck-up-Kurulum.exe";
    private const long MaximumSize = 1L << 30;

    private readonly Uri? _address;
    private readonly HttpClient _http;
    private readonly string _folder;

    /// <param name="address">İki dosyanın bulunduğu klasörün adresi. Boşsa veya güvenli değilse güncelleme kapalıdır.</param>
    public UpdateClient(string? address, string folder, HttpMessageHandler? handler = null)
    {
        _folder = folder;
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = Timeout.InfiniteTimeSpan;
        if (Uri.TryCreate(address?.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)) _address = uri;
    }

    public bool IsEnabled => _address is not null;

    /// <returns>Kurulu olandan yeni sürüm; yoksa veya internete ulaşılamazsa null.</returns>
    public async Task<UpdateInfo?> CheckAsync(Version current, CancellationToken token = default)
    {
        if (_address is null) return null;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(15));
            var info = JsonSerializer.Deserialize<UpdateInfo>(await _http.GetStringAsync(new Uri(_address, InfoFile), limit.Token));
            return info is { Sha256.Length: 64, Size: > 0 and <= MaximumSize } && Version.TryParse(info.Version, out var latest) &&
                Normal(latest) > Normal(current) ? info with { Version = latest.ToString() } : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException || ex is OperationCanceledException && !token.IsCancellationRequested) { return null; }
    }

    /// <summary>Kurulum dosyasını indirir. Dosya yayınlanan özetle birebir aynı değilse silinir ve hata verilir.</summary>
    public async Task<string> DownloadAsync(UpdateInfo info, IProgress<int>? progress = null, CancellationToken token = default)
    {
        if (_address is null) throw new InvalidOperationException("Güncelleme adresi yok.");
        Directory.CreateDirectory(_folder);
        var path = Path.Combine(_folder, SetupFile);
        try
        {
            using var response = await _http.GetAsync(new Uri(_address, SetupFile), HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long total = 0;
            await using (var source = await response.Content.ReadAsStreamAsync(token))
            await using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[128 * 1024];
                int read, last = -1;
                while (true)
                {
                    // Bağlantı koparsa sonsuza kadar beklenmez.
                    using var stall = CancellationTokenSource.CreateLinkedTokenSource(token);
                    stall.CancelAfter(TimeSpan.FromSeconds(30));
                    if ((read = await source.ReadAsync(buffer, stall.Token)) == 0) break;
                    if ((total += read) > info.Size) break;
                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), token);
                    int percent = (int)(total * 100 / info.Size);
                    if (percent != last) progress?.Report(last = percent);
                }
            }
            if (total != info.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(info.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("İnen dosya eksik veya bozuk.");
            return path;
        }
        catch
        {
            File.Delete(path);
            throw;
        }
    }

    /// <summary>Önceki güncellemeden kalan kurulum dosyasını siler; dosya hâlâ açıksa sonraki açılışa kalır.</summary>
    public void DeleteLeftover()
    {
        try { File.Delete(Path.Combine(_folder, SetupFile)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>1.2 ile 1.2.0.0 aynı sürümdür.</summary>
    private static Version Normal(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
}
