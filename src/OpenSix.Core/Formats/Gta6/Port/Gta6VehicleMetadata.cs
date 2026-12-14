using System.Buffers.Binary;
using System.Globalization;
using System.Xml.Linq;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Meta;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>A metadata file a vehicle's model streams with, swapped for the addon's own copy (joaats of the entry names).</summary>
public sealed record Gta6VehicleDependency(uint Donor, uint Addon);

/// <summary>
/// An addon vehicle's own per-vehicle metadata in packs.rpf's <c>vehicle_metadata.rpf</c>. A vehicle's model-info record
/// (type <see cref="ModelInfoType"/>, in its <c>&lt;vehicle&gt;/vehicleinfo</c>) lists the metadata files its model streams
/// with (<see cref="DependenciesMember"/>: joaats of their entry names); when one has loaded, each of its items is matched
/// to its model by name, and the variation item (colours, light settings, material flags) becomes the model info's
/// loaded data (+0x140), without which the game draws the body's collision as a placeholder. An addon made from its donor's
/// record streams the donor's files, whose items name the donor, so its model never gets that data: it gets copies named
/// after itself, and the larp plugin puts their joaats in its record (opensix-vehicles.txt).
/// </summary>
public static class Gta6VehicleMetadata
{
    public const string NestedPath = "packs/base/data/vehicles/vehicle_metadata";
    public const uint ModelInfoType = 0xE59AA857, DependenciesMember = 0x42A27F04;

    /// <summary>
    /// Appends the addon's copies of its donor's dependency files to <paramref name="packsPath"/> (one whose items name the
    /// donor exactly once, by its model hash) and gives their additions and the joaat swaps for its record.
    /// </summary>
    public static (List<Rpf9Addition> Additions, List<Gta6VehicleDependency> Dependencies) Build(string packsPath, Rpf9Keys keys,
        string name, string donor, List<string> log)
    {
        name = name.ToLowerInvariant();
        donor = donor.ToLowerInvariant();
        ulong donorHash = Rpf9Names.Hash(donor), addonHash = Rpf9Names.Hash(name);
        var copies = new List<(Rpf9Entry Template, string Entry, byte[] Data, uint DonorJoaat)>();
        using (var packs = Rpf9Archive.Open(packsPath, keys, Rpf9Names.TryLoad(Rpf9Names.DefaultFile)))
        {
            var nestedEntry = packs.Entries.FirstOrDefault(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(NestedPath))
                ?? throw new InvalidDataException($"packs.rpf has no {NestedPath}.");
            using var archive = packs.OpenNested(nestedEntry);
            var byJoaat = new Dictionary<uint, Rpf9Entry>();
            foreach (var entry in archive.Entries)
                if (archive.RowsOf(entry).TryGetValue(Rpf9Addition.JoaatColumn, out var row) && row.Length >= 4)
                    byJoaat.TryAdd(BinaryPrimitives.ReadUInt32LittleEndian(row), entry);

            var info = archive.Entries.FirstOrDefault(e => e.NameHash == Rpf9Names.Hash($"{donor}/vehicleinfo") && e.IsResource)
                ?? throw new InvalidDataException($"{donor} has no {donor}/vehicleinfo.");
            foreach (uint joaat in DependenciesOf(archive.Extract(info), info.ResourceFlags!.Value, donor))
            {
                if (!byJoaat.TryGetValue(joaat, out var file) || !file.IsResource)
                {
                    log.Add($"{donor}'s metadata file {joaat:X8} isn't in vehicle_metadata; the addon streams it as it is.");
                    continue;
                }
                var data = archive.Extract(file);
                var at = Occurrences(data, donorHash);
                if (at.Count != 1)
                {
                    log.Add($"{donor}'s metadata file {joaat:X8} names {donor} {at.Count} times; the addon shares it.");
                    continue;
                }
                var copy = (byte[])data.Clone();
                BinaryPrimitives.WriteUInt64LittleEndian(copy.AsSpan(at[0]), addonHash);
                string entryName = $"{name}/{FeatureOf(data, file.ResourceFlags!.Value)}";
                copies.Add((file, entryName, copy, joaat));
            }
        }
        var additions = new List<Rpf9Addition>();
        var dependencies = new List<Gta6VehicleDependency>();
        foreach (var (template, entryName, data, donorJoaat) in copies)
        {
            ulong? templateHash = template.NameHash;
            additions.Add(Gta6AddonParts.AddEntry(packsPath, keys, NestedPath, a => a.Entries.FirstOrDefault(e => e.NameHash == templateHash),
                entryName, data, template.ResourceFlags!.Value, template.Flags & 0xFF, joaat: true));
            dependencies.Add(new Gta6VehicleDependency(donorJoaat, GtaHash.Joaat(entryName)));
            log.Add($"{name}: {entryName} added ({data.Length:N0} bytes), in place of {donor}'s {donorJoaat:X8}.");
        }
        return (additions, dependencies);
    }

