using System.Text;

namespace OpenSix.Core.Archives.Rpf9;

/// <summary>True when a path is an entry the list already knows (or one just found).</summary>
internal delegate bool PathKnown(ReadOnlySpan<byte> path);

/// <summary>
/// Naming rules of GTA VI's content that turn one known name, or the name of the archive an entry is in, into the names
/// of related entries. Found by matching hashes; each rule is cheap enough to run on every name in the list.
/// </summary>
internal static class Rpf9NameRules
{
    /// <summary>
    /// Variants stored beside an entry under its name and a suffix: ped parts as <c>name+hi</c> and <c>name+lo</c> (the
    /// high and low detail drawables), the facial rig LODs of a head as <c>name_lod</c>, <c>_lod2</c> and <c>_lod3</c>,
    /// secondary motion LODs as <c>_lod1</c> to <c>_lod3</c>, and some fragments as <c>_hi</c>.
    /// </summary>
    internal static readonly string[] VariantSuffixes = ["+hi", "+lo", "_lod", "_lod1", "_lod2", "_lod3", "_hi"];

    /// <summary>
    /// The pieces a hair or garment's secondary motion is split into: <c>hairbob_fr1_000_wavy_l06_non_sr_n_full</c> moves
    /// as <c>..._n_base</c>, <c>..._n_top</c>, <c>..._n_front</c> and so on, each with <c>_lod1</c> to <c>_lod3</c>.
    /// </summary>
    internal static readonly string[] SecondaryMotionParts =
    [
        "base", "top", "front", "bottom", "main", "details", "bun", "sides", "filler", "buzz", "back", "base2", "fade", "tie",
        "accs", "tubes", "main2", "top2", "crown", "short", "transition", "braid", "detail", "side", "cull", "middle", "buns",
        "cap", "loose", "details2", "ties", "mid", "bot", "curly", "locks", "right", "base3", "twists", "shave", "sides2", "long",
        "front2", "band", "left", "twist", "base1", "open", "basetop", "featured",
    ];

    /// <summary>The suffixes a map section's placement files take as they are (<c>tw10_01_generic</c>).</summary>
    internal static readonly string[] MapSectionForms = ["", "_generic", "_lod", "_slod", "_slod1", "_slod2", "_slod3", "_occl", "_metadata", "_placement"];

    /// <summary>
    /// The suffixes a map section's placement files take with a count from 0: streamed and long-range maps
    /// (<c>_strm_0</c>, <c>_long_0</c>, as GTA V's) and the instanced entities by draw distance, each with its high-detail
    /// and LOD half (<c>tw10_01_instances_med_hd_0</c>); a terrain tile's are under <c>_placement</c>
    /// (<c>n13_w07_placement_instances_med_0</c>, maps and bounds of one name).
    /// </summary>
    internal static readonly string[] MapSectionCountedForms =
    [
        "_strm_", "_long_", "_critical_", "_instances_", "_instances_med_", "_instances_long_", "_instances_short_",
        "_instances_med_hd_", "_instances_med_lod_", "_instances_long_hd_", "_instances_long_lod_", "_instances_short_hd_",
        "_instances_short_lod_", "_instances_hd_", "_instances_lod_", "_occl_",
        "_placement_instances_", "_placement_instances_med_", "_placement_instances_long_", "_placement_instances_med_hd_",
        "_placement_instances_med_lod_", "_placement_instances_long_hd_", "_placement_instances_long_lod_",
        "_placement_instances_hd_", "_placement_instances_lod_",
    ];

    // Archive name endings that are not part of the map area's name (nb_merged, tw10_metadata, n01_e01_n04_e04_instance_placement).
    static readonly string[] AreaArchiveSuffixes = ["_instance_placement", "_metadata", "_merged", "_occl", "_bvh"];
    const int SectionCount = 100;
    const string SectionLetters = "abcdefgh";
    /// <summary>Counting stops after this many numbers in a row that name nothing.</summary>
    internal const int CountGap = 40;
    const int MapCountGap = 8;

    /// <summary>Tries the variants of a path (see <see cref="VariantSuffixes"/>), on its name without extension.</summary>
    internal static void TryVariants(string path, Rpf9NameBuilder.PathCandidate tryPath)
    {
        if (path.Length > Rpf9NameBuilder.MaxStringLength)
            return;
        Span<byte> buffer = stackalloc byte[Rpf9NameBuilder.MaxStringLength + 16];
        int length = WithoutExtension(path, buffer);
        foreach (string suffix in VariantSuffixes)
        {
            int end = length + Encoding.ASCII.GetBytes(suffix, buffer[length..]);
            tryPath(buffer[..end]);
        }
    }

