using System.Numerics;

namespace OpenSix.Core.Formats.GtaIv;

/// <summary>Selects the two playback keys from the active WAD sequence.</summary>
internal readonly record struct WadSceneInterval(int Sequence, int First, int Next, float Amount)
{
    public static WadSceneInterval At(WadAnimation animation, float elapsed, WadTrackSampler sampler)
    {
        double frame = animation.Duration > 0 ? (double)elapsed * animation.FrameCount / animation.Duration : 0;
        frame = Math.Clamp(frame, 0, animation.FrameCount - 1);
        if (!sampler.SequenceLocal)
            return Interval(-1, frame, animation.FrameCount - 1);

        // The duplicated boundary key belongs to the new sequence when its playback interval starts.
        int sequence = animation.Sequences.Count == 1 ? 0 : Math.Min((int)frame / animation.SequenceFrameLimit, animation.Sequences.Count - 1);
        int last = (int)animation.Sequences[sequence].FrameCount - 1;
        double local = Math.Clamp(frame - sequence * (double)animation.SequenceFrameLimit, 0, last);
        return Interval(sequence, local, last);
    }

    static WadSceneInterval Interval(int sequence, double local, int last)
    {
        int first = (int)local;
        return new WadSceneInterval(sequence, first, Math.Min(first + 1, last), (float)(local - first));
    }

    public Vector4 Read(WadTrackSampler sampler, bool interpolate = true)
    {
        var first = ReadKey(sampler, First);
        return interpolate && Amount > 0 ? Vector4.Lerp(first, ReadKey(sampler, Next), Amount) : first;
    }

    Vector4 ReadKey(WadTrackSampler sampler, int frame) =>
        Sequence < 0 ? sampler.ReadFrame(frame) : sampler.ReadBlockFrame(Sequence, frame);
}
