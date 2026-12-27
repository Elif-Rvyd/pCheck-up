using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;

namespace Ekspertiz.Domain.Rules;

/// <summary>Tek okuma. Ağ adı ve modem adresi bilerek okunmaz.</summary>
public sealed record WifiReading(bool Connected, double? SignalDbm, double? LinkMbps, double? FrequencyMhz, string? Generation);

public enum WifiProbeTarget { None, Modem, Internet }

/// <summary>W1 — Wi-Fi sinyali, bağlantı hızı, kopma ve yanıt süresi. Ağ yavaşlığı ile kart arızası ayrı tutulur.</summary>
public sealed class WifiRunTest
{
    public const double GoodSignal = 60, WeakSignal = 40;
    public const double GoodLink = 100, SlowLink = 20;
    public const double GoodInternet = 25, SlowInternet = 5;
    public const double GoodLossPercent = 2, BadLossPercent = 10;
    public const int MinimumReadings = 20;
    private const int MinimumProbes = 10;

    private readonly List<WifiReading> _readings = new();
    private readonly List<double?> _probes = new();
    private bool _wasConnected;

    public WifiProbeTarget Target { get; set; }
    public double? InternetMbps { get; set; }
    public int Drops { get; private set; }
    public int Count => _readings.Count;
    public bool HasResult => _readings.Count(r => r.Connected) >= MinimumReadings;
    public WifiReading? Last => _readings.LastOrDefault();
    public IReadOnlyList<WifiReading> Readings => _readings;

    public void Add(WifiReading reading)
    {
        if (_wasConnected && !reading.Connected) Drops++;
        _wasConnected = reading.Connected;
        _readings.Add(reading);
    }

    /// <summary>Yanıt gelmediyse null. Bağlantı koptuğunda çağrılmaz; kopma ayrıca sayılır.</summary>
    public void AddProbe(double? milliseconds) => _probes.Add(milliseconds);

    /// <summary>Windows'un kullandığı ölçek: −50 dBm ve üstü %100, −100 dBm %0.</summary>
    public static double SignalPercent(double dbm) => Math.Clamp(2 * (dbm + 100), 0, 100);

    public double? Signal => Median(_readings.Where(r => r is { Connected: true, SignalDbm: not null }).Select(r => SignalPercent(r.SignalDbm!.Value)));
    public double? LinkMbps => Median(_readings.Where(r => r is { Connected: true, LinkMbps: > 0 }).Select(r => r.LinkMbps!.Value));
    public double? Latency => LossPercent is null ? null : Median(_probes.OfType<double>());

    /// <summary>Hiç yanıt gelmediyse karşı taraf yanıt vermiyordur; bu kayıp sayılmaz.</summary>
    public double? LossPercent => Target == WifiProbeTarget.None || _probes.Count < MinimumProbes || _probes.All(p => p is null)
        ? null : 100.0 * _probes.Count(p => p is null) / _probes.Count;

    public string? Band => Last?.FrequencyMhz switch
    {
        null or 0 => null,
        < 3000 => "2,4 GHz",
        < 5925 => "5 GHz",
        _ => "6 GHz"
    };

    public static double GoodLatency(bool internet) => internet ? 100 : 30;
    public static double BadLatency(bool internet) => internet ? 300 : 100;

    private static double? Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        if (sorted.Count == 0) return null;
        int middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    public DiagnosticAttempt ToAttempt(string sessionId, HardwareDevice device, DateTimeOffset startedAt, DateTimeOffset endedAt)
    {
        if (!HasResult) throw new InvalidOperationException("Wi-Fi testi için bağlantı en az 20 saniye açık kalmalı.");
        var generation = _readings.LastOrDefault(r => r.Connected)?.Generation;
        var parts = new List<string>();
        if (generation is not null) parts.Add(generation);
        if (Band is not null) parts.Add(Band);
        if (Signal is { } s) parts.Add($"sinyal %{s:0}");
        if (LinkMbps is { } l) parts.Add($"bağlantı hızı {l:0} Mbps");
        parts.Add(Drops == 0 ? "kopma yok" : $"{Drops} kopma");
        if (Latency is { } ms) parts.Add($"{(Target == WifiProbeTarget.Internet ? "internet" : "modem")} yanıtı {ms:0} ms, kayıp %{LossPercent:0.#}");
        if (InternetMbps is { } net) parts.Add($"internet {net:0.#} Mbps");

        var attempt = new DiagnosticAttempt
        {
            AttemptId = $"ATT-W1-{endedAt:HHmmss}-{Guid.NewGuid().ToString("N")[..5].ToUpperInvariant()}",
            SessionId = sessionId, DeviceId = device.DeviceId, DeviceIdentitySnapshot = device.Identity,
            TestCode = "W1", TestName = "Wi-Fi Sinyali, Hızı ve Kopma", StartedAtUtc = startedAt, EndedAtUtc = endedAt,
            ExecutionState = AttemptExecutionState.Completed, Source = DataSourceKind.WindowsSystemApi,
            ConditionsSummary = $"{(endedAt - startedAt).TotalSeconds:0} saniye ölçüldü",
            MeasuredValueSummary = string.Join(", ", parts) + "."
        };
        void Sample(string name, double? value, string unit)
        {
            if (value is not null) attempt.TimeSeriesSamples.Add(new(endedAt, name, value, unit, DataSourceKind.WindowsSystemApi));
        }
        Sample("Kopma", Drops, "adet");
        Sample("Sinyal", Signal, "%");
        Sample("Bağlantı Hızı", LinkMbps, "Mbps");
        string who = Target == WifiProbeTarget.Internet ? "İnternet" : "Modem";
        Sample(who + " Yanıtı", Latency, "ms");
        Sample("Kayıp", LossPercent, "%");
        Sample("İnternet Hızı", InternetMbps, "Mbps");

        // Zayıf sinyal ve yavaş internet ortamdan kaynaklanabilir. Yalnızca sinyal iyiyken görülen kopma veya kayıp karta işaret eder.
        bool strong = Signal >= GoodSignal;
        attempt.Outcome = FindingOutcome.Pass; // satırlar yalnızca ölçülmüş denemede değerlendirilir
        attempt.Outcome = strong && (Drops >= 2 || Target == WifiProbeTarget.Modem && LossPercent > BadLossPercent) ? FindingOutcome.Issue
            : ExpectedResultRule.Build("W1", attempt).Any(r => r.Status is ExpectationStatus.Bad or ExpectationStatus.Warning) ? FindingOutcome.Warning
            : FindingOutcome.Pass;
        return attempt;
    }
}
