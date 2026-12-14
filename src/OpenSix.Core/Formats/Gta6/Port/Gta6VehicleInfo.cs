using System.Buffers.Binary;
using System.Text;
using OpenSix.Core.Archives.Rpf9;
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
/// (bumpers, racks...) stay the donor's.
/// </remarks>
public static class Gta6VehicleInfo
{
    /// <summary>The manifest member listing the merged metadata files (an array of atStrings) and its root offset.</summary>
    public const uint MergedList = 0xBDA5F9F5;
    public const string ManifestPath = "033f4000.psin";
    const int MergedListAt = 0x80, NameAt = 0x08;

    /// <summary>The addon's own entry name in <c>vehicle_metadata.rpf</c> (a root entry, as the merged files are; under 16 characters).</summary>
    public static string EntryName(string name) => $"o6v_{(uint)Rpf9Names.Hash(name.ToLowerInvariant()):x8}";

    /// <param name="shared">Names the common metadata refers to (shared slot definitions, which every vehicle repeats): kept.</param>
    public static byte[] Copy(byte[] donorInfo, ulong flags, string donor, string name, IReadOnlyDictionary<uint, uint> files,
        IReadOnlySet<uint>? shared = null, List<string>? log = null, IReadOnlySet<uint>? removeMods = null,
        uint? nameLabel = null, uint? makeLabel = null)
    {
        donor = donor.ToLowerInvariant();
        name = name.ToLowerInvariant();
        var data = (byte[])donorInfo.Clone();
        var pso = Gta6Pso.LoadResource(donorInfo, flags);
        var fields = Gta6PsoFields.Of(pso);
        long At(Gta6PsoField f) => pso.Blocks[f.Block - 1].Offset + f.At;

        // Every item's name, from the root list's items (a structure with a 32-bit name at +8).
        var names = new Dictionary<uint, uint>();
        var root = pso.Blocks[pso.RootIndex - 1];
        var rootInfo = pso.Struct(root.TypeHash)!;
        var listMember = rootInfo.Members.First(m => m.Type is Gta6PsoType.AtArray32 or Gta6PsoType.AtArray32Owned);
        var list = pso.Block(pso.RootIndex).Slice(listMember.Offset, 16);
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(list);
        if (pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(list[8..])) is { } items)
            for (int i = 0; i < count; i++)
            {
                ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(pso.Block(items.Block).Slice(items.Offset + i * 8, 8));
                if (pso.Resolve(pointer) is not { } item || pso.Struct(pso.Blocks[item.Block - 1].TypeHash) is not { } info)
                    continue;
                if (info.Members.FirstOrDefault(m => m.Offset == NameAt) is not { Type: Gta6PsoType.StringHash })
                    continue;
                uint old = BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(item.Block).Slice(item.Offset + NameAt, 4));
                if (old != 0 && shared?.Contains(old) != true)
                    names.TryAdd(old, 0);
            }
        foreach (uint old in names.Keys.ToList())
        {
            uint fresh = GtaHash.Joaat($"{name}/{old:x8}");
            while (fresh == 0 || names.ContainsKey(fresh) || names.ContainsValue(fresh))
                fresh++;
            names[old] = fresh;
        }

        ulong donorHash = Rpf9Names.Hash(donor), addonHash = Rpf9Names.Hash(name);
        int renamed = 0, models = 0, keys = 0, swapped = 0, strings = 0;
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
                    if (bytes.Length > end - text)
                        throw new NotSupportedException($"The addon's name {name} is longer than {donor}'s; names in a copied vehicleinfo can't grow yet.");
                    Array.Clear(data, (int)text, end - (int)text);
                    bytes.CopyTo(data, (int)text);
                    strings++;
                    break;
                }
            }
        }
        log?.Add($"{name}: vehicleinfo copied from {donor}: {names.Count} items renamed ({renamed} references; {count - names.Count} shared kept), {models} model hashes, " +
            $"{keys} keys, {swapped} metadata files, {strings} names.");
        StripDonorParts(data, flags, addonHash, name, log);
        // The donor's own cargo slots too (its vehicleinfo defines some besides the shared ones; renamed with the rest).
        if (removeMods != null)
        {
            var remove = new HashSet<uint>(removeMods);
            var current = Gta6Pso.LoadResource(data, flags);
            if (current.Struct(SlotType) is { } slotInfo && slotInfo.Members.FirstOrDefault(m => m.NameHash == GtaHash.Joaat("slot")) is { } slotMember)
                foreach (int block in Enumerable.Range(1, current.Blocks.Count).Where(b => current.Blocks[b - 1].TypeHash == SlotType))
                {
                    var bytes = current.Block(block);
                    for (int at = 0; at + slotInfo.Size <= bytes.Length; at += slotInfo.Size)
                        if (BinaryPrimitives.ReadUInt32LittleEndian(bytes[(at + slotMember.Offset)..]) == GtaHash.Joaat("cargo"))
                            remove.Add(BinaryPrimitives.ReadUInt32LittleEndian(bytes[(at + NameAt)..]));
                }
            RemoveMods(data, flags, remove, name, log);
        }
        // The name and make the game shows: text labels, the make in the model-info record (vehicleMakeName), the name in the
        // vehicle's name record (type 0x78814510, which every config and preset names by key, FB1F80FF): its member 73B59518
        // (contender's 0xC79273DF, "Contender" in 0094b010.zldbmt) and its gameName (joaat of the model name, also a label in
        // global.zldbmt). The configs' and presets' FB1F80FF (also joaat of the donor's name) stays: set to the addon's, the
        // spawn crashed at +0x54d0809 (read 0x8), with the name record's gameName changed alike or not (2026-12-13).
        uint donorName = fields.Where(f => f.Member.Owner.Hash == Gta6VehicleMetadata.ModelInfoType && f.Member.NameHash == GameNameMember)
            .Select(f => BinaryPrimitives.ReadUInt32LittleEndian(donorInfo.AsSpan((int)At(f)))).FirstOrDefault();
        foreach (var field in fields.Where(f => f.Type == Gta6PsoType.StringHash))
        {
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(donorInfo.AsSpan((int)At(field)));
            uint? label = field.Member.NameHash switch
            {
                GameNameMember when value == donorName && donorName != 0 => nameLabel,
                NameLabelMember when value != 0 => nameLabel,
                MakeNameMember when field.Member.Owner.Hash == Gta6VehicleMetadata.ModelInfoType => makeLabel,
                _ => null,
            };
            if (label is uint fresh)
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan((int)At(field)), fresh);
        }

        // The copy reads back as the addon's.
        var check = Gta6Pso.LoadResource(data, flags);
        var modelInfo = Gta6PsoFields.Of(check).FirstOrDefault(f => f.Type == Gta6PsoType.StringPointer && f.Member.Owner.Hash == Gta6VehicleMetadata.ModelInfoType && f.Member.Offset == NameAt);
        if (modelInfo == null || check.PointedString(BinaryPrimitives.ReadUInt64LittleEndian(check.Block(modelInfo.Block).Slice(modelInfo.At, 8))) != name)
            throw new InvalidDataException($"The copied vehicleinfo's model-info record doesn't name {name}.");
        return data;
    }

    public const uint PartType = 0x77F2B89E, SlotType = 0x0CAEF606;
    const uint GameNameMember = 0x120E5836, MakeNameMember = 0x3DB8DF3E, NameLabelMember = 0x73B59518;
    const int PartModelAt = 0x20, SlotElementsAt = 0x20;

    // The donor's own parts (bumpers, bull bars, racks, steps, its bed...: part recipes whose model isn't the addon's) taken
    // out of every slot's elements, in place (the list keeps its storage, its count shrinks): the addon's body has its own,
    // and the donor's were fitted around it. Only the chassis (the addon's own model) stays.
    static void StripDonorParts(byte[] data, ulong flags, ulong addonHash, string name, List<string>? log)
    {
        var pso = Gta6Pso.LoadResource(data, flags);
        long Abs(int block, int at) => pso.Blocks[block - 1].Offset + at;
        var items = new List<(uint Type, int Block, int Offset)>();
        var listMember = pso.Struct(pso.Blocks[pso.RootIndex - 1].TypeHash)!.Members.First(m => m.Type is Gta6PsoType.AtArray32 or Gta6PsoType.AtArray32Owned);
        var list = pso.Block(pso.RootIndex).Slice(listMember.Offset, 16);
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(list);
        if (pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(list[8..])) is not { } at)
            return;
        for (int i = 0; i < count; i++)
            if (pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(pso.Block(at.Block).Slice(at.Offset + i * 8, 8))) is { } item)
                items.Add((pso.Blocks[item.Block - 1].TypeHash, item.Block, item.Offset));
        var foreign = new HashSet<uint>();
        foreach (var (type, block, offset) in items.Where(i => i.Type == PartType))
            if (BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan((int)Abs(block, offset + PartModelAt))) != addonHash)
                foreign.Add(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)Abs(block, offset + NameAt))));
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
        }
        log?.Add($"{name}: {removed} of the donor's own parts taken out of {slots} slots ({foreign.Count} part recipes of other models).");
    }

    // Names taken out of every list of names the root items hold (configs' and presets' mods...), in place: the list keeps
    // its storage, its count shrinks.
    static void RemoveMods(byte[] data, ulong flags, IReadOnlySet<uint> remove, string name, List<string>? log)
    {
        var pso = Gta6Pso.LoadResource(data, flags);
        long Abs(int block, int at) => pso.Blocks[block - 1].Offset + at;
        var listMember = pso.Struct(pso.Blocks[pso.RootIndex - 1].TypeHash)!.Members.First(m => m.Type is Gta6PsoType.AtArray32 or Gta6PsoType.AtArray32Owned);
        var list = pso.Block(pso.RootIndex).Slice(listMember.Offset, 16);
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(list);
        if (pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(list[8..])) is not { } at)
            return;
        int removed = 0, lists = 0;
        for (int i = 0; i < count; i++)
        {
            if (pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(pso.Block(at.Block).Slice(at.Offset + i * 8, 8))) is not { } item
                || pso.Struct(pso.Blocks[item.Block - 1].TypeHash) is not { } info)
                continue;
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
                    if (!remove.Contains(value))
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
                removed += (int)elements - kept.Count;
                lists++;
            }
        }
        log?.Add($"{name}: {removed} shared parts and cargo taken out of {lists} lists (its body has its own).");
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
