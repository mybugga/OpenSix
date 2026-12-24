using System.Security.Cryptography;
using System.Text.RegularExpressions;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Crypto;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>A colour of a GTA V garment: its variant letter and the texture file it is in.</summary>
public sealed record Gta6SourceColour(string Letter, string File, Texture Texture);

/// <summary>A garment of a GTA V clothing mod: a component drawable (<c>uppr_004_u</c>) or a prop (<c>p_head_003</c>).</summary>
/// <param name="Slot">Its component slot (<c>uppr</c>), or its prop's (<c>p_head</c>).</param>
/// <param name="Female">Whom it is made for, by its folder's name; null when that doesn't say.</param>
/// <param name="Ped">The <c>.yft</c> of the ped it was made for, when the mod brings one.</param>
/// <param name="Head">The <c>.ydd</c> of that ped's head, which what is worn on the head was made for.</param>
public sealed record Gta6SourceGarment(string Name, string Slot, string File, IReadOnlyList<Gta6SourceColour> Colours, bool? Female, string? Ped = null, string? Head = null)
{
    public bool IsProp => Slot.StartsWith("p_", StringComparison.Ordinal);
}

/// <summary>
/// Reads GTA V clothing mods as they are shared: a folder, a .zip, .rar, .7z or .oiv, an add-on's dlc.rpf, or loose
/// <c>.ydd</c> files with their <c>.ytd</c> colours beside them. Unlike a ped, clothes need no <c>.yft</c>: the bones they
/// are skinned to are named in the <c>.ydd</c>, and stand where every GTA V ped has them (<see cref="PedBindPose"/>).
/// </summary>
public static class Gta6ClothingSource
{
    static readonly Regex MeshName = new(@"^(?:(?<ped>.+)\^)?(?<slot>head|berd|hair|uppr|lowr|hand|feet|teef|accs|task|decl|jbib|p_[a-z]+)_(?<index>\d{3})(?:_[a-z]+)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex ColourName = new(@"^(?:(?<ped>.+)\^)?(?<slot>head|berd|hair|uppr|lowr|hand|feet|teef|accs|task|decl|jbib|p_[a-z]+)_diff_(?<index>\d{3})_(?<letter>[a-z])(?:_.*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex Women = new(@"female|(^|[^a-z])f([^a-z]|$)|woman|women", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex Men = new(@"(^|[^e])male|(^|[^a-z])m([^a-z]|$)|(^|[^o])men([^a-z]|$)|player_(zero|one|two)|franklin|michael|trevor",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The garments <paramref name="source"/> holds, unpacked into <paramref name="work"/> when it is an archive.</summary>
    public static IReadOnlyList<Gta6SourceGarment> Read(string source, string work, GtaVKeys? keys, List<string> notes)
    {
        string root;
        if (Directory.Exists(source))
            root = source;
        else if (!File.Exists(source))
            throw new FileNotFoundException($"{source} is neither a file nor a folder.");
        else if (source.EndsWith(".ydd", StringComparison.OrdinalIgnoreCase))
        {
            string beside = Path.GetDirectoryName(Path.GetFullPath(source))!;
            var peds = new[] { beside, Path.GetDirectoryName(beside) }.OfType<string>().SelectMany(folder => Directory.EnumerateFiles(folder, "*.yft"));
            return Find([source, .. Directory.EnumerateFiles(beside, "*.ytd")], Path.GetFileName(source), notes, [.. peds.Where(p => IsPedOf(p, source))]);
        }
        else
            Unpack(source, root = Fresh(Path.Combine(work, "unpacked")));
        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).ToList();
        int number = 0;
        foreach (string archive in files.Where(f => f.EndsWith(".rpf", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            string into = Fresh(Path.Combine(work, "archives", $"{number++}_{Path.GetFileNameWithoutExtension(archive)}"));
            try
            {
                using var opened = Rpf7Archive.Open(archive, keys);
                Gta6PortSource.Extract(opened, into);
                files.AddRange(Directory.EnumerateFiles(into, "*", SearchOption.AllDirectories));
            }
            catch (Exception error) when (error is InvalidDataException or NotSupportedException or IOException or InvalidOperationException)
            {
                notes.Add($"{Path.GetFileName(archive)} could not be read: {error.Message}");
            }
        }
        return Find(files, Path.GetFileName(source.TrimEnd('\\', '/')), notes);
    }

    static void Unpack(string archive, string into)
    {
        if (Gta6ModArchive.IsArchive(archive))
            Gta6ModArchive.Unpack(archive, into);
        else if (archive.EndsWith(".rpf", StringComparison.OrdinalIgnoreCase))
            File.Copy(archive, Path.Combine(into, Path.GetFileName(archive)));
        else
            throw new NotSupportedException($"{Path.GetFileName(archive)} is not a clothing mod OpenSix reads (a folder, .zip, .rar, .7z, .oiv, .rpf or .ydd).");
    }

    static string Fresh(string folder)
    {
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
        Directory.CreateDirectory(folder);
        return folder;
    }

    // A ped's files lie in a folder with its name, or carry it before a ^.
    static bool IsPedOf(string yft, string garment)
    {
        string ped = Path.GetFileNameWithoutExtension(yft), folder = Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(garment)))!;
        return string.Equals(ped, folder, StringComparison.OrdinalIgnoreCase) || Path.GetFileName(garment).StartsWith(ped + "^", StringComparison.OrdinalIgnoreCase);
    }

    // The head a garment was made for: the first of its ped's in its folder, else the mod's when all lie in one folder.
    internal static string? HeadOf(string garment, IEnumerable<string> files)
    {
        static Match Named(string file) => MeshName.Match(Path.GetFileNameWithoutExtension(file));
        string folder = Path.GetDirectoryName(Path.GetFullPath(garment))!, ped = Named(garment).Groups["ped"].Value;
        var heads = files.Concat(Directory.EnumerateFiles(folder)).Where(f => f.EndsWith(".ydd", StringComparison.OrdinalIgnoreCase)).Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(f => Named(f) is { Success: true } match
                && match.Groups["slot"].Value.Equals("head", StringComparison.OrdinalIgnoreCase) && match.Groups["ped"].Value.Equals(ped, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase).ToList();
        return heads.FirstOrDefault(f => string.Equals(Path.GetDirectoryName(f), folder, StringComparison.OrdinalIgnoreCase))
            ?? (heads.Select(Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1 ? heads[0] : null);
    }

    static IReadOnlyList<Gta6SourceGarment> Find(IReadOnlyList<string> files, string sourceName, List<string> notes, IReadOnlyList<string>? skeletons = null)
    {
        skeletons ??= [.. files.Where(f => f.EndsWith(".yft", StringComparison.OrdinalIgnoreCase))];
        var garments = new List<Gta6SourceGarment>();
        // Mods bring one mesh several times over (for FiveM and for single player).
        var meshes = new HashSet<string>();
        var textures = files.Where(f => f.EndsWith(".ytd", StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (string file in files.Where(f => f.EndsWith(".ydd", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase))
        {
            string stem = Path.GetFileNameWithoutExtension(file);
            if (MeshName.Match(stem) is not { Success: true } match)
            {
                notes.Add($"{Path.GetFileName(file)}: not named like a garment (uppr_000_u, jbib_000_u, p_head_000 ...); left out.");
                continue;
            }
            if (!meshes.Add(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))))
            {
                notes.Add($"{Path.GetFileName(file)}: the same mesh as another of the mod's; left out.");
                continue;
            }
            string slot = match.Groups["slot"].Value.ToLowerInvariant(), ped = match.Groups["ped"].Value;
            string folder = Path.GetDirectoryName(file)!;
            var beside = textures.Where(t => string.Equals(Path.GetDirectoryName(t), folder, StringComparison.OrdinalIgnoreCase)).ToList();
            var colours = ColourFiles(file, [.. Directory.EnumerateFiles(folder, "*.ydd")], beside, notes);
            string name = stem[(stem.IndexOf('^') + 1)..].ToLowerInvariant();
            if (colours.Count == 0)
                colours = [("a", file)];   // its colour map inside the .ydd
            string place = sourceName + "/" + Path.GetRelativePath(files.Count > 1 ? Common(files) : folder, file);
            garments.Add(new Gta6SourceGarment(name, slot, file,
                [.. colours.Select(c => (c.Letter, c.File, Texture: ColourMap(c.File))).Where(c => c.Texture != null).Select(c => new Gta6SourceColour(c.Letter, c.File, c.Texture!))],
                Women.IsMatch(place) ? true : Men.IsMatch(place) ? false : null,
                // Extra garments lie in folders of their own: the mod's only ped is theirs.
                skeletons.FirstOrDefault(yft => IsPedOf(yft, file)) ?? (skeletons is [var only] && ped.Length == 0 ? only : null), HeadOf(file, files)));
        }
        if (garments.Count == 0 && textures.Any(t => ColourName.IsMatch(Path.GetFileNameWithoutExtension(t))))
            notes.Add("It holds only textures (.ytd): new colours for clothes GTA V has, with no mesh (.ydd) to port.");
        return garments;
    }

    /// <summary>
    /// The colour files of the garment <paramref name="mesh"/> among the <paramref name="textures"/> in its folder: those
    /// of its slot and number (uppr_diff_000_a_uni for uppr_000_u) or of its own name. Failing that, files no other of the
    /// folder's <paramref name="meshes"/> can claim, when only this one can: a mod that renumbered its drawable alone, or
    /// one garment with colours named freely. Never another garment's.
    /// </summary>
    public static List<(string Letter, string File)> ColourFiles(string mesh, IReadOnlyList<string> meshes, IReadOnlyList<string> textures, List<string> notes)
    {
        static string Stem(string file) => Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
        static (string Ped, string Slot) Place(Match match) => (match.Groups["ped"].Value, match.Groups["slot"].Value);
        static List<(string, string)> Lettered(IEnumerable<string> files) => [.. files.Take(26).Select((file, i) => (((char)('a' + i)).ToString(), file))];

        var (stem, match) = (Stem(mesh), MeshName.Match(Stem(mesh)));
        var sorted = textures.Order(StringComparer.OrdinalIgnoreCase).ToList();
        var numbered = sorted.Select(file => (File: file, Match: ColourName.Match(Stem(file)))).Where(t => t.Match.Success)
            .Select(t => (t.File, Place: Place(t.Match), Index: t.Match.Groups["index"].Value, Letter: t.Match.Groups["letter"].Value)).ToList();
        List<(string, string)> Numbered(string index) => [.. numbered.Where(t => t.Place == Place(match) && t.Index == index)
            .DistinctBy(t => t.Letter).Select(t => (t.Letter, t.File))];

        if (Numbered(match.Groups["index"].Value) is { Count: > 0 } own)
            return own;
        if (sorted.FirstOrDefault(file => Stem(file) == stem) is { } same)
            return [("a", same)];
        var others = meshes.Select(Stem).Where(other => other != stem).ToList();
        var taken = others.Select(other => MeshName.Match(other)).Where(m => m.Success && Place(m) == Place(match)).Select(m => m.Groups["index"].Value).ToHashSet();
        var free = numbered.Where(t => t.Place == Place(match) && !taken.Contains(t.Index)).Select(t => t.Index).Distinct().ToList();
        // Another garment of the slot without colours of its own could claim them as well.
        if (free is [var index] && taken.All(other => Numbered(other).Count > 0))
        {
            notes.Add($"{Path.GetFileName(mesh)}: no colour file of its own number; it takes {match.Groups["slot"].Value}_diff_{index}, the only one of its slot no other garment there has.");
            return Numbered(index);
        }
        return others.Count == 0 ? Lettered(sorted.Where(file => !ColourName.IsMatch(Stem(file)))) : [];
    }

    /// <summary>What the first colour file of a garment is called, for telling that it's missing: uppr_diff_000_a_*.ytd for uppr_000_u.</summary>
    public static string ColourFileName(string garment) =>
        MeshName.Match(garment) is { Success: true } match ? $"{match.Groups["slot"].Value}_diff_{match.Groups["index"].Value}_a_*.ytd" : garment + ".ytd";

    static string Common(IReadOnlyList<string> files)
    {
        string common = Path.GetDirectoryName(files[0])!;
        while (common.Length > 3 && !files.All(f => f.StartsWith(common, StringComparison.OrdinalIgnoreCase)))
            common = Path.GetDirectoryName(common) ?? "";
        return common.Length == 0 ? Path.GetPathRoot(files[0])! : common;
    }

    // The colour map of a texture dictionary: the one named after the file, else the largest that is no normal or specular map.
    static Texture? ColourMap(string file)
    {
        if (file.EndsWith(".ydd", StringComparison.OrdinalIgnoreCase))
        {
            // Inside a .ydd only what a shader shows as its colours: most hold just the normal and specular maps.
            var drawable = Drawable.LoadAll(File.ReadAllBytes(file), Path.GetFileName(file)).FirstOrDefault();
            var shown = drawable?.Shaders.Select(s => Path.GetFileNameWithoutExtension(s.DiffuseTexture)).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
            return drawable?.EmbeddedTextures?.Textures.Where(t => shown.Contains(Path.GetFileNameWithoutExtension(t.Name)) && !Gta6AddonParts.TextureFinder.IsDetailMap(t.Name))
                .MaxBy(t => t.Width * t.Height);
        }
        var textures = Gta6AddonParts.TextureFinder.Load(file);
        string stem = Path.GetFileNameWithoutExtension(file);
        stem = stem[(stem.IndexOf('^') + 1)..];
        return textures.FirstOrDefault(t => string.Equals(Path.GetFileNameWithoutExtension(t.Name), stem, StringComparison.OrdinalIgnoreCase))
            ?? textures.Where(t => !Gta6AddonParts.TextureFinder.IsDetailMap(t.Name)).MaxBy(t => t.Width * t.Height) ?? textures.FirstOrDefault();
    }
}
