using System.Globalization;
using OpenSix.Core.Animation;

namespace OpenSix.Core.Tests;

public sealed class AnimationTimelineTests
{
    [Fact]
    public void KeyFramesSpanTheWholeTimeline()
    {
        var timeline = AnimationTimeline.FromKeyFrames(2, 3);
        Assert.Equal(3, timeline.FrameCount);
        Assert.Equal(1, timeline.FrameInterval, 9);
        Assert.Equal(0, timeline.FrameAt(0));
        Assert.Equal(0, timeline.FrameAt(0.99));
        Assert.Equal(1, timeline.FrameAt(1));
        Assert.Equal(2, timeline.FrameAt(2));
        Assert.Equal(2, timeline.FrameAt(7));
        Assert.Equal(2, timeline.TimeOfFrame(2));
    }

    [Fact]
    public void FrameSpansHoldTheLastFrameToTheEnd()
    {
        // GTA IV WAD frames each cover Duration / FrameCount, so the last frame starts before the end.
        var timeline = AnimationTimeline.FromFrameSpans(1, 4);
        Assert.Equal(0.25, timeline.FrameInterval, 9);
        Assert.Equal(3, timeline.FrameAt(1));
        Assert.Equal(0.75, timeline.TimeOfFrame(3), 9);
        Assert.Equal(1, timeline.Step(1, 1));
        Assert.Equal(0.5, timeline.Step(1, -1), 9);
    }

    [Fact]
    public void SteppingMovesFromTheFrameOnDisplay()
    {
        var timeline = AnimationTimeline.FromKeyFrames(2, 3);
        Assert.Equal(0, timeline.Step(1.4, -1));
        Assert.Equal(2, timeline.Step(1.4, 1));
        Assert.Equal(1, timeline.Step(0, 1));
        Assert.Equal(0, timeline.Step(0, -5));
        Assert.Equal(2, timeline.Step(0, 10));
        Assert.Equal(1.4, timeline.Step(1.4, 0));
    }

    [Fact]
    public void ContentWithoutFramesStepsAtThirtyFramesASecond()
    {
        var section = AnimationTimeline.FromFrameRate(1);
        Assert.Equal(31, section.FrameCount);
        Assert.Equal(1 / 30d, section.FrameInterval, 9);
        Assert.Equal(1, AnimationTimeline.FromFrameRate(0).FrameCount);
        Assert.Equal(1, AnimationTimeline.FromKeyFrames(0, 10).FrameCount);
    }

    [Fact]
    public void ClipSegmentFramesFollowTheClipRate()
    {
        // A 61-frame animation over two seconds keys every thirtieth of a second.
        var normal = AnimationTimeline.ForClipSegment(1, 2, 61, 1);
        Assert.Equal(31, normal.FrameCount);
        Assert.Equal(1 / 30d, normal.FrameInterval, 9);

        // At double rate the same one-second window plays in half a second with the same frames.
        var fast = AnimationTimeline.ForClipSegment(0.5, 2, 61, 2);
        Assert.Equal(31, fast.FrameCount);
        Assert.Equal(1 / 60d, fast.FrameInterval, 9);
        Assert.Equal(15, fast.FrameAt(0.25));
    }

    [Fact]
    public void PlaybackStopsOrRepeatsAtTheEnds()
    {
        var timeline = AnimationTimeline.FromKeyFrames(2, 61);
        Assert.Equal(new PlaybackAdvance(0.25, false, false), timeline.Advance(0, 0.5, 1, 0.5, repeat: false));
        Assert.Equal(new PlaybackAdvance(2, true, false), timeline.Advance(1.9, 0.2, 1, 1, repeat: false));
        Assert.Equal(new PlaybackAdvance(0, true, false), timeline.Advance(0.1, 0.2, -1, 1, repeat: false));

        var forward = timeline.Advance(1.9, 0.2, 1, 1, repeat: true);
        Assert.True(forward.Wrapped);
        Assert.Equal(0.1, forward.Time, 9);
        var backward = timeline.Advance(0.1, 0.2, -1, 1, repeat: true);
        Assert.True(backward.Wrapped);
        Assert.Equal(1.9, backward.Time, 9);
        Assert.Equal(new PlaybackAdvance(1, false, false), timeline.Advance(1, 0.5, 0, 1, repeat: true));
    }

    [Fact]
    public void FormatsTheClockAndSpeed()
    {
        Assert.Equal("0:00.00", AnimationTimeline.FormatTime(0, CultureInfo.InvariantCulture));
        Assert.Equal("1:01.26", AnimationTimeline.FormatTime(61.256, CultureInfo.InvariantCulture));
        Assert.Equal("1:02:05.50", AnimationTimeline.FormatTime(3725.5, CultureInfo.InvariantCulture));
        Assert.Equal("0:01,50", AnimationTimeline.FormatTime(1.5, CultureInfo.GetCultureInfo("de-DE")));
        Assert.Equal("0:00.00", AnimationTimeline.FormatTime(double.NaN, CultureInfo.InvariantCulture));
        Assert.Equal("0.25×", AnimationTimeline.FormatSpeed(0.25, CultureInfo.InvariantCulture));
        Assert.Equal("2×", AnimationTimeline.FormatSpeed(2, CultureInfo.InvariantCulture));
        Assert.Contains(1d, AnimationTimeline.PlaybackSpeeds);
        Assert.Equal(0.1, AnimationTimeline.PlaybackSpeeds[0]);
    }

    [Fact]
    public void RejectsInvalidTimelines()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new AnimationTimeline(-1, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AnimationTimeline(1, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AnimationTimeline(1, 1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => AnimationTimeline.FromFrameRate(1, 0));
    }
}
