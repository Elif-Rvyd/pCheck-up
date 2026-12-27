using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;
using Xunit;

namespace Ekspertiz.Tests;

public sealed class ExpectedResultTests
{
    private static readonly string[] AllCodes =
        ["A1", "B1", "B2", "D1", "D2", "D3", "E1", "F1", "G1", "G2", "İ1", "İ2", "K1", "K3", "M1", "M2", "P1", "R1", "R2", "S1", "S2", "W1"];

    [Fact]
    public void EveryPageShowsExpectedValueBeforeAnyMeasurement()
    {
        foreach (var code in AllCodes)
        {
            var rows = ExpectedResultRule.Build(code, null);
            Assert.NotEmpty(rows);
            Assert.All(rows, r =>
            {
                Assert.False(string.IsNullOrWhiteSpace(r.Expected));
                Assert.Equal(ExpectationStatus.Unknown, r.Status);
                Assert.Null(r.Problem);
            });
        }
    }

    [Fact]
    public void SlowBenchmarkIsRedAndExplainsTheProblem()
    {
        var slow = Attempt("İ2");
        slow.Benchmarks.AddRange([Series("FFT • tek iş parçacığı", 200), Series("FFT • 8 iş parçacığı", 240), Series("Bellek", 1)]);
        slow.TimeSeriesSamples.Add(Sample("CPU Sıcaklığı", 97));
        var rows = ExpectedResultRule.Build("İ2", slow);
        Assert.Equal(4, rows.Count);
        Assert.All(rows, r =>
        {
            Assert.Equal(ExpectationStatus.Bad, r.Status);
            Assert.False(string.IsNullOrWhiteSpace(r.Problem));
            Assert.False(string.IsNullOrWhiteSpace(r.Advice));
        });

        var fast = Attempt("İ2");
        fast.Benchmarks.AddRange([Series("FFT • tek iş parçacığı", 5800), Series("FFT • 7 iş parçacığı", 19400), Series("Bellek", 5)]);
        fast.TimeSeriesSamples.Add(Sample("CPU Sıcaklığı", 80));
        Assert.All(ExpectedResultRule.Build("İ2", fast), r => Assert.Equal(ExpectationStatus.Good, r.Status));
    }

    [Fact]
    public void BatteryColoursMatchTheScoringThresholds()
    {
        ExpectationStatus Status(double ratio)
        {
            var a = Attempt("B1");
            a.TimeSeriesSamples.Add(Sample("Tam Dolum / Tasarım Oranı", ratio));
            return ExpectedResultRule.Build("B1", a).Single().Status;
        }
        Assert.Equal(ExpectationStatus.Good, Status(75));
        Assert.Equal(ExpectationStatus.Warning, Status(74.9));
        Assert.Equal(ExpectationStatus.Bad, Status(54.9));
    }

    [Fact]
    public void MissingTemperatureSensorIsNeitherAFaultNorAHazardStop()
    {
        // Yeni kayıt ve SafetyStop alanı bulunmayan eski kayıt aynı değerlendirilir.
        foreach (var attempt in new[]
                 {
                     Attempt("İ2", AttemptExecutionState.StoppedBySafetyGuard, FindingOutcome.Unmeasurable, SafetyStopReason.MissingRequiredThermalMonitoring),
                     Attempt("İ2", AttemptExecutionState.StoppedBySafetyGuard, FindingOutcome.Unmeasurable, null,
                         "Güvenlik Bekçisi (D01): Yük başlatılmadı (MissingRequiredThermalMonitoring)")
                 })
        {
            Assert.False(ExpectedResultRule.IsHazardStop(attempt));
            Assert.All(ExpectedResultRule.Build("İ2", attempt), r => Assert.Equal(ExpectationStatus.Unknown, r.Status));
            Assert.False(Report(attempt).HasSafetyStopInSession);
        }
    }

    [Fact]
    public void OverheatingStillStopsTheOverallLabelAndTurnsRed()
    {
        var older = Attempt("İ2");
        older.Benchmarks.AddRange([Series("a", 1000), Series("7", 4600), Series("b", 5)]);
        var hot = Attempt("İ2", AttemptExecutionState.StoppedBySafetyGuard, FindingOutcome.Unmeasurable,
            SafetyStopReason.ThermalLimitExceeded, startedAfterMinutes: 5);
        Assert.True(Report(hot).HasSafetyStopInSession);
        Assert.Same(hot, ExpectedResultRule.SelectAttempt([older, hot], "İ2"));
        // Tek sorun sıcaklıktır; biten hız ölçümü geçerli kalır, bitmeyenler sorun sayılmaz.
        hot.Benchmarks.AddRange([new BenchmarkSeries("FFT • tek iş parçacığı", "çift/sn", [6000]), new BenchmarkSeries("Bellek kopyalama • 32 MiB", "GiB/sn", [9])]);
        var rows = ExpectedResultRule.Build("İ2", hot);
        Assert.Equal([ExpectationStatus.Good, ExpectationStatus.Unknown, ExpectationStatus.Good, ExpectationStatus.Bad], rows.Select(r => r.Status));
        Assert.StartsWith("En yüksek sıcaklık", rows[3].Label);
        ExpectationStatus Cooling(string code) => ExpectedResultRule.Build(code, Attempt(code, AttemptExecutionState.StoppedBySafetyGuard,
            FindingOutcome.Unmeasurable, SafetyStopReason.ThermalLimitExceeded)).Single().Status;
        Assert.Equal(ExpectationStatus.Unknown, Cooling("S1"));
        Assert.Equal(ExpectationStatus.Bad, Cooling("S2"));
    }

