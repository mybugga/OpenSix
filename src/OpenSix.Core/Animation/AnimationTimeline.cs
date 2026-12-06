using System.Globalization;

namespace OpenSix.Core.Animation;

/// <summary>Where playback is after a timer tick.</summary>
/// <param name="Time">The new playback position, in seconds.</param>
/// <param name="Finished">Playback reached the start or end without repeating.</param>
/// <param name="Wrapped">Playback repeated from the opposite end.</param>
public readonly record struct PlaybackAdvance(double Time, bool Finished, bool Wrapped);

/// <summary>
/// Frame and time arithmetic for the animation players' shared transport: stepping, scrubbing, repeating playback and
/// the time and frame read-out. Times are seconds on the playback timeline, after any clip rate is applied.
/// </summary>
public sealed record AnimationTimeline
{
    /// <summary>The frame rate assumed for content that stores no frame count, such as a whole cutscene section.</summary>
    public const double DefaultFrameRate = 30;

    const double Epsilon = 1e-6;

    /// <summary>Times within a thousandth of a frame of its start show that frame, despite single-precision clip timing.</summary>
    const double FrameTolerance = 1e-3;

    /// <summary>The playback speeds offered by the speed list, slowest first.</summary>
    public static IReadOnlyList<double> PlaybackSpeeds { get; } = [0.1, 0.25, 0.5, 0.75, 1, 1.5, 2, 3, 5, 10];

    public double Duration { get; }
    public int FrameCount { get; }
    public double FrameInterval { get; }

    public AnimationTimeline(double duration, int frameCount, double frameInterval)
    {
        if (!double.IsFinite(duration) || duration < 0)
            throw new ArgumentOutOfRangeException(nameof(duration));
        if (frameCount < 1)
            throw new ArgumentOutOfRangeException(nameof(frameCount));
        if (!double.IsFinite(frameInterval) || frameInterval <= 0)
            throw new ArgumentOutOfRangeException(nameof(frameInterval));
        Duration = duration;
        FrameCount = frameCount;
        FrameInterval = frameInterval;
    }

    /// <summary>Frames sampled at both ends of the timeline, as GTA V clips and sampled track graphs store them.</summary>
    public static AnimationTimeline FromKeyFrames(double duration, int frameCount) =>
        frameCount < 2 || duration <= 0 ? FromFrameRate(duration)
            : new AnimationTimeline(duration, frameCount, duration / (frameCount - 1));

    /// <summary>Frames that each span an equal share of the timeline, as GTA IV WAD animations play them.</summary>
    public static AnimationTimeline FromFrameSpans(double duration, int frameCount) =>
        frameCount < 1 || duration <= 0 ? FromFrameRate(duration)
            : new AnimationTimeline(duration, frameCount, duration / frameCount);

    /// <summary>Content without stored frames, stepped at a fixed rate.</summary>
    public static AnimationTimeline FromFrameRate(double duration, double framesPerSecond = DefaultFrameRate)
    {
        if (!double.IsFinite(framesPerSecond) || framesPerSecond <= 0)
            throw new ArgumentOutOfRangeException(nameof(framesPerSecond));
        duration = double.IsFinite(duration) ? Math.Max(0, duration) : 0;
        return new AnimationTimeline(duration, (int)Math.Min(int.MaxValue, Math.Floor(duration * framesPerSecond + Epsilon) + 1),
            1 / framesPerSecond);
    }

    /// <summary>
    /// One segment of a GTA V clip: a window of an animation, played at the clip's rate. The animation's key frames are
    /// spread evenly over its own duration, so a segment's frames are that spacing divided by the rate.
    /// </summary>
    public static AnimationTimeline ForClipSegment(double segmentDuration, double animationDuration, int animationFrames, double rate)
    {
        if (animationFrames < 2 || animationDuration <= 0 || !(rate > 0) || !double.IsFinite(rate) || segmentDuration <= 0)
            return FromFrameRate(segmentDuration);
        double interval = animationDuration / (animationFrames - 1) / rate;
        int frames = (int)Math.Min(int.MaxValue, Math.Floor(segmentDuration / interval + 1e-3) + 1);
        return new AnimationTimeline(segmentDuration, Math.Max(1, frames), interval);
    }

    public double Clamp(double time) => double.IsFinite(time) ? Math.Clamp(time, 0, Duration) : 0;

    /// <summary>The zero-based frame shown at a time.</summary>
    public int FrameAt(double time)
    {
        double frame = Math.Floor(Clamp(time) / FrameInterval + FrameTolerance);
        return (int)Math.Clamp(frame, 0, FrameCount - 1);
    }

    /// <summary>The time at which a frame starts.</summary>
    public double TimeOfFrame(int frame) => Math.Min(Duration, Math.Clamp(frame, 0, FrameCount - 1) * FrameInterval);

    /// <summary>Moves a number of frames from the frame shown at a time, never moving the other way.</summary>
    public double Step(double time, int frames)
    {
        time = Clamp(time);
        if (frames == 0)
            return time;
        double target = TimeOfFrame(FrameAt(time) + frames);
        return frames > 0 ? Math.Max(time, target) : Math.Min(time, target);
    }

    /// <summary>Advances playback by elapsed wall-clock time, scaled by the speed, repeating at the ends when asked.</summary>
    public PlaybackAdvance Advance(double time, double elapsedSeconds, int direction, double speed, bool repeat)
    {
        time = Clamp(time);
        if (direction == 0 || !double.IsFinite(elapsedSeconds) || !double.IsFinite(speed))
            return new PlaybackAdvance(time, false, false);
        double next = time + Math.Sign(direction) * Math.Max(0, elapsedSeconds) * Math.Max(0, speed);
        if (direction > 0 && next >= Duration)
            return repeat && Duration > 0 ? new PlaybackAdvance(Wrap(next), false, true) : new PlaybackAdvance(Duration, true, false);
        if (direction < 0 && next <= 0)
            return repeat && Duration > 0 ? new PlaybackAdvance(Wrap(next), false, true) : new PlaybackAdvance(0, true, false);
        return new PlaybackAdvance(next, false, false);
    }

    double Wrap(double time)
    {
        double wrapped = time - Duration * Math.Floor(time / Duration);
        return Math.Clamp(wrapped, 0, Duration);
    }

    /// <summary>A clock read-out such as "0:01.25", or "1:02:03.50" past an hour.</summary>
    public static string FormatTime(double seconds, IFormatProvider? provider = null)
    {
        provider ??= CultureInfo.CurrentCulture;
        string separator = NumberFormatInfo.GetInstance(provider).NumberDecimalSeparator;
        long hundredths = (long)Math.Round(double.IsFinite(seconds) ? Math.Max(0, seconds) * 100 : 0, MidpointRounding.AwayFromZero);
        long totalSeconds = hundredths / 100;
        long hours = totalSeconds / 3600, minutes = totalSeconds / 60 % 60, wholeSeconds = totalSeconds % 60;
        string fraction = (hundredths % 100).ToString("00", CultureInfo.InvariantCulture);
        return hours > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{hours}:{minutes:00}:{wholeSeconds:00}{separator}{fraction}")
            : string.Create(CultureInfo.InvariantCulture, $"{minutes}:{wholeSeconds:00}{separator}{fraction}");
    }

    /// <summary>A speed list label such as "0.25×" or "2×".</summary>
    public static string FormatSpeed(double speed, IFormatProvider? provider = null) =>
        speed.ToString("0.##", provider ?? CultureInfo.CurrentCulture) + "×";
}
