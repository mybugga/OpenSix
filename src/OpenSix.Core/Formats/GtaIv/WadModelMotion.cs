using System.Numerics;

namespace OpenSix.Core.Formats.GtaIv;

/// <summary>Samples the tag-zero WAD tracks that move or rotate the entire model.</summary>
public sealed class WadModelMotion
{
    sealed record Track(WadAnimation Animation, WadTrackSampler Sampler);
    readonly Track? position, rotation;

    WadModelMotion(Track? position, Track? rotation)
    {
        this.position = position;
        this.rotation = rotation;
    }

    public static WadModelMotion? Bind(WadFile dictionary, WadAnimation animation)
    {
        var position = dictionary.FindSceneSampler(animation, 5, 3);
        var rotation = dictionary.FindSceneSampler(animation, 6, 4);
        return position == null && rotation == null ? null : new WadModelMotion(
            position == null ? null : new Track(animation, position), rotation == null ? null : new Track(animation, rotation));
    }

    internal static WadModelMotion? Overlay(WadModelMotion? first, WadModelMotion? last) => (first, last) switch
    {
        (null, _) => last,
        (_, null) => first,
        _ => new WadModelMotion(last.position ?? first.position, last.rotation ?? first.rotation),
    };

    public Matrix4x4 Sample(float elapsed)
    {
        if (!float.IsFinite(elapsed))
            throw new ArgumentOutOfRangeException(nameof(elapsed));
        Vector4 translation = SampleTrack(position, Vector4.Zero);
        Vector4 orientation = SampleTrack(rotation, Vector4.UnitW);
        float lengthSquared = orientation.LengthSquared();
        if (!(lengthSquared > 0) || !float.IsFinite(lengthSquared))
            throw new InvalidDataException("A WAD model rotation contains an invalid quaternion.");
        var quaternion = Quaternion.Normalize(new Quaternion(orientation.X, orientation.Y, orientation.Z, orientation.W));
        return Matrix4x4.CreateFromQuaternion(quaternion) * Matrix4x4.CreateTranslation(translation.X, translation.Y, translation.Z);

        Vector4 SampleTrack(Track? track, Vector4 fallback)
        {
            if (track == null)
                return fallback;
            var (animation, sampler) = track;
            var value = WadSceneInterval.At(animation, elapsed, sampler).Read(sampler);
            if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z) || !float.IsFinite(value.W))
                throw new InvalidDataException("A WAD model track contains a non-finite value.");
            return value;
        }
    }
}
