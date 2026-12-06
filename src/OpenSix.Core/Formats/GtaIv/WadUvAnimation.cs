using System.Globalization;
using System.Numerics;

namespace OpenSix.Core.Formats.GtaIv;

/// <summary>Steps the two affine UV rows of a GTA IV WAD material clip.</summary>
public sealed class WadUvAnimation
{
    readonly WadTrackSampler u, v;

    WadUvAnimation(WadAnimation animation, int shaderIndex, WadTrackSampler u, WadTrackSampler v)
    {
        Animation = animation;
        ShaderIndex = shaderIndex;
        this.u = u;
        this.v = v;
    }

    public WadAnimation Animation { get; }
    public int ShaderIndex { get; }

    internal static int FindShaderIndex(WadAnimation animation, string objectName)
    {
        int marker = animation.Name.IndexOf("_uv_", StringComparison.OrdinalIgnoreCase);
        if (!animation.HasStoredName || marker <= 0 ||
            !animation.Name.AsSpan(0, marker).Equals(objectName, StringComparison.OrdinalIgnoreCase))
            return -1;
        var material = animation.Name.AsSpan(marker + 4);
        return int.TryParse(material[..Math.Min(4, material.Length)], NumberStyles.None, CultureInfo.InvariantCulture, out int index)
            ? index : -1;
    }

    internal static WadUvAnimation? Bind(WadFile dictionary, WadAnimation animation, int shaderIndex)
    {
        if (animation.FrameCount == 0 || animation.Sequences.Count == 0 ||
            animation.Sequences.Count > 1 && animation.SequenceFrameLimit <= 0 ||
            animation.Sequences.Any(sequence => sequence.FrameCount is 0 or > ushort.MaxValue + 1u))
            return null;
        var u = Row(130);
        var v = Row(131);
        return u == null || v == null ? null : new WadUvAnimation(animation, shaderIndex, u, v);

        WadTrackSampler? Row(byte usage)
        {
            var track = animation.Tracks.FirstOrDefault(track => track.Usage == usage && track.BoneId == 0 &&
                (track.DataFlags & 15) == 0 && track.Blocks.Count == animation.Sequences.Count);
            return track == null ? null : dictionary.CreateSampler(animation, track);
        }
    }

    public Matrix3x2 Sample(double elapsed)
    {
        if (!double.IsFinite(elapsed))
            throw new ArgumentOutOfRangeException(nameof(elapsed));
        int frame = Animation.Duration > 0
            ? (int)Math.Clamp(elapsed / ((double)Animation.Duration / Animation.FrameCount), 0, Animation.FrameCount - 1)
            : 0;
        int sequence = Animation.Sequences.Count == 1 ? 0 :
            Math.Min(frame / Animation.SequenceFrameLimit, Animation.Sequences.Count - 1);
        int local = Math.Min(frame - sequence * Animation.SequenceFrameLimit,
            Math.Max(0, (int)Animation.Sequences[sequence].FrameCount - 2));
        Vector4 rowU = u.ReadBlockFrame(sequence, local), rowV = v.ReadBlockFrame(sequence, local);
        if (!Finite(rowU) || !Finite(rowV))
            throw new InvalidDataException("A WAD material animation contains a non-finite UV row.");

        // The shipped GTA IV shader dots each row with (u, v, 1).
        return new Matrix3x2(rowU.X, rowV.X, rowU.Y, rowV.Y, rowU.Z, rowV.Z);

        static bool Finite(Vector4 row) => float.IsFinite(row.X) && float.IsFinite(row.Y) && float.IsFinite(row.Z);
    }
}