    [Fact]
    public void MemoryErrorsAndStuckKeysAreRedButSkippedKeysAreNot()
    {
        var ram = Attempt("R1", outcome: FindingOutcome.Issue);
        ram.TimeSeriesSamples.AddRange([Sample("R1 Desen #1", 0), Sample("R1 Desen #2", 3)]);
        Assert.Equal(ExpectationStatus.Bad, ExpectedResultRule.Build("R1", ram)[0].Status);

        var skipped = Attempt("K1");
        skipped.TimeSeriesSamples.AddRange([Sample("Tuş [A]", 1), Sample("Tuş [S]", null)]);
        Assert.Equal(ExpectationStatus.Warning, ExpectedResultRule.Build("K1", skipped)[0].Status);

        var stuck = Attempt("K1", outcome: FindingOutcome.Warning);
        stuck.TimeSeriesSamples.AddRange([Sample("Tuş [A]", 1), Sample("Tuş [S]", .5)]);
        var row = ExpectedResultRule.Build("K1", stuck)[0];
        Assert.Equal(ExpectationStatus.Bad, row.Status);
        Assert.Contains("Tuş [S]", row.Problem);
    }

    [Fact]
    public void MouseAndAudioRowsReadTheRealEngineOutput()
    {
        var device = Device(HardwareCategory.Peripheral);
        var engine = new Ekspertiz.Diagnostics.Deep.DeepDiagnosticsEngine();
        var mouse = engine.EvaluateMouseCheckK3("S", device, new MousePrecisionAnalysis(125, 0, 0, true, true, false, []), DateTimeOffset.UtcNow);
        var rows = ExpectedResultRule.Build("K3", mouse);
        Assert.Contains("tekerlek", rows[0].Measured);
        Assert.Equal(ExpectationStatus.Warning, rows[0].Status);
        Assert.Equal(ExpectationStatus.Unknown, rows[1].Status);
        Assert.Equal(ExpectationStatus.Good, rows[2].Status);

        // Yönlendirmeli test: kullanıcının bildirdiği arıza kırmızı, sağlam fare baştan sona yeşil olmalı.
        var broken = engine.EvaluateMouseCheckK3("S", device, new MousePrecisionAnalysis(125, 0, 0, true, false, true, [])
            { DoubleClicksOutOfThree = 1, ReportedFaults = ["çift tıklama", "sağ tuş"] }, DateTimeOffset.UtcNow);
        Assert.Equal(FindingOutcome.Warning, broken.Outcome);
        Assert.Equal([ExpectationStatus.Bad, ExpectationStatus.Warning, ExpectationStatus.Good, ExpectationStatus.Unknown],
            ExpectedResultRule.Build("K3", broken).Select(r => r.Status));
        var sound = engine.EvaluateMouseCheckK3("S", device, new MousePrecisionAnalysis(125, 1600, 1, true, true, true,
            [new(1, 8.56, 5392), new(2, 8.56, 5350), new(3, 8.56, 5440)])
            { DoubleClicksOutOfThree = 3 }, DateTimeOffset.UtcNow);
        Assert.Equal(FindingOutcome.Pass, sound.Outcome);
        Assert.All(ExpectedResultRule.Build("K3", sound), r => Assert.Equal(ExpectationStatus.Good, r.Status));
        Assert.Contains("1600 DPI", ExpectedResultRule.Build("K3", sound)[3].Measured);

        var audio = engine.EvaluateAudioAndCameraM1M2("S", device,
            new AudioCameraCheckInput(true, false, true, 12.5, false, null, "Denenmedi", []), DateTimeOffset.UtcNow);
        var speaker = ExpectedResultRule.Build("M1", audio[0]);
        Assert.Equal(ExpectationStatus.Bad, speaker[0].Status);
        Assert.Equal(ExpectationStatus.Good, speaker[1].Status);
        Assert.All(ExpectedResultRule.Build("M2", audio[1]), r => Assert.Equal(ExpectationStatus.Unknown, r.Status));
    }

    private static OverallGeneralReportRecord Report(DiagnosticAttempt attempt)
    {
        var session = new InspectionSession { SessionId = "S", ComputerFingerprint = "F", CreatedAtUtc = DateTimeOffset.UtcNow };
        session.Attempts.Add(attempt);
        return OverallDecisionRule.BuildGeneralDecisionReport(session, 1);
    }

    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static BenchmarkSeries Series(string name, double value) => new(name, "x", [value, value, value]);
    private static TimeSeriesSample Sample(string metric, double? value) => new(Start, metric, value, "x", DataSourceKind.WindowsSystemApi);

    private static DiagnosticAttempt Attempt(string code, AttemptExecutionState state = AttemptExecutionState.Completed,
        FindingOutcome outcome = FindingOutcome.Pass, SafetyStopReason? stop = null, string? conditions = null, int startedAfterMinutes = 0) => new()
    {
        AttemptId = Guid.NewGuid().ToString("N"), SessionId = "S", DeviceId = "D", DeviceIdentitySnapshot = Device(HardwareCategory.Processor).Identity,
        TestCode = code, TestName = code, StartedAtUtc = Start.AddMinutes(startedAfterMinutes), ExecutionState = state, Outcome = outcome,
        SafetyStop = stop, ConditionsSummary = conditions
    };

    private static HardwareDevice Device(HardwareCategory category) => new()
    {
        DeviceId = "D", Category = category, Manufacturer = "M", Model = "M", DataSource = DataSourceKind.WmiCim,
        Identity = new PersistentHardwareIdentity { FingerprintKey = "F", SignatureGroupKey = "F", Confidence = IdentityConfidence.Definite }
    };
}
