using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>A clip track bound to a skeleton bone: the track's index in the clip's motion, the bone and what it sets.</summary>
public readonly record struct Gta6BoneTrack(int Track, int Bone, Gta6BoneChannel Channel);

public enum Gta6BoneChannel { Translation, Rotation, Scale }

/// <summary>How well a skeleton fits a clip: the bones its tracks drive and how many of them the skeleton has.</summary>
public readonly record struct Gta6ClipFit(Gta6Clip Clip, int MatchedBones, int AnimatedBones)
{
    /// <summary>At least half of the animated bones exist in the skeleton.</summary>
    public bool IsConfident => YcdModelMatch.IsConfident(MatchedBones, AnimatedBones);
}

/// <summary>
/// Plays GTA VI clips on skeletons: finds the bone each track drives, by the joaat id of the bone's name or, in clips
/// kept from GTA V's era, by its 16-bit bone tag, and chooses a model for a clip dictionary when the choice is clear.
/// </summary>
public static class Gta6ClipMatch
{
    public const uint BoneTranslation = 0xF791A95F, BoneRotation = 0x98E1750C, BoneScale = 0x7AAA9F60;

    /// <summary>The ped body fragments (in <c>packs/base/models/metaped_fragments</c>) GTA VI's men and women use.</summary>
    public const string DefaultMaleBody = "ambient_malebody", DefaultFemaleBody = "ambient_femalebody";

    static readonly string[] FemaleHints = ["female", "@f@", "_f@", "woman"];

    public static bool IsBoneTrack(Gta6AnimationTrack track) => track.Type is BoneTranslation or BoneRotation or BoneScale;

    /// <summary>Bone ids and tags of a skeleton, the first bone winning when two share one.</summary>
    public sealed class BoneLookup
    {
        readonly Dictionary<uint, int> byId = [];
        readonly Dictionary<ushort, int> byTag = [];

        public BoneLookup(Skeleton skeleton) : this(skeleton.Bones.Select(bone => (bone.Name, bone.Tag))) { }

        /// <summary>The bones of a ped by their names, which their tags are made from.</summary>
        public BoneLookup(IEnumerable<string> names) : this(names.Select(name => (name, name == "SKEL_ROOT" ? (ushort)0 : Gta6BoneNames.Tag(name)))) { }

        BoneLookup(IEnumerable<(string Name, ushort Tag)> bones)
        {
            foreach (var (i, (name, tag)) in bones.Index())
            {
                if (name.Length > 0)
                    byId.TryAdd(GtaHash.Joaat(name), i);
                byTag.TryAdd(tag, i);
            }
        }

        /// <summary>
        /// The bone a track's id names: the bone whose name hashes to it, or for an id that fits 16 bits, the bone with
        /// that tag (0 is the root's). -1 when the skeleton has no such bone.
        /// </summary>
        public int Find(uint boneId)
        {
            if (byId.TryGetValue(boneId, out int bone))
                return bone;
            return boneId <= ushort.MaxValue && byTag.TryGetValue((ushort)boneId, out bone) ? bone : -1;
        }
    }

    /// <summary>The clip's bone tracks that drive bones of the skeleton.</summary>
    public static IReadOnlyList<Gta6BoneTrack> Bind(Gta6ClipMotion motion, Skeleton skeleton) => Bind(motion, new BoneLookup(skeleton));

    internal static IReadOnlyList<Gta6BoneTrack> Bind(Gta6ClipMotion motion, BoneLookup lookup)
    {
        var result = new List<Gta6BoneTrack>();
        for (int i = 0; i < motion.Tracks.Count; i++)
        {
            var track = motion.Tracks[i].Track;
            if (!IsBoneTrack(track) || lookup.Find(track.BoneId) is not (>= 0 and var bone))
                continue;
            result.Add(new Gta6BoneTrack(i, bone, track.Type switch
            {
                BoneTranslation => Gta6BoneChannel.Translation,
                BoneRotation => Gta6BoneChannel.Rotation,
                _ => Gta6BoneChannel.Scale,
            }));
        }
        return result;
    }

