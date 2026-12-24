using System.Buffers.Binary;
using System.Text;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Meta;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// An addon vehicle's own <c>vehicleinfo</c>: what the game builds a vehicle from (its model-info record, presets,
/// configs, slots and part recipes, the chassis among them), as a copy of its donor's <c>&lt;donor&gt;/vehicleinfo</c>.
/// The game reads every vehicle's from the merged files the vehicle metadata manifest lists (<see cref="MergedList"/>:
/// <c>common_vehicle</c>, <c>lights_and_vehicleinfo</c>), so the copy is an entry of its own named in that list, and the
/// game makes the addon from it as it makes its own vehicles: no model info, presets or specs copied at run time.
/// </summary>
/// <remarks>
/// The copy is renamed in place, field by field (<see cref="Gta6PsoFields"/>): every item's name (32-bit) gets a value of
/// the addon's, and every field holding one is changed with it, so the copy's presets, configs and slots point at its own
/// items; 64-bit model hashes of the donor become the addon's (the chassis part's model, the presets' and configs' model);
/// namespace-1 keys (the model's chassis default) get values of the addon's; the model-info record's name becomes the
/// addon's and its metadata files the addon's own (<see cref="Gta6VehicleMetadata"/>). Part models other than the donor's
/// (bumpers, racks...) stay the donor's. The donor's name, as a string (the model-info record's name, member 0B939623), is
/// overwritten where it is when the addon's fits; a longer one goes at the end of its block, which moves to the end of the
/// resource (<see cref="Gta6Pso.AppendToResourceBlock"/>), and the copy then has page flags of its own.
/// </remarks>
public static class Gta6VehicleInfo
{
    /// <summary>The manifest member listing the merged metadata files (an array of atStrings) and its root offset.</summary>
    public const uint MergedList = 0xBDA5F9F5;
    public const string ManifestPath = "033f4000.psin";
    const int MergedListAt = 0x80, NameAt = 0x08;

    /// <summary>The addon's own entry name in <c>vehicle_metadata.rpf</c> (a root entry, as the merged files are; under 16 characters).</summary>
    public static string EntryName(string name) => $"o6v_{(uint)Rpf9Names.Hash(name.ToLowerInvariant()):x8}";

