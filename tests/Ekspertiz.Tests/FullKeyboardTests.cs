using Ekspertiz.Diagnostics.Display;
using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;
using Xunit;

namespace Ekspertiz.Tests;

public sealed class FullKeyboardTests
{
    private static void Tap(FullKeyboardTest test, int code, long at) { test.Press(code, at); test.Release(code, at + 80); }

    private static (DiagnosticAttempt Attempt, ExpectedResultRow Row) Evaluate(FullKeyboardTest test)
    {
        var device = new HardwareDevice
        {
            DeviceId = "DEV-KB", Category = HardwareCategory.Peripheral, Manufacturer = "T", Model = "Klavye", DataSource = DataSourceKind.WmiCim,
            Identity = new PersistentHardwareIdentity { FingerprintKey = "F", SignatureGroupKey = "G", Confidence = IdentityConfidence.Definite }
        };
        var attempt = new DisplayColorTestEngine().EvaluateKeyboardCheckK1("S", device, test.Results(), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        return (attempt, ExpectedResultRule.Build("K1", attempt)[0]);
    }

    private static FullKeyboardTest AllPressed(params int[] except)
    {
        var test = new FullKeyboardTest();
        long at = 1000;
        foreach (var key in test.Keys.Where(k => !k.IsOptional && !except.Contains(k.Code))) Tap(test, key.Code, at += 200);
        return test;
    }

    [Fact]
    public void LayoutHasUniqueKeysThatDoNotOverlap()
    {
        var keys = FullKeyboardTest.Layout;
        Assert.Equal(105, keys.Count);
        Assert.Equal(keys.Count, keys.Select(k => k.Code).Distinct().Count());
        Assert.Equal(keys.Count, keys.Select(k => k.Name).Distinct().Count());
        foreach (var a in keys)
            Assert.DoesNotContain(keys, b => b.Code != a.Code && a.X < b.X + b.Width - .001 && b.X < a.X + a.Width - .001
                && a.Y < b.Y + b.Height - .001 && b.Y < a.Y + a.Height - .001);
    }

    [Fact]
    public void PressingEveryKeyPassesAndMissingOptionalKeysDoNotCount()
    {
        var (attempt, row) = Evaluate(AllPressed());
        Assert.Equal(FindingOutcome.Pass, attempt.Outcome);
        Assert.Equal(ExpectationStatus.Good, row.Status);
        Assert.Equal(101, attempt.TimeSeriesSamples.Count);
    }

    [Fact]
    public void DeadKeyIsAFaultButUntriedKeyIsNot()
    {
        var untried = AllPressed(0x1E);
        Assert.Equal(FindingOutcome.Pass, Evaluate(untried).Attempt.Outcome);
        Assert.Equal(ExpectationStatus.Warning, Evaluate(untried).Row.Status);

        untried.CycleManualMark(0x1E);
        var (attempt, row) = Evaluate(untried);
        Assert.Equal(FindingOutcome.Issue, attempt.Outcome);
        Assert.Equal(ExpectationStatus.Bad, row.Status);
        Assert.Contains("Çalışmayan tuş: A.", row.Problem);

        untried.CycleManualMark(0x1E);
        Assert.Equal(KeyMark.Absent, untried.MarkOf(0x1E));
        Assert.Equal(ExpectationStatus.Good, Evaluate(untried).Row.Status);
    }

    [Fact]
    public void DoubleFiringKeyIsFoundButFastTypingAndAutoRepeatAreNot()
    {
        var test = AllPressed();
        for (int i = 0; i < 20; i++) test.Press(0x1F, 90_000 + i * 30);
        test.Release(0x1F, 91_000);
        Tap(test, 0x1F, 91_140);
        Assert.Equal(KeyMark.Working, test.MarkOf(0x1F));

        Tap(test, 0x20, 100_000); Tap(test, 0x20, 100_096); Tap(test, 0x20, 100_192);
        Assert.Equal(KeyMark.Bouncing, test.MarkOf(0x20));
        var (attempt, row) = Evaluate(test);
        Assert.Equal(FindingOutcome.Warning, attempt.Outcome);
        Assert.Contains("iki kez yazan tuş: D.", row.Problem);
    }

    [Fact]
    public void StuckKeyIsReportedButSwitchingWindowsIsNot()
    {
        var test = AllPressed(0x39);
        test.Press(0x39, 200_000);
        Assert.Equal(ExpectationStatus.Bad, Evaluate(test).Row.Status);
        test.ForgetHeld();
        Assert.Equal(KeyMark.Waiting, test.MarkOf(0x39));
        Assert.False(test.Press(0xE020, 1)); // ses tuşu haritada yok
    }

    [Fact]
    public void KeyboardWithoutNumberPadIsComplete()
    {
        var test = AllPressed();
        test.HasNumberPad = false;
        Assert.DoesNotContain(test.Results(), r => r.KeyGroup == "Sayı takımı");
        Assert.Equal(84, test.Results().Count);
    }
}
