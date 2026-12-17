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
/// A vehicle's material table (see <see cref="Gta6VehicleMetadata.MaterialTable"/>), by material ID: the material, whether
/// the ID is the cabin's, and whether its material is a paint colour (which the spawn's colours set).
/// </summary>
public sealed record Gta6VehicleMaterialTable(uint[] Materials, bool[] Cabin, bool[] Paint);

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
    /// sierra25's cab, 2026-12-13). A config or preset lists them by name. The rims among them stay after all
    /// (<see cref="Gta6VehicleInfo.Copy"/> keeps them, as the port's chosen rim): GTA VI draws its own wheel, not the model's.
    /// </summary>
    public static HashSet<uint> WheelMods(string packsPath, Rpf9Keys keys) => SharedMods(packsPath, keys, cargoOnly: false);

    /// <summary>
    /// The common metadata's cargo alone (slot items of slot "cargo"): what an addon whose model doesn't bring its own
    /// wheels leaves out (the shared rims and the rest stay). biff's flatbed config names one (0xF9E88E66) as its load.
    /// </summary>
    public static HashSet<uint> CargoMods(string packsPath, Rpf9Keys keys) => SharedMods(packsPath, keys, cargoOnly: true);

    static HashSet<uint> SharedMods(string packsPath, Rpf9Keys keys, bool cargoOnly)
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
                if (cargoOnly && !visual)
                    continue;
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

    /// <summary>
    /// What the common metadata's mods are, for the installer's strip and its log (<see cref="CommonMods"/>): each slot
    /// item's slot and the model of its first part recipe, and the shared spawn generators that bring cargo.
    /// </summary>
    public sealed class Gta6CommonMods
    {
        /// <summary>Each common slot item (mod) by name: its slot.</summary>
        public required IReadOnlyDictionary<uint, uint> SlotOf { get; init; }
        /// <summary>Each common slot item with a part recipe: the model of its first (a 64-bit name hash).</summary>
        public required IReadOnlyDictionary<uint, ulong> ModelOf { get; init; }
        /// <summary>
        /// The common spawn generators (type <see cref="Gta6VehicleInfo.PresetType"/>) with a cargo slot, or including
        /// one that has (member 03AE1CB0, followed), by name: their slots.
        /// </summary>
        public required IReadOnlyDictionary<uint, IReadOnlyList<uint>> CargoGenerators { get; init; }

        public bool IsCargo(uint mod) => SlotOf.TryGetValue(mod, out uint slot) && slot == Gta6VehicleInfo.CargoSlot;
    }

    /// <summary>
    /// The common metadata's mods catalogued (see <see cref="Gta6CommonMods"/>). A vehicle's own spawn generators include
    /// common ones by name (03AE1CB0): biff's include 0x18DABBA6 (cargo: four loads, 0xF9E88E66 among them) and
    /// 0xC9AA6A2E (cargo and 0xAC89920D), and truck-bed generators such as 0xF42259E5 include cargo ones in turn: so
    /// flatbed3 still spawned with a load, a different one each time (bulk bags, crates), once its config's own load
    /// field was cleared (2026-12-16).
    /// </summary>
    public static Gta6CommonMods CommonMods(string packsPath, Rpf9Keys keys)
    {
        var (data, flags, _, _) = Extract(packsPath, keys, "common_vehicle");
        var pso = Gta6Pso.LoadResource(data, flags);
        IEnumerable<(int Block, int At, Gta6PsoStruct Info)> Items(uint type) => pso.Struct(type) is not { } info ? []
            : Enumerable.Range(1, pso.Blocks.Count).Where(b => pso.Blocks[b - 1].TypeHash == type)
                .SelectMany(b => Enumerable.Range(0, pso.Block(b).Length / info.Size).Select(i => (b, i * info.Size, info)));
        uint U32(int block, int at) => BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(block)[at..]);
        List<uint> Names(int block, int at, Gta6PsoMember member)
        {
            var header = pso.Block(block).Slice(at + member.Offset, 16);
            var (count, pointer) = member.Type == Gta6PsoType.AtArray ? (BinaryPrimitives.ReadUInt16LittleEndian(header[8..]), BinaryPrimitives.ReadUInt64LittleEndian(header))
                : member.Type == Gta6PsoType.AtArrayLarge ? (BinaryPrimitives.ReadUInt32LittleEndian(header[8..]), BinaryPrimitives.ReadUInt64LittleEndian(header))
                : (BinaryPrimitives.ReadUInt32LittleEndian(header), BinaryPrimitives.ReadUInt64LittleEndian(header[8..]));
            return count == 0 || pso.Resolve(pointer) is not { } list ? [] : [.. Enumerable.Range(0, (int)count).Select(e => U32(list.Block, list.Offset + e * 4))];
        }
        var models = new Dictionary<uint, ulong>();
        foreach (var (block, at, _) in Items(Gta6VehicleInfo.PartType))
            models.TryAdd(U32(block, at + 8), BinaryPrimitives.ReadUInt64LittleEndian(pso.Block(block)[(at + PartModelAt)..]));
        var slotOf = new Dictionary<uint, uint>();
        var modelOf = new Dictionary<uint, ulong>();
        foreach (var (block, at, info) in Items(Gta6VehicleInfo.SlotType))
        {
            uint name = U32(block, at + 8);
            slotOf.TryAdd(name, U32(block, at + info.Members.First(m => m.NameHash == GtaHash.Joaat("slot")).Offset));
            if (info.Members.FirstOrDefault(m => m.NameHash == GtaHash.Joaat("elements")) is { } elements
                && Names(block, at, elements).Select(e => models.GetValueOrDefault(e)).FirstOrDefault(m => m != 0) is var model and not 0)
                modelOf.TryAdd(name, model);
        }
        var generators = new Dictionary<uint, (List<uint> Slots, List<uint> Includes)>();
        foreach (var (block, at, info) in Items(Gta6VehicleInfo.PresetType))
        {
            var slots = new List<uint>();
            if (info.Members.FirstOrDefault(m => m.NameHash == GtaHash.Joaat("slots")) is { } slotsMember && Gta6Pso.Element(slotsMember) is { Type: Gta6PsoType.Struct } element
                && pso.Struct(element.Extra) is { } slotInfo && slotInfo.Members.FirstOrDefault(m => m.NameHash == GtaHash.Joaat("slot")) is { } slotMember)
            {
                var header = pso.Block(block).Slice(at + slotsMember.Offset, 16);
                var (count, pointer) = slotsMember.Type == Gta6PsoType.AtArray ? (BinaryPrimitives.ReadUInt16LittleEndian(header[8..]), BinaryPrimitives.ReadUInt64LittleEndian(header))
                    : slotsMember.Type == Gta6PsoType.AtArrayLarge ? (BinaryPrimitives.ReadUInt32LittleEndian(header[8..]), BinaryPrimitives.ReadUInt64LittleEndian(header))
                    : (BinaryPrimitives.ReadUInt32LittleEndian(header), BinaryPrimitives.ReadUInt64LittleEndian(header[8..]));
                if (count > 0 && pso.Resolve(pointer) is { } list)
                    for (int s = 0; s < count; s++)
                        slots.Add(U32(list.Block, list.Offset + s * slotInfo.Size + slotMember.Offset));
            }
            var includes = info.Members.FirstOrDefault(m => m.NameHash == IncludesMember) is { } includesMember ? Names(block, at, includesMember) : [];
            generators.TryAdd(U32(block, at + 8), (slots, includes));
        }
        // With cargo, or including (at any depth) one with cargo.
        var cargo = new Dictionary<uint, bool>();
        bool HasCargo(uint generator, HashSet<uint> path)
        {
            if (cargo.TryGetValue(generator, out bool known))
                return known;
            if (!generators.TryGetValue(generator, out var g) || !path.Add(generator))
                return false;
            bool result = g.Slots.Contains(Gta6VehicleInfo.CargoSlot) || g.Includes.Any(i => HasCargo(i, path));
            path.Remove(generator);
            return cargo[generator] = result;
        }
        return new Gta6CommonMods
        {
            SlotOf = slotOf,
            ModelOf = modelOf,
            CargoGenerators = generators.Keys.Where(g => HasCargo(g, [])).ToDictionary(g => g, g => (IReadOnlyList<uint>)generators[g].Slots),
        };
    }

    /// <summary>The spawn generators' member listing the generators they include (common ones by name).</summary>
    public const uint IncludesMember = 0x03AE1CB0;

    /// <summary>
    /// The common metadata's roof light bars: every slot item (mod) of common_vehicle with a part recipe hanging from a
    /// light bar socket (<see cref="Gta6VehicleSirens.Socket"/>, member 0x079BABA7): cmn_siren_roofbar1_01 to _05,
    /// _02_tinted_rb and the boat's. Each brings the bar's siren lights and flash patterns (its features) and raises the
    /// trigger under which the car's chassis fits its roof mount.
    /// </summary>
    public static HashSet<uint> LightBarMods(string packsPath, Rpf9Keys keys)
    {
        var (data, flags, _, _) = Extract(packsPath, keys, "common_vehicle");
        var pso = Gta6Pso.LoadResource(data, flags);
        var bars = new HashSet<uint>();
        uint socket = Gta6VehicleSirens.BoneHash(Gta6VehicleSirens.Socket);
        if (pso.Struct(Gta6VehicleInfo.PartType) is not { } partInfo
            || partInfo.Members.FirstOrDefault(m => m.NameHash == AttachMember) is not { } attach)
            return bars;
        foreach (int block in Enumerable.Range(1, pso.Blocks.Count).Where(b => pso.Blocks[b - 1].TypeHash == Gta6VehicleInfo.PartType))
        {
            var bytes = pso.Block(block);
            for (int at = 0; at + partInfo.Size <= bytes.Length; at += partInfo.Size)
                if (BinaryPrimitives.ReadUInt32LittleEndian(bytes[(at + attach.Offset)..]) == socket && BinaryPrimitives.ReadUInt64LittleEndian(bytes[(at + PartModelAt)..]) != 0)
                    bars.Add(BinaryPrimitives.ReadUInt32LittleEndian(bytes[(at + 8)..]));
        }
        var mods = new HashSet<uint>();
        var slotInfo = pso.Struct(Gta6VehicleInfo.SlotType);
        if (slotInfo == null)
            return mods;
        foreach (int block in Enumerable.Range(1, pso.Blocks.Count).Where(b => pso.Blocks[b - 1].TypeHash == Gta6VehicleInfo.SlotType))
        {
            var bytes = pso.Block(block);
            for (int at = 0; at + slotInfo.Size <= bytes.Length; at += slotInfo.Size)
            {
                uint count = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(at + ElementsAt)..]);
                if (count == 0 || pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(bytes[(at + ElementsAt + 8)..])) is not { } list)
                    continue;
                for (int e = 0; e < count; e++)
                    if (bars.Contains(BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(list.Block)[(list.Offset + e * 4)..])))
                    {
                        mods.Add(BinaryPrimitives.ReadUInt32LittleEndian(bytes[(at + 8)..]));
                        break;
                    }
            }
        }
        mods.Remove(0);
        return mods;
    }

    const uint AttachMember = 0x079BABA7;

    /// <summary>
    /// The donor's material table: what each material ID (vertex slot 24, 0-255) of its body draws. A vehicle's variation
    /// entry (<c>&lt;vehicle&gt;/f14244fd</c>, item type <see cref="VariationType"/>) lists a material per ID (member
    /// 0x2EFFF0AE's items, their 0x4F9F7603) and per ID a record whose member 0x7AB682E7 marks the cabin's IDs. Each material
    /// is a record of common_vehicle (type <see cref="MaterialType"/>) whose 0xADB52EC3 is 1 for a paint colour (the
    /// palette's "red", "black", "Silver"..., which the spawn's colours set) and 3 for a fixed material (leather 0x2DDF822E,
    /// plastic 0x5015ED7C, chrome 0x42725904...). Null when the donor has no such entry.
    /// </summary>
    public static Gta6VehicleMaterialTable? MaterialTable(string packsPath, Rpf9Keys keys, string donor)
    {
        donor = donor.ToLowerInvariant();
        uint[]? materials = null;
        bool[]? cabin = null;
        using (var packs = Rpf9Archive.Open(packsPath, keys, Rpf9Names.TryLoad(Rpf9Names.DefaultFile)))
        {
            var nestedEntry = packs.Entries.FirstOrDefault(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(NestedPath));
            if (nestedEntry == null)
                return null;
            using var archive = packs.OpenNested(nestedEntry);
            var info = archive.Entries.FirstOrDefault(e => e.NameHash == Rpf9Names.Hash($"{donor}/vehicleinfo") && e.IsResource);
            if (info == null)
                return null;
            var byJoaat = new Dictionary<uint, Rpf9Entry>();
            foreach (var entry in archive.Entries)
                if (archive.RowsOf(entry).TryGetValue(Rpf9Addition.JoaatColumn, out var row) && row.Length >= 4)
                    byJoaat.TryAdd(BinaryPrimitives.ReadUInt32LittleEndian(row), entry);
            foreach (uint joaat in DependenciesOf(archive.Extract(info), info.ResourceFlags!.Value, donor))
            {
                if (!byJoaat.TryGetValue(joaat, out var file) || !file.IsResource)
                    continue;
                var pso = Gta6Pso.LoadResource(archive.Extract(file), file.ResourceFlags!.Value);
                if (pso.Struct(VariationType) == null)
                    continue;
                var fields = Gta6PsoFields.Of(pso);
                uint Hash(Gta6PsoField f) => BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(f.Block)[f.At..]);
                var names = fields.Where(f => f.Member.NameHash == MaterialMember && f.Type is Gta6PsoType.StringHash or Gta6PsoType.NamespacedHash or Gta6PsoType.PartialStringHash)
                    .Take(256).Select(Hash).ToArray();
                var flags = fields.Where(f => f.Member.NameHash == CabinMember && f.Type == Gta6PsoType.Bool && f.Member.Owner.Hash != VariationType)
                    .Take(256).Select(f => pso.Block(f.Block)[f.At] != 0).ToArray();
                if (names.Length == 256)
                    (materials, cabin) = (names, flags.Length == 256 ? flags : new bool[256]);
                break;
            }
        }
        if (materials == null)
            return null;
        // Which materials are paint colours (common_vehicle's material records).
        var (data, flags2, _, _) = Extract(packsPath, keys, "common_vehicle");
        var common = Gta6Pso.LoadResource(data, flags2);
        var paints = new HashSet<uint>();
        if (common.Struct(MaterialType) is { } record && record.Members.FirstOrDefault(m => m.NameHash == MaterialKindMember) is { } kind)
            foreach (int block in Enumerable.Range(1, common.Blocks.Count).Where(b => common.Blocks[b - 1].TypeHash == MaterialType))
            {
                var bytes = common.Block(block);
                for (int at = 0; at + record.Size <= bytes.Length; at += record.Size)
                {
                    long value = kind.Type switch
                    {
                        Gta6PsoType.S8 => (sbyte)bytes[at + kind.Offset],
                        Gta6PsoType.U8 => bytes[at + kind.Offset],
                        Gta6PsoType.S16 or Gta6PsoType.U16 => BinaryPrimitives.ReadInt16LittleEndian(bytes[(at + kind.Offset)..]),
                        _ => BinaryPrimitives.ReadInt32LittleEndian(bytes[(at + kind.Offset)..]),
                    };
                    if (value == 1)
                        paints.Add(BinaryPrimitives.ReadUInt32LittleEndian(bytes[(at + 8)..]));
                }
            }
        return new Gta6VehicleMaterialTable(materials, cabin!, [.. materials.Select(paints.Contains)]);
    }

    public const uint VariationType = 0xF14244FD, MaterialType = 0xF1379639;
    const uint MaterialMember = 0x4F9F7603, CabinMember = 0x7AB682E7, MaterialKindMember = 0xADB52EC3;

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