    /// <summary>The distinct bones a clip's bone tracks drive, read from its animations' track lists without decoding them.</summary>
    public static IReadOnlyList<uint> AnimatedBoneIds(Gta6Clip clip) =>
        clip.Parts.Where(part => part.Animation != null).SelectMany(part => part.Animation!.Tracks).Where(IsBoneTrack)
            .Select(track => track.BoneId).Distinct().ToArray();

    public static Gta6ClipFit Fit(Gta6Clip clip, Skeleton skeleton) => Fit(clip, new BoneLookup(skeleton));

    static Gta6ClipFit Fit(Gta6Clip clip, BoneLookup lookup)
    {
        var animated = AnimatedBoneIds(clip);
        return new Gta6ClipFit(clip, animated.Count(id => lookup.Find(id) >= 0), animated.Count);
    }

    /// <summary>
    /// The clip that best fits a skeleton: the first confident one, in the order given, or else the one with the most
    /// matched bones. Null when no clip drives any bone of the skeleton.
    /// </summary>
    public static Gta6ClipFit? BestClip(IEnumerable<Gta6Clip> clips, Skeleton skeleton)
    {
        var lookup = new BoneLookup(skeleton);
        Gta6ClipFit? best = null;
        foreach (var clip in clips)
        {
            var fit = Fit(clip, lookup);
            if (fit.IsConfident)
                return fit;
            if (fit.MatchedBones > 0 && (best == null || fit.MatchedBones > best.Value.MatchedBones))
                best = fit;
        }
        return best;
    }

    /// <summary>
    /// Model names (without extensions) to try for a clip dictionary beside it: the vehicle of a <c>va_&lt;vehicle&gt;</c>
    /// dictionary, as GTA V's, its detailed <c>_hi</c> model first.
    /// </summary>
    public static IReadOnlyList<string> CandidateModels(string dictionaryFileName)
    {
        string stem = Path.GetFileNameWithoutExtension(dictionaryFileName).ToLowerInvariant();
        return stem.StartsWith("va_", StringComparison.Ordinal) && stem.Length > 3 ? [stem[3..] + "_hi", stem[3..]] : [];
    }

    /// <summary>Whether a dictionary's name says its clips are made for women.</summary>
    public static bool IsFemale(string dictionaryName)
    {
        string name = dictionaryName.ToLowerInvariant();
        return FemaleHints.Any(hint => name.Contains(hint, StringComparison.Ordinal));
    }

    /// <summary>
    /// Where a clip has a bone when it starts, from the one that carries it; null when it doesn't say. That works for bones that no part of the body
    /// goes with too, such as those that have a weapon.
    /// </summary>
    /// <param name="size">That of the ped who plays it (<see cref="Gta6TargetSkeleton.Size"/>).</param>
    internal static Gta6Placement? PlaceOf(Gta6Clip clip, string bone, float size)
    {
        var motion = clip.DecodeMotion();
        var tracks = Bind(motion, new BoneLookup([bone]));
        if (!new[] { Gta6BoneChannel.Translation, Gta6BoneChannel.Rotation }.All(channel => tracks.Any(track => track.Channel == channel)))
            return null;
        var place = new (Vector3 Translation, Quaternion Rotation, Vector3 Scale)[1];
        Sample(motion, tracks, 0, place);
        return new Gta6Placement(place[0].Translation * size, Quaternion.Normalize(place[0].Rotation));
    }

    /// <summary>
    /// A sampler that writes the bound tracks' values at a clip time into a local pose (translation, rotation, scale per
    /// bone), leaving the other bones as they are.
    /// </summary>
    public static void Sample(Gta6ClipMotion motion, IReadOnlyList<Gta6BoneTrack> tracks, float clipTime,
        Span<(Vector3 Translation, Quaternion Rotation, Vector3 Scale)> pose)
    {
        foreach (var (track, bone, channel) in tracks)
        {
            var value = motion.Sample(track, clipTime);
            if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z) || !float.IsFinite(value.W))
                throw new InvalidDataException("The animation pose contains a non-finite value.");
            var xyz = new Vector3(value.X, value.Y, value.Z);
            switch (channel)
            {
                case Gta6BoneChannel.Translation: pose[bone].Translation = xyz; break;
                case Gta6BoneChannel.Rotation: pose[bone].Rotation = new Quaternion(xyz, value.W); break;
                default: pose[bone].Scale = xyz; break;
            }
        }
    }
}
