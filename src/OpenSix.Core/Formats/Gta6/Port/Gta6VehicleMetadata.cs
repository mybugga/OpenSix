using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>A metadata file a vehicle's model streams with, swapped for the addon's own copy (joaats of the entry names).</summary>
public sealed record Gta6VehicleDependency(uint Donor, uint Addon);

/// <summary>
/// A vehicle's material table (see <see cref="Gta6VehicleMetadata.MaterialTable"/>), by material ID: the material, whether
/// the ID is the cabin's, and whether its material is a paint colour (which the spawn's colours set).
/// </summary>
public sealed record Gta6VehicleMaterialTable(uint[] Materials, bool[] Cabin, bool[] Paint)
{
    /// <summary>The game's paint colours (see <see cref="Gta6VehicleColours"/>).</summary>
    public IReadOnlyList<Gta6VehiclePaint> Palette { get; init; } = [];
}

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
    /// Appends the addon's copies of its donor's dependency files to <paramref name="packs"/> (packs.rpf; one whose items name the
    /// donor exactly once, by its model hash) and gives their additions and the joaat swaps for its record. The material IDs
    /// in <paramref name="paints"/> get those paints in its material table (see <see cref="Gta6VehicleColours"/>).
    /// <paramref name="order"/> is <see cref="MaterialOrder"/>, needed with paints only.
    /// With <paramref name="ownNames"/> the copies' items (the liveries) get names of their own too, listed there for the
    /// addon's own vehicleinfo; an addon on its donor's vehicleinfo, which names the donor's, goes without.
    /// </summary>
    internal static (List<Rpf9Addition> Additions, List<Gta6VehicleDependency> Dependencies) Build(Gta6NestedArchives packs,
        string name, string donor, List<string> log, IReadOnlyDictionary<int, uint>? paints, IReadOnlyDictionary<uint, int>? order, Dictionary<uint, uint>? ownNames)
    {
        name = name.ToLowerInvariant();
        donor = donor.ToLowerInvariant();
        ulong donorHash = Rpf9Names.Hash(donor), addonHash = Rpf9Names.Hash(name);
        var copies = new List<(Rpf9Entry Template, string Entry, byte[] Data, uint DonorJoaat)>();
        var archive = packs.Open(NestedPath).Archive;
        var byJoaat = archive.EntriesByJoaat();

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
            int others = NameOtherVariations(copy, file.ResourceFlags!.Value, name);
            if (others > 0)
                log.Add($"{name}: {others} variation{(others == 1 ? "" : "s")} of {donor}'s objects in its copy given names of its own.");
            if (ownNames != null && NameItems(copy, file.ResourceFlags!.Value, name, ownNames) is > 0 and var items)
                log.Add($"{name}: {items} liver{(items == 1 ? "y" : "ies")} of {donor}'s in its copy given names of {(items == 1 ? "its" : "their")} own.");
            if (paints is { Count: > 0 } && SetPaints(copy, file.ResourceFlags!.Value, paints, order!) is > 0 and var tables)
                log.Add($"{name}: {paints.Count} plain colours in its material table{(tables == 1 ? "" : $"s ({tables})")}.");
            string entryName = $"{name}/{FeatureOf(data, file.ResourceFlags!.Value)}";
            copies.Add((file, entryName, copy, joaat));
        }
        var additions = new List<Rpf9Addition>();
        var dependencies = new List<Gta6VehicleDependency>();
        foreach (var (template, entryName, data, donorJoaat) in copies)
        {
            ulong? templateHash = template.NameHash;
            additions.Add(Gta6AddonParts.AddEntry(packs, NestedPath, a => a.Entries.FirstOrDefault(e => e.NameHash == templateHash),
                entryName, data, template.ResourceFlags!.Value, template.Flags & 0xFF, joaat: true));
            dependencies.Add(new Gta6VehicleDependency(donorJoaat, GtaHash.Joaat(entryName)));
            log.Add($"{name}: {entryName} added ({data.Length:N0} bytes), in place of {donor}'s {donorJoaat:X8}.");
        }
        return (additions, dependencies);
    }

    /// <summary>
    /// Gives a variation file's items that aren't the addon's names of their own; how many. A quarter of the stock files
    /// hold an object's variation after the vehicle's (lazer's its ejection seat's, prop_am_ac_ejectionseat_01a), which the
    /// game finds by the object's name: in an addon's copy it was a second one of that name, gone when the addon unloaded.
    /// </summary>
    internal static int NameOtherVariations(byte[] data, ulong flags, string name)
    {
        var pso = Gta6Pso.LoadResource(data, flags);
        if (pso.Struct(VariationType) is not { } type || type.Members.FirstOrDefault(m => m.NameHash == VariationNameMember) is not { } member)
            return 0;
        ulong own = Rpf9Names.Hash(name);
        int renamed = 0;
        foreach (var block in pso.Blocks.Where(b => b.TypeHash == VariationType))
            for (int at = block.Offset + member.Offset; at + 8 <= block.Offset + block.Length; at += type.Size)
            {
                ulong item = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(at));
                if (item == own || item == 0)
                    continue;
                BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(at), Rpf9Names.Hash($"{name}/{item:x16}"));
                renamed++;
            }
        return renamed;
    }

    /// <summary>
    /// Gives a variation file's items with a 32-bit name (its liveries, type 0xB07176AB) names of the addon's own, added to
    /// <paramref name="ownNames"/>; how many. As with the objects' variations, the game takes the first livery of a name out
    /// of its list when a file with one unloads: seadoo's, named as seashark's, left the list an entry to freed memory.
    /// </summary>
    internal static int NameItems(byte[] data, ulong flags, string name, Dictionary<uint, uint> ownNames)
    {
        var pso = Gta6Pso.LoadResource(data, flags);
        int items = Gta6VehicleInfo.AddOwnNames(ownNames, pso, name);
        foreach (var field in Gta6PsoFields.Of(pso).Where(f => f.Type is Gta6PsoType.StringHash or Gta6PsoType.NamespacedHash or Gta6PsoType.PartialStringHash))
        {
            var at = data.AsSpan(pso.Blocks[field.Block - 1].Offset + field.At);
            if (ownNames.TryGetValue(BinaryPrimitives.ReadUInt32LittleEndian(at), out uint own))
                BinaryPrimitives.WriteUInt32LittleEndian(at, own);
        }
        return items;
    }

    /// <summary>
    /// common_vehicle with addons' slots beside their donors' in its lists of slots (type 0x3148B4B0: a name and its mods),
    /// which name the paint and livery slots of the cars, not those of boats, aircraft or buses; null when they name none of
    /// <paramref name="slots"/> (each addon's, donor's name to own). An addon's slot under its donor's name was in them.
    /// </summary>
    public static (byte[] Data, ulong Flags, int Added)? ListSlots(byte[] common, ulong flags, IReadOnlyList<IReadOnlyDictionary<uint, uint>> slots)
    {
        var pso = Gta6Pso.LoadResource(common, flags);
        var mods = pso.Struct(SlotListType)?.Members.FirstOrDefault(m => m.NameHash == GtaHash.Joaat("mods"))
            ?? throw new InvalidDataException("common_vehicle has no lists of slots.");
        // Each longer list goes to the end of the block that holds it, with those of the other lists there.
        var longer = new List<(long Header, int Block, byte[] Names, uint Count)>();
        int added = 0;
        foreach (var (_, block, offset) in Gta6VehicleInfo.RootItems(pso).Where(i => i.Type == SlotListType))
        {
            long header = pso.Blocks[block - 1].Offset + offset + mods.Offset;
            var (count, pointer) = Gta6VehicleInfo.ArrayHeader(common, header, mods.Type);
            if (count == 0 || pso.Resolve(pointer) is not { } at)
                continue;
            var bytes = pso.Block(at.Block).Slice(at.Offset, checked((int)count * 4)).ToArray();
            var names = Enumerable.Range(0, (int)count).Select(i => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i * 4))).ToList();
            var own = slots.SelectMany(s => names.Where(s.ContainsKey).Select(n => s[n])).Distinct().Except(names).ToList();
            if (own.Count == 0)
                continue;
            longer.Add((header, at.Block, [.. bytes, .. own.SelectMany(BitConverter.GetBytes)], count + (uint)own.Count));
            added += own.Count;
        }
        if (added == 0)
            return null;
        var data = common;
        foreach (var lists in longer.GroupBy(l => l.Block))
        {
            (data, flags, int start) = Gta6Pso.AppendToResourceBlock(data, flags, lists.Key, lists.SelectMany(l => l.Names).ToArray(), 8);
            foreach (var (header, block, names, count) in lists)
            {
                // (The headers stay where they are unless their own block is the one that grew.)
                Gta6VehicleInfo.SetArray(data, Moved(header), mods.Type, count, block, start);
                start += names.Length;
            }
        }
        return (data, flags, added);

        long Moved(long header)
        {
            int block = Enumerable.Range(0, pso.Blocks.Count).First(b => header >= pso.Blocks[b].Offset && header < pso.Blocks[b].Offset + pso.Blocks[b].Length);
            return header - pso.Blocks[block].Offset + Gta6Pso.LoadResource(data, flags).Blocks[block].Offset;
        }
    }

    // The place of each material in common_vehicle's list, which a material table keeps beside the material's name.
    internal static Dictionary<uint, int> MaterialOrder(Rpf9Archive archive)
    {
        var (data, flags, _, _) = Extract(archive, "common_vehicle");
        var order = new Dictionary<uint, int>();
        foreach (var (name, _) in Materials(Gta6Pso.LoadResource(data, flags)))
            order.TryAdd(name, order.Count);
        return order;
    }

    // Each material record of common_vehicle, in its order: its name and its bytes.
    static IEnumerable<(uint Name, byte[] Record)> Materials(Gta6Pso common)
    {
        if (common.Struct(MaterialType) is not { } record)
            yield break;
        foreach (int block in Enumerable.Range(1, common.Blocks.Count).Where(b => common.Blocks[b - 1].TypeHash == MaterialType))
            for (int at = 0; at + record.Size <= common.Block(block).Length; at += record.Size)
                yield return (BinaryPrimitives.ReadUInt32LittleEndian(common.Block(block)[(at + 8)..]), common.Block(block).Slice(at, record.Size).ToArray());
    }

    /// <summary>
    /// Gives material IDs paints in every whole material table (256 IDs) of a variation file, by name and, where it
    /// lists them, by its place in common_vehicle's list; how many tables. Throws when a table's places aren't those of its names.
    /// </summary>
    internal static int SetPaints(byte[] data, ulong flags, IReadOnlyDictionary<int, uint> paints, IReadOnlyDictionary<uint, int> order)
    {
        var pso = Gta6Pso.LoadResource(data, flags);
        if (pso.Struct(VariationType) == null)
            return 0;
        var fields = Gta6PsoFields.Of(pso);
        int At(Gta6PsoField field) => pso.Blocks[field.Block - 1].Offset + field.At;
        uint Name(Gta6PsoField field) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(At(field)));
        bool IsName(Gta6PsoField field) => field.Member.NameHash == MaterialMember && field.Type is Gta6PsoType.StringHash or Gta6PsoType.NamespacedHash or Gta6PsoType.PartialStringHash;
        bool IsPlace(Gta6PsoField field) => field.Type is Gta6PsoType.S16 or Gta6PsoType.U16;
        int tables = 0;
        for (int i = 0; i < fields.Count;)
        {
            // A table's names, one an item, then its places in a row (or none: calder's and six more of the first 20 donors').
            if (!IsName(fields[i]))
            {
                i++;
                continue;
            }
            uint item = fields[i].Member.Owner.Hash;
            var names = new List<Gta6PsoField>();
            for (; i < fields.Count && fields[i].Member.Owner.Hash == item; i++)
                if (IsName(fields[i]))
                    names.Add(fields[i]);
            var places = new List<Gta6PsoField>();
            for (; i < fields.Count && IsPlace(fields[i]) && places.Count < names.Count; i++)
                places.Add(fields[i]);
            if (names.Count != 256)
                continue;
            if (places.Count is not (0 or 256) || places.Count > 0 && Enumerable.Range(0, 256).Any(id => order.TryGetValue(Name(names[id]), out int place) && place != BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(At(places[id])))))
                throw new InvalidDataException("A vehicle's material table doesn't list its materials' places as expected.");
            foreach (var (id, paint) in paints)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(At(names[id])), paint);
                if (places.Count > 0)
                    BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(At(places[id])), checked((short)order[paint]));
            }
            tables++;
        }
        return tables;
    }

    /// <summary>An entry of <c>vehicle_metadata.rpf</c>: a resource by its name (<c>contender/vehicleinfo</c>), or a plain file by its path.</summary>
    public static (byte[] Data, ulong Flags, uint Kind, ulong? NameHash) Extract(string packsPath, Rpf9Keys keys, string name, bool resource = true)
    {
        using var packs = Rpf9Archive.Open(packsPath, keys, Rpf9Names.Shared());
        var nestedEntry = packs.Entries.FirstOrDefault(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(NestedPath))
            ?? throw new InvalidDataException($"packs.rpf has no {NestedPath}.");
        using var archive = packs.OpenNested(nestedEntry);
        return Extract(archive, name, resource);
    }

    /// <summary>The same from <see cref="NestedPath"/> opened already (with paths when it is no resource).</summary>
    internal static (byte[] Data, ulong Flags, uint Kind, ulong? NameHash) Extract(Rpf9Archive archive, string name, bool resource = true)
    {
        var entry = (resource
            ? archive.Entries.FirstOrDefault(e => e.IsResource && e.NameHash == Rpf9Names.Hash(name))
            : archive.Find(name) is { IsResource: false } file ? file : null)
            ?? throw new InvalidDataException($"{NestedPath} has no {name}.");
        return (archive.Extract(entry), entry.ResourceFlags ?? 0, entry.Flags & 0xFF, entry.NameHash);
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
        /// The common spawn generators (type <see cref="Gta6VehicleInfo.PresetType"/>) with a slot of cargo or truck beds, or including
        /// one that has (member 03AE1CB0, followed), by name: their slots.
        /// </summary>
        public required IReadOnlyDictionary<uint, IReadOnlyList<uint>> LoadGenerators { get; init; }
        /// <summary>
        /// The groups of mods a vehicle's shop offers by name (type <see cref="Gta6VehicleInfo.GroupType"/>) whose every mod
        /// brings a part: the bones those hang from (joaat).
        /// </summary>
        public required IReadOnlyDictionary<uint, IReadOnlySet<uint>> GroupMounts { get; init; }
        /// <summary>The mods that bring a truck's bed or something hanging from one (<see cref="BedMounts"/>).</summary>
        public required IReadOnlySet<uint> BedParts { get; init; }
        /// <summary>
        /// The mods whose every model hangs from a bone, none of them a plate's (plates, their frames and mounts): mudflaps,
        /// aerials, search lights, tow straps, hood catches, seats, steering wheels... Rims, tyres and brakes hang from none.
        /// </summary>
        public required IReadOnlySet<uint> HangingParts { get; init; }
        /// <summary>Those of them that are front seats and steering wheels: the bones each hangs from (joaat). See <see cref="Gta6VehicleFurniture"/>.</summary>
        public required IReadOnlyDictionary<uint, IReadOnlySet<uint>> Furniture { get; init; }
        /// <summary>The common spawn generators by name: where each lies in <see cref="Source"/>, what its slots offer, which it includes and which it names elsewhere (see <see cref="Gta6VehicleGenerators"/>).</summary>
        internal IReadOnlyDictionary<uint, (int Block, int Offset, List<List<uint>> Options, List<uint> Includes, HashSet<uint> Named)> Generators { get; init; } = null!;
        internal Gta6Pso Source { get; init; } = null!;

        public bool IsCargo(uint mod) => SlotOf.TryGetValue(mod, out uint slot) && slot == Gta6VehicleInfo.CargoSlot;
    }

    /// <summary>
    /// The bones the game's shared truck beds hang from, and those of the beds that footboards, cranes, coolers and side
    /// guards hang from. The game's lorries are a cab and a chassis with one of these beds: flatbed3 on biff wore a tipper's
    /// or a tanker's over its own deck (2026-12-24).
    /// </summary>
    public static readonly IReadOnlySet<uint> BedMounts = new[]
    {
        "cmnb_truckbed_attach", "cmnb_truckbed_cabback_attach", "footboard_attach", "crane_attach", "vent1_attach",
        "refrigerator_attach_hi", "refrigerator_attach_mid", "refrigerator_attach_lo",
        "sideguard_attach_l", "sideguard_attach_l_da", "sideguard_attach_r", "sideguard_attach_r_da",
    }.Select(GtaHash.Joaat).ToHashSet();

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
        var mountOf = new Dictionary<uint, uint>();
        foreach (var (block, at, info) in Items(Gta6VehicleInfo.PartType))
        {
            models.TryAdd(U32(block, at + 8), BinaryPrimitives.ReadUInt64LittleEndian(pso.Block(block)[(at + PartModelAt)..]));
            if (info.Members.FirstOrDefault(m => m.NameHash == Gta6VehicleInfo.AttachMember) is { } attach)
                mountOf.TryAdd(U32(block, at + 8), U32(block, at + attach.Offset));
        }
        var partsOf = new Dictionary<uint, List<uint>>();
        var slotOf = new Dictionary<uint, uint>();
        var modelOf = new Dictionary<uint, ulong>();
        foreach (var (block, at, info) in Items(Gta6VehicleInfo.SlotType))
        {
            uint name = U32(block, at + 8);
            slotOf.TryAdd(name, U32(block, at + info.Members.First(m => m.NameHash == GtaHash.Joaat("slot")).Offset));
            if (info.Members.FirstOrDefault(m => m.NameHash == GtaHash.Joaat("elements")) is not { } elements)
                continue;
            partsOf.TryAdd(name, Names(block, at, elements));
            if (Names(block, at, elements).Select(e => models.GetValueOrDefault(e)).FirstOrDefault(m => m != 0) is var model and not 0)
                modelOf.TryAdd(name, model);
        }
        var groupMounts = new Dictionary<uint, IReadOnlySet<uint>>();
        foreach (var (block, at, info) in Items(Gta6VehicleInfo.GroupType))
        {
            if (info.Members.FirstOrDefault(m => m.NameHash == GtaHash.Joaat("mods")) is not { } modsMember)
                continue;
            var mounts = Names(block, at, modsMember).Select(mod => partsOf.GetValueOrDefault(mod, []).Select(part => mountOf.GetValueOrDefault(part)).ToList()).ToList();
            if (mounts.Count > 0 && mounts.All(of => of.Count > 0 && !of.Contains(0)))
                groupMounts.TryAdd(U32(block, at + 8), mounts.SelectMany(of => of).ToHashSet());
        }
        var generators = new Dictionary<uint, (List<uint> Slots, List<uint> Includes)>();
        var catalogue = new Dictionary<uint, (int, int, List<List<uint>>, List<uint>, HashSet<uint>)>();
        foreach (var (block, at, info) in Items(Gta6VehicleInfo.PresetType))
        {
            var slots = new List<uint>();
            var offered = new List<List<uint>>();
            var named = new HashSet<uint>();
            if (info.Members.FirstOrDefault(m => m.NameHash == BaseMember) is { } baseMember)
                named.Add(U32(block, at + baseMember.Offset));
            if (info.Members.FirstOrDefault(m => m.NameHash == GtaHash.Joaat("slots")) is { } slotsMember && Gta6Pso.Element(slotsMember) is { Type: Gta6PsoType.Struct } element
                && pso.Struct(element.Extra) is { } slotInfo && slotInfo.Members.FirstOrDefault(m => m.NameHash == GtaHash.Joaat("slot")) is { } slotMember)
            {
                var header = pso.Block(block).Slice(at + slotsMember.Offset, 16);
                var (count, pointer) = slotsMember.Type == Gta6PsoType.AtArray ? (BinaryPrimitives.ReadUInt16LittleEndian(header[8..]), BinaryPrimitives.ReadUInt64LittleEndian(header))
                    : slotsMember.Type == Gta6PsoType.AtArrayLarge ? (BinaryPrimitives.ReadUInt32LittleEndian(header[8..]), BinaryPrimitives.ReadUInt64LittleEndian(header))
                    : (BinaryPrimitives.ReadUInt32LittleEndian(header), BinaryPrimitives.ReadUInt64LittleEndian(header[8..]));
                if (count > 0 && pso.Resolve(pointer) is { } list)
                {
                    var options = slotInfo.Members.First(m => m.NameHash == GtaHash.Joaat("options"));
                    var optionInfo = pso.Struct(Gta6Pso.Element(options).Extra)!;
                    var chosen = slotInfo.Members.FirstOrDefault(m => m.NameHash == ChosenMember);
                    int modAt = optionInfo.Members.First(m => m.NameHash == GtaHash.Joaat("mod")).Offset;
                    for (int s = 0; s < count; s++)
                    {
                        int slotAt = list.Offset + s * slotInfo.Size;
                        slots.Add(U32(list.Block, slotAt + slotMember.Offset));
                        var (optionCount, optionPointer) = Gta6VehicleInfo.ArrayHeader(pso.Block(list.Block).Slice(slotAt + options.Offset, 16).ToArray(), 0, options.Type);
                        offered.Add(optionCount == 0 || pso.Resolve(optionPointer) is not { } first ? []
                            : [.. Enumerable.Range(0, (int)optionCount).Select(o => U32(first.Block, first.Offset + o * optionInfo.Size + modAt))]);
                        if (chosen == null)
                            continue;
                        var (lists, listsPointer) = Gta6VehicleInfo.ArrayHeader(pso.Block(list.Block).Slice(slotAt + chosen.Offset, 16).ToArray(), 0, chosen.Type);
                        if (lists > 0 && pso.Resolve(listsPointer) is { } listsAt)
                            for (int l = 0; l < lists; l++)
                                named.UnionWith(Names(listsAt.Block, listsAt.Offset + l * 16 - Gta6Pso.Element(chosen).Offset, Gta6Pso.Element(chosen)));
                    }
                }
            }
            var includes = info.Members.FirstOrDefault(m => m.NameHash == IncludesMember) is { } includesMember ? Names(block, at, includesMember) : [];
            generators.TryAdd(U32(block, at + 8), (slots, includes));
            catalogue.TryAdd(U32(block, at + 8), (block, at, offered, includes, [.. named.Where(n => n != 0)]));
        }
        var bedParts = partsOf.Where(mod => mod.Value.Any(part => models.GetValueOrDefault(part) != 0 && BedMounts.Contains(mountOf.GetValueOrDefault(part)))).Select(mod => mod.Key).ToHashSet();
        // What each mod's models hang from (0: from no bone, as a wheel's).
        var hangsFrom = partsOf.ToDictionary(mod => mod.Key, mod => mod.Value.Where(part => models.GetValueOrDefault(part) != 0).Select(part => mountOf.GetValueOrDefault(part)).ToHashSet());
        var plateMounts = hangsFrom.Where(mod => slotOf[mod.Key] == PlateSlot).SelectMany(mod => mod.Value).Append(0u).ToHashSet();
        var hangingParts = hangsFrom.Where(mod => mod.Key != 0 && mod.Value.Count > 0 && !mod.Value.Overlaps(plateMounts)).Select(mod => mod.Key).ToHashSet();
        var loadSlots = bedParts.Select(mod => slotOf[mod]).Append(Gta6VehicleInfo.CargoSlot).ToHashSet();
        // With cargo or a bed, or including (at any depth) one with it.
        var loads = new Dictionary<uint, bool>();
        bool HasLoad(uint generator, HashSet<uint> path)
        {
            if (loads.TryGetValue(generator, out bool known))
                return known;
            if (!generators.TryGetValue(generator, out var g) || !path.Add(generator))
                return false;
            bool result = g.Slots.Any(loadSlots.Contains) || g.Includes.Any(i => HasLoad(i, path));
            path.Remove(generator);
            return loads[generator] = result;
        }
        return new Gta6CommonMods
        {
            SlotOf = slotOf,
            ModelOf = modelOf,
            GroupMounts = groupMounts,
            BedParts = bedParts,
            HangingParts = hangingParts,
            Furniture = hangingParts.Where(mod => FurnitureSlots.Contains(slotOf[mod])).ToDictionary(mod => mod, mod => (IReadOnlySet<uint>)hangsFrom[mod]),
            Generators = catalogue,
            Source = pso,
            LoadGenerators = generators.Keys.Where(g => HasLoad(g, [])).ToDictionary(g => g, g => (IReadOnlyList<uint>)generators[g].Slots),
        };
    }

    // "License Plate Front / Rear": the plates themselves.
    const uint PlateSlot = 0xA239AC32;
    // "Steering", "Seat Left Front" and "Seat Right Front".
    static readonly uint[] FurnitureSlots = [0x74D5E091, 0x5BF3AA11, 0xB05E2751];

    // A slot's lists of the generators that follow from what was chosen for it, and the one a generator builds on.
    internal const uint ChosenMember = 0x47B64A77, BaseMember = 0x7E8839F4;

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
        using (var packs = Rpf9Archive.Open(packsPath, keys, Rpf9Names.Shared()))
        {
            var nestedEntry = packs.Entries.FirstOrDefault(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(NestedPath));
            if (nestedEntry == null)
                return null;
            using var archive = packs.OpenNested(nestedEntry);
            var info = archive.Entries.FirstOrDefault(e => e.NameHash == Rpf9Names.Hash($"{donor}/vehicleinfo") && e.IsResource);
            if (info == null)
                return null;
            var byJoaat = archive.EntriesByJoaat();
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
        var palette = new List<Gta6VehiclePaint>();
        if (common.Struct(MaterialType) is { } record && record.Members.FirstOrDefault(m => m.NameHash == MaterialKindMember) is { } kind)
        {
            var colour = record.Members.FirstOrDefault(m => m.NameHash == GtaHash.Joaat("colour"));
            var finish = record.Members.FirstOrDefault(m => m.NameHash == FinishMember);
            foreach (var (name, bytes) in Materials(common))
            {
                if (Number(bytes, kind) != 1)
                    continue;
                paints.Add(name);
                // (Blue in the lowest byte's place holds red: "red" reads 00009E, "blue" 692D11.)
                if (colour != null && BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(colour.Offset)) is var value && (value & 0xFFFFFF) != 0)
                    palette.Add(new(name, new Vector3(value & 0xFF, value >> 8 & 0xFF, value >> 16 & 0xFF) / 255, finish == null || Number(bytes, finish) == UsualFinish));
            }
        }
        return new Gta6VehicleMaterialTable(materials, cabin!, [.. materials.Select(paints.Contains)]) { Palette = palette };
    }

    static long Number(byte[] record, Gta6PsoMember member) => member.Type switch
    {
        Gta6PsoType.S8 => (sbyte)record[member.Offset],
        Gta6PsoType.U8 => record[member.Offset],
        Gta6PsoType.S16 or Gta6PsoType.U16 => BinaryPrimitives.ReadInt16LittleEndian(record.AsSpan(member.Offset)),
        _ => BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(member.Offset)),
    };

    // A paint's finish, and the one 562 of the 1,310 paints have.
    const uint FinishMember = 0xC8313558;
    const long UsualFinish = 232;

    public const uint VariationType = 0xF14244FD, MaterialType = 0xF1379639;
    const uint MaterialMember = 0x4F9F7603, CabinMember = 0x7AB682E7, VariationNameMember = 0xE6E17F14, MaterialKindMember = 0xADB52EC3;

    const uint SlotDefinitionType = 0x000639E9, SlotListType = 0x3148B4B0;
    const int PartModelAt = 0x20, ElementsAt = 0x20;

    static readonly uint DataMember = GtaHash.JoaatCaseSensitive("Data"), ModelNameMember = GtaHash.JoaatCaseSensitive("modelName"),
        HandlingInfoType = GtaHash.JoaatCaseSensitive("CAIHandlingInfo");

    // The items the root lists. (Members and types by their hashes: only the app has a list of the names.)
    static IEnumerable<Gta6PsoNode> RootItems(Gta6Pso pso) => Gta6PsoNode.Root(pso).Field(DataMember).Items();

    // The metadata files the donor's model-info record lists.
    internal static List<uint> DependenciesOf(byte[] vehicleInfo, ulong flags, string donor)
    {
        var record = RootItems(Gta6Pso.LoadResource(vehicleInfo, flags)).FirstOrDefault(item => item.Structure?.Hash == ModelInfoType
            && string.Equals(item.Field(ModelNameMember).Text, donor, StringComparison.OrdinalIgnoreCase));
        if (!record.Exists)
            throw new InvalidDataException($"{donor}/vehicleinfo has no model-info record for {donor}.");
        return [.. record.Field(DependenciesMember).Items().Select(item => item.UInt32)];
    }

    // The first root item's type, as the copy's entry name (e.g. "f14244fd" for the variation file). It never depends on
    // which names are known: installs already out there have these.
    internal static string FeatureOf(byte[] data, ulong flags) =>
        RootItems(Gta6Pso.LoadResource(data, flags)).FirstOrDefault().Structure?.Hash switch
        {
            null => "metadata",
            uint type when type == HandlingInfoType => "caihandlinginfo",
            uint type => $"{type:x8}",
        };

    static List<int> Occurrences(byte[] data, ulong value)
    {
        var found = new List<int>();
        for (int at = 0; at + 8 <= data.Length; at += 8)
            if (BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(at)) == value)
                found.Add(at);
        return found;
    }
}