    /// <summary>An entry of <c>vehicle_metadata.rpf</c>: a resource by its name (<c>contender/vehicleinfo</c>), or a plain file by its path.</summary>
    public static (byte[] Data, ulong Flags, uint Kind, ulong? NameHash) Extract(string packsPath, Rpf9Keys keys, string name, bool resource = true)
    {
        using var packs = Rpf9Archive.Open(packsPath, keys, Rpf9Names.TryLoad(Rpf9Names.DefaultFile));
        var nestedEntry = packs.Entries.FirstOrDefault(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(NestedPath))
            ?? throw new InvalidDataException($"packs.rpf has no {NestedPath}.");
        using var archive = packs.OpenNested(nestedEntry);
        var entry = (resource
            ? archive.Entries.FirstOrDefault(e => e.IsResource && e.NameHash == Rpf9Names.Hash(name))
            : archive.Entries.FirstOrDefault(e => !e.IsResource && string.Equals(e.Path, name, StringComparison.OrdinalIgnoreCase)))
            ?? throw new InvalidDataException($"{NestedPath} has no {name}.");
        return (archive.Extract(entry), entry.ResourceFlags ?? 0, entry.Flags & 0xFF, entry.NameHash);
    }

    /// <summary>
    /// Every 32-bit name the merged common metadata (<c>common_vehicle</c>) refers to: per-vehicle items under these names
    /// (shared slot definitions) are what the common data uses, so a copied vehicleinfo keeps them.
    /// </summary>
    public static HashSet<uint> SharedNames(string packsPath, Rpf9Keys keys)
    {
        var (data, flags, _, _) = Extract(packsPath, keys, "common_vehicle");
        var pso = Gta6Pso.LoadResource(data, flags);
        var names = new HashSet<uint>();
        foreach (var field in Gta6PsoFields.Of(pso))
            if (field.Type is Gta6PsoType.StringHash or Gta6PsoType.NamespacedHash or Gta6PsoType.PartialStringHash)
                names.Add(BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(field.Block).Slice(field.At, 4)));
        names.Remove(0);
        return names;
    }

    /// <summary>
    /// The common metadata's mods an addon with a body of its own leaves out: every slot item whose part recipes have a
    /// model, except tyres (slot definitions of type <see cref="SlotDefinitionType"/> whose text names tyres), and the
    /// cargo (random loads placed at the donor's own load points, which lie inside the model's cab: a bin bag sat in
    /// sierra25's cab, 2026-12-13). A config or preset lists them by name.
    /// </summary>
    public static HashSet<uint> WheelMods(string packsPath, Rpf9Keys keys)
    {
        var (data, flags, _, _) = Extract(packsPath, keys, "common_vehicle");
        var pso = Gta6Pso.LoadResource(data, flags);
        var slotInfo = pso.Struct(Gta6VehicleInfo.SlotType) ?? throw new InvalidDataException("common_vehicle has no slot items.");
        var definition = pso.Struct(SlotDefinitionType) ?? throw new InvalidDataException("common_vehicle has no slot definitions.");
        int slotAt = slotInfo.Members.First(m => m.NameHash == GtaHash.Joaat("slot")).Offset;
        int textAt = definition.Members.First(m => m.NameHash == GtaHash.Joaat("string")).Offset;
        int groupAt = definition.Members.First(m => m.NameHash == GtaHash.Joaat("group")).Offset;
        var definitions = new List<(uint Name, string Text, uint Group)>();
        foreach (int block in Enumerable.Range(1, pso.Blocks.Count).Where(b => pso.Blocks[b - 1].TypeHash == SlotDefinitionType))
        {
            var bytes = pso.Block(block);
            for (int at = 0; at + definition.Size <= bytes.Length; at += definition.Size)
                definitions.Add((BinaryPrimitives.ReadUInt32LittleEndian(bytes[(at + 8)..]), pso.AtString(bytes.Slice(at + textAt, 16)),
                    BinaryPrimitives.ReadUInt32LittleEndian(bytes[(at + groupAt)..])));
        }
        uint[] wheelSlots = [GtaHash.Joaat("rims"), GtaHash.Joaat("tyres")];
        var groups = definitions.Where(d => wheelSlots.Contains(d.Name)).Select(d => d.Group).ToHashSet();
        // Cargo too: random loads (bin bags, crates) placed at the donor's own load points, which lie inside the model's cab.
        // Every shared part with a model (rims, calipers, brake discs, hood catches, plates, bumper accessories, aerials,
        // snorkels, roof and truck-bed lights...: fitted at the donor's attach points, they cut into the model's body and
        // flickered where the surfaces crossed, sierra25's grille, rear bumper and bed, 2026-12-13), and the cargo. The tyre
        // slots stay (slot text naming tyres): GTA VI builds the tyre around the rim from them, and it steers, turns and
        // deforms with the wheel.
        var keep = definitions.Where(d => d.Text.Contains("tyre", StringComparison.OrdinalIgnoreCase)).Select(d => d.Name).Append(GtaHash.Joaat("tyres")).ToHashSet();
        var withModel = new HashSet<uint>();
        if (pso.Struct(Gta6VehicleInfo.PartType) is { } partInfo)
            foreach (int block in Enumerable.Range(1, pso.Blocks.Count).Where(b => pso.Blocks[b - 1].TypeHash == Gta6VehicleInfo.PartType))
            {
                var bytes = pso.Block(block);
                for (int at = 0; at + partInfo.Size <= bytes.Length; at += partInfo.Size)
                    if (BinaryPrimitives.ReadUInt64LittleEndian(bytes[(at + PartModelAt)..]) != 0)
                        withModel.Add(BinaryPrimitives.ReadUInt32LittleEndian(bytes[(at + 8)..]));
            }
        uint cargo = GtaHash.Joaat("cargo");
        var mods = new HashSet<uint>();
        foreach (int block in Enumerable.Range(1, pso.Blocks.Count).Where(b => pso.Blocks[b - 1].TypeHash == Gta6VehicleInfo.SlotType))
        {
            var bytes = pso.Block(block);
            for (int at = 0; at + slotInfo.Size <= bytes.Length; at += slotInfo.Size)
            {
                uint slot = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(at + slotAt)..]);
                if (keep.Contains(slot))
                    continue;
                bool visual = slot == cargo;
                uint count = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(at + ElementsAt)..]);
                if (!visual && count > 0 && pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(bytes[(at + ElementsAt + 8)..])) is { } list)
                    for (int e = 0; e < count && !visual; e++)
                        visual = withModel.Contains(BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(list.Block)[(list.Offset + e * 4)..]));
                if (visual)
                    mods.Add(BinaryPrimitives.ReadUInt32LittleEndian(bytes[(at + 8)..]));
            }
        }
        mods.Remove(0);
        return mods;
    }

    const uint SlotDefinitionType = 0x000639E9;
    const int PartModelAt = 0x20, ElementsAt = 0x20;

    // The metadata files the donor's model-info record lists.
    static List<uint> DependenciesOf(byte[] vehicleInfo, ulong flags, string donor)
    {
        var pso = Gta6Pso.LoadResource(vehicleInfo, flags);
        var names = new Gta6PsoNames(MetaNames.LoadDefault(), Rpf9Names.TryLoad(Rpf9Names.DefaultFile)?.Paths);
        var xml = XDocument.Parse(System.Text.Encoding.UTF8.GetString(Gta6PsoXml.Write(pso, names).Xml).TrimStart('﻿'));
        string type = $"UNK_TYPE_0x{ModelInfoType:X8}", member = $"UNK_MEMBER_0x{DependenciesMember:X8}";
        var record = xml.Descendants("Item").FirstOrDefault(i => (string?)i.Attribute("type") == type
            && string.Equals((string?)i.Element("modelName"), donor, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException($"{donor}/vehicleinfo has no model-info record for {donor}.");
        return [.. (record.Element(member)?.Elements("Item") ?? []).Select(item => uint.Parse(item.Value.Trim().Replace("0x", ""), NumberStyles.HexNumber))];
    }

    // The first root item's type, as the copy's entry name (e.g. "f14244fd" for the variation file).
    static string FeatureOf(byte[] data, ulong flags)
    {
        var pso = Gta6Pso.LoadResource(data, flags);
        var names = new Gta6PsoNames(MetaNames.LoadDefault(), null);
        var xml = XDocument.Parse(System.Text.Encoding.UTF8.GetString(Gta6PsoXml.Write(pso, names).Xml).TrimStart('﻿'));
        string? type = xml.Root?.Element("Data")?.Elements("Item").FirstOrDefault()?.Attribute("type")?.Value;
        return type == null ? "metadata" : type.Replace("UNK_TYPE_0x", "").ToLowerInvariant();
    }

    static List<int> Occurrences(byte[] data, ulong value)
    {
        var found = new List<int>();
        for (int at = 0; at + 8 <= data.Length; at += 8)
            if (BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(at)) == value)
                found.Add(at);
        return found;
    }
}