    /// <summary>
    /// When a name ends in <c>_full</c> (a whole drawable), tries the pieces its secondary motion may be split into (see
    /// <see cref="SecondaryMotionParts"/>), and their LODs.
    /// </summary>
    internal static void TrySecondaryMotionParts(string path, Rpf9NameBuilder.PathCandidate tryPath)
    {
        if (path.Length > Rpf9NameBuilder.MaxStringLength)
            return;
        Span<byte> buffer = stackalloc byte[Rpf9NameBuilder.MaxStringLength + 32];
        int length = WithoutExtension(path, buffer);
        if (!buffer[..length].EndsWith("_full"u8))
            return;
        int root = length - 4;
        foreach (string part in SecondaryMotionParts)
        {
            int end = root + Encoding.ASCII.GetBytes(part, buffer[root..]);
            tryPath(buffer[..end]);
            "_lod"u8.CopyTo(buffer[end..]);
            for (byte level = (byte)'1'; level <= '3'; level++)
            {
                buffer[end + 4] = level;
                tryPath(buffer[..(end + 5)]);
            }
        }
    }

    /// <summary>
    /// When a name ends in a number written without padding (<c>core_7</c>, <c>lo_fts_01_12</c>, <c>int_hse_1_gfa_b7</c>),
    /// the name before the number, from which <see cref="CountOn"/> counts; otherwise null. Padded numbers are counted by
    /// <see cref="Rpf9NameBuilder.SweepNumbers(string, Rpf9NameBuilder.PathCandidate)"/>.
    /// </summary>
    internal static string? TrailingNumberRoot(string path)
    {
        string name = WithoutExtension(path);
        int digits = name.Length;
        while (digits > 0 && char.IsAsciiDigit(name[digits - 1]))
            digits--;
        if (digits == name.Length || digits == 0 || name[digits - 1] == '/' || (name.Length - digits > 1 && name[digits] == '0'))
            return null;
        return name[..digits];
    }

    /// <summary>
    /// When a name ends in a letter and a number after an underscore (<c>int_grg_3_gfa_bespoke_b21</c>, the tiles of an
    /// interior's minimap, lettered by floor), the name before the letter; otherwise null. See <see cref="TryLetterSeries"/>.
    /// </summary>
    internal static string? LetterSeriesRoot(string path)
    {
        string name = WithoutExtension(path);
        int digits = name.Length;
        while (digits > 0 && char.IsAsciiDigit(name[digits - 1]))
            digits--;
        if (digits == name.Length || digits < 3 || !char.IsAsciiLetterLower(name[digits - 1]) || name[digits - 2] != '_')
            return null;
        return name[..(digits - 1)];
    }

    /// <summary>Counts each series <c>root</c> + letter + number, for every letter from a to z.</summary>
    internal static void TryLetterSeries(string root, Rpf9NameBuilder.PathCandidate tryPath, PathKnown known)
    {
        if (root.Length > Rpf9NameBuilder.MaxStringLength)
            return;
        Span<byte> buffer = stackalloc byte[Rpf9NameBuilder.MaxStringLength + 1];
        int length = Encoding.ASCII.GetBytes(root, buffer);
        for (byte letter = (byte)'a'; letter <= 'z'; letter++)
        {
            buffer[length] = letter;
            CountOn(buffer[..(length + 1)], tryPath, known, CountGap);
        }
    }

    /// <summary>Counts from 0 after <paramref name="root"/> (see <see cref="CountOn"/>).</summary>
    internal static void CountOn(string root, Rpf9NameBuilder.PathCandidate tryPath, PathKnown known)
    {
        if (root.Length > Rpf9NameBuilder.MaxStringLength)
            return;
        Span<byte> buffer = stackalloc byte[Rpf9NameBuilder.MaxStringLength];
        int length = Encoding.ASCII.GetBytes(root, buffer);
        CountOn(buffer[..length], tryPath, known, CountGap);
    }

    /// <summary>
    /// Tries <paramref name="root"/> followed by 0, 1, 2 ... until <paramref name="gap"/> numbers in a row name no entry,
    /// new or known; numbered files (bounds, scenes, placements) are numbered without gaps.
    /// </summary>
    internal static void CountOn(ReadOnlySpan<byte> root, Rpf9NameBuilder.PathCandidate tryPath, PathKnown known, int gap)
    {
        if (root.Length > Rpf9NameBuilder.MaxStringLength)
            return;
        Span<byte> buffer = stackalloc byte[Rpf9NameBuilder.MaxStringLength + 16];
        root.CopyTo(buffer);
        for (int value = 0, misses = 0; misses < gap && value < 1_000_000; value++)
        {
            value.TryFormat(buffer[root.Length..], out int written);
            var candidate = buffer[..(root.Length + written)];
            misses = tryPath(candidate) || known(candidate) ? 0 : misses + 1;
        }
    }