    /// <param name="ownNames">
    /// The items renamed in the addon's copies of its other files (<see cref="Gta6VehicleMetadata.Build"/>), whose references
    /// follow; this file's are added (donor's name to own).
    /// </param>
    /// <param name="bareMounts">
    /// Of the bones it is asked about, those at which the addon's body has no seat or steering wheel of its own: the donor's
    /// shared ones stay there. Asked only for a donor that has such parts.
    /// </param>
    /// <returns>The copy and its page flags (the donor's, unless the addon's name is longer than the donor's: see the remarks).</returns>
    public static (byte[] Data, ulong Flags) Copy(byte[] donorInfo, ulong flags, string donor, string name, IReadOnlyDictionary<uint, uint> files,
        Dictionary<uint, uint>? ownNames = null, List<string>? log = null, IReadOnlySet<uint>? removeMods = null,
        uint? nameLabel = null, uint? makeLabel = null, Gta6SirenFit? sirens = null, Gta6VehicleMetadata.Gta6CommonMods? common = null,
        uint? rim = null, uint? handling = null, Gta6SeatMove? seat = null, IReadOnlySet<uint>? lostGroups = null,
        Func<IReadOnlySet<uint>, IReadOnlySet<uint>>? bareMounts = null)
    {
        donor = donor.ToLowerInvariant();
        name = name.ToLowerInvariant();
        var data = (byte[])donorInfo.Clone();
        var pso = Gta6Pso.LoadResource(donorInfo, flags);
        var fields = Gta6PsoFields.Of(pso);
        long At(Gta6PsoField f) => pso.Blocks[f.Block - 1].Offset + f.At;

        // Every item gets a name of its own, also one the common metadata mentions. The game keeps the items of all loaded files
        // in one list a type, adds one without looking for its name and takes out the first of that name, so an addon's item
        // under its donor's name takes the donor's out, or leaves an entry to freed memory when it unloads (+0xD89EFC, 2026-12-23).
        // Before that crash, names the common data mentions were kept, and each cost something: with contender's spec
        // F7A3BE22 sierra25 read "CONTENDER" on the HUD, with its bed's slot CBC45BE8 it opened contender's tailgate
        // (2026-12-15), and with biff's body slot 652CE12D flatbed3 and biff were drawn with one body (2026-12-23).
        var names = ownNames ?? [];
        int items = AddOwnNames(names, pso, name);

        ulong donorHash = Rpf9Names.Hash(donor), addonHash = Rpf9Names.Hash(name);
        int renamed = 0, models = 0, keys = 0, swapped = 0, strings = 0;
        var longer = new List<(long At, int Block)>();
        foreach (var field in fields)
        {
            long at = At(field);
            switch (field.Type)
            {
                case Gta6PsoType.StringHash:
                case Gta6PsoType.NamespacedHash:
                case Gta6PsoType.PartialStringHash:
                {
                    uint value = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)at));
                    if (names.TryGetValue(value, out uint fresh))
                    {
                        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan((int)at), fresh);
                        renamed++;
                    }
                    else if (files.TryGetValue(value, out uint own))
                    {
                        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan((int)at), own);
                        swapped++;
                    }
                    break;
                }
                case Gta6PsoType.NamespacedHash64:
                {
                    ulong value = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan((int)at));
                    if (value == 0)
                        break;
                    if (value == donorHash)
                    {
                        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan((int)at), addonHash);
                        models++;
                    }
                    else if (field.Member.Subtype == 1)
                    {
                        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan((int)at), Rpf9Names.Hash($"{name}/{value:x16}"));
                        keys++;
                    }
                    break;
                }
                case Gta6PsoType.StringPointer:
                {
                    ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan((int)at));
                    if (pso.Resolve(pointer) is not { } target)
                        break;
                    long text = pso.Blocks[target.Block - 1].Offset + target.Offset;
                    int end = Array.IndexOf(data, (byte)0, (int)text);
                    string value = Encoding.UTF8.GetString(data, (int)text, end - (int)text);
                    if (!string.Equals(value, donor, StringComparison.OrdinalIgnoreCase))
                        break;
                    var bytes = Encoding.UTF8.GetBytes(name);
                    strings++;
                    if (bytes.Length > end - text)
                    {
                        // Longer than the donor's: a string of its own, added below.
                        longer.Add((at, target.Block));
                        break;
                    }
                    Array.Clear(data, (int)text, end - (int)text);
                    bytes.CopyTo(data, (int)text);
                    break;
                }
            }
        }
        string grew = "";
        if (longer.Count > 0)
        {
            // The name, NUL-terminated, at the end of the block holding the donor's (its characters' block): the block moves
            // to the end of the resource, which grows by it (Gta6Pso.AppendToResourceBlock), so whatever else points into it
            // still does. Every pointer to the donor's name points at it; the donor's string stays, unreferenced.
            var (grown, grownFlags, offset) = Gta6Pso.AppendToResourceBlock(data, flags, longer[0].Block, [.. Encoding.UTF8.GetBytes(name), 0]);
            foreach (var (at, _) in longer)
            {
                ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(grown.AsSpan((int)at));
                BinaryPrimitives.WriteUInt64LittleEndian(grown.AsSpan((int)at), (pointer & 1UL << 63) | (ulong)offset << 20 | (uint)longer[0].Block);
            }
            grew = $" ({name} is longer than {donor}: added to block {longer[0].Block}, {data.Length:N0} -> {grown.Length:N0} bytes)";
            (data, flags) = (grown, grownFlags);
        }
        log?.Add($"{name}: vehicleinfo copied from {donor}: {items} items renamed ({renamed} references), {models} model hashes, " +
            $"{keys} keys, {swapped} metadata files, {strings} names{grew}.");
        var hanging = common?.HangingParts.ToHashSet();
        var needed = new HashSet<uint>();
        if (hanging != null)
        {
            if (sirens != null)
                hanging.ExceptWith(sirens.BarMods);
            var furniture = Gta6VehicleGenerators.Spawned(data, flags, common!).Where(common!.Furniture.ContainsKey).ToList();
            if (furniture.Count > 0 && bareMounts?.Invoke(furniture.SelectMany(mod => common.Furniture[mod]).ToHashSet()) is { Count: > 0 } bare)
            {
                needed = furniture.Where(mod => common.Furniture[mod].Overlaps(bare)).ToHashSet();
                hanging.ExceptWith(needed);
                log?.Add($"{name}: {needed.Count} of {donor}'s shared seats and steering wheels stay: its body has none of its own there.");
            }
        }
        var emptied = StripDonorParts(data, flags, addonHash, name, log, sirens);
        StripShop(data, flags, emptied, SpawnAlternatives(data, flags, emptied, sirens?.BarMods), lostGroups, name, log);
        // The donor's own cargo slots too (its vehicleinfo defines some besides the shared ones; renamed with the rest),
        // whether or not the model brings its own wheels (removeMods, the shared parts it replaces, is null when it
        // doesn't): the cargo lies where the donor's body is, not the model's.
        {
            var remove = new HashSet<uint>(removeMods ?? new HashSet<uint>());
            // (An emergency model's light bars stay: see Gta6SirenFit.)
            if (sirens != null)
                remove.ExceptWith(sirens.BarMods);
            remove.ExceptWith(needed);
            var current = Gta6Pso.LoadResource(data, flags);
            // The copy's own slot items (renamed), by name: their slots, for the cargo test and the log.
            var ownSlots = new Dictionary<uint, uint>();
            if (current.Struct(SlotType) is { } slotInfo && slotInfo.Members.FirstOrDefault(m => m.NameHash == GtaHash.Joaat("slot")) is { } slotMember)
                foreach (int block in Enumerable.Range(1, current.Blocks.Count).Where(b => current.Blocks[b - 1].TypeHash == SlotType))
                {
                    var bytes = current.Block(block);
                    for (int at = 0; at + slotInfo.Size <= bytes.Length; at += slotInfo.Size)
                    {
                        uint item = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(at + NameAt)..]), slot = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(at + slotMember.Offset)..]);
                        ownSlots.TryAdd(item, slot);
                        if (slot == CargoSlot)
                            remove.Add(item);
                    }
                }
            // The common spawn generators that bring cargo or a truck bed go from the copy's generators' includes (see
            // CommonMods), the beds themselves from every list: the model has its own.
            if (common != null)
            {
                remove.UnionWith(common.LoadGenerators.Keys);
                remove.UnionWith(common.BedParts);
            }
            // The rims stay, every one the port's choice (2026-12-16). GTA VI draws the wheel itself (the rim a config or
            // spawn generator names, the tyre around it), and the port leaves the model's rims out (Gta6VehicleBody.OwnRims):
            // taken out with the other shared parts, every config and generator lost its rim, and the game fitted a plain
            // black steel wheel (the 300 SL on comet7). Each donor rim named becomes the one the port chose as closest to
            // the model's (Gta6VehicleRims, the pack's Rim); a pack without one keeps the donor's.
            if (common != null)
            {
                var rims = common.SlotOf.Where(kv => RimSlots.Contains(kv.Value)).Select(kv => kv.Key).ToHashSet();
                remove.ExceptWith(rims);
                if (rim is uint chosen && chosen != 0)
                    ReplaceRims(data, flags, rims, chosen, name, log);
            }
            var alternatives = SpawnAlternatives(data, flags, emptied, sirens?.BarMods);
            if (sirens != null)
                alternatives.ExceptWith(sirens.BarMods);
            SpawnStandardParts(data, flags, alternatives, name, log);
            // (From the spawn setups alone: a condition on the mods fitted, type 63368D27, says another thing without them.)
            RemoveMods(data, flags, alternatives, new StripKinds(ownSlots, common), name, log, [ConfigType, PresetType]);
            RemoveMods(data, flags, remove, new StripKinds(ownSlots, common), name, log);
            // What hangs from the donor's bones hovers beside the model: the Peterbilt's mudflaps, the yacht's search lights
            // (2026-12-24). It goes whether or not the model has its own wheels, from the spawn setups; the shop goes by LostGroups.
            if (hanging != null)
                RemoveMods(data, flags, hanging, new StripKinds(ownSlots, common), name, log, [ConfigType, PresetType], blank: true);
        }
        if (sirens != null)
            FitLightBars(data, flags, sirens.BarMods, name, log);
        // The name and make the game shows: text labels, the make in the model-info record (vehicleMakeName), the name in the
        // vehicle's spec (name record, type SpecType, which every config names by key in spec and every preset in 954DEE30;
        // renamed above): its member 73B59518 (contender's 0xC79273DF, "Contender" in 0094b010.zldbmt) and its gameName (joaat
        // of the model name, also a label in global.zldbmt). The HUD's model line is the spec's: the model info's gameName
        // alone left sierra25 "Contender". The configs', presets' and spec's FB1F80FF is handling (the handling id, joaat of
        // the donor's name), not the name: set to the addon's, the spawn crashed at +0x54d0809 (read 0x8), the lookup of a
        // handling entry that doesn't exist (2026-12-13), so it stays the donor's unless the addon has handling of its own
        // (handling: its key, see Gta6VehicleHandling). A config's own 73B59518 (zorrusso's
        // 4B2D2D9D) is a trim's name; the slot items' (0CAEF606) are their mods' names, kept: set to the addon's name, every
        // mod of the copy was named after the vehicle (2026-12-15).
        uint donorName = fields.Where(f => f.Member.Owner.Hash == Gta6VehicleMetadata.ModelInfoType && f.Member.NameHash == GameNameMember)
            .Select(f => BinaryPrimitives.ReadUInt32LittleEndian(donorInfo.AsSpan((int)At(f)))).FirstOrDefault();
        uint donorHandling = GtaHash.Joaat(donor);
        if (handling != null && !fields.Any(f => f.Type == Gta6PsoType.StringHash && f.Member.NameHash == HandlingMember
            && BinaryPrimitives.ReadUInt32LittleEndian(donorInfo.AsSpan((int)At(f))) == donorHandling))
            throw new InvalidDataException($"{donor}'s vehicleinfo doesn't name {donor}'s handling.");
        foreach (var field in fields.Where(f => f.Type == Gta6PsoType.StringHash))
        {
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(donorInfo.AsSpan((int)At(field)));
            uint? label = field.Member.NameHash switch
            {
                GameNameMember when value == donorName && donorName != 0 => nameLabel,
                NameLabelMember when value != 0 && field.Member.Owner.Hash == SpecType => nameLabel,
                // Both are keys of the shops' items too (see ShopKeys), a config's asked for first: with the vehicle's own there,
                // registering would cost what the vehicle does. The donor's trim isn't the addon's: none, as contender's configs.
                NameLabelMember when nameLabel != null && field.Member.Owner.Hash == ConfigType => 0,
                HandlingMember when value == donorHandling => handling,
                MakeNameMember when field.Member.Owner.Hash == Gta6VehicleMetadata.ModelInfoType => makeLabel,
                _ => null,
            };
            if (label is uint fresh)
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan((int)At(field)), fresh);
        }
        // Its own layout, whose driver's seat has an offset (see Gta6VehicleSeats).
        if (seat != null)
        {
            var layouts = fields.Where(f => f.Type == Gta6PsoType.StringHash && BinaryPrimitives.ReadUInt32LittleEndian(donorInfo.AsSpan((int)At(f))) == seat.Layout).ToList();
            if (layouts.Count == 0)
                throw new InvalidDataException($"{donor}'s vehicleinfo doesn't name the layout {seat.Layout:X8}.");
            foreach (var field in layouts)
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan((int)At(field)), seat.OwnLayout);
        }
        // (Last: it moves blocks, and the fields above are where the donor's lay.)
        if (hanging != null)
            (data, flags) = Gta6VehicleGenerators.Trim(data, flags, name, common!, hanging.Concat(common!.SlotOf.Where(m => m.Value == CargoSlot).Select(m => m.Key)).ToHashSet(), log);

        // The copy reads back as the addon's.
        var check = Gta6Pso.LoadResource(data, flags);
        var modelInfo = Gta6PsoFields.Of(check).FirstOrDefault(f => f.Type == Gta6PsoType.StringPointer && f.Member.Owner.Hash == Gta6VehicleMetadata.ModelInfoType && f.Member.Offset == NameAt);
        if (modelInfo == null || check.PointedString(BinaryPrimitives.ReadUInt64LittleEndian(check.Block(modelInfo.Block).Slice(modelInfo.At, 8))) != name)
            throw new InvalidDataException($"The copied vehicleinfo's model-info record doesn't name {name}.");
        return (data, flags);
    }

    /// <summary>The rim slots: RIMS, "Rims front" (0xBB36E0EE) and "Rims rear" (0xCD3C05E8), slot definitions of common_vehicle.</summary>
    public static readonly HashSet<uint> RimSlots = [GtaHash.Joaat("rims"), 0xBB36E0EE, 0xCD3C05E8];

    // Every name of a rim mod in the copy (configs' mod lists, spawn generators' options) becomes the chosen rim's.
    static void ReplaceRims(byte[] data, ulong flags, IReadOnlySet<uint> rims, uint rim, string name, List<string>? log)
    {
        var pso = Gta6Pso.LoadResource(data, flags);
        var replaced = new Dictionary<uint, int>();
        foreach (var field in Gta6PsoFields.Of(pso))
        {
            if (field.Type is not (Gta6PsoType.StringHash or Gta6PsoType.NamespacedHash or Gta6PsoType.PartialStringHash))
                continue;
            int at = (int)(pso.Blocks[field.Block - 1].Offset + field.At);
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));
            if (value == rim || !rims.Contains(value))
                continue;
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at), rim);
            replaced[value] = replaced.GetValueOrDefault(value) + 1;
        }
        log?.Add($"{name}: rims: {replaced.Values.Sum()} donor rim names ({replaced.Count} rims) became the chosen rim {rim:X8}.");
    }

    /// <summary>joaat("cargo"): the slot of the loads (bags, boxes, crates) the game puts on or in a vehicle.</summary>
    public static readonly uint CargoSlot = GtaHash.Joaat("cargo");

    public const uint PartType = 0x77F2B89E, SlotType = 0x0CAEF606, SpecType = 0x78814510, ConfigType = 0x51019114, PresetType = 0xFC1C7000,
        FeatureType = 0x6191DDC2;
    // A part recipe's bone it hangs from; a feature's conditional elements (each {trigger, second trigger, element}).
    public const uint AttachMember = 0x079BABA7;
    const uint FeatureElementsMember = 0x99773916;
    const uint GameNameMember = 0x120E5836, MakeNameMember = 0x3DB8DF3E, NameLabelMember = 0x73B59518, HandlingMember = 0xFB1F80FF;
    const int PartModelAt = 0x20, SlotElementsAt = 0x20;

    /// <summary>The root list's items: type, block and offset.</summary>
    internal static List<(uint Type, int Block, int Offset)> RootItems(Gta6Pso pso)
    {
        var items = new List<(uint Type, int Block, int Offset)>();
        if (pso.Struct(pso.Blocks[pso.RootIndex - 1].TypeHash)?.Members.FirstOrDefault(m => m.Type is Gta6PsoType.AtArray32 or Gta6PsoType.AtArray32Owned) is not { } listMember)
            return items;
        var list = pso.Block(pso.RootIndex).Slice(listMember.Offset, 16);
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(list);
        if (pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(list[8..])) is not { } at)
            return items;
        for (int i = 0; i < count; i++)
            if (pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(pso.Block(at.Block).Slice(at.Offset + i * 8, 8))) is { } item)
                items.Add((pso.Blocks[item.Block - 1].TypeHash, item.Block, item.Offset));
        return items;
    }

    /// <summary>The names of a metadata file's root items, by type: 32-bit ones, or 64-bit ones (a variation's model).</summary>
    public static IEnumerable<(uint Type, ulong Name, bool Wide)> ItemNames(Gta6Pso pso)
    {
        foreach (var (type, block, offset) in RootItems(pso))
        {
            var member = pso.Struct(type)?.Members.FirstOrDefault(m => m.Offset == NameAt)?.Type;
            var at = pso.Block(block)[(offset + NameAt)..];
            ulong name = member switch
            {
                Gta6PsoType.StringHash => BinaryPrimitives.ReadUInt32LittleEndian(at),
                Gta6PsoType.NamespacedHash64 => BinaryPrimitives.ReadUInt64LittleEndian(at),
                _ => 0,
            };
            if (name != 0)
                yield return (type, name, member == Gta6PsoType.NamespacedHash64);
        }
    }

    /// <summary>
    /// Adds a name of <paramref name="name"/>'s own for each root item of a file with a 32-bit one, the same at every
    /// install, to <paramref name="names"/> (donor's name to own); how many were added.
    /// </summary>
    internal static int AddOwnNames(Dictionary<uint, uint> names, Gta6Pso pso, string name)
    {
        var old = ItemNames(pso).Where(i => !i.Wide).Select(i => (uint)i.Name).Where(n => !names.ContainsKey(n)).Distinct().ToList();
        var taken = names.Keys.Concat(names.Values).Concat(old).ToHashSet();
        foreach (uint item in old)
        {
            uint fresh = GtaHash.Joaat(OwnName(name, item));
            while (fresh == 0 || !taken.Add(fresh))
                fresh++;
            names[item] = fresh;
        }
        return old.Count;
    }

    /// <summary>The name an addon's copy of its donor's item <paramref name="item"/> gets (<see cref="AddOwnNames"/>).</summary>
    internal static string OwnName(string name, uint item) => $"{name}/{item:x8}";

    /// <summary>
    /// The keys of a vehicle's items in the shops' catalog (<c>catalog_sp</c>), one a spec that has one, with the spec's name,
    /// which the item gives as its model: the spec's 73B59518, also the label of its name. The shops find what a vehicle
    /// costs to register by it (the game's +0x213C900; contender's C79273DF: $29,150).
    /// </summary>
    public static List<(uint Key, uint Spec)> ShopKeys(Gta6Pso pso)
    {
        var keys = new List<(uint Key, uint Spec)>();
        if (pso.Struct(SpecType)?.Members.FirstOrDefault(m => m.NameHash == NameLabelMember) is not { } member)
            return keys;
        foreach (var (_, block, offset) in RootItems(pso).Where(i => i.Type == SpecType))
        {
            uint Value(int at) => BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(block)[(offset + at)..]);
            if (Value(member.Offset) is not 0 and var key)
                keys.Add((key, Value(NameAt)));
        }
        return keys;
    }

    // Names of the part recipes whose model isn't <paramref name="own"/> (the vehicle's own model: the chassis) nor one of
    // <paramref name="keep"/>.
    static HashSet<uint> ForeignParts(Gta6Pso pso, List<(uint Type, int Block, int Offset)> items, ulong own, IReadOnlySet<ulong>? keep = null)
    {
        var foreign = new HashSet<uint>();
        foreach (var (_, block, offset) in items.Where(i => i.Type == PartType))
        {
            var bytes = pso.Block(block);
            ulong model = BinaryPrimitives.ReadUInt64LittleEndian(bytes[(offset + PartModelAt)..]);
            if (model != own && keep?.Contains(model) != true)
                foreign.Add(BinaryPrimitives.ReadUInt32LittleEndian(bytes[(offset + NameAt)..]));
        }
        return foreign;
    }

    /// <summary>The donor's slot items whose elements hold a part of its own (one whose model isn't the donor's chassis).</summary>
    public static HashSet<uint> DonorPartSlots(Gta6Pso pso, ulong donorHash)
    {
        var items = RootItems(pso);
        return SlotsHolding(pso, items, ForeignParts(pso, items, donorHash));
    }

    static HashSet<uint> SlotsHolding(Gta6Pso pso, List<(uint Type, int Block, int Offset)> items, HashSet<uint> parts)
    {
        var slots = new HashSet<uint>();
        foreach (var (_, block, offset) in items.Where(i => i.Type == SlotType))
        {
            var bytes = pso.Block(block);
            uint elements = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(offset + SlotElementsAt)..]);
            if (elements == 0 || pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(bytes[(offset + SlotElementsAt + 8)..])) is not { } target)
                continue;
            for (int e = 0; e < elements; e++)
                if (parts.Contains(BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(target.Block)[(target.Offset + e * 4)..])))
                {
                    slots.Add(BinaryPrimitives.ReadUInt32LittleEndian(bytes[(offset + NameAt)..]));
                    break;
                }
        }
        slots.Remove(0);
        return slots;
    }

    // The donor's own parts (bumpers, bull bars, racks, steps, its bed...: part recipes whose model isn't the addon's) taken
    // out of every slot's elements, in place (the list keeps its storage, its count shrinks): the addon's body has its own,
    // and the donor's were fitted around it. Only the chassis (the addon's own model) stays. Each such slot has a name of the
    // copy's own (Copy): under the donor's name the game fits the donor's slot.
    //
    // An emergency model's roof siren mounts (Gta6SirenFit.Mounts) stay, and hang from its anchor bone when it has one.
    // The features' conditional elements naming a part taken out go too (6191DDC2 items, {trigger, trigger, element}: the
    // chassis fits buffalo6's roof mount when a light bar's mod raises 0x011F9D0B, its bull bar slot the bull bar with
    // integrated sirens when 0xE625A5A6 is raised): a police preset's mods raise them, and the donor's bull bar would
    // stand in the model's nose.
    // Returns the slot items left with no part at all.
    static HashSet<uint> StripDonorParts(byte[] data, ulong flags, ulong addonHash, string name, List<string>? log, Gta6SirenFit? sirens = null)
    {
        var emptied = new HashSet<uint>();
        var pso = Gta6Pso.LoadResource(data, flags);
        long Abs(int block, int at) => pso.Blocks[block - 1].Offset + at;
        var items = RootItems(pso);
        var foreign = ForeignParts(pso, items, addonHash, sirens?.Mounts);
        if (sirens is { Mounts.Count: > 0 })
        {
            int kept = 0, anchored = 0;
            var attach = pso.Struct(PartType)?.Members.FirstOrDefault(m => m.NameHash == AttachMember);
            foreach (var (_, block, offset) in items.Where(i => i.Type == PartType))
            {
                if (!sirens.Mounts.Contains(BinaryPrimitives.ReadUInt64LittleEndian(pso.Block(block)[(offset + PartModelAt)..])))
                    continue;
                kept++;
                if (sirens.Anchor is uint anchor && attach != null)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan((int)Abs(block, offset + attach.Offset)), anchor);
                    anchored++;
                }
            }
            log?.Add($"{name}: {kept} roof siren mount recipes kept for its light bar{(anchored > 0 ? $", hung from bone {sirens.Anchor:X8} instead of the chassis" : "")}.");
        }
        int features = 0;
        if (pso.Struct(FeatureType) is { } featureInfo && featureInfo.Members.FirstOrDefault(m => m.NameHash == FeatureElementsMember) is { } entries
            && Gta6Pso.Element(entries) is { Type: Gta6PsoType.Struct } entryElement && pso.Struct(entryElement.Extra) is { } entryInfo
            && entryInfo.Members.FirstOrDefault(m => m.NameHash == GtaHash.Joaat("element")) is { } elementMember)
            foreach (var (_, block, offset) in items.Where(i => i.Type == FeatureType))
            {
                long header = Abs(block, offset + entries.Offset);
                var (count, pointer) = ArrayHeader(data, header, entries.Type);
                if (count == 0 || pso.Resolve(pointer) is not { } target)
                    continue;
                long first = Abs(target.Block, target.Offset);
                var keptEntries = new List<byte[]>();
                for (int e = 0; e < count; e++)
                {
                    var entry = data.AsSpan((int)(first + (long)e * entryInfo.Size), entryInfo.Size);
                    if (!foreign.Contains(BinaryPrimitives.ReadUInt32LittleEndian(entry[elementMember.Offset..])))
                        keptEntries.Add(entry.ToArray());
                }
                if (keptEntries.Count == count)
                    continue;
                for (int e = 0; e < keptEntries.Count; e++)
                    keptEntries[e].CopyTo(data.AsSpan((int)(first + (long)e * entryInfo.Size)));
                SetArrayCount(data, header, entries.Type, (uint)keptEntries.Count);
                features += (int)count - keptEntries.Count;
            }
        if (features > 0)
            log?.Add($"{name}: {features} conditional elements naming the donor's own parts taken out of its features.");
        int removed = 0, slots = 0;
        foreach (var (type, block, offset) in items.Where(i => i.Type == SlotType))
        {
            long header = Abs(block, offset + SlotElementsAt);
            uint elements = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)header));
            if (elements == 0 || pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan((int)header + 8))) is not { } target)
                continue;
            long first = Abs(target.Block, target.Offset);
            var kept = new List<uint>();
            for (int e = 0; e < elements; e++)
            {
                uint value = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)(first + e * 4)));
                if (!foreign.Contains(value))
                    kept.Add(value);
            }
            if (kept.Count == elements)
                continue;
            for (int e = 0; e < elements; e++)
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan((int)(first + e * 4)), e < kept.Count ? kept[e] : 0);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan((int)header), (uint)kept.Count);
            removed += (int)elements - kept.Count;
            slots++;
            if (kept.Count == 0)
                emptied.Add(BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(block)[(offset + NameAt)..]));
        }
        log?.Add($"{name}: {removed} of the donor's own parts taken out of {slots} slots ({foreign.Count} part recipes of other models).");
        return emptied;
    }

    /// <summary>The spec's two lists the mod shop goes by: the slot items it offers, and the slots (its categories).</summary>
    public const uint ShopOffersMember = 0x381BAF1B, ShopCategoriesMember = 0xB6BDF2C1;
    /// <summary>The spec's list of common_vehicle's groups of mods (type <see cref="GroupType"/>) the shop offers besides.</summary>
    public const uint SharedOffersMember = 0xAB8E6E7D, GroupType = 0x63368D27;
    /// <summary>What a livery's slot item names as its feature: the donor's livery textures, laid out for its body.</summary>
    const uint LiveryType = 0x44CC9D8C;
    const uint SetType = 0xF5E9D7DF;

    // The donor's parts and liveries out of the shop: the slot items StripDonorParts emptied (`emptied`) and the donor's own
    // liveries. Left on offer, contender's third front bumper took the Sierra's grille and fog lights off and brought
    // nothing, and its liveries showed nothing (2026-12-23). A category left without an offer goes too, as in the game's
    // own vehicles: 187 of its 326 offer no front bumper, and all but blast leave the category out.
    // An offer can bring a whole set of mods too (SetType, a feature of its slot item; contender has 27): one with a livery
    // of the donor's or one of its emptied parts that isn't standard (`alternatives`) goes, engine and transmission alone stay.
    // And the shared parts that hung from the donor's own (`lostGroups`, see Gta6VehicleInstaller.LostGroups): contender's snorkels showed nothing.
    static void StripShop(byte[] data, ulong flags, IReadOnlySet<uint> emptied, IReadOnlySet<uint> alternatives,
        IReadOnlySet<uint>? lostGroups, string name, List<string>? log)
    {
        var pso = Gta6Pso.LoadResource(data, flags);
        var items = RootItems(pso);
        long Abs(int block, int at) => pso.Blocks[block - 1].Offset + at;
        uint NameOf((uint Type, int Block, int Offset) item) => BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(item.Block)[(item.Offset + NameAt)..]);
        if (pso.Struct(SlotType) is not { } slotInfo || slotInfo.Members.FirstOrDefault(m => m.NameHash == GtaHash.Joaat("slot")) is not { } slotMember
            || pso.Struct(SpecType) is not { } specInfo || specInfo.Members.FirstOrDefault(m => m.NameHash == ShopOffersMember) is not { } offers)
            return;

        var liveries = items.Where(i => i.Type == LiveryType).Select(NameOf).ToHashSet();
        var features = slotInfo.Members.FirstOrDefault(m => m.NameHash == GtaHash.Joaat("features"));
        var slotOf = new Dictionary<uint, uint>();
        foreach (var item in items.Where(i => i.Type == SlotType))
            slotOf.TryAdd(NameOf(item), BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(item.Block)[(item.Offset + slotMember.Offset)..]));
        HashSet<uint> With(IReadOnlySet<uint> wanted) => features == null ? [] : [.. items.Where(i => i.Type == SlotType
            && NamesAt(Abs(i.Block, i.Offset + features.Offset), features.Type).Any(wanted.Contains)).Select(NameOf)];
        var painted = With(liveries);
        var sets = pso.Struct(SetType) is not { } setInfo ? [] : items.Where(i => i.Type == SetType
            && ModsOf(pso, data, setInfo, i.Block, i.Offset).Any(m => painted.Contains(m) || alternatives.Contains(m))).Select(NameOf).ToHashSet();
        HashSet<uint> remove = [.. emptied, .. painted, .. With(sets)];
        foreach (var spec in items.Where(i => i.Type == SpecType))
        {
            if (lostGroups is { Count: > 0 } && specInfo.Members.FirstOrDefault(m => m.NameHash == SharedOffersMember) is { } sharedOffers)
            {
                long at = Abs(spec.Block, spec.Offset + sharedOffers.Offset);
                var groups = NamesAt(at, sharedOffers.Type);
                var mounted = groups.Where(g => !lostGroups.Contains(g)).ToList();
                if (mounted.Count < groups.Count)
                {
                    Keep(at, sharedOffers.Type, mounted);
                    log?.Add($"{name}: {groups.Count - mounted.Count} of {groups.Count} groups of shared parts taken out of the mod shop: they hung from the donor's own parts.");
                }
            }
            var offered = NamesAt(Abs(spec.Block, spec.Offset + offers.Offset), offers.Type);
            var kept = offered.Where(o => !remove.Contains(o)).ToList();
            if (kept.Count == offered.Count)
                continue;
            Keep(Abs(spec.Block, spec.Offset + offers.Offset), offers.Type, kept);
            HashSet<uint> Slots(IEnumerable<uint> names) => [.. names.Where(slotOf.ContainsKey).Select(n => slotOf[n])];
            var gone = Slots(offered).Except(Slots(kept)).ToHashSet();
            if (specInfo.Members.FirstOrDefault(m => m.NameHash == ShopCategoriesMember) is { } categories)
            {
                long at = Abs(spec.Block, spec.Offset + categories.Offset);
                Keep(at, categories.Type, [.. NamesAt(at, categories.Type).Where(c => !gone.Contains(c))]);
            }
            log?.Add($"{name}: {offered.Count - kept.Count} of the donor's {offered.Count} parts and liveries taken out of the mod shop, {gone.Count} categories with them.");
        }

        List<uint> NamesAt(long header, Gta6PsoType type)
        {
            var (count, pointer) = ArrayHeader(data, header, type);
            if (count == 0 || pso.Resolve(pointer) is not { } target)
                return [];
            long first = Abs(target.Block, target.Offset);
            return [.. Enumerable.Range(0, (int)count).Select(e => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)(first + e * 4))))];
        }

        // The list keeps its storage, its count shrinks.
        void Keep(long header, Gta6PsoType type, List<uint> names)
        {
            var (count, pointer) = ArrayHeader(data, header, type);
            if (count == 0 || pso.Resolve(pointer) is not { } target)
                return;
            long first = Abs(target.Block, target.Offset);
            for (int e = 0; e < count; e++)
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan((int)(first + e * 4)), e < names.Count ? names[e] : 0);
            SetArrayCount(data, header, type, (uint)names.Count);
        }
    }

    /// <summary>The groups of shared mods <paramref name="donorInfo"/>'s shop offers.</summary>
    public static HashSet<uint> SharedGroups(byte[] donorInfo, ulong flags)
    {
        var pso = Gta6Pso.LoadResource(donorInfo, flags);
        var groups = new HashSet<uint>();
        if (pso.Struct(SpecType)?.Members.FirstOrDefault(m => m.NameHash == SharedOffersMember) is not { } offers)
            return groups;
        foreach (var (_, block, offset) in RootItems(pso).Where(i => i.Type == SpecType))
        {
            var (count, pointer) = ArrayHeader(donorInfo, pso.Blocks[block - 1].Offset + offset + offers.Offset, offers.Type);
            if (count == 0 || pso.Resolve(pointer) is not { } target)
                continue;
            for (int e = 0; e < count; e++)
                groups.Add(BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(target.Block)[(target.Offset + e * 4)..]));
        }
        return groups;
    }

    /// <summary>The models of the donor's own parts, which <see cref="Copy"/> takes out of its slots (64-bit name hashes).</summary>
    public static HashSet<ulong> PartModels(byte[] donorInfo, ulong flags, ulong donorHash, IReadOnlySet<ulong>? keep = null)
    {
        var pso = Gta6Pso.LoadResource(donorInfo, flags);
        return [.. RootItems(pso).Where(i => i.Type == PartType).Select(i => BinaryPrimitives.ReadUInt64LittleEndian(pso.Block(i.Block)[(i.Offset + PartModelAt)..]))
            .Where(m => m != 0 && m != donorHash && keep?.Contains(m) != true)];
    }

    // The emptied slot items (StripDonorParts) that aren't the donor's standard for their slot: those no more than half of
    // its configs name. 4 of contender's 17 configs fit its third front bumper, which takes the Sierra's grille off and
    // brings nothing. The standard ones stay: they hold more than parts (contender's bed, in every config, its volume).
    // An emergency model's are counted in the configs with a light bar alone, which the others become copies of (FitLightBars):
    // counted in all of buffalo6's, the police interior, in every one with a bar, went for an alternative (2026-12-23).
    static HashSet<uint> SpawnAlternatives(byte[] data, ulong flags, IReadOnlySet<uint> emptied, IReadOnlySet<uint>? barMods)
    {
        var pso = Gta6Pso.LoadResource(data, flags);
        if (pso.Struct(ConfigType) is not { } info)
            return [];
        var configs = RootItems(pso).Where(i => i.Type == ConfigType).Select(i => ModsOf(pso, data, info, i.Block, i.Offset).ToHashSet()).ToList();
        if (barMods != null && configs.Any(c => c.Overlaps(barMods)))
            configs.RemoveAll(c => !c.Overlaps(barMods));
        return configs.Count == 0 ? [] : [.. emptied.Where(e => configs.Count(c => c.Contains(e)) * 2 <= configs.Count)];
    }

    // The spawn generators' options naming one of `alternatives` name the first other option of their slot in its place (an
    // option can't be taken out: see RemoveMods, which drops a slot that has only such options).
    static void SpawnStandardParts(byte[] data, ulong flags, IReadOnlySet<uint> alternatives, string name, List<string>? log)
    {
        var pso = Gta6Pso.LoadResource(data, flags);
        if (pso.Struct(PresetType) is not { } info)
            return;
        long Abs(int block, int at) => pso.Blocks[block - 1].Offset + at;
        uint At(long at) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)at));
        int replaced = 0;
        foreach (var (_, block, offset) in RootItems(pso).Where(i => i.Type == PresetType))
            foreach (var options in OptionMods(pso, data, info, block, offset))
            {
                uint standard = options.Select(At).FirstOrDefault(m => m != 0 && !alternatives.Contains(m));
                if (standard == 0)
                    continue;
                foreach (long at in options.Where(o => alternatives.Contains(At(o))))
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan((int)at), standard);
                    replaced++;
                }
            }
        log?.Add($"{name}: {alternatives.Count} of the donor's emptied parts taken out of its spawn setups; {replaced} choices of the spawn generators became their slot's standard part.");
    }

    // Where the mods of each slot's options stand in the file, slot by slot.
    static IEnumerable<List<long>> OptionMods(Gta6Pso pso, byte[] data, Gta6PsoStruct info, int block, int offset)
    {
        long Abs(int b, int at) => pso.Blocks[b - 1].Offset + at;
        foreach (var member in info.Members)
        {
            if (member.Type is not (Gta6PsoType.AtArray or Gta6PsoType.AtArrayLarge or Gta6PsoType.AtArray32 or Gta6PsoType.AtArray32Owned)
                || Gta6Pso.Element(member) is not { Type: Gta6PsoType.Struct } element || pso.Struct(element.Extra) is not { } slotInfo
                || slotInfo.Members.FirstOrDefault(m => m.NameHash == OptionsMember) is not { } options
                || Gta6Pso.Element(options) is not { Type: Gta6PsoType.Struct } optionElement || pso.Struct(optionElement.Extra) is not { } optionInfo
                || optionInfo.Members.FirstOrDefault(m => m.NameHash == ModMember) is not { } mod)
                continue;
            var (count, pointer) = ArrayHeader(data, Abs(block, offset + member.Offset), member.Type);
            if (count == 0 || pso.Resolve(pointer) is not { } target)
                continue;
            for (int s = 0; s < count; s++)
            {
                var (optionCount, optionPointer) = ArrayHeader(data, Abs(target.Block, target.Offset) + (long)s * slotInfo.Size + options.Offset, options.Type);
                if (optionCount > 0 && pso.Resolve(optionPointer) is { } optionsAt)
                    yield return [.. Enumerable.Range(0, (int)optionCount).Select(o => Abs(optionsAt.Block, optionsAt.Offset) + (long)o * optionInfo.Size + mod.Offset)];
            }
        }
    }

    // Every config and spawn preset of an emergency model fits a light bar: one without (a civilian config of a donor with
    // police ones, a police preset whose lights are on a bull bar or the grille) becomes a copy of the one with a light bar
    // fitting the fewest mods, all but its name (its arrays shared with it). Without, a spawn of 2015polstang would most
    // often have been a buffalo6 config or preset fitting no bar, and nothing on it could flash.
    static void FitLightBars(byte[] data, ulong flags, IReadOnlySet<uint> barMods, string name, List<string>? log)
    {
        var pso = Gta6Pso.LoadResource(data, flags);
        long Abs(int block, int at) => pso.Blocks[block - 1].Offset + at;
        var items = RootItems(pso);
        foreach (var (type, what) in new[] { (ConfigType, "configs"), (PresetType, "spawn presets") })
        {
            if (pso.Struct(type) is not { } info)
                continue;
            var mine = items.Where(i => i.Type == type).ToList();
            var mods = mine.ToDictionary(i => i, i => ModsOf(pso, data, info, i.Block, i.Offset));
            var withBar = mine.Where(i => mods[i].Any(barMods.Contains)).ToList();
            var without = mine.Except(withBar).ToList();
            if (without.Count == 0)
            {
                log?.Add($"{name}: all {mine.Count} {what} fit a light bar.");
                continue;
            }
            if (withBar.Count == 0)
            {
                log?.Add($"{name}: none of its {mine.Count} {what} fits a light bar; they stay as they are.");
                continue;
            }
            var source = withBar.MinBy(i => mods[i].Count);
            var bytes = data.AsSpan((int)Abs(source.Block, source.Offset), info.Size).ToArray();
            foreach (var (_, block, offset) in without)
            {
                long at = Abs(block, offset);
                uint own = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)at + NameAt));
                bytes.CopyTo(data.AsSpan((int)at));
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan((int)at + NameAt), own);
            }
            log?.Add($"{name}: {without.Count} of its {mine.Count} {what} fit no light bar: made copies of {BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(NameAt)):X8} " +
                $"(fitting {string.Join(", ", mods[source].Where(barMods.Contains).Distinct().Select(m => m.ToString("X8")))}).");
        }
    }

    // The mods a config or preset names: its lists of names (a config's mods), and its slots' options' mods (a preset's).
    internal static List<uint> ModsOf(Gta6Pso pso, byte[] data, Gta6PsoStruct info, int block, int offset)
    {
        var result = new List<uint>();
        long Abs(int b, int at) => pso.Blocks[b - 1].Offset + at;
        foreach (var member in info.Members)
        {
            if (member.Type is not (Gta6PsoType.AtArray or Gta6PsoType.AtArrayLarge or Gta6PsoType.AtArray32 or Gta6PsoType.AtArray32Owned))
                continue;
            var (count, pointer) = ArrayHeader(data, Abs(block, offset + member.Offset), member.Type);
            if (count == 0 || pso.Resolve(pointer) is not { } target)
                continue;
            long first = Abs(target.Block, target.Offset);
            if (Gta6Pso.Element(member).Type is Gta6PsoType.StringHash or Gta6PsoType.PartialStringHash)
                for (int e = 0; e < count; e++)
                    result.Add(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)(first + e * 4))));
        }
        foreach (long at in OptionMods(pso, data, info, block, offset).SelectMany(o => o))
            result.Add(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)at)));
        return result;
    }

    // What a stripped name is, for the log: a mod by its slot (and its first part's model), a common spawn generator by
    // its slots. The copy's own slot items first, then the common data's.
    sealed class StripKinds(IReadOnlyDictionary<uint, uint> own, Gta6VehicleMetadata.Gta6CommonMods? common)
    {
        readonly Gta6PsoNames names = Gta6PsoNames.Shared();

        string Name(uint hash) => names.HashValue(hash) ?? $"0x{hash:X8}";

        public bool IsCargo(uint mod) => own.TryGetValue(mod, out uint slot) ? slot == CargoSlot : common?.IsCargo(mod) == true;

        public bool IsGenerator(uint name) => common?.LoadGenerators.ContainsKey(name) == true;

        // "cargo", "slot 0xA239AC32 (veh_plate_1)", "spawn generator (slots cargo, 0xAC89920D)", "unknown".
        public string Of(uint value)
        {
            if (common?.LoadGenerators.TryGetValue(value, out var slots) == true)
                return $"common spawn generator with cargo or a truck bed (slots {(slots.Count == 0 ? "none, includes one" : string.Join(", ", slots.Distinct().Select(Name)))})";
            uint? slot = own.TryGetValue(value, out uint mine) ? mine : common?.SlotOf.TryGetValue(value, out uint shared) == true ? shared : null;
            if (slot is not uint s)
                return "unknown";
            if (s == CargoSlot)
                return "cargo";
            string model = common?.ModelOf.TryGetValue(value, out ulong m) == true ? $" ({names.HashValue64(m) ?? $"model 0x{m:X16}"})" : "";
            return $"slot {Name(s)}{model}{(own.ContainsKey(value) ? ", the donor's" : "")}";
        }

        public string Describe(uint value) => $"{Name(value)} [{Of(value)}]";
    }

    // Names taken out of every list of names the root items hold (configs' and presets' mods, generators' includes...), in
    // place: the list keeps its storage, its count shrinks. Every name taken out, field cleared or kept, generator slot
    // dropped goes in the log with what it is (StripKinds), so a strip that takes a part it shouldn't shows there.
    // With blank, slots stay (they name generators of their own for what was chosen) and a removed mod among their options
    // becomes the game's "null", which brings nothing.
    static void RemoveMods(byte[] data, ulong flags, IReadOnlySet<uint> remove, StripKinds kinds, string name, List<string>? log, uint[]? types = null, bool blank = false)
    {
        var pso = Gta6Pso.LoadResource(data, flags);
        long Abs(int block, int at) => pso.Blocks[block - 1].Offset + at;
        var listMember = pso.Struct(pso.Blocks[pso.RootIndex - 1].TypeHash)!.Members.First(m => m.Type is Gta6PsoType.AtArray32 or Gta6PsoType.AtArray32Owned);
        var list = pso.Block(pso.RootIndex).Slice(listMember.Offset, 16);
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(list);
        if (pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(list[8..])) is not { } at)
            return;
        int lists = 0, generators = 0;
        var fromLists = new Dictionary<uint, int>();
        var cleared = new List<string>();
        var keptFields = new List<string>();
        var droppedSlots = new List<string>();
        var blanked = new List<string>();
        for (int i = 0; i < count; i++)
        {
            if (pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(pso.Block(at.Block).Slice(at.Offset + i * 8, 8))) is not { } item
                || pso.Struct(pso.Blocks[item.Block - 1].TypeHash) is not { } info || types?.Contains(info.Hash) == false)
                continue;
            uint itemName = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)Abs(item.Block, item.Offset + NameAt)));
            string Where(Gta6PsoMember member) => $"{ItemKind(info.Hash)} 0x{itemName:X8} member 0x{member.NameHash:X8}";
            // Single names too, outside the slot items (whose own name, at +8, a removed mod's is): a config names its load
            // by itself, in member 618C23A5. biff's flatbed config (5F7EC95F, biff_flatbed_batchlod) has the common cargo
            // 0xF9E88E66 there (every other config 0), granger3600lx's one config 0xB43E82C9: taken out of the configs' mod
            // lists, it still loaded flatbed3's deck with two strapped pallets of boxes at every spawn (2026-12-16). Such a
            // field becomes 0, as the configs without a load have it: a cargo field only. Cleared wherever a removed mod
            // stood, buffalo6's features lost the siren bars they fit (51AAB7C1 items, data 0x17B64888
            // cmn_siren_bumper_r_bar1_01_x1, the grille and skirt bars) and 2015polstang's rear plate was gone; sandkingxt's
            // lost its snorkel (2026-12-16): any other field naming a removed mod is kept, and logged as kept.
            if (info.Hash != SlotType)
                foreach (var member in info.Members.Where(m => m.Type is Gta6PsoType.StringHash or Gta6PsoType.PartialStringHash && m.Offset != NameAt))
                {
                    long fieldAt = Abs(item.Block, item.Offset + member.Offset);
                    uint value = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)fieldAt));
                    if (value == 0 || !remove.Contains(value))
                        continue;
                    if (kinds.IsCargo(value))
                    {
                        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan((int)fieldAt), 0);
                        cleared.Add($"{Where(member)} = {kinds.Describe(value)}");
                    }
                    else
                        keptFields.Add($"{Where(member)} = {kinds.Describe(value)}");
                }
            foreach (var member in info.Members)
            {
                if (member.Type is not (Gta6PsoType.AtArray or Gta6PsoType.AtArray32 or Gta6PsoType.AtArray32Owned)
                    || Gta6Pso.Element(member).Type is not (Gta6PsoType.StringHash or Gta6PsoType.PartialStringHash))
                    continue;
                long header = Abs(item.Block, item.Offset + member.Offset);
                bool small = member.Type == Gta6PsoType.AtArray;
                uint elements = small ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)header + 8)) : BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)header));
                ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan((int)header + (small ? 0 : 8)));
                if (elements == 0 || pso.Resolve(pointer) is not { } target)
                    continue;
                long first = Abs(target.Block, target.Offset);
                var kept = new List<uint>();
                for (int e = 0; e < elements; e++)
                {
                    uint value = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)(first + e * 4)));
                    // (A generator's includes name generators: only the common ones with cargo or a truck bed go from them; a name list
                    // elsewhere loses every removed mod.)
                    bool includes = member.NameHash == Gta6VehicleMetadata.IncludesMember;
                    if (includes ? kinds.IsGenerator(value) : remove.Contains(value) && !kinds.IsGenerator(value))
                        fromLists[value] = fromLists.GetValueOrDefault(value) + 1;
                    else
                        kept.Add(value);
                }
                if (kept.Count == elements)
                    continue;
                for (int e = 0; e < elements; e++)
                    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan((int)(first + e * 4)), e < kept.Count ? kept[e] : 0);
                if (small)
                    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan((int)header + 8), (ushort)kept.Count);
                else
                    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan((int)header), (uint)kept.Count);
                lists++;
            }
            // Lists of weighted choices too: the spawn generators (items of type FC1C7000) give a slot list, each slot a
            // list of options {mod, probability}, from which a spawned vehicle's mods are drawn. They are lists of
            // structures, not of names, and were left: granger3600lx's generators put its cargo (0x1E808E5A, a bag of
            // crisps, a drinks bottle) in the boot at probability 1, and the V-Class's tailgate, 25 cm shorter than the
            // Granger's, had them sticking out of it left of the plate (2026-12-16). A cargo slot goes from its list
            // whatever its options name (the common data's cargo, 0xE087768B, isn't in every removal list), as does a slot
            // all of whose options are removed mods (the generators without one have none). Options are never taken out
            // of a slot that stays: its 0xBD18D75C lists hold indices into them (0 1 2 for three options).
            foreach (var member in info.Members)
            {
                if (member.Type is not (Gta6PsoType.AtArray or Gta6PsoType.AtArrayLarge or Gta6PsoType.AtArray32 or Gta6PsoType.AtArray32Owned)
                    || Gta6Pso.Element(member) is not { Type: Gta6PsoType.Struct } element || pso.Struct(element.Extra) is not { } slotInfo
                    || slotInfo.Members.FirstOrDefault(m => m.NameHash == OptionsMember && m.Type is Gta6PsoType.AtArray or Gta6PsoType.AtArrayLarge
                        or Gta6PsoType.AtArray32 or Gta6PsoType.AtArray32Owned) is not { } options
                    || Gta6Pso.Element(options) is not { Type: Gta6PsoType.Struct } optionElement || pso.Struct(optionElement.Extra) is not { } optionInfo
                    || optionInfo.Members.FirstOrDefault(m => m.NameHash == ModMember && m.Type is Gta6PsoType.StringHash or Gta6PsoType.PartialStringHash) is not { } mod)
                    continue;
                var slotMember = slotInfo.Members.FirstOrDefault(m => m.NameHash == SlotMember && m.Type is Gta6PsoType.StringHash or Gta6PsoType.PartialStringHash);
                long header = Abs(item.Block, item.Offset + member.Offset);
                var (slotCount, slotPointer) = ArrayHeader(data, header, member.Type);
                if (slotCount == 0 || pso.Resolve(slotPointer) is not { } slotsAt)
                    continue;
                long firstSlot = Abs(slotsAt.Block, slotsAt.Offset);
                var keptSlots = new List<byte[]>();
                for (int s = 0; s < slotCount; s++)
                {
                    long slotAt = firstSlot + (long)s * slotInfo.Size;
                    uint slot = slotMember == null ? 0 : BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)(slotAt + slotMember.Offset)));
                    var (optionCount, optionPointer) = ArrayHeader(data, slotAt + options.Offset, options.Type);
                    var mods = new List<uint>();
                    long firstOption = 0;
                    if (optionCount > 0 && pso.Resolve(optionPointer) is { } optionsAt)
                    {
                        firstOption = Abs(optionsAt.Block, optionsAt.Offset);
                        mods = [.. Enumerable.Range(0, (int)optionCount).Select(o => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)(firstOption + (long)o * optionInfo.Size + mod.Offset))))];
                    }
                    if (slot == CargoSlot || !blank && mods.Count > 0 && mods.All(remove.Contains))
                    {
                        droppedSlots.Add($"generator 0x{itemName:X8} slot {(slot == CargoSlot ? "cargo" : $"0x{slot:X8}")} (options {string.Join(", ", mods.Select(kinds.Describe))})");
                        continue;
                    }
                    for (int o = 0; blank && o < mods.Count; o++)
                        if (remove.Contains(mods[o]))
                        {
                            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan((int)(firstOption + (long)o * optionInfo.Size + mod.Offset)), Gta6VehicleGenerators.NoMod);
                            blanked.Add($"{kinds.Describe(mods[o])} in generator 0x{itemName:X8} slot 0x{slot:X8}");
                        }
                    keptSlots.Add(data.AsSpan((int)slotAt, slotInfo.Size).ToArray());
                }
                if (keptSlots.Count == slotCount)
                    continue;
                for (int s = 0; s < keptSlots.Count; s++)
                    keptSlots[s].CopyTo(data.AsSpan((int)(firstSlot + (long)s * slotInfo.Size)));
                SetArrayCount(data, header, member.Type, (uint)keptSlots.Count);
                generators++;
            }
        }
        if (log == null)
            return;
        log.Add($"{name}: strip: {fromLists.Values.Sum()} names taken out of {lists} lists, {droppedSlots.Count} spawn generator slots dropped from {generators} generators, " +
            $"{cleared.Count} cargo fields cleared, {keptFields.Count} fields naming a removed mod kept (its body has its own parts and no load).");
        foreach (var group in fromLists.GroupBy(m => kinds.Of(m.Key)).OrderBy(g => g.Key, StringComparer.Ordinal))
            log.Add($"{name}: strip: taken out of lists, {group.Key}: {string.Join(", ", group.OrderBy(m => m.Key).Select(m => $"{kinds.Describe(m.Key).Split(" [")[0]} x{m.Value}"))}.");
        foreach (string option in blanked)
            log.Add($"{name}: strip: option left empty, {option}.");
        foreach (string slot in droppedSlots)
            log.Add($"{name}: strip: dropped {slot}.");
        foreach (string field in cleared)
            log.Add($"{name}: strip: cleared {field}.");
        foreach (string field in keptFields)
            log.Add($"{name}: strip: kept (not cargo) {field}.");
    }

    static string ItemKind(uint type) => type switch
    {
        ConfigType => "config",
        PresetType => "spawn generator",
        SpecType => "spec",
        PartType => "part recipe",
        _ => $"item of type 0x{type:X8}",
    };

    static readonly uint OptionsMember = GtaHash.Joaat("options"), ModMember = GtaHash.Joaat("mod"), SlotMember = GtaHash.Joaat("slot");

    // An array member's element count and data pointer (see Gta6PsoType: AtArray and AtArrayLarge {T* data; count ...},
    // AtArray32 {u32 count; u32 capacity; T* data}).
    internal static (uint Count, ulong Pointer) ArrayHeader(byte[] data, long header, Gta6PsoType type) => type switch
    {
        Gta6PsoType.AtArray => (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)header + 8)), BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan((int)header))),
        Gta6PsoType.AtArrayLarge => (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)header + 8)), BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan((int)header))),
        _ => (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)header)), BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan((int)header + 8))),
    };

    internal static void SetArrayCount(byte[] data, long header, Gta6PsoType type, uint count)
    {
        if (type == Gta6PsoType.AtArray)
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan((int)header + 8), (ushort)count);
        else if (type == Gta6PsoType.AtArrayLarge)
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan((int)header + 8), count);
        else
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan((int)header), count);
    }

    /// <summary>Makes an array hold <paramref name="count"/> elements from another place of its file: its count, its capacity and its pointer.</summary>
    internal static void SetArray(byte[] data, long header, Gta6PsoType type, uint count, int block, int offset)
    {
        SetArrayCount(data, header, type, count);
        var (capacityAt, pointerAt) = type is Gta6PsoType.AtArray ? (10, 0) : type is Gta6PsoType.AtArrayLarge ? (12, 0) : (4, 8);
        if (type == Gta6PsoType.AtArray)
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan((int)header + capacityAt), checked((ushort)count));
        else
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan((int)header + capacityAt), count);
        var pointer = data.AsSpan((int)header + pointerAt);
        BinaryPrimitives.WriteUInt64LittleEndian(pointer, BinaryPrimitives.ReadUInt64LittleEndian(pointer) & 1UL << 63 | (ulong)offset << 20 | (uint)block);
    }

    /// <summary>The vehicle metadata manifest with <paramref name="entries"/> added to its merged files (inline atStrings).</summary>
    public static byte[] AddMerged(byte[] manifest, IReadOnlyList<string> entries, List<string>? log = null)
    {
        var pso = Gta6Pso.Load(manifest);
        if (pso.ChecksumValid != true)
            throw new InvalidDataException("The vehicle metadata manifest's checksum does not match.");
        var root = pso.Blocks[pso.RootIndex - 1];
        var member = pso.Struct(root.TypeHash)?.Members.FirstOrDefault(m => m.NameHash == MergedList && m.Offset == MergedListAt)
            ?? throw new InvalidDataException("The vehicle metadata manifest has no list of merged files.");
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(manifest.AsSpan(root.Offset + MergedListAt));
        ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(manifest.AsSpan(root.Offset + MergedListAt + 8));
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var target = pso.Resolve(pointer) ?? throw new InvalidDataException("The merged files list is empty.");
        for (int i = 0; i < count; i++)
            existing.Add(pso.AtString(pso.Block(target.Block).Slice(target.Offset + i * 16, 16)));
        var added = entries.Where(e => !existing.Contains(e)).ToList();
        if (added.Count == 0)
            return manifest;
        int block = target.Block;
        if (target.Offset + count * 16 != pso.Blocks[block - 1].Length)
            throw new InvalidDataException("The merged files list does not end its block.");
        var bytes = new List<byte>();
        foreach (string entry in added)
        {
            var text = Encoding.UTF8.GetBytes(entry);
            if (text.Length > 15)
                throw new NotSupportedException($"{entry} is too long for an inline atString.");
            var item = new byte[16];
            text.CopyTo(item, 0);
            item[15] = (byte)(0x80 | text.Length);
            bytes.AddRange(item);
        }
        var data = Gta6VehicleRegistry.GrowBlocks(manifest, pso, new() { [block] = bytes });
        var rebuilt = Gta6Pso.Load(data);
        var newRoot = rebuilt.Blocks[rebuilt.RootIndex - 1];
        uint total = checked(count + (uint)added.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(newRoot.Offset + MergedListAt), total);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(newRoot.Offset + MergedListAt + 4), total);
        Gta6Pso.UpdateChecksum(data);
        var check = Gta6Pso.Load(data);
        if (check.ChecksumValid != true)
            throw new InvalidDataException("The edited manifest's checksum does not verify.");
        log?.Add($"Vehicle metadata manifest: {string.Join(", ", added)} added to the merged files ({total} now).");
        return data;
    }
}

/// <summary>
/// What an emergency model's vehicleinfo keeps for its light bar (see <see cref="Gta6SirenPlan"/>): the donor's roof siren
/// mounts (part models, path hashes of their entries), the body bone they hang from instead of the chassis (joaat; null
/// keeps the chassis), and the common light bar mods (<see cref="Gta6VehicleMetadata.LightBarMods"/>), which every config
/// and preset then fits.
/// </summary>
public sealed record Gta6SirenFit(IReadOnlySet<ulong> Mounts, uint? Anchor, IReadOnlySet<uint> BarMods);
