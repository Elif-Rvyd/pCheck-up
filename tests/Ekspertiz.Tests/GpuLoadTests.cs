using Ekspertiz.Diagnostics.Graphics;
using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;
using Xunit;

namespace Ekspertiz.Tests;

public sealed class GpuLoadTests
{
    private const string Software = "Microsoft Basic Render Driver";

    private static readonly HardwareDevice Card = new()
    {
        DeviceId = "DEV-GPU", Category = HardwareCategory.Graphics, Manufacturer = "Test", Model = Software,
        DataSource = DataSourceKind.WmiCim,
        Identity = new PersistentHardwareIdentity { FingerprintKey = "F", SignatureGroupKey = "G", Confidence = IdentityConfidence.Definite }
    };

    private static SynchronizedTelemetrySample Heat(double? cpu, double? gpu = null, bool approximate = true) =>
        new(DateTimeOffset.UtcNow, 10, cpu, 2000, null, gpu, null, null, false, null, approximate);

    private static GpuLoadTest Run(double endFactor = 1, double celsius = 75, double gflops = 450, long wrong = 0, long memory = 0, int seconds = 60)
    {
        var test = new GpuLoadTest { MemoryTestedBytes = 256L << 20 };
        for (int i = 0; i <= seconds; i++) test.AddWork(i, i < 30 ? gflops : gflops * endFactor, i == 40 ? wrong : 0);
        test.AddMemoryErrors(memory);
        test.AddTelemetry(Heat(celsius));
        return test;
    }

    private static DiagnosticAttempt Save(GpuLoadTest test) => test.ToAttempt("S", Card, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow);
    private static Dictionary<string, ExpectedResultRow> Rows(DiagnosticAttempt a) => ExpectedResultRule.Build("G2", a).ToDictionary(r => r.Label);

    [Fact]
    public void HealthyCardPassesAndCountsTowardsGraphicsScore()
    {
        var attempt = Save(Run());
        Assert.Equal(FindingOutcome.Pass, attempt.Outcome);
        Assert.All(Rows(attempt).Values, r => Assert.Equal(ExpectationStatus.Good, r.Status));
        var session = new InspectionSession { SessionId = "S", ComputerFingerprint = "M", CreatedAtUtc = DateTimeOffset.UtcNow };
        session.Devices.Add(Card);
        session.Attempts.Add(attempt);
        Assert.Equal(6d, OverallDecisionRule.BuildGeneralDecisionReport(session, 1).TotalEvaluatedWeight);
    }

    [Fact]
    public void SlowdownHeatAndWeakCardWarnButOnlyWrongResultsAreAFault()
    {
        var cool = Rows(Save(Run(endFactor: 0.5, celsius: 68)))["Yük altında yavaşlama"];
        Assert.Equal(ExpectationStatus.Warning, cool.Status);
        Assert.Contains("ısınmadı", cool.Problem);
        var slow = Save(Run(endFactor: 0.5, celsius: 84));
        Assert.Equal(FindingOutcome.Warning, slow.Outcome);
        Assert.Equal("%50", Rows(slow)["Yük altında yavaşlama"].Measured);
        Assert.Equal(ExpectationStatus.Bad, Rows(slow)["Yük altında yavaşlama"].Status);
        Assert.Equal(FindingOutcome.Warning, Save(Run(celsius: 88)).Outcome);
        Assert.Equal(ExpectationStatus.Warning, Rows(Save(Run(gflops: 60)))["Grafik gücü"].Status);
        Assert.Equal(FindingOutcome.Issue, Save(Run(wrong: 3)).Outcome);
        Assert.Equal(FindingOutcome.Issue, Save(Run(memory: 1)).Outcome);
        Assert.Equal(FindingOutcome.Issue, Save(new GpuLoadTest { DriverCrashed = true }).Outcome);
    }

    [Fact]
    public void ErrorFoundBeforeSafetyStopIsNotHiddenButPlainStopIsNotAFault()
    {
        var hot = Run(seconds: 10);
        (hot.Stop, hot.StopMessage) = (SafetyStopReason.ThermalLimitExceeded, "Çok ısındı.");
        var stopped = Save(hot);
        Assert.Equal(AttemptExecutionState.StoppedBySafetyGuard, stopped.ExecutionState);
        Assert.Contains(ExpectedResultRule.Build("G2", stopped), r => r.Problem == "Çok ısındı.");
        hot.AddMemoryErrors(4);
        Assert.Equal(FindingOutcome.Issue, Save(hot).Outcome);
        Assert.Throws<InvalidOperationException>(() => Save(Run(seconds: 10)));
    }

    [Fact]
    public void ShadersGiveTheSameIntegersAsTheProcessorAndMemoryErrorsAreSeen()
    {
        using var gpu = GpuLoad.Open(Software, memoryBlocks: 1);
        Assert.NotNull(gpu);
        Assert.Equal(0, gpu.Work(0.05).WrongPixels);
        gpu.FillMemory(3);
        Assert.Equal(0, gpu.CheckMemory(3));
        Assert.True(gpu.CheckMemory(4) > 4_000_000);
        Assert.True(gpu.DrawScene(1).Distinct().Count() > 20);
        Assert.Null(GpuLoad.Open("Olmayan kart"));
    }

    [Fact]
    public async Task LoadDoesNotStartWithoutTemperatureAndStopsWhenHot()
    {
        var policy = new LoadSafetyPolicy();
        var blind = await GpuLoadRunner.RunAsync(Software, 5, policy, _ => Task.FromResult(Heat(null)), null, default);
        Assert.Equal(SafetyStopReason.MissingRequiredThermalMonitoring, blind.Stop);
        Assert.Empty(blind.Speeds);

        int reads = 0;
        var hot = await GpuLoadRunner.RunAsync(Software, 30, policy, _ => Task.FromResult(Heat(reads++ == 0 ? 60 : 93, gpu: reads == 1 ? 60 : 93)), null, default);
        Assert.Equal(SafetyStopReason.ThermalLimitExceeded, hot.Stop);
        Assert.True(hot.Elapsed < 10);
    }
}
