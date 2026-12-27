using Ekspertiz.Diagnostics.Display;
using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;
using Xunit;

namespace Ekspertiz.Tests;

public sealed class WifiRunTests
{
    private static readonly HardwareDevice Card = new()
    {
        DeviceId = "DEV-WIFI", Category = HardwareCategory.Peripheral, Manufacturer = "Kablosuz ağ", Model = "Intel Wireless", CapacityOrSpec = "Wi-Fi",
        DataSource = DataSourceKind.WindowsSystemApi,
        Identity = new PersistentHardwareIdentity { FingerprintKey = "F", SignatureGroupKey = "G", Confidence = IdentityConfidence.Definite }
    };

    private static WifiRunTest Run(double dbm = -55, double mbps = 400, int drops = 0, WifiProbeTarget target = WifiProbeTarget.Modem, double? ms = 4, int lostOf60 = 0)
    {
        var test = new WifiRunTest { Target = target };
        for (int i = 0; i < 60; i++)
        {
            test.Add(new(true, dbm, mbps, 5260, "Wi-Fi 5"));
            if (target != WifiProbeTarget.None) test.AddProbe(i < lostOf60 ? null : ms);
            if (i < drops) { test.Add(new(false, null, null, null, null)); test.Add(new(false, null, null, null, null)); }
        }
        return test;
    }

    private static (FindingOutcome Outcome, Dictionary<string, ExpectedResultRow> Rows) Evaluate(WifiRunTest test)
    {
        var attempt = test.ToAttempt("S", Card, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow);
        return (attempt.Outcome, ExpectedResultRule.Build("W1", attempt).ToDictionary(r => r.Label));
    }

    [Fact]
    public void GoodConnectionPassesAndInternetRowAppearsOnlyWhenMeasured()
    {
        var test = Run();
        var (outcome, rows) = Evaluate(test);
        Assert.Equal(FindingOutcome.Pass, outcome);
        Assert.All(rows.Values, r => Assert.Equal(ExpectationStatus.Good, r.Status));
        Assert.False(rows.ContainsKey("İnternet hızı"));
        Assert.Equal("5 GHz", test.Band);
        test.InternetMbps = 3;
        Assert.Equal(ExpectationStatus.Bad, Evaluate(test).Rows["İnternet hızı"].Status);
        Assert.Equal(FindingOutcome.Warning, Evaluate(test).Outcome);
    }

    [Fact]
    public void EachDropIsCountedOnceAndRepeatedDropsWithStrongSignalAreAFault()
    {
        Assert.Equal(3, Run(drops: 3).Drops);
        Assert.Equal(FindingOutcome.Issue, Evaluate(Run(drops: 3)).Outcome);
        Assert.Equal(FindingOutcome.Warning, Evaluate(Run(drops: 1)).Outcome);
        Assert.Equal(FindingOutcome.Warning, Evaluate(Run(dbm: -82, drops: 3)).Outcome);
    }

    [Fact]
    public void WeakSignalAndSlowLinkAreExplainedButNotCalledBrokenHardware()
    {
        var (outcome, rows) = Evaluate(Run(dbm: -85, mbps: 12));
        Assert.Equal(FindingOutcome.Warning, outcome);
        Assert.Equal(ExpectationStatus.Bad, rows["Wi-Fi sinyali"].Status);
        Assert.Equal("%30", rows["Wi-Fi sinyali"].Measured);
        Assert.Equal(ExpectationStatus.Bad, rows["Bağlantı hızı"].Status);
    }

    [Fact]
    public void SilentModemIsNotCountedAsLossButRealLossIs()
    {
        foreach (var silent in new[] { Run(target: WifiProbeTarget.None), Run(ms: null) })
        {
            var (outcome, rows) = Evaluate(silent);
            Assert.Equal(FindingOutcome.Pass, outcome);
            Assert.Equal(ExpectationStatus.Unknown, rows["Modem yanıtı"].Status);
        }
        var lossy = Evaluate(Run(lostOf60: 12));
        Assert.Equal(FindingOutcome.Issue, lossy.Outcome);
        Assert.Contains("kayıp %20", lossy.Rows["Modem yanıtı"].Measured);
        Assert.Equal(ExpectationStatus.Good, Evaluate(Run(target: WifiProbeTarget.Internet, ms: 60)).Rows["İnternet yanıtı"].Status);
    }

    [Fact]
    public void WifiCardGetsItsOwnTestAndShortRunsAreRejected()
    {
        Assert.Equal(["W1"], ExpectedResultRule.CodesForDevice(Card));
        Assert.Equal("W1", new DisplayColorTestEngine().GetSupportedTestsForDevice(Card).Single().TestCode);
        var test = new WifiRunTest();
        test.Add(new(true, -50, 100, 2437, null));
        Assert.Throws<InvalidOperationException>(() => Evaluate(test));
    }
}
