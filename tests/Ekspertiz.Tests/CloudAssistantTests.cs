using System.Net;
using System.Net.Http;
using System.Text.Json;
using Ekspertiz.AI;
using Ekspertiz.Domain.Rules;
using Xunit;

namespace Ekspertiz.Tests;

public sealed class CloudAssistantTests
{
    private static readonly ExpectedResultRow[] Rows =
    [
        new("D2", "Disk okuma hızı", "En az 400", "1.600 MiB/sn", ExpectationStatus.Good),
        new("K1", "Klavye", "Hepsi çalışır", "-", ExpectationStatus.Unknown),
        new("B1", "Pil sağlığı", "%80 ve üstü", "%46", ExpectationStatus.Bad, "Pil çok yıpranmış.", "Pili değiştirin.")
    ];

    private sealed class Server(HttpStatusCode code, string body) : HttpMessageHandler
    {
        public string Sent = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Sent = await request.Content!.ReadAsStringAsync(token);
            if (code == 0) throw new HttpRequestException("yok");
            return new HttpResponseMessage(code) { Content = new StringContent(body) };
        }
    }

    private static string Ask(Server server) =>
        CloudAssistant.Create("https://ornek.test/", server).AnswerAsync(" Pil nasıl? ", Rows).GetAwaiter().GetResult();

    [Fact]
    public void AnswerIsShownAsPlainText()
    {
        var server = new Server(HttpStatusCode.OK, """{"cevap":"## Pil\n**Yıpranmış.**\n* Değiştirin"}""");
        Assert.Equal("Pil\nYıpranmış.\n• Değiştirin", Ask(server));
        using var sent = JsonDocument.Parse(server.Sent);
        Assert.Equal("Pil nasıl?", sent.RootElement.GetProperty("soru").GetString());
        var results = sent.RootElement.GetProperty("sonuclar").GetString()!;
        Assert.StartsWith("SORUN Pil sağlığı: %46.", results);
        Assert.Contains("Klavye: ölçülmedi", results);
    }

    [Fact]
    public void LabelBeforeASentenceIsRemoved()
    {
        Assert.Equal("Pil yıpranmış.", Ask(new Server(HttpStatusCode.OK, """{"cevap":"SORUN Pil yıpranmış."}""")));
        Assert.Equal("Fan tozlu.", Ask(new Server(HttpStatusCode.OK, """{"cevap":"**DİKKAT:** Fan tozlu."}""")));
        Assert.Equal("Soğutun. İşlemci sıcak.", Ask(new Server(HttpStatusCode.OK, """{"cevap":"Soğutun. SORUN İşlemci sıcak."}""")));
        Assert.Equal("Sorun pilde.", Ask(new Server(HttpStatusCode.OK, """{"cevap":"Sorun pilde."}""")));
        Assert.Equal("SORUN yok.", Ask(new Server(HttpStatusCode.OK, """{"cevap":"SORUN yok."}""")));
    }

    [Fact]
    public void ReadyAnswerIsUsedWhenTheServerCannotAnswer()
    {
        Assert.StartsWith("Bugünkü yapay zeka soru hakkı doldu.", Ask(new Server(HttpStatusCode.TooManyRequests, "{}")));
        foreach (var server in new Server[] { new(0, ""), new(HttpStatusCode.OK, "<html>"), new(HttpStatusCode.OK, "[]"), new(HttpStatusCode.OK, "{\"cevap\":5}"), new(HttpStatusCode.BadGateway, "{}") })
        {
            var answer = Ask(server);
            Assert.StartsWith("Yapay zeka", answer);
            Assert.Contains("Pil sağlığı: %46", answer);
        }
    }

    [Fact]
    public void WithoutASecureAddressNothingIsSent()
    {
        foreach (var address in new[] { null, "", "http://ornek.test", "ornek" })
            Assert.False(CloudAssistant.Create(address).IsConnected);
    }

    [Fact]
    public void ResultsNeverExceedTheServerLimit()
    {
        var many = Enumerable.Range(0, 500).Select(i => new ExpectedResultRow("X", "Uzun adlı ölçüm " + i, "a", new string('b', 80), ExpectationStatus.Good)).Append(Rows[2]).ToList();
        var text = CloudAssistant.Describe(many);
        Assert.True(text.Length <= CloudAssistant.MaximumResults);
        Assert.StartsWith("SORUN", text);
    }
}
