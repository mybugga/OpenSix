using System.Text.RegularExpressions;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A GTA VI creature kit: a body fragment in <c>packs/base/models/metaped_fragments</c> holding the creature's skeleton
/// (<c>crb_crane_whooping_m_00</c>), and the part drawables named after it in <c>metapeds_c</c>
/// (<c>crb_crane_whooping_m_00_body_00</c>, <c>_feather_00</c>, <c>_scapulars_00</c>).
/// </summary>
/// <param name="Name">The kit, which is also the body fragment's name.</param>
/// <param name="Parts">Every part named after the kit, variations included.</param>
public sealed record Gta6CreatureKit(string Name, IReadOnlyList<string> Parts)
{
    /// <summary>The kit without its sex and number: <c>crb_crane_whooping</c>.</summary>
    public string Species => Gta6CreatureKits.Species(Name);

    public bool IsFemale => Gta6CreatureKits.IsFemaleKit(Name);

    /// <summary>The parts the creature wears by default (<see cref="Gta6CreatureKits.BaseParts"/>).</summary>
    public IReadOnlyList<string> BaseParts => Gta6CreatureKits.BaseParts(Name, Parts);
}

/// <summary>
/// Finds GTA VI creatures (animals) and which one a clip dictionary animates. Creatures are built like peds: a kit's body
/// fragment holds the skeleton and its parts the meshes. Kits are named <c>cr?_&lt;species&gt;_&lt;m|f&gt;_NN</c>, the
/// letter after <c>cr</c> the kind: <c>cra_</c> amphibians, <c>crb_</c> birds, <c>crc_</c> crustaceans, <c>crf_</c>
/// fish, <c>cri_</c> insects, <c>crm_</c> mammals and <c>crr_</c> reptiles. Their clips name the species in their
/// animations (<c>bird_large_land_q5@crb_crane_whooping…</c>) or the dictionary (<c>…@bird@whooping_crane</c>).
/// </summary>
public static partial class Gta6CreatureKits
{
    [GeneratedRegex("^cr[a-z]_[a-z0-9_]+_[mf]_[0-9]{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex KitPattern();

    [GeneratedRegex("_[mf]_[0-9]{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex SexAndNumber();

    /// <summary>Whether a name (without folders or extension) is a creature kit's.</summary>
    public static bool IsKit(string name) => KitPattern().IsMatch(name);

    /// <summary>The kit without its sex and number: <c>crb_crane_whooping_m_00</c> is <c>crb_crane_whooping</c>.</summary>
    public static string Species(string kit) => SexAndNumber().Replace(kit.ToLowerInvariant(), "");

    public static bool IsFemaleKit(string kit) => kit.Length > 5 && kit[^5..^3].Equals("_f", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The creature kits among archive paths (as the path list holds them, with or without folders and extensions), each
    /// with the parts named after it.
    /// </summary>
    public static IReadOnlyList<Gta6CreatureKit> Find(IEnumerable<string> paths)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string path in paths)
        {
            // Only names starting cr?_ matter; skip the rest before allocating.
            int slash = path.LastIndexOf('/');
            var file = path.AsSpan(slash + 1);
            if (file.Length < 4 || file[0] is not ('c' or 'C') || file[1] is not ('r' or 'R') || file[3] != '_')
                continue;
            int dot = file.LastIndexOf('.');
            names.Add((dot > 0 ? file[..dot] : file).ToString().ToLowerInvariant());
        }
        var kits = new List<Gta6CreatureKit>();
        foreach (string name in names)
        {
            if (!IsKit(name))
                continue;
            string prefix = name + "_";
            // The names are sorted, so the kit's parts follow it.
            var parts = names.GetViewBetween(prefix, prefix + '￿').ToArray();
            kits.Add(new Gta6CreatureKit(name, parts));
        }
        return kits;
    }

    /// <summary>
    /// The parts a creature wears by default: the first variation of each slot (<c>_body_00</c>, not
    /// <c>_body_03_corpse_roadkill</c>), and of the fur layers, the medium one.
    /// </summary>
    public static IReadOnlyList<string> BaseParts(string kit, IEnumerable<string> parts)
    {
        string prefix = kit.ToLowerInvariant() + "_";
        var slots = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string part in parts)
        {
            if (!part.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;
            var tokens = part[prefix.Length..].ToLowerInvariant().Split('_');
            if (tokens.Length < 2 || tokens[^1] != "00" || tokens.Any(token => token.Length == 0))
                continue;
            // body_00, eye_00; fur_body_medium_00 and fur_body_blood_00 share the fur_body slot.
            string slot = tokens.Length > 2 ? $"{tokens[0]}_{tokens[1]}" : tokens[0];
            if (!slots.TryGetValue(slot, out string? chosen) || Rank(part).CompareTo(Rank(chosen)) < 0 ||
                Rank(part) == Rank(chosen) && string.CompareOrdinal(part, chosen) < 0)
                slots[slot] = part;
        }
        return slots.Values.Order(StringComparer.Ordinal).ToArray();

        static (int, int) Rank(string part) => (part.Contains("_medium_", StringComparison.OrdinalIgnoreCase) ? 0 : 1, part.Length);
    }

    /// <summary>
    /// The kits a clip dictionary most likely animates, best first: those whose species its animations or its own name
    /// spell out (<c>crb_crane_whooping</c>), then those whose species' words all appear in its name
    /// (<c>…@bird@whooping_crane</c>), then those of the animal it names (<c>…@mammal@bear</c> for every bear). Among kits of one species, the sex the dictionary names comes first (<c>_m</c>
    /// otherwise), then the lowest number.
    /// </summary>
    public static IReadOnlyList<Gta6CreatureKit> Candidates(IEnumerable<Gta6CreatureKit> kits, string dictionaryName,
        IEnumerable<string> animationNames)
    {
        string dictionary = Path.GetFileNameWithoutExtension(dictionaryName).ToLowerInvariant();
        var animations = animationNames.Select(name => name.ToLowerInvariant()).Distinct().ToArray();
        var words = dictionary.Split(['@', '_', '-', '.', '/'], StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        bool female = Gta6ClipMatch.IsFemale(dictionaryName);
        var ranked = new List<(Gta6CreatureKit Kit, int Score)>();
        foreach (var kit in kits)
        {
            string species = kit.Species;
            int score;
            if (animations.Any(name => name.Contains(species, StringComparison.Ordinal)))
                score = 0;
            else if (dictionary.Contains(species, StringComparison.Ordinal))
                score = 1;
            else if (species.Split('_').Skip(1).ToArray() is not { Length: > 0 } speciesWords)
                continue;
            else if (speciesWords.All(words.Contains))
                score = 2;
            else if (words.Contains(speciesWords[0]))
                score = 3;
            else
                continue;
            ranked.Add((kit, score));
        }
        return ranked.OrderBy(row => row.Score).ThenBy(row => row.Kit.Species, StringComparer.Ordinal)
            .ThenBy(row => row.Kit.IsFemale != female).ThenBy(row => row.Kit.Name, StringComparer.Ordinal)
            .Select(row => row.Kit).ToArray();
    }
}
