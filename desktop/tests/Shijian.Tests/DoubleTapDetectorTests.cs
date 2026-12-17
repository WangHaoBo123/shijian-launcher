using Shijian.App.Interop;
using Xunit;

namespace Shijian.Tests;

public sealed class DoubleTapDetectorTests
{
    [Fact]
    public void TwoTapsInsideTheWindowTrigger()
    {
        var detector = new DoubleTapDetector(500);

        Assert.False(detector.Tap(1000, chorded: false));
        Assert.True(detector.Tap(1200, chorded: false));
    }

    [Fact]
    public void TwoTapsOutsideTheWindowDoNotTrigger()
    {
        var detector = new DoubleTapDetector(500);

        Assert.False(detector.Tap(1000, chorded: false));
        Assert.False(detector.Tap(1700, chorded: false));
    }

    [Fact]
    public void HoldingAltDoesNotEatTheWindow()
    {
        // Press times are what matter, not release times.
        var detector = new DoubleTapDetector(500);

        Assert.False(detector.Tap(1000, chorded: false));
        Assert.True(detector.Tap(1450, chorded: false));
    }

    [Fact]
    public void AChordedTapNeverCounts()
    {
        var detector = new DoubleTapDetector(500);

        Assert.False(detector.Tap(1000, chorded: true));
        Assert.False(detector.Tap(1100, chorded: false));
    }

    [Fact]
    public void AChordedSecondTapDoesNotPairWithTheNextOne()
    {
        var detector = new DoubleTapDetector(500);

        Assert.False(detector.Tap(1000, chorded: false));
        Assert.False(detector.Tap(1100, chorded: true));
        Assert.False(detector.Tap(1500, chorded: false));
    }

    [Fact]
    public void AThirdQuickTapStartsANewPair()
    {
        var detector = new DoubleTapDetector(500);

        Assert.False(detector.Tap(1000, chorded: false));
        Assert.True(detector.Tap(1100, chorded: false));
        Assert.False(detector.Tap(1200, chorded: false));
        Assert.True(detector.Tap(1300, chorded: false));
    }
}
