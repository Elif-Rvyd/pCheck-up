using System.Globalization;
using Ekspertiz.Domain.Rules;

namespace Ekspertiz.AI;

/// <summary>Test sonuçlarını anlatan ve soruları yanıtlayan yardımcı. Gerçek yapay zeka bu arayüzle bağlanır.</summary>
public interface IAssistant
{
    /// <summary>Gerçek bir yapay zeka modeli bağlı mı? Değilse ekranda açıkça yazılır.</summary>
    bool IsConnected { get; }

    Task<string> AnswerAsync(string question, IReadOnlyList<ExpectedResultRow> rows, CancellationToken cancellationToken = default);
}

/// <summary>
/// Yapay zeka bağlanana kadar çalışır: soruyu anahtar kelimeden tanır, cevabı yalnızca kayıtlı test sonuçlarından kurar.
/// İnternete hiçbir şey göndermez; bilmediğini söyler, tahmin yürütmez.
/// </summary>
public sealed class LocalAssistant : IAssistant
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    /// <param name="Hint">Ölçüm yoksa önerilen test.</param>
    private sealed record Topic(string Name, string[] Words, string[] Codes, string Hint);

    // Sıra önemlidir: "ekran kartı" ekrandan, "bilgisayar ısınıyor" işlemciden önce aranır.
    private static readonly Topic[] Topics =
    [
        new("Grafik", ["ekran kart", "grafik", "gpu", "oyun"], ["G1", "G2"], "Grafik sayfasındaki testi"),
        new("Isınma ve fan", ["ısın", "sıcak", "soğut", "fan"], ["S1", "S2"], "Soğutma sayfasındaki testi"),
        new("Pil", ["pil", "batarya", "şarj"], ["B1", "B2"], "Pil sayfasındaki testi"),
        new("Hız", ["yavaş", "hız", "kasıyor", "donuyor"], ["İ2", "R1", "D2", "D3", "D1"], "Benchmark testini"),
        new("Disk", ["disk", "ssd", "depolama", "dosya"], ["D1", "D2", "D3"], "Depolama sayfasındaki testi"),
        new("Bellek", ["bellek", "ram", "hafıza"], ["R1", "R2"], "Bellek sayfasındaki testi"),
        new("Ekran", ["ekran", "piksel", "leke", "panel"], ["E1"], "Ekran sayfasındaki renk testini"),
        new("Klavye", ["klavye", "tuş"], ["K1"], "Klavye testini"),
        new("Fare", ["fare", "mouse", "tekerlek", "tıkla"], ["K3"], "Fare testini"),
        new("Kamera", ["kamera", "webcam"], ["M2"], "Ses ve kamera testini"),
        new("Ses", ["ses", "hoparlör", "mikrofon", "müzik"], ["M1"], "Ses ve kamera testini"),
        new("Wi-Fi", ["wifi", "wi-fi", "internet", "kablosuz"], ["W1"], "Wi-Fi testini"),
        new("Bağlantılar", ["usb", "hdmi", "bluetooth", "port", "bağlantı"], ["P1"], "Bağlantılar testini"),
        new("Kasa", ["kasa", "menteşe", "vida"], ["F1"], "Anakart sayfasındaki kasa kontrolünü"),
        new("İşlemci", ["işlemci", "cpu", "çekirdek"], ["İ1", "İ2"], "Benchmark testini"),
        new("Anakart", ["anakart", "sistem hata"], ["A1"], "Hızlı testi")
    ];

    public bool IsConnected => false;

    public Task<string> AnswerAsync(string question, IReadOnlyList<ExpectedResultRow> rows, CancellationToken cancellationToken = default) =>
        Task.FromResult(Answer(question, rows));

    /// <summary>Sonuçları tek bakışta özetleyen ilk cümle.</summary>
    public static string Introduce(IReadOnlyList<ExpectedResultRow> rows)
    {
        if (rows.All(r => r.Status == ExpectationStatus.Unknown))
            return "Merhaba! Henüz ölçüm yok. Testi yapın, sonucun ne anlama geldiğini burada anlatayım.";
        var flagged = Flagged(rows);
        if (flagged.Count == 0) return "Testlere baktım. Ölçülen değerlerde sorun görmedim.";
        int bad = flagged.Count(r => r.Status == ExpectationStatus.Bad), warn = flagged.Count - bad;
        var counts = bad > 0 && warn > 0 ? $"{bad} sorun ve dikkat edilecek {warn} sonuç"
            : bad > 0 ? $"{bad} sorun" : $"dikkat edilecek {warn} sonuç";
        return $"Testlere baktım, {counts} buldum." + (flagged.Count > 1 ? $" En önemlisi: {flagged[0].Label}." : "");
    }

    /// <summary>Sonuçlara uygun hazır sorular.</summary>
    public static IReadOnlyList<string> Suggest(IReadOnlyList<ExpectedResultRow> rows)
    {
        var flagged = Flagged(rows);
        if (flagged.Count == 0)
            return rows.Any(r => r.Status == ExpectationStatus.Good) ? ["Bu bilgisayar alınır mı?", "Neler ölçülmedi?"] : ["Neler ölçülmedi?"];
        var topic = Topics.FirstOrDefault(t => t.Codes.Contains(flagged[0].TestCode) && t.Name != "Hız");
        return topic is null ? ["Önce ne yapmalıyım?", "Bu bilgisayar alınır mı?"]
            : ["Önce ne yapmalıyım?", $"{topic.Name} sonucu ne demek?", "Bu bilgisayar alınır mı?"];
    }

    public static string Answer(string question, IReadOnlyList<ExpectedResultRow> rows)
    {
        var text = question.Trim().ToLower(Turkish);
        if (text.Length == 0) return "Sorunuzu yazın, sonuçlara bakıp yanıtlayayım.";
        var words = text.Split([' ', ',', '.', '?', '!', ';', ':', '\'', '’', '"', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries);
        var plain = string.Join(' ', words);
        bool Has(params string[] keys) => keys.Any(k => k.Contains(' ')
            ? (" " + plain).Contains(" " + k, StringComparison.Ordinal)
            : words.Any(w => w.StartsWith(k, StringComparison.Ordinal)));

        if (Topics.FirstOrDefault(t => Has(t.Words)) is { } topic) return AboutTopic(topic, rows);
        if (Has("ölçülmedi", "ölçülmeyen", "eksik", "atlan")) return Missing(rows);

        bool measured = rows.Any(r => r.Status != ExpectationStatus.Unknown);
        bool buying = Has("alınır", "alın", "alay", "alma", "satın", "değer", "fiyat", "pazarlık");
        bool general = Has("önce", "ne yap", "nereden", "sorun", "özet", "sonuç", "durum", "nasıl", "sağlam", "iyi", "kötü", "arıza", "anlat");
        if (buying || general)
        {
            if (!measured) return "Henüz ölçüm yok, bu yüzden yorum yapamam. Önce Hızlı testi yapın.";
            return buying ? Buying(rows) : Has("önce", "ne yap", "nereden") ? FirstStep(rows) : Summary(rows);
        }
        if (Has("merhaba", "selam", "günaydın", "iyi akşam")) return "Merhaba! " + Introduce(rows);
        if (Has("teşekkür", "sağ ol", "sağol")) return "Rica ederim. Aklınıza takılan başka bir sonuç varsa sorabilirsiniz.";
        return "Bunu test sonuçlarından yanıtlayamıyorum. Pil, disk, ekran, klavye, ses, kamera, ısınma veya hız hakkında sorabilirsiniz.";
    }

    private static List<ExpectedResultRow> Flagged(IEnumerable<ExpectedResultRow> rows) =>
        rows.Where(r => r.Status is ExpectationStatus.Bad or ExpectationStatus.Warning).OrderByDescending(r => r.Status).ToList();

    private static string AboutTopic(Topic topic, IReadOnlyList<ExpectedResultRow> rows)
    {
        var own = rows.Where(r => topic.Codes.Contains(r.TestCode) && r.Status != ExpectationStatus.Unknown).ToList();
        var absent = rows.Where(r => topic.Codes.Contains(r.TestCode) && r.Absent).Select(r => r.Label).Distinct().ToList();
        if (own.Count == 0 && absent.Count > 0 && rows.Where(r => topic.Codes.Contains(r.TestCode)).All(r => r.Absent))
            return $"{string.Join(", ", absent)}: bu bilgisayarda yok. Bu yüzden ölçülmez, arıza değildir.";
        if (own.Count == 0) return $"{topic.Name} için henüz ölçüm yok. {topic.Hint} yapın, sonucu anlatayım.";
        var flagged = Flagged(own);
        if (flagged.Count == 0)
            return $"{topic.Name} tarafında sorun görünmüyor.\n" + string.Join("\n", own.Take(4).Select(r => $"{r.Label}: {r.Measured}"));
        return string.Join("\n\n", flagged.Select(Explain));
    }

    private static string Explain(ExpectedResultRow row) => string.Join("\n", new[]
    {
        $"{row.Label}: {row.Measured}. Normali: {row.Expected}.", row.Problem,
        string.IsNullOrWhiteSpace(row.Advice) ? null : "Ne yapmalı: " + row.Advice
    }.Where(s => !string.IsNullOrWhiteSpace(s)));

    private static string FirstStep(IReadOnlyList<ExpectedResultRow> rows)
    {
        var flagged = Flagged(rows);
        if (flagged.Count == 0) return "Acil bir iş görünmüyor. " + Missing(rows);
        var rest = flagged.Skip(1).Take(3).Select(r => r.Label).ToList();
        return "Önce şuna bakın.\n" + Explain(flagged[0]) + (rest.Count == 0 ? "" : "\n\nSonra: " + string.Join(", ", rest) + ".");
    }

    private static string Summary(IReadOnlyList<ExpectedResultRow> rows)
    {
        var flagged = Flagged(rows);
        return Introduce(rows) + (flagged.Count == 0 ? "" : "\n" + string.Join("\n", flagged.Select(r => $"• {r.Label}: {r.Measured}")));
    }

    private static string Buying(IReadOnlyList<ExpectedResultRow> rows)
    {
        var bad = rows.Where(r => r.Status == ExpectationStatus.Bad).Select(r => r.Label).ToList();
        int missing = rows.Count(r => r.Status == ExpectationStatus.Unknown && !r.Absent);
        var note = missing > 0 ? $" {missing} değer ölçülmedi; karardan önce onları da tamamlayın." : "";
        return (bad.Count == 0
            ? "Ölçülen değerlerde alıma engel bir sorun görmedim."
            : $"Şu sorunlar var: {string.Join(", ", bad)}. Onarım ücretini öğrenip fiyattan düşün; satıcı kabul etmezse acele etmeyin.")
            + note + " Kararı yalnızca bu testlere bakarak vermeyin, cihazı elinizde de inceleyin.";
    }

    private static string Missing(IReadOnlyList<ExpectedResultRow> rows)
    {
        var names = rows.Where(r => r.Status == ExpectationStatus.Unknown && !r.Absent).Select(r => r.Label).Distinct().ToList();
        return names.Count == 0 ? "Bütün değerler ölçülmüş."
            : $"Ölçülmeyenler: {string.Join(", ", names.Take(8))}" + (names.Count > 8 ? $" ve {names.Count - 8} değer daha." : ".");
    }
}
