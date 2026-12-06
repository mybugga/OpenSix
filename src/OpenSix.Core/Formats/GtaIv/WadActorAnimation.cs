using System.Numerics;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.GtaIv;

public sealed partial class WadFile
{
    /// <summary>Matches a clip's sequence entries to a drawable skeleton by bone tag.</summary>
    public WadActorAnimation BindActor(WadAnimation animation, Skeleton skeleton)
    {
        var boneIndices = new Dictionary<ushort, int>();
        for (int i = 0; i < skeleton.Bones.Count; i++)
            boneIndices.TryAdd(skeleton.Bones[i].Tag, i);

        var data = systemData.Span;
        var sequences = new WadActorSequence[animation.SequencePointers.Length];
        var matched = new HashSet<(ushort Bone, byte Usage)>();
        int unmatched = 0, unsupported = 0, other = 0;
        if (sequences.Length > 1 && animation.SequenceFrameLimit <= 0)
            throw new InvalidDataException("A WAD clip has multiple sequences without a frame stride.");

        for (int sequenceIndex = 0; sequenceIndex < sequences.Length; sequenceIndex++)
        {
            var header = Resolve(data, animation.SequencePointers[sequenceIndex], 0x10);
            int count = Half(header, 4);
            uint frameCount = Word(header, 0x0C);
            if (frameCount is 0 or > ushort.MaxValue + 1u)
                throw new InvalidDataException("A WAD sequence has an invalid frame count.");
            var blocks = count == 0 ? ReadOnlySpan<byte>.Empty : Resolve(data, Word(header, 0), count * 4);
            var bindings = new List<WadBoneBinding>();
            var seen = new HashSet<(ushort Bone, byte Usage)>();
            for (int blockIndex = 0; blockIndex < count; blockIndex++)
            {
                var block = Resolve(data, Word(blocks, blockIndex * 4), 0x18);
                byte usage = block[0];
                if (usage is not (0 or 1))
                {
                    other++;
                    continue;
                }
                ushort tag = Half(block, 2);
                if (!seen.Add((tag, usage)))
                    continue;
                if (!boneIndices.TryGetValue(tag, out int boneIndex))
                {
                    unmatched++;
                    continue;
                }
                int components = usage == 0 ? 3 : 4;
                var channels = ComponentCount(block[1]) == components ? ReadSampleChannels(ReadTrackBlock(data, block), components) : null;
                if (channels == null)
                {
                    unsupported++;
                    continue;
                }
                bindings.Add(new WadBoneBinding(boneIndex, usage == 1, channels));
                matched.Add((tag, usage));
            }
            sequences[sequenceIndex] = new WadActorSequence((int)frameCount, bindings.ToArray());
        }
        return new WadActorAnimation(animation, skeleton.Bones.Count, sequences, matched.Count, unmatched, unsupported, other);
    }
}

public sealed class WadActorAnimation
{
    readonly WadActorSequence[] sequences;
    readonly WadAnimation animation;
    readonly int boneCount;
    readonly WadActorAnimation? previous;

    internal WadActorAnimation(WadAnimation animation, int boneCount, WadActorSequence[] sequences,
        int matched, int unmatched, int unsupported, int other)
    {
        this.animation = animation;
        this.boneCount = boneCount;
        this.sequences = sequences;
        MatchedTrackCount = matched;
        UnmatchedBlockCount = unmatched;
        UnsupportedBlockCount = unsupported;
        NonBoneBlockCount = other;
    }

    WadActorAnimation(WadActorAnimation first, WadActorAnimation last)
        : this(last.animation, last.boneCount, last.sequences,
            first.sequences.Concat(last.sequences).SelectMany(sequence => sequence.Bindings)
                .Select(binding => (binding.BoneIndex, binding.Rotation)).Distinct().Count(),
            first.UnmatchedBlockCount + last.UnmatchedBlockCount,
            first.UnsupportedBlockCount + last.UnsupportedBlockCount, first.NonBoneBlockCount + last.NonBoneBlockCount)
    {
        previous = first;
    }

    internal static WadActorAnimation? Overlay(WadActorAnimation? first, WadActorAnimation? last) => (first, last) switch
    {
        ({ MatchedTrackCount: > 0 }, { MatchedTrackCount: > 0 }) => new WadActorAnimation(first, last),
        ({ MatchedTrackCount: > 0 }, _) => first,
        _ => last,
    };

    public int MatchedTrackCount { get; }
    public int UnmatchedBlockCount { get; }
    public int UnsupportedBlockCount { get; }
    public int NonBoneBlockCount { get; }

    /// <summary>Updates the matched local translations and rotations in a pose initialized from the bind pose.</summary>
    public void Apply(float elapsed, Span<(Vector3 Translation, Quaternion Rotation, Vector3 Scale)> pose)
    {
        if (pose.Length != boneCount)
            throw new ArgumentException("The pose must belong to the bound skeleton.", nameof(pose));
        if (!float.IsFinite(elapsed))
            throw new ArgumentOutOfRangeException(nameof(elapsed));
        previous?.Apply(elapsed, pose);
        if (MatchedTrackCount == 0 || animation.FrameCount == 0)
            return;

        double frame = animation.Duration > 0 ? (double)elapsed * animation.FrameCount / animation.Duration : 0;
        frame = Math.Clamp(frame, 0, animation.FrameCount - 1);
        int sequenceIndex = sequences.Length == 1 ? 0 : Math.Min((int)frame / animation.SequenceFrameLimit, sequences.Length - 1);
        var sequence = sequences[sequenceIndex];
        double localFrame = Math.Clamp(frame - sequenceIndex * (double)animation.SequenceFrameLimit, 0, sequence.FrameCount - 1);
        int first = (int)localFrame;
        int next = Math.Min(first + 1, sequence.FrameCount - 1);
        float amount = (float)(localFrame - first);
        foreach (var binding in sequence.Bindings)
        {
            Vector4 value = Vector4.Lerp(WadSampleChannel.ReadComponents(binding.Channels, first),
                WadSampleChannel.ReadComponents(binding.Channels, next), amount);
            if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z) || !float.IsFinite(value.W))
                throw new InvalidDataException("A WAD bone sample contains a non-finite value.");
            var xyz = new Vector3(value.X, value.Y, value.Z);
            if (!binding.Rotation)
                pose[binding.BoneIndex].Translation = xyz;
            else if (value.LengthSquared() > 0)
                pose[binding.BoneIndex].Rotation = Quaternion.Normalize(new Quaternion(xyz, value.W));
        }
    }
}

internal sealed record WadActorSequence(int FrameCount, WadBoneBinding[] Bindings);
internal sealed record WadBoneBinding(int BoneIndex, bool Rotation, WadSampleChannel[] Channels);
