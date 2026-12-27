using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ekspertiz.Domain.Rules;

namespace Ekspertiz.AI;

/// <summary>
/// Soruyu ve test sonuçlarını ara sunucuya (sunucu/worker.js) gönderir, yapay zekanın cevabını getirir.
/// Sunucuya ulaşılamazsa veya günlük hak bittiyse bunu söyler ve <see cref="LocalAssistant"/> cevabını verir.
/// </summary>
public sealed class CloudAssistant : IAssistant
{
    /// <summary>Sunucunun kabul ettiği en uzun metin.</summary>
    public const int MaximumResults = 12000;

    private readonly HttpClient _http;
    private readonly Uri _address;

    private CloudAssistant(Uri address, HttpMessageHandler? handler)
    {
        _address = address;
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromSeconds(40);
        // Cloudflare kendini tanıtmayan istekleri reddedebilir.
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("pCheck-up/1.0");
    }

    /// <returns>Adres boşsa veya güvenli değilse yerel asistan.</returns>
    public static IAssistant Create(string? address, HttpMessageHandler? handler = null) =>
        Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)
            ? new CloudAssistant(uri, handler) : new LocalAssistant();

    public bool IsConnected => true;

    public async Task<string> AnswerAsync(string question, IReadOnlyList<ExpectedResultRow> rows, CancellationToken cancellationToken = default)
    {
        string reason;
        try
        {
            using var response = await _http.PostAsJsonAsync(_address, new { soru = question.Trim(), sonuclar = Describe(rows) }, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                if (body.RootElement.ValueKind == JsonValueKind.Object && body.RootElement.TryGetProperty("cevap", out var answer) &&
                    answer.ValueKind == JsonValueKind.String && Plain(answer.GetString()!) is { Length: > 0 } text) return text;
            }
            reason = response.StatusCode == HttpStatusCode.TooManyRequests ? "Bugünkü yapay zeka soru hakkı doldu." : "Yapay zeka şu an cevap veremedi.";
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            reason = "Yapay zekaya ulaşılamadı.";
        }
        return $"{reason} Test sonuçlarınıza göre hazır cevap:\n\n{LocalAssistant.Answer(question, rows)}";
    }

    /// <summary>Yalnızca ölçüm satırları; aygıt adı, seri numarası ve oturum bilgisi eklenmez. Sorunlar başta gelir, sığmazsa sondakiler çıkar.</summary>
    public static string Describe(IReadOnlyList<ExpectedResultRow> rows)
    {
        var text = new StringBuilder();
        foreach (var row in rows.OrderByDescending(r => r.Status is ExpectationStatus.Bad or ExpectationStatus.Warning ? r.Status : 0))
        {
            var line = row.Absent ? $"{row.Label}: bu bilgisayarda yok" : row.Status switch
            {
                ExpectationStatus.Unknown => $"{row.Label}: ölçülmedi",
                ExpectationStatus.Good => $"{row.Label}: {row.Measured} (normal)",
                _ => $"{(row.Status == ExpectationStatus.Bad ? "SORUN" : "DİKKAT")} {row.Label}: {row.Measured}. Normali: {row.Expected}. {row.Problem} {row.Advice}".TrimEnd()
            };
            if (text.Length + line.Length + 1 > MaximumResults) break;
            text.Append(line).Append('\n');
        }
        return text.ToString();
    }

    /// <summary>Sohbet düz metin gösterir; modelin bıraktığı kalın yazı, başlık işaretleri ve cümle başındaki SORUN/DİKKAT etiketi silinir.</summary>
    private static string Plain(string text) => string.Join("\n", Regex.Replace(text.Replace("**", "").TrimStart(), @"(^|[.!?\n]\s*)(SORUN|DİKKAT)\b(?!\s+yok)[\s:.,-]*", "$1").Split('\n').Select(line =>
    {
        var trimmed = line.TrimStart('#', ' ');
        return trimmed.StartsWith("* ") || trimmed.StartsWith("- ") ? "• " + trimmed[2..] : trimmed;
    })).Trim();
}
