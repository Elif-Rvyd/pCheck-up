using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;
using Xunit;

namespace Ekspertiz.Tests;

public sealed class DisplayObservationTests
{
    [Fact]
    public void RepeatedLocationsAcrossColorsCountOnce()
    {
        var now = DateTimeOffset.UtcNow;
        var unique = DisplayPointDeduplicationRule.MergeMarksIntoFindings([
            new RawColorMark(DisplayTestColor.Red, 40, 60, 1920, 1080, now),
            new RawColorMark(DisplayTestColor.Green, 40, 60, 1920, 1080, now),
            new RawColorMark(DisplayTestColor.Blue, 310, 690, 1920, 1080, now)
        ]);
        Assert.Equal(2, unique.Count);
        Assert.Equal(200d / (1920 * 1080), DisplayPointDeduplicationRule.ObservedPercent(unique.Count, 1920, 1080));
    }

    [Fact]
    public void InvalidPanelDoesNotProduceFalseZero()
    {
        Assert.Null(DisplayPointDeduplicationRule.ObservedPercent(0, null, 1080));
        Assert.Null(DisplayPointDeduplicationRule.ObservedPercent(1, 1920, 0));
        Assert.Equal(0d, DisplayPointDeduplicationRule.ObservedPercent(0, 1920, 1080));
        Assert.Equal(100d / 2_500_000_000L, DisplayPointDeduplicationRule.ObservedPercent(1, 50000, 50000));
    }
}
