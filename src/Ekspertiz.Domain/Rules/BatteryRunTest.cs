using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;

namespace Ekspertiz.Domain.Rules;

/// <summary>Tek okuma. Kapasiteler mWh, güç mW; Windows gücü vermezse PowerMw null kalır.</summary>
public sealed record BatteryReading(double Seconds, bool OnBattery, double FullMwh, double RemainingMwh, double? PowerMw);

public enum BatteryRunStop { None, ChargerConnected, ComputerSlept, BatteryLow, Unreadable }

/// <summary>
/// B2 — Pil süresi. Pildeyken harcanan enerjiyi ölçer ve dolu pilin aynı kullanımda kaç dakika dayanacağını hesaplar.
/// Ayrıca yıpranmış pillerde görülen ani şarj düşüşünü yakalar.
/// </summary>
public sealed class BatteryRunTest
{
    public const double MinimumSeconds = 180;
    public const double GoodMinutes = 180, BadMinutes = 60;
    public const double SuddenDropPercentLimit = 3;
    private const double LowChargePercent = 8, LongestGapSeconds = 60;
    /// <summary>Pil denetleyicisi kapasiteyi en çok dakikada bir yeniler; gecikme ani düşüş sanılmamalı.</summary>
    private const double RefreshDelaySeconds = 60;

    private readonly List<BatteryReading> _readings = new();
    private readonly List<BatteryReading> _changes = new();

    public BatteryRunStop Stop { get; private set; }
    public double SuddenDropPercent { get; private set; }
    public BatteryReading? Last => _readings.LastOrDefault();
    public double ElapsedSeconds => _readings.Count == 0 ? 0 : _readings[^1].Seconds - _readings[0].Seconds;
    public double? ChargePercent => Last is { } r ? Math.Clamp(100 * r.RemainingMwh / r.FullMwh, 0, 100) : null;
    public bool HasResult => ElapsedSeconds >= MinimumSeconds && AveragePowerMw is > 0;

    /// <returns>Ölçüm sürüyorsa true.</returns>
    public bool Add(BatteryReading reading)
    {
        if (Stop != BatteryRunStop.None) return false;
        if (reading.FullMwh <= 0 || reading.RemainingMwh < 0) return End(BatteryRunStop.Unreadable);
        if (!reading.OnBattery) return End(BatteryRunStop.ChargerConnected);
        if (Last is { } previous)
        {
            if (reading.Seconds - previous.Seconds > LongestGapSeconds) return End(BatteryRunStop.ComputerSlept);
            if (reading.RemainingMwh != previous.RemainingMwh)
            {
                CheckSuddenDrop(previous, reading);
                _changes.Add(reading);
            }
        }
        _readings.Add(reading);
        return 100 * reading.RemainingMwh / reading.FullMwh > LowChargePercent || End(BatteryRunStop.BatteryLow);
    }

    private bool End(BatteryRunStop reason)
    {
        Stop = reason;
        return false;
    }

    private void CheckSuddenDrop(BatteryReading previous, BatteryReading now)
    {
        double lost = previous.RemainingMwh - now.RemainingMwh;
        double percent = 100 * lost / now.FullMwh;
        double since = now.Seconds - (_changes.Count > 0 ? _changes[^1] : _readings[0]).Seconds;
        double power = Math.Max(now.PowerMw ?? 0, previous.PowerMw ?? 0);
        double expected = power * (since + RefreshDelaySeconds) / 3600;
        if (percent >= SuddenDropPercentLimit && lost > 3 * expected) SuddenDropPercent = Math.Max(SuddenDropPercent, percent);
    }

    /// <summary>
    /// Önce gerçekten eksilen enerjiye bakılır; ölçüm iki kapasite yenilemesi arasında yapılır ki başlangıç ve bitişteki gecikme sonucu bozmasın.
    /// Eksilme henüz çok küçükse veya ani düşüş varsa bildirilen gücün ortalaması kullanılır.
    /// </summary>
    public double? AveragePowerMw
    {
        get
        {
            if (_changes.Count >= 2 && SuddenDropPercent == 0)
            {
                var (first, last) = (_changes[0], _changes[^1]);
                double seconds = last.Seconds - first.Seconds, used = first.RemainingMwh - last.RemainingMwh;
                if (seconds >= 120 && used >= first.FullMwh * .01) return used * 3600 / seconds;
            }
            var reported = _readings.Where(r => r.PowerMw is > 0).Select(r => r.PowerMw!.Value).ToList();
            return reported.Count > 0 ? reported.Average() : null;
        }
    }

    public double? FullRuntimeMinutes => AveragePowerMw is > 0 and var p && Last is { } r ? r.FullMwh / p * 60 : null;
    public double? RemainingMinutes => AveragePowerMw is > 0 and var p && Last is { } r ? r.RemainingMwh / p * 60 : null;

    public static string FormatMinutes(double minutes)
    {
        int total = (int)Math.Round(minutes);
        return total < 60 ? $"{total} dk" : total % 60 == 0 ? $"{total / 60} sa" : $"{total / 60} sa {total % 60} dk";
    }

    public DiagnosticAttempt ToAttempt(string sessionId, HardwareDevice battery, DateTimeOffset startedAt, DateTimeOffset endedAt, double? healthPercent)
    {
        if (!HasResult) throw new InvalidOperationException("Pil süresi için en az 3 dakika ölçüm gerekir.");
        double runtime = FullRuntimeMinutes!.Value, watts = AveragePowerMw!.Value / 1000;
        double? asNew = healthPercent is > 0 and < 95 ? runtime / (healthPercent.Value / 100) : null;
        var outcome = runtime < BadMinutes || SuddenDropPercent > 0 ? FindingOutcome.Issue
            : runtime < GoodMinutes ? FindingOutcome.Warning : FindingOutcome.Pass;

        var attempt = new DiagnosticAttempt
        {
            AttemptId = $"ATT-B2-{endedAt:HHmmss}-{Guid.NewGuid().ToString("N")[..5].ToUpperInvariant()}",
            SessionId = sessionId, DeviceId = battery.DeviceId, DeviceIdentitySnapshot = battery.Identity,
            TestCode = "B2", TestName = "Pil Süresi", StartedAtUtc = startedAt, EndedAtUtc = endedAt,
            ExecutionState = AttemptExecutionState.Completed, Outcome = outcome,
            Source = DataSourceKind.WindowsSystemApi, MeasurementUnit = "dakika",
            ConditionsSummary = $"Pilde {FormatMinutes(ElapsedSeconds / 60)} ölçüldü | Ortalama tüketim {watts:0.0} W",
            MeasuredValueSummary = $"Dolu pil bu kullanımda yaklaşık {FormatMinutes(runtime)} dayanır. Ortalama tüketim {watts:0.0} W, ölçüm {FormatMinutes(ElapsedSeconds / 60)}."
                + (asNew is { } n ? $" Pil yeni olsaydı yaklaşık {FormatMinutes(n)} dayanırdı." : "")
                + (SuddenDropPercent > 0 ? $" Şarj bir anda %{SuddenDropPercent:0} düştü." : "")
        };
        void Sample(string name, double value, string unit) =>
            attempt.TimeSeriesSamples.Add(new(endedAt, name, value, unit, DataSourceKind.WindowsSystemApi));
        Sample("Pil Süresi", runtime, "dk");
        Sample("Ortalama Tüketim", watts, "W");
        Sample("Ani Düşüş", SuddenDropPercent, "%");
        if (asNew is { } fresh) Sample("Yeni Pille Süre", fresh, "dk");
        return attempt;
    }
}
