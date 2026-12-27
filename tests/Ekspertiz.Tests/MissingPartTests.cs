using Ekspertiz.Diagnostics.Deep;
using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;
using Xunit;

namespace Ekspertiz.Tests;

public sealed class MissingPartTests
{
    private static HardwareDevice Device(HardwareCategory category) => new()
    {
        DeviceId = "DEV", Category = category, Manufacturer = "Test", Model = "Test", CapacityOrSpec = "Ses", DataSource = DataSourceKind.WindowsSystemApi,
        Identity = new PersistentHardwareIdentity { FingerprintKey = "F", SignatureGroupKey = "G", Confidence = IdentityConfidence.Definite }
    };

    [Fact]
    public void MissingPartsAreNamedInsteadOfLeftUnmeasured()
    {
        var rows = ExpectedResultRule.BuildMany([], ["B1", "B2", "M1", "M2"], [MissingPart.Battery, MissingPart.Camera]);
        Assert.All(rows.Where(r => r.TestCode is "B1" or "B2" or "M2"), r => { Assert.True(r.Absent); Assert.Equal(MissingPart.NotHere, r.Measured); });
        Assert.All(rows.Where(r => r.TestCode == "M1"), r => { Assert.False(r.Absent); Assert.Equal(ExpectedResultRule.NotMeasured, r.Measured); });
    }

    [Fact]
    public void MissingPortsAppearOnlyOnTheMotherboard()
    {
        var session = new InspectionSession { SessionId = "S", ComputerFingerprint = "F", CreatedAtUtc = DateTimeOffset.UtcNow, MissingParts = [MissingPart.Ethernet, MissingPart.Hinge] };
        var board = ExpectedResultRule.BuildMany([], ["P1"], ExpectedResultRule.MissingFor(session, Device(HardwareCategory.Motherboard)));
        Assert.Contains(board, r => r.Label == MissingPart.Ethernet && r.Absent);
        Assert.DoesNotContain(board, r => r.Label == MissingPart.CardReader);
        Assert.DoesNotContain(MissingPart.Ethernet, ExpectedResultRule.MissingFor(session, Device(HardwareCategory.Peripheral)));
    }

    [Fact]
    public void MeasuredResultWinsOverMissingFlag()
    {
        var audio = Audio(new AudioCameraCheckInput(false, null, true, 12, false, null, "Denenmedi", []));
        var row = ExpectedResultRule.BuildMany([audio], ["M1"], [MissingPart.Microphone]).Single(r => r.Label != "Hoparlör");
        Assert.Equal(ExpectationStatus.Good, row.Status);
        Assert.False(row.Absent);
    }

    [Fact]
    public void MicrophoneNoiseIsNotTakenForSpeech()
    {
        // 0,7 yalnızca mikrofonun kendi uğultusudur.
        foreach (var (peak, expected) in new[] { (12, ExpectationStatus.Good), (0.7, ExpectationStatus.Warning), (0.02, ExpectationStatus.Bad) })
            Assert.Equal(expected, ExpectedResultRule.Build("M1", Audio(new AudioCameraCheckInput(false, null, true, peak, false, null, "Denenmedi", [])))
                .Single(r => r.Label != "Hoparlör").Status);
    }

    [Fact]
    public void SavedSpeakerAndMicrophoneAnswersCanBeReadBack()
    {
        var saved = Audio(new AudioCameraCheckInput(true, false, true, 12.5, false, null, "Denenmedi", [], "sol hoparlör"));
        Assert.Equal((false, "sol hoparlör"), ExpectedResultRule.SpeakerAnswer(saved));
        Assert.Equal(12.5, ExpectedResultRule.MicrophonePeak(saved));
        Assert.Equal((null, null), ExpectedResultRule.SpeakerAnswer(null));
        Assert.Null(ExpectedResultRule.MicrophonePeak(null));
    }

    private static DiagnosticAttempt Audio(AudioCameraCheckInput input) =>
        new DeepDiagnosticsEngine().EvaluateAudioAndCameraM1M2("S", Device(HardwareCategory.Peripheral), input, DateTimeOffset.UtcNow)[0];
}

public sealed class BenchmarkPageRowsTests
{
    [Fact]
    public void BenchmarkShowsOnlySpeedAndHeat()
    {
        var rows = ExpectedResultRule.BuildPerformance([]);
        Assert.Contains(rows, r => r.Label == "Disk okuma hızı");
        Assert.Contains(rows, r => r.Label == "Grafik gücü");
        Assert.Contains(rows, r => r.Label == "Bellek okuma hızı");
        Assert.Contains(rows, r => r.Label == "Tek çekirdek hızı");
        Assert.DoesNotContain(rows, r => r.Label.Contains("hata") || r.Label.Contains("doğruluk") || r.TestCode is "M1" or "M2" or "F1" or "P1" or "K3");
        var hot = new DiagnosticAttempt
        {
            AttemptId = "A", SessionId = "S", DeviceId = "D", TestCode = "S2", TestName = "S2", StartedAtUtc = DateTimeOffset.UtcNow,
            DeviceIdentitySnapshot = new PersistentHardwareIdentity { FingerprintKey = "F", SignatureGroupKey = "G", Confidence = IdentityConfidence.Definite },
            ExecutionState = AttemptExecutionState.StoppedBySafetyGuard, SafetyStop = SafetyStopReason.ThermalLimitExceeded
        };
        Assert.DoesNotContain(ExpectedResultRule.BuildPerformance([hot]), r => r.TestCode == "S2");
        Assert.Equal(rows.Count, rows.Select(r => r.Label).Distinct().Count());
    }
}
