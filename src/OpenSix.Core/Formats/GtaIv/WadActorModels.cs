using System.Globalization;
using System.Numerics;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.GtaIv;

public sealed record WadPlayerActor(string Name, string ArchivePath, IReadOnlyList<string> Models);
public sealed record WadActorArchive(string Name, string ArchivePath);

/// <summary>GTA IV and EFLC PC actor recipes and shared skeleton validation for WAD previews.</summary>
public static class WadActorModels
{
    static readonly string[] PlayerParts =
        ["head_000_r.wdr", "teef_000_u.wdr", "uppr_000_u.wdr", "hand_000_r.wdr", "lowr_000_u.wdr", "feet_000_u.wdr"];
    static readonly IReadOnlyList<string> PlayerPartsWithHair = Array.AsReadOnly<string>([..PlayerParts, "hair_000_u.wdr"]);
    static readonly IReadOnlyDictionary<uint, string> StreetDefaults = DefaultComponents(["head", "teef", "uppr", "hand", "lowr", "feet"])
        .Append("hair_000_u").ToDictionary(GtaHash.JoaatUtf16);
    static readonly IReadOnlyDictionary<uint, string> CutsceneDefaults = DefaultComponents(IvCutsceneVariation.Slots).ToDictionary(GtaHash.JoaatUtf16);

    static IEnumerable<string> DefaultComponents(IEnumerable<string> slots) => slots
        .SelectMany(part => new[] { "_u", "_r", "_m" }.Select(variant => part + "_000" + variant));

    // These are the model sets registered by the PC animation viewer for the three episodes.
    public static IReadOnlyList<WadPlayerActor> Players { get; } = Array.AsReadOnly(new[]
    {
        new WadPlayerActor("GTA IV player", "pc/models/cdimages/playerped.rpf", PlayerPartsWithHair),
        new WadPlayerActor("TLAD player", "TLAD/pc/models/cdimages/playerped.rpf", Array.AsReadOnly(PlayerParts)),
        new WadPlayerActor("TBoGT player", "TBoGT/pc/models/cdimages/playerped.rpf", PlayerPartsWithHair),
    });

    public static IReadOnlyList<WadActorArchive> ComponentArchives { get; } = Array.AsReadOnly(new[]
    {
        new WadActorArchive("GTA IV component actor…", "pc/models/cdimages/componentpeds.img"),
        new WadActorArchive("TLAD component actor…", "TLAD/pc/models/cdimages/componentpeds.img"),
        new WadActorArchive("TBoGT component actor…", "TBoGT/pc/models/cdimages/componentpeds.img"),
    });

    public static IReadOnlyList<Drawable> ReadPlayerComponents(LegacyArchive archive, WadPlayerActor player)
    {
        var components = new List<Drawable>();
        foreach (string name in player.Models)
        {
            var entry = archive.Entries.FirstOrDefault(item => !item.IsDirectory && !item.IsArchive &&
                item.Path.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (entry != null)
                components.Add(WftFragment.LoadDrawables(archive.Extract(entry), name).Single());
        }
        return components.AsReadOnly();
    }

    public static IReadOnlyList<Drawable> ReadStreetComponents(byte[] resource, Func<uint, string?>? resolveName = null) =>
        WftFragment.LoadWadComponents(resource, hash => ResolvedName(hash, resolveName) is { } name &&
            name.Contains("000", StringComparison.Ordinal) ? name : StreetDefaults.GetValueOrDefault(hash));

    internal static (Drawable Model, IvCutsceneOutfit? Outfit) ReadCutsceneActor(IvCutsceneParticipant participant,
        byte[] resource, Func<uint, string?>? resolveName)
    {
        var variants = participant.Variations.Where(change => (uint)change.Slot < IvCutsceneVariation.Slots.Length).ToArray();
        var required = variants.Where(change => change.DrawableIndex > 0).Select(change => (change.Slot, change.DrawableIndex)).ToHashSet();
        var alternateNames = required.SelectMany(variant => new[] { "_u", "_r", "_m" }.Select(suffix =>
            FormattableString.Invariant($"{IvCutsceneVariation.Slots[variant.Slot]}_{variant.DrawableIndex:D3}{suffix}")))
            .ToDictionary(GtaHash.JoaatUtf16);
        var selected = WftFragment.LoadWadComponents(resource, hash =>
        {
            string? label = ResolvedName(hash, resolveName)?.ToLowerInvariant() ?? CutsceneDefaults.GetValueOrDefault(hash)
                ?? alternateNames.GetValueOrDefault(hash);
            return label != null && TryComponent(label, out int slot, out int index) && (index == 0 || required.Contains((slot, index)))
                ? label : null;
        }).Select(component =>
        {
            TryComponent(component.Name, out int slot, out int index);
            return (Model: component, Slot: slot, Index: index);
        }).OrderByDescending(component => component.Model.Skeleton is { Bones.Count: > 0 })
            .ThenBy(component => component.Index).ToArray();
        if (selected.Length == 0)
            throw new InvalidDataException($"'{participant.Model}' has no recognized cutscene ped components.");
        if (selected.GroupBy(component => (component.Slot, component.Index)).Any(group => group.Count() > 1))
            throw new InvalidDataException($"'{participant.Model}' has duplicate drawable indices in a cutscene ped slot.");
        var actor = Assemble(participant.Model, selected.Select(component => component.Model).ToArray());
        if (variants.Length == 0)
            return (actor, null);
        selected[0].Model = actor;
        return (actor, new IvCutsceneOutfit(variants, selected));

        static bool TryComponent(string name, out int slot, out int index)
        {
            var parts = name.Split('_');
            slot = Array.IndexOf(IvCutsceneVariation.Slots, parts[0]);
            index = -1;
            return slot >= 0 && parts.Length >= 2 && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out index);
        }
    }

