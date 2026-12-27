using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using Ekspertiz.Infrastructure.Updates;
using Xunit;

namespace Ekspertiz.Tests;

public sealed class UpdateClientTests
{
    private const string Address = "https://ornek.test/ekspertiz";
    private static readonly byte[] Setup = [.. Enumerable.Range(0, 300_000).Select(i => (byte)(i * 7))];

    private sealed class Site(string info, byte[] setup) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Asked.Add(request.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = request.RequestUri.AbsolutePath.EndsWith(".json") ? new StringContent(info) : new ByteArrayContent(setup)
            });
        }
    }

    private static string Info(string version) =>
        $$"""{"surum":"{{version}}","sha256":"{{Convert.ToHexString(SHA256.HashData(Setup))}}","boyut":{{Setup.Length}}}""";

    private static string? Latest(string info) =>
        new UpdateClient(Address, "", new Site(info, [])).CheckAsync(new Version(1, 9, 0, 0)).GetAwaiter().GetResult()?.Version;

    [Fact]
    public void OnlyANewerVersionIsOffered()
    {
        Assert.Equal("1.10.0", Latest(Info("1.10.0")));
        Assert.Null(Latest(Info("1.9.0")));
        Assert.Null(Latest(Info("1.9")));
        Assert.Null(Latest(Info("1.8.5")));
        Assert.Null(Latest(Info("yeni")));
        Assert.Null(Latest("<html>bulunamadı</html>"));
        Assert.Null(Latest("{}"));
    }

    [Fact]
    public void OnlySecureAddressesAreUsed()
    {
        var site = new Site(Info("2.0.0"), []);
        foreach (var address in new[] { null, "", "http://ornek.test", "file:///C:/x" })
        {
            var client = new UpdateClient(address, "", site);
            Assert.False(client.IsEnabled);
            Assert.Null(client.CheckAsync(new Version(1, 0)).GetAwaiter().GetResult());
        }
        Assert.Empty(site.Asked);
    }

    [Fact]
    public void ABrokenDownloadIsDeleted()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ekspertiz-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            UpdateClient Client(byte[] served) => new(Address, folder, new Site(Info("2.0.0"), served));
            var update = Client(Setup).CheckAsync(new Version(1, 0)).GetAwaiter().GetResult()!;
            var path = Client(Setup).DownloadAsync(update).GetAwaiter().GetResult();
            Assert.Equal(Setup, File.ReadAllBytes(path));

            var changed = (byte[])Setup.Clone();
            changed[1234] ^= 1;
            foreach (var bad in new[] { changed, Setup[..^1], [.. Setup, 0] })
            {
                Assert.Throws<InvalidDataException>(() => { Client(bad).DownloadAsync(update).GetAwaiter().GetResult(); });
                Assert.False(File.Exists(path));
            }
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
