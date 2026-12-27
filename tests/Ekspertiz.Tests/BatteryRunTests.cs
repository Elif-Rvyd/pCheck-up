using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;
using Xunit;

namespace Ekspertiz.Tests;

public sealed class BatteryRunTests
{
    private static readonly HardwareDevice Battery = new()
    {
        DeviceId = "DEV-BAT", Category = HardwareCategory.PowerAndBattery, Manufacturer = "T", Model = "Pil", DataSource = DataSourceKind.WmiCim,
        Identity = new PersistentHardwareIdentity { FingerprintKey = "F", SignatureGroupKey = "G", Confidence = IdentityConfidence.Definite }
    };

    /// <summary>Pil denetleyicisi gibi kapasiteyi 30 saniyede bir yeniler.</summary>
    private static BatteryRunTest Run(double watts, double seconds, double full = 40_000, bool reportsPower = true, double dropAt = -1, double dropMwh = 0)
    {
        var test = new BatteryRunTest();
        for (double t = 0; t <= seconds; t += 5)
        {
            double shown = Math.Floor(t / 30) * 30;
            double left = full * .8 - watts * 1000 * shown / 3600 - (dropAt >= 0 && t >= dropAt ? dropMwh : 0);
            if (!test.Add(new(t, true, full, left, reportsPower ? watts * 1000 : null))) break;
        }
        return test;
    }

    private static DiagnosticAttempt Attempt(BatteryRunTest test, double? health = null) =>
        test.ToAttempt("S", Battery, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, health);

    [Fact]
    public void RuntimeIsMeasuredWithAndWithoutReportedPower()
    {
        Assert.Equal(240, Run(10, 300).FullRuntimeMinutes!.Value, 3);
        Assert.Equal(240, Run(10, 900, reportsPower: false).FullRuntimeMinutes!.Value, 3);
    }

    [Fact]
    public void ShortRuntimeIsFlaggedAndComparedWithANewBattery()
    {
        Assert.Equal(FindingOutcome.Pass, Attempt(Run(10, 300)).Outcome);
        var medium = Attempt(Run(20, 300), 50);
        Assert.Equal(FindingOutcome.Warning, medium.Outcome);
        var row = ExpectedResultRule.Build("B2", medium)[0];
        Assert.Equal("Yaklaşık 2 sa", row.Measured);
        Assert.Contains("yaklaşık 4 sa dayanırdı", row.Problem);
        var bad = Attempt(Run(50, 300));
        Assert.Equal(FindingOutcome.Issue, bad.Outcome);
        Assert.Equal(ExpectationStatus.Bad, ExpectedResultRule.Build("B2", bad)[0].Status);
    }

    [Fact]
    public void SuddenDropIsFoundButHeavyLoadIsNotMistakenForIt()
    {
        var dropped = Run(10, 300, dropAt: 150, dropMwh: 4000);
        Assert.InRange(dropped.SuddenDropPercent, 9.9, 10.5);
        Assert.Equal(240, dropped.FullRuntimeMinutes!.Value, 3);
        Assert.Equal(ExpectationStatus.Bad, ExpectedResultRule.Build("B2", Attempt(dropped))[1].Status);
        Assert.Equal(0, Run(150, 300).SuddenDropPercent);
    }

    [Fact]
    public void ChargerSleepAndLowBatteryStopTheMeasurement()
    {
        var charger = Run(10, 100);
        Assert.False(charger.Add(new(105, false, 40_000, 31_000, null)));
        Assert.Equal(BatteryRunStop.ChargerConnected, charger.Stop);
        Assert.False(charger.HasResult);
        Assert.Throws<InvalidOperationException>(() => Attempt(charger));

        var slept = Run(10, 300);
        Assert.False(slept.Add(new(4000, true, 40_000, 31_000, 10_000)));
        Assert.Equal(BatteryRunStop.ComputerSlept, slept.Stop);
        Assert.Equal(240, slept.FullRuntimeMinutes!.Value, 3);

        var low = new BatteryRunTest();
        Assert.False(low.Add(new(0, true, 40_000, 3_000, 10_000)));
        Assert.Equal(BatteryRunStop.BatteryLow, low.Stop);
    }
}
