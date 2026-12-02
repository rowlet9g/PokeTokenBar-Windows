using PokeTokenBar.Core;

namespace PokeTokenBar.Core.Tests;

public sealed class PettingDetectorTests
{
    [Fact]
    public void Three_reversals_in_a_short_window_trigger_hearts()
    {
        var detector = new PettingDetector();
        Assert.False(detector.Feed(0, 0, 10));
        Assert.False(detector.Feed(15, .1, 10));
        Assert.False(detector.Feed(0, .2, 10));
        Assert.False(detector.Feed(15, .3, 10));
        Assert.True(detector.Feed(0, .4, 10));
    }

    [Fact]
    public void Jitter_straight_motion_and_slow_strokes_do_not_trigger()
    {
        var detector = new PettingDetector();
        for (var i = 0; i < 20; i++) Assert.False(detector.Feed(i % 2, i * .05, 5));
        detector.Reset();
        for (var i = 0; i < 20; i++) Assert.False(detector.Feed(i * 15, i * .05, 5));
        detector.Reset();
        for (var i = 0; i < 20; i++) Assert.False(detector.Feed(i % 2 * 20, i, 5));
    }

    [Fact]
    public void Leaving_dragging_or_a_gap_starts_a_new_gesture()
    {
        var detector = new PettingDetector();
        detector.Feed(0, 0, 10);
        detector.Feed(20, .1, 10);
        detector.Feed(0, .2, 10);
        detector.Feed(20, .3, 10);
        detector.Reset();
        Assert.False(detector.Feed(0, .4, 10));
        Assert.False(detector.Feed(20, .5, 10));
        Assert.False(detector.Feed(0, 3, 10));
        Assert.False(detector.Feed(20, 3.1, 10));
        Assert.False(detector.Feed(0, 3.2, 10));
        Assert.False(detector.Feed(20, 3.3, 10));
        Assert.True(detector.Feed(0, 3.4, 10));
    }
}
