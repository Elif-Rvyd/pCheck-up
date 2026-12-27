using Ekspertiz.Diagnostics.Deep;
using Ekspertiz.Diagnostics.Display;
using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;
using Xunit;

namespace Ekspertiz.Tests;

public class BenchmarkTests
{
    private static HardwareDevice Device(HardwareCategory category) => new()
    {
        Category = category, DeviceId = "Device", Manufacturer = "Test", Model = "Test",
        DataSource = DataSourceKind.WindowsSystemApi,
        Identity = new PersistentHardwareIdentity
        {
            FingerprintKey = "Test", SignatureGroupKey = "Test", Confidence = IdentityConfidence.Definite
        }
    };

    [Fact]
    public void FftFindsKnownFrequenciesAndRestoresTheInput()
    {
        var signal = Enumerable.Range(0, 4096).Select(i =>
            new System.Numerics.Complex(Math.Sin(2 * Math.PI * i * 17 / 4096)
                + 0.5 * Math.Cos(2 * Math.PI * i * 31 / 4096), 0)).ToArray();
        var work = signal.ToArray();
        PerformanceSuite.Transform(work, false);
        Assert.Equal(-2048d, work[17].Imaginary, 7);
        Assert.Equal(1024d, work[31].Real, 7);
        Assert.True(PerformanceSuite.RoundTrip(signal, work));
    }

    [Fact]
    public void MedianAndMadPreserveOutliersWithoutLettingOneSpikeDominate()
    {
        var run = new BenchmarkSeries("Test", "ms", [1000, 10, 9, 11, 10]);
        Assert.Equal(10d, run.Median);
        Assert.Equal(10d, run.RelativeMad);
        Assert.Equal(9.4, run.P10, 6);
        Assert.Equal(604.4, run.P90, 6);
        Assert.Equal(1000d, run.Samples[0]);
        Assert.Equal(4d, BenchmarkSeries.Percentile([6, 2], .5));
        Assert.Throws<ArgumentException>(() => BenchmarkSeries.Percentile([double.NaN], .99));
    }

    [Fact]
    public void MissingFrameTimingDoesNotBecomeAnInventedFps()
    {
        var now = DateTimeOffset.UtcNow;
        var a = new DisplayColorTestEngine().EvaluateGraphicsSceneG1("S", Device(HardwareCategory.Graphics),
            null, 0, true, false, false, now, now);
        Assert.Equal(FindingOutcome.Unmeasurable, a.Outcome);
        Assert.Null(a.TimeSeriesSamples.Single().Value);
    }

    [Fact]
    public async Task CriticalDiskPreventsLoadBeforeAnyWorkerSamples()
    {
        int probes = 0;
        var attempts = await new DeepDiagnosticsEngine().RunControlledComputeAndThermalLoadAsync(
            "S", Device(HardwareCategory.Processor), null, null, 12, true, false, new LoadSafetyPolicy(),
            _ => {
                probes++;
                return Task.FromResult(new SynchronizedTelemetrySample(DateTimeOffset.UtcNow,
                    15, 50, 2500, null, null, null, null, false, null));
            }, _ => Task.FromResult(true));
        Assert.Equal(1, probes);
        Assert.Equal(AttemptExecutionState.StoppedBySafetyGuard, attempts.Single().ExecutionState);
        Assert.Empty(attempts.Single().Benchmarks);
    }

    [Fact]
    public void LegacyTimerAndVramUsageDoNotCountAsGpuLoad()
    {
        var device = Device(HardwareCategory.Graphics);
        var session = new InspectionSession { SessionId = "S", ComputerFingerprint = "M", CreatedAtUtc = DateTimeOffset.UtcNow };
        session.Devices.Add(device);
        foreach (var code in new[] { "G2", "G3" })
            session.Attempts.Add(new DiagnosticAttempt
            {
                SessionId = "S", DeviceId = device.DeviceId, DeviceIdentitySnapshot = device.Identity, AttemptId = code,
                RuleVersion = "D-0.2", StartedAtUtc = session.CreatedAtUtc, TestName = code, TestCode = code,
                ExecutionState = AttemptExecutionState.Completed, Outcome = FindingOutcome.Pass
            });
        var report = OverallDecisionRule.BuildGeneralDecisionReport(session, 1);
        Assert.Null(report.OverallScoreOutOf100);
        Assert.Equal(0d, report.TotalEvaluatedWeight);
    }
}
