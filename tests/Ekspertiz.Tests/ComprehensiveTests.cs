using Ekspertiz.Application.Interfaces;
using Ekspertiz.Diagnostics.Deep;
using Ekspertiz.Diagnostics.Display;
using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;
using Xunit;

namespace Ekspertiz.Tests;

public sealed class ComprehensiveTests
{
    private static HardwareDevice Device(HardwareCategory category) => new()
    {
        DeviceId = "DEV-" + category, Category = category, Manufacturer = "T", Model = "M", DataSource = DataSourceKind.WmiCim,
        Identity = new PersistentHardwareIdentity { FingerprintKey = "F", SignatureGroupKey = "G", Confidence = IdentityConfidence.Definite }
    };

    private static DiagnosticAttempt Graphics(double fps, int wrong) => new DisplayColorTestEngine().EvaluateGraphicsSceneG1(
        "S", Device(HardwareCategory.Graphics), null, fps, true, false, false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
        new GraphicsRenderCheck(100_000, wrong));

    [Fact]
    public void WrongRenderedColorsFailGraphicsWithoutAskingTheUser()
    {
        Assert.Equal(FindingOutcome.Pass, Graphics(60, 3).Outcome);
        var bad = Graphics(60, 5000);
        Assert.Equal(FindingOutcome.Issue, bad.Outcome);
        var rows = ExpectedResultRule.Build("G1", bad);
        Assert.Equal(ExpectationStatus.Bad, rows.Single(r => r.Label == "Çizilen renkler").Status);
        Assert.Equal(ExpectationStatus.Good, rows.Single(r => r.Label == "Görüntü akıcılığı").Status);
    }

    [Fact]
    public void DiskSpaceIsReportedAndLowSpaceIsNotAHardwareFault()
    {
        var records = new[] { new DiskReadOnlyHealthRecord("M", null, "Sağlıklı", "OK", false, true, "T", null, 200_000_000_000, 14_000_000_000) };
        var attempt = new DisplayColorTestEngine().EvaluateDiskHealthD1("S", Device(HardwareCategory.Storage), records, DateTimeOffset.UtcNow);
        Assert.Equal(FindingOutcome.Pass, attempt.Outcome);
        var row = ExpectedResultRule.Build("D1", attempt).Single(r => r.Label == "Boş disk alanı");
        Assert.Equal(ExpectationStatus.Warning, row.Status);
        Assert.Equal(7d, row.Value!.Value, 3);
    }

    [Fact]
    public async Task MemoryCheckMeasuresReadAndWriteSpeed()
    {
        var attempt = await new DisplayColorTestEngine().RunMemoryReadWriteVerificationR1Async("S", Device(HardwareCategory.Memory));
        Assert.Equal(["Bellek okuma", "Bellek yazma", "Bellek kopyalama"], attempt.Benchmarks.Select(b => b.Name));
        Assert.True(attempt.Benchmarks.All(b => b.Median > 0));
        Console.WriteLine("     " + attempt.MeasuredValueSummary);
    }

    [Fact]
    public async Task ConsentedDiskWriteMeasuresSpeedAndRemovesItsFile()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ekspertiz-d3-" + Guid.NewGuid().ToString("N"));
        try
        {
            var engine = new DeepDiagnosticsEngine();
            var write = await engine.RunExtendedDiskCheckAsync("S", Device(HardwareCategory.Storage), false, true, true, false, folder);
            Assert.Equal(FindingOutcome.Pass, write.Outcome);
            Assert.Empty(Directory.GetFiles(folder));
            Assert.Equal(["Sıralı yazma", "Sıralı okuma"], write.Benchmarks.Select(b => b.Name));
            var read = await engine.RunExtendedDiskCheckAsync("S", Device(HardwareCategory.Storage), false, false, false, false, folder);
            Assert.Single(read.Benchmarks);
            Console.WriteLine($"     {write.MeasuredValueSummary}\n     {read.MeasuredValueSummary} {read.ConditionsSummary}");
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public void SpeakerProblemNamesTheFailingSide()
    {
        var input = new AudioCameraCheckInput(true, false, false, null, false, null, "Denenmedi", [], "sağ hoparlör");
        var m1 = new DeepDiagnosticsEngine().EvaluateAudioAndCameraM1M2("S", Device(HardwareCategory.Peripheral), input, DateTimeOffset.UtcNow)[0];
        var row = ExpectedResultRule.Build("M1", m1)[0];
        Assert.Equal(ExpectationStatus.Bad, row.Status);
        Assert.Contains("sağ hoparlör", row.Problem);
    }

    [Fact]
    public void EveryQuickCheckHasAPlainExplanation() =>
        Assert.Equal(TestGuide.QuickCodes, TestGuide.For(TestGuide.QuickCodes).Select(e => e.Code));
}