    static string? ResolvedName(uint hash, Func<uint, string?>? resolveName)
    {
        if (resolveName?.Invoke(hash) is { } label)
        {
            string name = Path.GetFileName(label.Replace('\\', '/'));
            if (GtaHash.JoaatUtf16(name) != hash)
                name = Path.GetFileNameWithoutExtension(name);
            if (GtaHash.JoaatUtf16(name) == hash)
                return name;
        }
        return null;
    }

    public static Drawable Assemble(string name, IReadOnlyList<Drawable> components)
    {
        if (components.Count == 0 || components[0].Skeleton is not { Bones.Count: > 0 } skeleton)
            throw new InvalidDataException("The actor's first drawable must supply its shared skeleton.");

        Vector3 min = components[0].BoundsMin, max = components[0].BoundsMax;
        foreach (var component in components)
        {
            if (component.Parts.Count != 0 || component.DamagedDrawable != null)
                throw new InvalidDataException($"'{component.Name}' is a fragment. The actor requires drawable components.");
            if (component.Skeleton is { Bones.Count: > 0 } candidate && !MatchesSkeleton(skeleton, candidate))
                throw new InvalidDataException($"'{component.Name}' uses a different bone layout from the actor.");
            foreach (var geometry in component.Lods.SelectMany(lod => lod))
                ValidateSkin(geometry, skeleton.Bones.Count, component.Name);
            min = Vector3.Min(min, component.BoundsMin);
            max = Vector3.Max(max, component.BoundsMax);
        }

        var primary = components[0];
        var result = new Drawable
        {
            Name = name,
            Skeleton = skeleton,
            BoundsMin = min,
            BoundsMax = max,
            EmbeddedTextures = primary.EmbeddedTextures,
        };
        result.Shaders.AddRange(primary.Shaders);
        for (int lod = 0; lod < primary.Lods.Length; lod++)
            result.Lods[lod].AddRange(primary.Lods[lod]);
        foreach (var component in components.Skip(1))
            result.Parts.Add(new DrawablePart(component, Matrix4x4.Identity, component.Name));
        return result;
    }

    static bool MatchesSkeleton(Skeleton expected, Skeleton candidate)
    {
        if (expected.Bones.Count != candidate.Bones.Count)
            return false;
        for (int i = 0; i < expected.Bones.Count; i++)
            if (expected.Bones[i].Tag != candidate.Bones[i].Tag || expected.Bones[i].Parent != candidate.Bones[i].Parent)
                return false;
        return true;
    }

    static void ValidateSkin(DrawableGeometry geometry, int boneCount, string name)
    {
        if (geometry.RigidBoneIndex is int rigid && (uint)rigid >= (uint)boneCount)
            throw new InvalidDataException($"'{name}' has a rigid binding outside the actor skeleton.");
        if (!geometry.HasPackedBoneWeights)
            return;
        if (!geometry.LayoutMatchesStride() || geometry.Vertices.Length != (long)geometry.VertexCount * geometry.Stride)
            throw new InvalidDataException($"'{name}' has an invalid skinned vertex buffer.");

        int weights = geometry.OffsetOf(1), slots = geometry.OffsetOf(2);
        var palette = geometry.BonePalette.Span;
        for (int i = 0; i < geometry.VertexCount; i++)
        {
            var vertex = geometry.Vertices.AsSpan(i * geometry.Stride, geometry.Stride);
            for (int influence = 0; influence < 4; influence++)
            {
                if (vertex[weights + influence] == 0)
                    continue;
                int slot = vertex[slots + influence];
                int bone = palette.IsEmpty ? slot : slot < palette.Length ? palette[slot] : -1;
                if ((uint)bone >= (uint)boneCount)
                    throw new InvalidDataException($"'{name}' has a weighted binding outside the actor skeleton.");
            }
        }
    }
}

public static partial class WftFragment
{
    internal static IReadOnlyList<Drawable> LoadWadComponents(byte[] file, Func<uint, string?> resolveDefaultName)
    {
        var (system, graphics) = Rsc5Resource.ReadSegments(file);
        GtaIvDrawableDictionary.RequireDrawableType(file);
        return new Reader(system, graphics).ReadWadComponents(resolveDefaultName);
    }

    sealed partial class Reader
    {
        internal IReadOnlyList<Drawable> ReadWadComponents(Func<uint, string?> resolveDefaultName)
        {
            var components = new List<Drawable>();
            foreach (var (hash, pointer) in GtaIvDrawableDictionary.ReadEntries(system.Span, graphics.Span))
                if (pointer != 0 && resolveDefaultName(hash) is { } name)
                    components.Add(ReadDrawable(pointer, name));
            return components.AsReadOnly();
        }
    }
}
