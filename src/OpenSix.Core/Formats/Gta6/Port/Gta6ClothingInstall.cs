using System.Globalization;
using System.Text.Json;
using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>An installed garment's colour, for menus: the kit to put on, what it is, and for whom.</summary>
public sealed record Gta6CatalogClothes(string Kit, string Label, string Kind, string Body);

/// <summary>The clothing packs' part of <see cref="Gta6AddonInstaller"/>: their kits in the shared library, and the catalog of them.</summary>
static class Gta6ClothingInstall
{
    /// <summary>The game's kit library with the garments in it: replacements first, then the new kits.</summary>
    public static byte[] Dress(byte[] library, IReadOnlyList<Gta6PackGarment> garments, List<string> log)
    {
        var pso = Gta6Pso.Load(library);
        var kits = Gta6ClothingKits.Read(pso);
        uint underwear = garments.Any(g => g.OverUnderwear) ? Gta6ClothingKits.HidesUnderwear(pso, kits) : 0;
        // Two packs replacing one garment: the one installed last shows.
        var replacements = garments.Where(g => g.Replaces != null).GroupBy(g => PartHash(g.Replaces!)).ToList();
        foreach (var same in replacements)
        {
            foreach (var hidden in same.SkipLast(1))
                log.Add($"{hidden.Part}: {same.Last().Part}, installed after it, replaces the same garment and shows instead.");
            var garment = same.Last();
            ulong model = PartHash(garment.Donor);
            uint kit = model != same.Key ? Gta6ClothingKits.DonorOf(kits, model)?.Kit ?? 0 : 0;
            (library, var changed) = Gta6ClothingKits.Replace(library, same.Key, [.. garment.Colours.Select(c => Look(garment, c, underwear))], kit);
            log.Add($"{garment.Part}: in place of {garment.Replaces} ({changed.Count} kits).");
        }
        var added = new List<(uint, uint, Gta6WearableLook)>();
        foreach (var garment in garments.Where(g => g.Replaces == null))
        {
            ulong donor = PartHash(garment.Donor);
            uint masks = garment.DonorMasks ? Gta6ClothingKits.MasksOf(kits, donor) : 0;
            var kit = Gta6ClothingKits.DonorOf(kits, donor)
                ?? throw new InvalidDataException($"No shared kit wears {garment.Donor}, so {garment.Part} can't be modelled on it.");
            added.AddRange(garment.Colours.Select(c => (Gta6ClothingPort.KitHash(c.Kit), kit.Kit, Look(garment, c, underwear) with { Masks = masks })));
        }
        if (added.Count > 0)
            log.Add($"{Gta6ClothingKits.LibraryPath}: {added.Count} kits added.");
        library = Gta6ClothingKits.Add(library, added);
        int started = Gta6Pso.Load(library).Blocks.Count - pso.Blocks.Count;
        if (started > 0)
            log.Add($"{Gta6ClothingKits.LibraryPath}: its tables were full, so {started} more started, as in the game's own files.");
        return library;
    }

    // (The in-game menu shows the labels as they stand in the file.)
    static readonly JsonSerializerOptions CatalogJson = new(Gta6PortOptions.Json) { Encoder = Gta6ObjectPort.CatalogJson.Encoder };

    /// <summary>Writes the list of installed clothes that can be put on, or takes it out when there are none.</summary>
    public static void SaveCatalog(string modsFolder, IReadOnlyList<Gta6PackGarment> garments)
    {
        string path = Path.Combine(modsFolder, Gta6ModsPaths.ClothingCatalog);
        var clothes = garments.Where(g => g.Replaces == null)
            .SelectMany(g => g.Colours.Select(c => new Gta6CatalogClothes(c.Kit, c.Label, g.Kind, g.Body))).ToList();
        if (clothes.Count == 0)
        {
            File.Delete(path);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(new { Clothes = clothes }, CatalogJson));
    }

    /// <summary>A part's hash from its name, or from <c>0x...</c> for one whose name isn't known.</summary>
    internal static ulong PartHash(string part) =>
        part.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? ulong.Parse(part.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) : Rpf9Names.Hash(part);

    static Gta6WearableLook Look(Gta6PackGarment garment, Gta6PackColour colour, uint underwear) => new(Rpf9Names.Hash(garment.Part), Rpf9Names.Hash(colour.Albedo),
        colour.Normal != null ? Rpf9Names.Hash(colour.Normal) : Gta6AddonParts.LegacyNormal, Gta6AddonParts.LegacyMaterial,
        garment.Under != null ? Rpf9Names.Hash(garment.Under) : 0, OverUnderwear: garment.OverUnderwear ? underwear : 0, CoversHead: garment.CoversHead);
}