    /// <summary>
    /// Names a map archive's placement and collision files from the area it is named after: <c>lo_fts_merged</c> holds
    /// the bounds <c>lo_fts_01_0</c>, <c>lo_fts_01_1</c> ... and <c>hi@lo_fts_01_0</c> ... of the area's sections, a
    /// terrain tile's archive <c>n13_w07</c> holds <c>n13_w07_0</c> ... and <c>hi@n13_w07_0</c> ..., and
    /// <c>tw10_metadata</c> holds the maps of the sections <c>tw10_01</c>, <c>tw10_01b</c> ... with the forms in
    /// <see cref="MapSectionForms"/> and <see cref="MapSectionCountedForms"/>. A terrain block's archives
    /// (<c>n13_w05_n16_w08_*</c>) are tried with each of its tiles as a section too. Maps and bounds can share a name
    /// (<c>n13_w05_placement_instances_0</c>), so both are tried for either.
    /// </summary>
    internal static void TryArchiveSections(string archiveName, Rpf9NameBuilder.PathCandidate tryPath, PathKnown known)
    {
        string area = AreaName(archiveName);
        if (area.Length == 0 || area.Length > 64)
            return;
        bool Exists(string name)
        {
            Span<byte> buffer = stackalloc byte[Rpf9NameBuilder.MaxStringLength];
            int length = Encoding.ASCII.GetBytes(name, buffer);
            return tryPath(buffer[..length]) | known(buffer[..length]);
        }

        // Sections: the area itself, its numbered sections, those with a letter that exist, and a terrain block's tiles.
        var sections = new List<string> { area };
        for (int number = 0; number < SectionCount; number++)
        {
            string section = $"{area}_{number:D2}";
            sections.Add(section);
            foreach (char letter in SectionLetters)
                if (Exists(section + letter))
                    sections.Add(section + letter);
        }
        for (int number = 0; number < 10; number++)
            sections.Add($"{area}_{number}");
        sections.AddRange(TerrainTiles(area));

        Span<byte> root = stackalloc byte[Rpf9NameBuilder.MaxStringLength];
        foreach (string section in sections)
        {
            Count(section + "_", root);
            Count("hi@" + section + "_", root);
            foreach (string form in MapSectionForms)
                Exists(section + form);
            foreach (string form in MapSectionCountedForms)
            {
                int length = Encoding.ASCII.GetBytes(section + form, root);
                CountOn(root[..length], tryPath, known, MapCountGap);
            }
        }

        void Count(string start, Span<byte> buffer)
        {
            int length = Encoding.ASCII.GetBytes(start, buffer);
            CountOn(buffer[..length], tryPath, known, CountGap);
        }
    }

    /// <summary>The map area an archive is named after: its name without <c>.rpf</c> and endings such as <c>_merged</c>.</summary>
    internal static string AreaName(string archiveName)
    {
        string name = Path.GetFileName(archiveName).ToLowerInvariant();
        if (name.EndsWith(".rpf", StringComparison.Ordinal))
            name = name[..^4];
        foreach (string suffix in AreaArchiveSuffixes)
            if (name.EndsWith(suffix, StringComparison.Ordinal))
                return name[..^suffix.Length];
        return name;
    }

    /// <summary>The tiles of a terrain block named by its corners, as <c>n13_w05_n16_w08</c>: <c>n13_w05</c> to <c>n16_w08</c>.</summary>
    internal static IEnumerable<string> TerrainTiles(string block)
    {
        var parts = block.Split('_');
        if (parts.Length != 4 || !Tile(parts[0], parts[1], out char ns, out int a0, out char ew, out int b0)
            || !Tile(parts[2], parts[3], out char ns1, out int a1, out char ew1, out int b1) || ns != ns1 || ew != ew1)
            yield break;
        for (int a = Math.Min(a0, a1); a <= Math.Max(a0, a1); a++)
            for (int b = Math.Min(b0, b1); b <= Math.Max(b0, b1); b++)
                yield return $"{ns}{a:D2}_{ew}{b:D2}";

        static bool Tile(string first, string second, out char ns, out int a, out char ew, out int b)
        {
            ns = first.Length == 3 ? first[0] : ' ';
            ew = second.Length == 3 ? second[0] : ' ';
            a = b = 0;
            return ns is 'n' or 's' && ew is 'e' or 'w' && int.TryParse(first.AsSpan(1), out a) && int.TryParse(second.AsSpan(1), out b);
        }
    }

    /// <summary>Copies a path into <paramref name="buffer"/> without the extension of its last segment; returns the length.</summary>
    static int WithoutExtension(string path, Span<byte> buffer) => Encoding.ASCII.GetBytes(WithoutExtension(path), buffer);

    static string WithoutExtension(string path)
    {
        int slash = path.LastIndexOf('/');
        int dot = path.IndexOf('.', slash + 1);
        return dot > slash + 1 ? path[..dot] : path;
    }
}
