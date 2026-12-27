using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;

namespace Ekspertiz.Domain.Rules;

/// <summary>G2 — Ağır grafik testinin ölçümleri: hesap ve bellek hatası, yük altında yavaşlama, sıcaklık.</summary>
public sealed class GpuLoadTest
{
    // Tümleşik grafik gücünü işlemciyle paylaşır; arka plandaki programlar hızı sağlam kartta da %25 kadar oynatır.
    public const double GoodSlowdown = 25, BadSlowdown = 40;
    /// <summary>Bunun altındaki sıcaklıkta yavaşlama ısınmaya bağlanmaz.</summary>
    public const double HotCelsius = 80;
    public const double GoodTemperature = 85, BadTemperature = 95;
    public const double GoodPower = 150;
    public const double MinimumSeconds = 20;
    private const double WindowSeconds = 8;

    private readonly List<(double Seconds, double Gflops)> _speeds = new();
    private readonly List<SynchronizedTelemetrySample> _telemetry = new();

    public long WrongResults { get; private set; }
    public long MemoryErrors { get; private set; }
    public long MemoryTestedBytes { get; set; }
    public bool DriverCrashed { get; set; }
    public SafetyStopReason Stop { get; set; }
    public string? StopMessage { get; set; }

    public IReadOnlyList<(double Seconds, double Gflops)> Speeds => _speeds;
    public IReadOnlyList<SynchronizedTelemetrySample> Telemetry => _telemetry;
    public double Elapsed => _speeds.Count == 0 ? 0 : _speeds[^1].Seconds;
    public bool Faulty => DriverCrashed || WrongResults > 0 || MemoryErrors > 0;
    public bool HasResult => Faulty || Elapsed >= MinimumSeconds;

    public void AddWork(double seconds, double gflops, long wrong)
    {
        _speeds.Add((seconds, gflops));
        WrongResults += wrong;
    }

    public void AddMemoryErrors(long count) => MemoryErrors += count;
    public void AddTelemetry(SynchronizedTelemetrySample sample) => _telemetry.Add(sample);

    /// <summary>Kartın kendi sıcaklığı yoksa işlemcininki. Tümleşik grafikte ikisi aynı yongadadır.</summary>
    public static double? TemperatureOf(SynchronizedTelemetrySample sample) => sample.GpuTemperatureCelsius ?? sample.CpuTemperatureCelsius;

    public bool TemperatureIsApproximate => _telemetry.Any(t => t.GpuTemperatureCelsius is null && t.CpuTemperatureIsApproximate);
    public double? HottestCelsius => _telemetry.Select(TemperatureOf).Max();
    public double? Power => Median(_speeds.Select(s => s.Gflops));

    /// <summary>İlk ve son saniyelerin ortanca hızı arasındaki kayıp. İlk 2 saniye kart hızlanırken ölçüldüğü için sayılmaz.</summary>
    public double? SlowdownPercent
    {
        get
        {
            if (Elapsed < MinimumSeconds) return null;
            double? start = Median(_speeds.Where(s => s.Seconds is >= 2 and < 2 + WindowSeconds).Select(s => s.Gflops));
            double? end = Median(_speeds.Where(s => s.Seconds > Elapsed - WindowSeconds).Select(s => s.Gflops));
            return start > 0 && end is not null ? Math.Max(0, 100 * (1 - end.Value / start.Value)) : null;
        }
    }

    private static double? Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        if (sorted.Count == 0) return null;
        int middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    public DiagnosticAttempt ToAttempt(string sessionId, HardwareDevice device, DateTimeOffset startedAt, DateTimeOffset endedAt)
    {
        // Bulunan hata, test sonradan sıcaklık yüzünden dursa bile geçerlidir.
        bool stopped = Stop is not (SafetyStopReason.None or SafetyStopReason.UserCancelled) && !Faulty;
        if (!stopped && !HasResult) throw new InvalidOperationException("Ağır grafik testi en az 20 saniye sürmeli.");

        var parts = new List<string>
        {
            DriverCrashed ? "ekran kartı sürücüsü çöktü" : WrongResults == 0 ? "hesap hatası yok" : $"{WrongResults:N0} hesap hatası",
            $"{MemoryTestedBytes >> 20} MB ekran belleğinde " + (MemoryErrors == 0 ? "hata yok" : $"{MemoryErrors:N0} hata")
        };
        if (SlowdownPercent is { } slow) parts.Add($"yavaşlama %{slow:0}");
        if (HottestCelsius is { } hot) parts.Add($"en yüksek sıcaklık {hot:0} °C{(TemperatureIsApproximate ? " (yaklaşık)" : "")}");
        if (Power is { } power) parts.Add($"güç {power:N0} GFLOPS");

        var attempt = new DiagnosticAttempt
        {
            AttemptId = $"ATT-G2-{endedAt:HHmmss}-{Guid.NewGuid().ToString("N")[..5].ToUpperInvariant()}",
            SessionId = sessionId, DeviceId = device.DeviceId, DeviceIdentitySnapshot = device.Identity,
            TestCode = "G2", TestName = "Ağır Grafik Testi", RuleVersion = "G2-1.0", StartedAtUtc = startedAt, EndedAtUtc = endedAt,
            ExecutionState = stopped ? AttemptExecutionState.StoppedBySafetyGuard : AttemptExecutionState.Completed,
            Source = DataSourceKind.WindowsSystemApi,
            ConditionsSummary = $"{Elapsed:0} saniye yük" + (StopMessage is null ? "" : $". {StopMessage}"),
            MeasuredValueSummary = stopped ? StopMessage : string.Join(", ", parts) + ".",
            InterruptionReason = stopped ? StopMessage : null,
            SafetyStop = stopped ? Stop : null
        };
        void Sample(string name, double? value, string unit)
        {
            if (value is not null) attempt.TimeSeriesSamples.Add(new(endedAt, name, value, unit, DataSourceKind.WindowsSystemApi));
        }
        Sample("Hesap Hatası", WrongResults, "nokta");
        Sample("Sürücü Çökmesi", DriverCrashed ? 1 : 0, "adet");
        Sample("Ekran Belleği Hatası", MemoryTestedBytes > 0 ? MemoryErrors : null, "adet");
        Sample("Denenen Ekran Belleği", MemoryTestedBytes >> 20, "MB");
        Sample("Yavaşlama", SlowdownPercent, "%");
        Sample(TemperatureIsApproximate ? "Yaklaşık Sıcaklık" : "Sıcaklık", HottestCelsius, "°C");
        Sample("Grafik Gücü", Power, "GFLOPS");

        if (stopped)
        {
            attempt.Outcome = FindingOutcome.Unmeasurable;
            return attempt;
        }
        attempt.Outcome = FindingOutcome.Pass; // satırlar yalnızca ölçülmüş denemede değerlendirilir
        var statuses = ExpectedResultRule.Build("G2", attempt).Select(r => r.Status).ToList();
        // Yavaşlama ve ısınma soğutmayla düzelebilir; kart arızası yalnızca yanlış sonuç veya çökmedir.
        attempt.Outcome = Faulty ? FindingOutcome.Issue
            : statuses.Any(s => s is ExpectationStatus.Bad or ExpectationStatus.Warning) ? FindingOutcome.Warning : FindingOutcome.Pass;
        return attempt;
    }
}
