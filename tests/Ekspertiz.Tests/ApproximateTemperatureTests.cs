using Ekspertiz.Diagnostics.Deep;
using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;
using Xunit;

namespace Ekspertiz.Tests;

public class ApproximateTemperatureTests
{
    private static SynchronizedTelemetrySample Sample(double? temp, bool approximate) =>
        new(DateTimeOffset.UtcNow, 80, temp, 2500, null, null, null, null, false, null, approximate);

    private static Task<IReadOnlyList<DiagnosticAttempt>> Run(Func<SynchronizedTelemetrySample> read) =>
        new DeepDiagnosticsEngine().RunControlledComputeAndThermalLoadAsync("S", new HardwareDevice
        {
            Category = HardwareCategory.Processor, DeviceId = "Device", Manufacturer = "Test", Model = "Test",
            DataSource = DataSourceKind.WindowsSystemApi,
            Identity = new PersistentHardwareIdentity
            {
                FingerprintKey = "Test", SignatureGroupKey = "Test", Confidence = IdentityConfidence.Definite
            }
        }, null, null, 12, true, false, new LoadSafetyPolicy(), _ => Task.FromResult(read()), _ => Task.FromResult(false));

    [Fact]
    public void ApproximateTemperatureStopsAtNinetyButCpuSensorKeepsNinetyFive()
    {
        var policy = new LoadSafetyPolicy();
        Assert.True(LoadSafetyGuardRule.EvaluateLiveTelemetryTick(Sample(90, true), 0, false, false, policy).MustStopImmediately);
        Assert.False(LoadSafetyGuardRule.EvaluateLiveTelemetryTick(Sample(89, true), 0, false, false, policy).MustStopImmediately);
        Assert.False(LoadSafetyGuardRule.EvaluateLiveTelemetryTick(Sample(94, false), 0, false, false, policy).MustStopImmediately);
        Assert.True(LoadSafetyGuardRule.EvaluateLiveTelemetryTick(Sample(95, false), 0, false, false, policy).MustStopImmediately);
        // Daha sıkı bir politika gevşetilmez.
        Assert.Equal(80, LoadSafetyGuardRule.CpuLimitFor(Sample(50, true), new LoadSafetyPolicy(MaxSafeCpuTemperatureCelsius: 80)));
    }

    [Fact]
    public void OnlyUnchangingApproximateSensorCountsAsFrozen()
    {
        var flat = Enumerable.Repeat(Sample(28, true), 5).ToArray();
        Assert.True(LoadSafetyGuardRule.IsApproximateSensorFrozen(flat, TimeSpan.FromSeconds(5)));
        Assert.False(LoadSafetyGuardRule.IsApproximateSensorFrozen(flat, TimeSpan.FromSeconds(4)));
        Assert.False(LoadSafetyGuardRule.IsApproximateSensorFrozen([.. flat, Sample(35, true)], TimeSpan.FromSeconds(9)));
        Assert.False(LoadSafetyGuardRule.IsApproximateSensorFrozen(Enumerable.Repeat(Sample(28, false), 5).ToArray(), TimeSpan.FromSeconds(9)));
    }

    [Fact]
    public async Task MissingTemperatureStillBlocksTheLoad()
    {
        var i2 = (await Run(() => Sample(null, false))).Single(a => a.TestCode == "İ2");
        Assert.Equal(SafetyStopReason.MissingRequiredThermalMonitoring, i2.SafetyStop);
        Assert.Empty(i2.Benchmarks);
    }

    [Fact]
    public async Task FrozenApproximateSensorStopsTheRealLoad()
    {
        var i2 = (await Run(() => Sample(28, true))).Single(a => a.TestCode == "İ2");
        Assert.Equal(AttemptExecutionState.StoppedBySafetyGuard, i2.ExecutionState);
        Assert.Equal(SafetyStopReason.SensorStreamLostDuringLoad, i2.SafetyStop);
        Assert.Contains("hiç değişmedi", i2.InterruptionReason);
        Assert.Empty(i2.Benchmarks);
    }
}
