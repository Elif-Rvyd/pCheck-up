using Ekspertiz.Diagnostics.Display;
using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;
using Xunit;

namespace Ekspertiz.Tests;

public sealed class InputDeviceTests
{
    /// <summary>Rastgele basılan tuşların, belirli sürede bir okunan klavyeden biraz gecikmeyle gelmesini taklit eder.</summary>
    private static List<double> Typing(double period, double jitter, double averageGap, int seed)
    {
        var random = new Random(seed);
        var times = new List<double>();
        for (double at = 0; at < 10_000; at += random.NextDouble() * 2 * averageGap)
            times.Add(Math.Ceiling(at / period) * period + random.NextDouble() * jitter);
        times.Sort();
        return times;
    }

    [Fact]
    public void KeyboardRateFindsThePollingPeriod()
    {
        for (int seed = 1; seed <= 20; seed++)
        {
            Assert.Equal(125.0, KeyboardRate.Estimate(Typing(8, .5, 22, seed)));
            Assert.Equal(250.0, KeyboardRate.Estimate(Typing(4, .3, 22, seed)));
            double laptop = KeyboardRate.Estimate(Typing(10, .5, 22, seed))!.Value;
            Assert.True(laptop is > 95 and < 105, $"10 ms için {laptop} Hz");
            double fast = KeyboardRate.Estimate(Typing(1, .3, 22, seed))!.Value;
            Assert.True(fast >= 500, $"1 ms için {fast} Hz");
        }
    }

    [Fact]
    public void KeyboardRateStaysUnknownWhenTypingIsSlowOrShort()
    {
        Assert.Null(KeyboardRate.Estimate([]));
        Assert.Null(KeyboardRate.Estimate(Typing(8, .5, 400, 1)));
        Assert.Null(KeyboardRate.Estimate(Typing(8, .5, 22, 1).Take(20).ToList()));
    }

    [Fact]
    public void KeyboardRateIsSavedWithoutChangingTheKeyCount()
    {
        var device = new HardwareDevice
        {
            DeviceId = "D", Category = HardwareCategory.Peripheral, Model = "Klavye", Manufacturer = "X", DataSource = DataSourceKind.WindowsSystemApi,
            Identity = new PersistentHardwareIdentity { FingerprintKey = "F", SignatureGroupKey = "G", Confidence = IdentityConfidence.Definite }
        };
        var keys = new[] { new KeyboardKeyCheckResult("Harf", "A", 30, true, true, false, false) };
        var rows = ExpectedResultRule.Build("K1", new DisplayColorTestEngine()
            .EvaluateKeyboardCheckK1("S", device, keys, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 125));
        Assert.Equal("1 / 1", rows[0].Measured);
        Assert.Equal("125 Hz", rows[1].Measured);
        Assert.Equal(ExpectationStatus.Good, rows[1].Status);
    }

    [Fact]
    public void MouseDpiUsesTheCardLengthAndRejectsUnevenTrials()
    {
        var test = new MouseDpiTest();
        double? Slide(int counts)
        {
            test.Press();
            for (int i = 0; i < 10; i++) test.Move(counts / 10, i % 2 == 0 ? 3 : -3);
            return test.Release();
        }
        test.Move(5000, 0); // düğme basılı değilken sayılmaz
        Assert.Null(Slide(20));
        Assert.Equal(1600, Math.Round(Slide(5390)!.Value / 50) * 50);
        Slide(5300); Slide(5480);
        Assert.True(test.IsComplete && test.IsConsistent);

        test.Reset();
        Slide(5390); Slide(5390); Slide(2500);
        Assert.True(test.IsComplete);
        Assert.False(test.IsConsistent);
    }
}
