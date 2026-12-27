using Ekspertiz.AI;
using Ekspertiz.Domain.Rules;
using Xunit;

namespace Ekspertiz.Tests;

public sealed class AssistantTests
{
    private static readonly ExpectedResultRow[] Rows =
    [
        new("D1", "Boş disk alanı", "En az %15 boş", "%7", ExpectationStatus.Warning, "Disk dolmak üzere.", "Yer açın."),
        new("B1", "Pil sağlığı", "En az %75", "%46", ExpectationStatus.Bad, "Pil çok yıpranmış.", "Pili değiştirin."),
        new("E1", "Ölü piksel veya leke", "0 nokta", "0 nokta", ExpectationStatus.Good),
        new("G1", "Görüntü akıcılığı", "En az 44 kare/sn", "60 kare/sn", ExpectationStatus.Good),
        new("M2", "Kamera", "Net görüntü", "Ölçülmedi", ExpectationStatus.Unknown)
    ];

    [Fact]
    public void AnswersComeFromTheMeasuredRow()
    {
        var battery = LocalAssistant.Answer("PİLİM kötü mü?", Rows);
        Assert.Contains("%46", battery);
        Assert.Contains("Pili değiştirin.", battery);
        Assert.DoesNotContain("Boş disk", battery);
        Assert.Contains("60 kare/sn", LocalAssistant.Answer("Ekran kartı nasıl?", Rows));
        Assert.Contains("0 nokta", LocalAssistant.Answer("Ekran sağlam mı", Rows));
    }

    [Fact]
    public void UnmeasuredAndUnknownQuestionsAreNotGuessed()
    {
        Assert.Contains("henüz ölçüm yok", LocalAssistant.Answer("Kamera çalışıyor mu?", Rows));
        Assert.Contains("yanıtlayamıyorum", LocalAssistant.Answer("Hava bugün kaç derece?", Rows));
        Assert.Contains("yorum yapamam", LocalAssistant.Answer("Bu bilgisayar alınır mı?", []));
        Assert.Contains("Kamera", LocalAssistant.Answer("Neler ölçülmedi?", Rows));
    }

    [Fact]
    public void WorstResultComesFirstAndSuggestionsAreAnswerable()
    {
        Assert.Contains("1 sorun ve dikkat edilecek 1 sonuç", LocalAssistant.Introduce(Rows));
        Assert.Contains("En önemlisi: Pil sağlığı", LocalAssistant.Introduce(Rows));
        Assert.StartsWith("Önce şuna bakın.\nPil sağlığı", LocalAssistant.Answer("Önce ne yapmalıyım?", Rows));
        Assert.Contains("Pil sağlığı", LocalAssistant.Answer("Bu bilgisayar alınır mı?", Rows));
        Assert.All(LocalAssistant.Suggest(Rows), q => Assert.DoesNotContain("yanıtlayamıyorum", LocalAssistant.Answer(q, Rows)));
        Assert.False(new LocalAssistant().IsConnected);
    }
}
