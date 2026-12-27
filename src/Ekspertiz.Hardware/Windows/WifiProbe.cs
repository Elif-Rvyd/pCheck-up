using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Ekspertiz.Domain.Rules;

namespace Ekspertiz.Hardware.Windows;

/// <summary>Yanıt süresini ve kullanıcı isterse internet hızını ölçer. Wi-Fi adresine bağlanır ki kablolu ağ sonucu karıştırmasın.</summary>
public sealed class WifiProbe
{
    /// <summary>Kullanıcı internet ölçümünü seçmedikçe bu adrese hiçbir istek gitmez.</summary>
    public const string InternetHost = "speed.cloudflare.com";
    public const int MaximumDownloadBytes = 50_000_000;
    private const int TimeoutMilliseconds = 1000;

    private readonly IPAddress? _local;
    private Func<CancellationToken, Task<double?>>? _measure;

    private WifiProbe(IPAddress? local) => _local = local;

    public WifiProbeTarget Target { get; private set; }

    /// <summary>Bazı modemler yanıt vermez. Sırayla ping ve sık açık olan kapılar denenir; hiçbiri olmazsa ve izin varsa internet kullanılır.</summary>
    public static async Task<WifiProbe> CreateAsync(IPAddress? modem, IPAddress? local, bool allowInternet, CancellationToken token)
    {
        var probe = new WifiProbe(local);
        if (modem is not null)
        {
            var options = new List<Func<CancellationToken, Task<double?>>> { _ => PingAsync(modem) };
            options.AddRange(new[] { 53, 80, 443 }.Select(port => (Func<CancellationToken, Task<double?>>)(t => probe.ConnectAsync(new IPEndPoint(modem, port), t))));
            var answers = await Task.WhenAll(options.Select(o => o(token)));
            int first = Array.FindIndex(answers, a => a is not null);
            if (first >= 0)
            {
                probe._measure = options[first];
                probe.Target = WifiProbeTarget.Modem;
                return probe;
            }
        }
        if (!allowInternet) return probe;
        try
        {
            var address = (await Dns.GetHostAddressesAsync(InternetHost, AddressFamily.InterNetwork, token)).FirstOrDefault();
            if (address is null) return probe;
            var target = new IPEndPoint(address, 443);
            if (await probe.ConnectAsync(target, token) is null) return probe;
            probe._measure = t => probe.ConnectAsync(target, t);
            probe.Target = WifiProbeTarget.Internet;
        }
        catch (SocketException) { }
        return probe;
    }

    public Task<double?> MeasureAsync(CancellationToken token) => _measure?.Invoke(token) ?? Task.FromResult<double?>(null);

    private static async Task<double?> PingAsync(IPAddress address)
    {
        try
        {
            using var ping = new Ping();
            var clock = Stopwatch.StartNew();
            var reply = await ping.SendPingAsync(address, TimeoutMilliseconds);
            // RoundtripTime tam sayıdır; 1 ms altında 0 gösterir.
            return reply.Status == IPStatus.Success ? reply.RoundtripTime > 0 ? reply.RoundtripTime : Math.Min(1, clock.Elapsed.TotalMilliseconds) : null;
        }
        catch (PingException) { return null; }
    }

    private async Task<double?> ConnectAsync(IPEndPoint target, CancellationToken token)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeoutMilliseconds);
        var clock = Stopwatch.StartNew();
        try
        {
            if (_local is not null) socket.Bind(new IPEndPoint(_local, 0));
            await socket.ConnectAsync(target, limit.Token);
            return clock.Elapsed.TotalMilliseconds;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
        // "Reddedildi" de karşı taraftan gelen bir yanıttır; ama Windows bunu yeniden denediği için süresi ölçüye alınmaz.
        catch (SocketException) { return null; }
    }

    /// <summary>En çok 8 saniye veya 50 MB indirir; gelen veri saklanmaz.</summary>
    /// <returns>Mbps; ölçülemezse null.</returns>
    public async Task<double?> DownloadAsync(CancellationToken token, int bytes = MaximumDownloadBytes)
    {
        using var handler = new SocketsHttpHandler
        {
            UseProxy = false, AllowAutoRedirect = false,
            ConnectCallback = async (context, t) =>
            {
                var address = (await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, AddressFamily.InterNetwork, t)).First();
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    if (_local is not null) socket.Bind(new IPEndPoint(_local, 0));
                    await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), t);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch { socket.Dispose(); throw; }
            }
        };
        using var client = new HttpClient(handler);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(13));
        long total = 0;
        var clock = new Stopwatch();
        try
        {
            using var response = await client.GetAsync($"https://{InternetHost}/__down?bytes={bytes}", HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (!response.IsSuccessStatusCode) return null;
            await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
            var buffer = new byte[128 * 1024];
            clock.Start();
            int read;
            while (clock.Elapsed.TotalSeconds < 8 && (read = await stream.ReadAsync(buffer, limit.Token)) > 0) total += read;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or SocketException || ex is OperationCanceledException && !token.IsCancellationRequested) { }
        return total >= 200_000 && clock.Elapsed.TotalSeconds > .05 ? total * 8 / 1e6 / clock.Elapsed.TotalSeconds : null;
    }
}
