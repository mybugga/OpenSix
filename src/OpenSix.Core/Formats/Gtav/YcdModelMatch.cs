using OpenSix.Core.Animation;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>One playable animation segment of a clip: the whole clip, or one entry of an animation list.</summary>
public sealed record YcdClipSegment(YcdClip Clip, int PartIndex)
{
    public YcdClipPart Part => Clip.Parts[PartIndex];

    /// <summary>Seconds of playback: the part's animation window divided by its rate.</summary>
    public float Duration => Part.Rate > 0 ? (Part.EndTime - Part.StartTime) / Part.Rate : 0;

    public bool IsPlayable => Duration is > 0 and < float.PositiveInfinity;

    public AnimationTimeline Timeline =>
        AnimationTimeline.ForClipSegment(Duration, Part.Animation.Duration, Part.Animation.FrameCount, Part.Rate);

    /// <summary>The distinct bone tags that the segment's translation, rotation and scale tracks drive.</summary>
    public IReadOnlyList<ushort> BoneTags => Part.Animation.Tracks.Where(track => track.Track <= 2)
        .Select(track => track.BoneTag).Distinct().ToArray();

    /// <summary>Every playable segment, by clip name and then part order, as the clip list shows them.</summary>
    public static IReadOnlyList<YcdClipSegment> List(YcdFile dictionary) =>
        dictionary.Clips.OrderBy(clip => clip.Name, StringComparer.OrdinalIgnoreCase)
            .SelectMany(clip => clip.Parts.Select((_, index) => new YcdClipSegment(clip, index)))
            .Where(segment => segment.IsPlayable).ToArray();
}

/// <summary>How well a model's skeleton fits a segment.</summary>
public readonly record struct YcdSkeletonMatch(YcdClipSegment Segment, int MatchedBones, int AnimatedBones)
{
    /// <summary>At least half of the animated bones exist in the skeleton.</summary>
    public bool IsConfident => YcdModelMatch.IsConfident(MatchedBones, AnimatedBones);
}

/// <summary>Chooses a model to play a clip dictionary on, without asking, when the choice is clear.</summary>
public static class YcdModelMatch
{
    /// <summary>The stock pedestrians used for human clips: a man first, unless the dictionary is for women.</summary>
    public const string DefaultMalePed = "a_m_y_business_01";
    public const string DefaultFemalePed = "a_f_y_business_01";

    const int MaximumClipCandidates = 16;

    static readonly string[] FemaleHints = ["move_f@", "@female", "_female", "female@", "@f@"];

    public static bool IsConfident(int matchedBones, int animatedBones) => animatedBones > 0 && matchedBones > 0 &&
        matchedBones * 2 >= animatedBones;

    public static int CountMatchedBones(Skeleton skeleton, IEnumerable<ushort> boneTags)
    {
        var tags = skeleton.Bones.Select(bone => bone.Tag).ToHashSet();
        return boneTags.Distinct().Count(tags.Contains);
    }

    /// <summary>
    /// The segment that best fits a skeleton: the first confident one, in list order, or else the one with the most
    /// matched bones. Null when no segment drives any bone of the skeleton.
    /// </summary>
    public static YcdSkeletonMatch? BestSegment(IReadOnlyList<YcdClipSegment> segments, Skeleton skeleton)
    {
        var tags = skeleton.Bones.Select(bone => bone.Tag).ToHashSet();
        YcdSkeletonMatch? best = null;
        foreach (var segment in segments)
        {
            var animated = segment.BoneTags;
            var match = new YcdSkeletonMatch(segment, animated.Count(tags.Contains), animated.Count);
            if (match.IsConfident)
                return match;
            if (match.MatchedBones > 0 && (best == null || match.MatchedBones > best.Value.MatchedBones))
                best = match;
        }
        return best;
    }

    /// <summary>
    /// Model names to try for a clip dictionary, most likely first, without extensions: the vehicle of a
    /// <c>va_&lt;model&gt;</c> dictionary, the animal of a <c>creatures@&lt;animal&gt;@</c> dictionary, a model named like the
    /// dictionary or like one of its clips, as map prop dictionaries name them, and then stock pedestrians for the human
    /// skeleton most clips are made for.
    /// </summary>
    public static IReadOnlyList<string> CandidateModels(string dictionaryFileName, IEnumerable<string>? clipNames = null)
    {
        string stem = Path.GetFileNameWithoutExtension(dictionaryFileName).ToLowerInvariant();
        var names = new List<string>();
        if (stem.StartsWith("va_", StringComparison.Ordinal) && stem.Length > 3)
        {
            names.Add(stem[3..]);
            names.Add(stem[3..] + "_hi");
        }
        const string creatures = "creatures@";
        if (stem.StartsWith(creatures, StringComparison.Ordinal))
        {
            string animal = stem[creatures.Length..].Split('@', 2)[0];
            if (animal.Length > 0)
            {
                names.Add($"a_c_{animal}");
                names.Add($"a_c_{animal}_01");
                names.Add($"a_c_{animal}_02");
            }
        }
        if (!stem.Contains('@') && !stem.StartsWith("va_", StringComparison.Ordinal))
        {
            names.Add(stem);
            names.AddRange((clipNames ?? []).Select(name => name.ToLowerInvariant())
                .Where(name => name.Length > 0 && !name.Contains('@') && !name.Contains('/') && !name.StartsWith("0x", StringComparison.Ordinal))
                .Take(MaximumClipCandidates));
        }
        bool female = FemaleHints.Any(hint => stem.Contains(hint, StringComparison.Ordinal));
        names.Add(female ? DefaultFemalePed : DefaultMalePed);
        names.Add(female ? DefaultMalePed : DefaultFemalePed);
        return names.Distinct(StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// The archives under <c>models\cdimages</c> that hold a ped by its name prefix: <c>a_m_y_business_01</c> lives in
    /// <c>componentpeds_a_m_y.rpf</c> and animals such as <c>a_c_boar</c> in <c>componentpeds_a_c.rpf</c>.
    /// </summary>
    public static IReadOnlyList<string> PedArchiveNames(string modelName)
    {
        var tokens = modelName.ToLowerInvariant().Split('_');
        var prefixes = new List<string>();
        if (tokens.Length > 3)
            prefixes.Add(string.Join('_', tokens.Take(3)));
        if (tokens.Length > 2)
            prefixes.Add(string.Join('_', tokens.Take(2)));
        return prefixes.SelectMany(prefix => new[] { $"componentpeds_{prefix}.rpf", $"streamedpeds_{prefix}.rpf" }).ToArray();
    }
}
