using System.Buffers.Binary;
using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// The ped texture registries (<c>packs/base/models/metaped_textures_&lt;archive&gt;.psin</c>): a map of texture hash to
/// {properties, guid, two lists, average colour 0x8E9261BB, flag 0xB03B6E39}. The game uses a part texture a kit names
/// only when it is listed here (a texture added to a texture database alone is not drawn). The flag is set for masks (the
/// linear formats) and not for colour maps (the sRGB ones). Normal maps have a map of their own, where both are zero.
/// </summary>
public static class Gta6TextureRegistry
{
    /// <summary>The root map of colour maps and masks.</summary>
    public const uint TextureMap = 0x4EEB5CCD;
    /// <summary>The root map of normal maps (of the 1,602 the game's kits name, one is in <see cref="TextureMap"/>).</summary>
    public const uint NormalMap = 0xEBC1D7A8;
    const uint AverageColour = 0x8E9261BB, MaskFlag = 0xB03B6E39;

    /// <summary>The registry file of a metaped archive (<c>metapeds_s</c> -> <c>packs/base/models/metaped_textures_s</c>, hashed without the extension).</summary>
    public static string FileOf(string archive) => "packs/base/models/" + archive.Replace("metapeds_", "metaped_textures_", StringComparison.Ordinal);

    /// <summary>A texture to list: a colour map with its average colour (0xAABBGGRR), or a normal map.</summary>
    public sealed record ListedTexture(ulong Hash, uint Colour, bool Normal);

    /// <summary>
    /// A copy of a registry file with these textures listed, colour maps and normal maps each in their own map (a texture
    /// already listed gets the new colour). Each entry is modelled on the map's first plain one, key and guid replaced.
    /// </summary>
    public static byte[] AddTextures(byte[] file, IReadOnlyList<ListedTexture> textures)
    {
        foreach (var kind in textures.GroupBy(t => t.Normal))
        {
            uint map = kind.Key ? NormalMap : TextureMap;
            ulong modelOn = Plain(file, map);
            file = AddModelled(file, map, [.. kind.Select(t => new ModelledEntry(modelOn, t.Hash,
                new Dictionary<ulong, ulong> { [modelOn] = t.Hash }, kind.Key ? null : t.Colour))]);
        }
        return file;
    }

    /// <summary>
    /// A new entry of a registry map: a copy of <see cref="ModelOn"/>'s with every 64-bit value in <see cref="Swaps"/>
    /// replaced. One with a colour is a colour map's: its mask flag is cleared.
    /// </summary>
    public sealed record ModelledEntry(ulong ModelOn, ulong Key, IReadOnlyDictionary<ulong, ulong> Swaps, uint? Colour = null);

    /// <summary>
    /// A copy of a registry file whose root swiss map <paramref name="map"/> has these entries (an entry already there is
    /// replaced). Each is a copy of its model's slot (its lists shared with the model's, as the slot only points at them)
    /// with the swapped values, put in the table as the game places keys: control byte key &amp; 0x7F, home group
    /// (key &gt;&gt; 7) % groups, the next group when that one is full. The size, count and checksum stay.
    /// </summary>
    public static byte[] AddModelled(byte[] file, uint map, IReadOnlyList<ModelledEntry> entries)
    {
        file = Room(file, map, entries.Select(e => e.Key).Distinct().ToList());
        var pso = Gta6Pso.Load(file);
        var node = Gta6PsoNode.Root(pso).Field(map);
        var (headerBlock, headerAt) = node.Location;
        int header = pso.Blocks[headerBlock - 1].Offset + headerAt;
        uint groups = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(header));
        ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(file.AsSpan(header + 8));
        var target = pso.Resolve(pointer) ?? throw new InvalidDataException("The map has no data.");
        var group = pso.Struct(pso.Blocks[target.Block - 1].TypeHash)!;
        var (control, slots) = (group.Members[0], group.Members[1]);
        var slotMember = Gta6Pso.Element(slots);
        int stride = pso.SizeOf(slotMember);
        int tableAt = pso.Blocks[target.Block - 1].Offset + target.Offset;
        int ControlAt(int g, int j) => tableAt + g * group.Size + control.Offset + j;
        int SlotAt(int g, int j) => tableAt + g * group.Size + slots.Offset + j * stride;
        // The value's colour and mask flag members (texture registries), relative to the slot.
        var pair = pso.Struct(slotMember.Extra) ?? throw new InvalidDataException("The map's slots are not pairs.");
        var valueMember = pair.Members[1];
        int MemberAt(uint name) => pso.Struct(valueMember.Extra)?.Members.FirstOrDefault(m => m.NameHash == name) is { } member
            ? valueMember.Offset + member.Offset : -1;
        int colourAt = MemberAt(AverageColour), maskAt = MemberAt(MaskFlag);

        var output = (byte[])file.Clone();
        (int G, int J)? Find(ulong key)
        {
            for (int g = 0; g < groups; g++)
                for (int j = 0; j < 16; j++)
                    if ((output[ControlAt(g, j)] & 0x80) == 0 && BinaryPrimitives.ReadUInt64LittleEndian(output.AsSpan(SlotAt(g, j))) == key)
                        return (g, j);
            return null;
        }
        foreach (var entry in entries)
        {
            var model = Find(entry.ModelOn) ?? throw new InvalidDataException($"The registry has no 0x{entry.ModelOn:X16} to model entries on.");
            var slot = output.AsSpan(SlotAt(model.G, model.J), stride).ToArray();
            for (int at = 0; at + 8 <= stride; at += 8)
                if (entry.Swaps.TryGetValue(BinaryPrimitives.ReadUInt64LittleEndian(slot.AsSpan(at)), out ulong swapped))
                    BinaryPrimitives.WriteUInt64LittleEndian(slot.AsSpan(at), swapped);
            BinaryPrimitives.WriteUInt64LittleEndian(slot, entry.Key);
            if (colourAt >= 0 && entry.Colour is uint colour)
                BinaryPrimitives.WriteUInt32LittleEndian(slot.AsSpan(colourAt), colour);
            if (maskAt >= 0 && entry.Colour != null)
                slot[maskAt] = 0;
            if (Find(entry.Key) is not { } place)
            {
                int home = (int)((entry.Key >> 7) % groups);
                place = (-1, -1);
                for (int step = 0; step < groups && place.G < 0; step++)
                {
                    int g = (home + step) % (int)groups;
                    for (int j = 0; j < 16; j++)
                        if ((output[ControlAt(g, j)] & 0x80) != 0)
                        {
                            place = (g, j);
                            break;
                        }
                }
                if (place.G < 0)
                    throw new InvalidOperationException("The registry is full.");
                output[ControlAt(place.G, place.J)] = (byte)(entry.Key & 0x7F);
            }
            slot.CopyTo(output, SlotAt(place.G, place.J));
        }
        // The checksum is kept as it was (so the file's other compressed chunks stay byte for byte): six bytes of the first
        // empty slot after the last change, which the game never reads, are set to make it come out the same. The count
        // stays too (lookups go by the control bytes), as it lies after the slots.
        int lastChange = LastDifference(output, file);
        int free = -1;
        for (int g = 0; g < groups && free < 0; g++)
            for (int j = 0; j < 16 && free < 0; j++)
                if ((output[ControlAt(g, j)] & 0x80) != 0 && SlotAt(g, j) > lastChange)
                    free = SlotAt(g, j);
        // With no empty slot after the last change the checksum is made again: the registries are written whole (redirected),
        // so keeping the other compressed chunks byte for byte is only a nicety.
        if (free < 0)
            Gta6Pso.UpdateChecksum(output);
        else
            Gta6AddonPeds.KeepChecksum(output, file, [free + 8, free + 9, free + 10, free + 11, free + 12, free + 13]);
        if (Gta6Pso.Load(output).ChecksumValid != true)
            throw new InvalidOperationException("The edited registry's checksum does not verify.");
        return output;
    }

    // A swiss table never filled past 7/8: a lookup of a key it doesn't hold ends at a group with an empty slot, and the
    // small registries (metapeds_l 55 of 64, metapeds_head_fb 23 of 32) filled up after a few dozen addon peds ("the
    // registry is full", 2026-12-13). With too little room the table is made again with twice the groups (or more),
    // every key placed as the game places it (home group (key >> 7) % groups, the next group when that one is full,
    // control byte key & 0x7F), and its header's group count and item count set; the file grows by the new groups.
    static byte[] Room(byte[] file, uint map, IReadOnlyList<ulong> keys)
    {
        var pso = Gta6Pso.Load(file);
        var root = Gta6PsoNode.Root(pso);
        var (headerBlock, headerAt) = root.Field(map).Location;
        int header = pso.Blocks[headerBlock - 1].Offset + headerAt;
        uint groups = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(header));
        ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(file.AsSpan(header + 8));
        var target = pso.Resolve(pointer) ?? throw new InvalidDataException("The map has no data.");
        var group = pso.Struct(pso.Blocks[target.Block - 1].TypeHash)!;
        var (control, slots) = (group.Members[0], group.Members[1]);
        int stride = pso.SizeOf(Gta6Pso.Element(slots));
        int tableAt = pso.Blocks[target.Block - 1].Offset + target.Offset;
        var used = new List<(ulong Key, byte[] Slot)>();
        for (int g = 0; g < groups; g++)
            for (int j = 0; j < 16; j++)
                if ((file[tableAt + g * group.Size + control.Offset + j] & 0x80) == 0)
                {
                    int slot = tableAt + g * group.Size + slots.Offset + j * stride;
                    used.Add((BinaryPrimitives.ReadUInt64LittleEndian(file.AsSpan(slot)), file.AsSpan(slot, stride).ToArray()));
                }
        var present = used.Select(u => u.Key).ToHashSet();
        long wanted = used.Count + keys.Count(k => !present.Contains(k));
        if (wanted * 8 <= groups * 16L * 7)
            return file;
        uint newGroups = groups;
        while (wanted * 8 > newGroups * 16L * 7)
            newGroups *= 2;
        var table = new byte[newGroups * group.Size];
        for (int g = 0; g < newGroups; g++)
            table.AsSpan(g * group.Size + control.Offset, 16).Fill(0x80);
        foreach (var (key, slot) in used)
        {
            int home = (int)((key >> 7) % newGroups);
            bool placed = false;
            for (int step = 0; step < newGroups && !placed; step++)
            {
                int g = (int)((home + step) % newGroups);
                for (int j = 0; j < 16 && !placed; j++)
                    if (table[g * group.Size + control.Offset + j] == 0x80)
                    {
                        table[g * group.Size + control.Offset + j] = (byte)(key & 0x7F);
                        slot.CopyTo(table, g * group.Size + slots.Offset + j * stride);
                        placed = true;
                    }
            }
        }
        // Other maps whose tables share the block (texture registries keep two there) move with the change.
        var headers = root.Members().Where(m => m.Value.Member?.Type == Gta6PsoType.SwissMap)
            .Select(m => pso.Blocks[m.Value.Location.Block - 1].Offset + m.Value.Location.Offset + 8).ToList();
        var output = Gta6Pso.SpliceBlock(file, target.Block, target.Offset, (int)(groups * group.Size), table,
            headers.Where(h => h != header + 8));
        // The header may lie after the table's block; find it again in the new file.
        var check = Gta6Pso.Load(output);
        var (newHeaderBlock, newHeaderAt) = Gta6PsoNode.Root(check).Field(map).Location;
        int newHeader = check.Blocks[newHeaderBlock - 1].Offset + newHeaderAt;
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(newHeader), newGroups);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(newHeader + 4), (uint)used.Count);
        Gta6Pso.UpdateChecksum(output);
        return output;
    }

    /// <summary>The parts map of a metaped archive's part registry (<c>packs/base/models/metapeds_s.psin</c>).</summary>
    public const uint PartMap = 0xD66228BE;

    /// <summary>
    /// A copy of a part registry (<c>packs/base/models/metapeds_&lt;x&gt;</c>, which lists every part of the archive with its
    /// <c>+hi</c>/<c>+lo</c> levels and tags) with new parts, each listed like the part it was built on, under its own
    /// names (the game draws a part a kit names only when it is listed here).
    /// </summary>
    public static byte[] AddParts(byte[] file, IReadOnlyList<(string Template, string Name)> parts) =>
        AddModelled(file, PartMap, [.. parts.Select(p => new ModelledEntry(Rpf9Names.Hash(p.Template), Rpf9Names.Hash(p.Name),
            new Dictionary<ulong, ulong>
            {
                [Rpf9Names.Hash(p.Template)] = Rpf9Names.Hash(p.Name),
                [Rpf9Names.Hash(p.Template + "+hi")] = Rpf9Names.Hash(p.Name + "+hi"),
                [Rpf9Names.Hash(p.Template + "+lo")] = Rpf9Names.Hash(p.Name + "+lo"),
            }))]);

    static int LastDifference(byte[] a, byte[] b)
    {
        for (int i = a.Length - 1; i >= 0; i--)
            if (a[i] != b[i])
                return i;
        return -1;
    }

    /// <summary>The key of a map's first entry with no properties and empty lists (one to model new entries on).</summary>
    static ulong Plain(byte[] file, uint map)
    {
        var pso = Gta6Pso.Load(file);
        foreach (var item in Gta6PsoNode.Root(pso).Field(map).Items())
            if (item.Value.Members().All(m => m.Value.Member is not { } member || !IsContainer(member.Type) || !m.Value.Items().Any()))
                return item.Key.UInt64;
        throw new InvalidDataException("The registry has no plain entry.");
    }

    static bool IsContainer(Gta6PsoType type) => type is Gta6PsoType.SwissMap or Gta6PsoType.SwissSet or Gta6PsoType.AtArray or
        Gta6PsoType.AtArrayLarge or Gta6PsoType.AtArray32 or Gta6PsoType.AtArray32Owned or Gta6PsoType.OpenHashMap or Gta6PsoType.BinaryMap or
        Gta6PsoType.SmallSet;

    /// <summary>Every used slot of a root swiss map: group, position in it, control byte, the key's first 8 bytes.</summary>
    public static IReadOnlyList<(int Group, int Slot, byte Control, ulong Key)> Slots(byte[] data, uint map)
    {
        var pso = Gta6Pso.Load(data);
        var node = Gta6PsoNode.Root(pso).Field(map);
        var (block, at) = node.Location;
        var header = pso.Block(block)[at..];
        uint groups = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header);
        ulong pointer = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(header[8..]);
        var target = pso.Resolve(pointer) ?? throw new InvalidDataException("No table data.");
        var group = pso.Struct(pso.Blocks[target.Block - 1].TypeHash)!;
        var (control, slots) = (group.Members[0], group.Members[1]);
        int stride = pso.SizeOf(Gta6Pso.Element(slots));
        var bytes = pso.Block(target.Block);
        var result = new List<(int, int, byte, ulong)>();
        for (int g = 0; g < groups; g++)
        {
            int start = target.Offset + g * group.Size;
            for (int j = 0; j < 16; j++)
            {
                byte c = bytes[start + control.Offset + j];
                if ((c & 0x80) == 0)
                    result.Add((g, j, c, System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(bytes[(start + slots.Offset + j * stride)..])));
            }
        }
        return result;
    }

    /// <summary>The file's root members (type, raw header, item count) and blocks, for inspection.</summary>
    public static IReadOnlyList<string> Describe(byte[] data)
    {
        var pso = Gta6Pso.Load(data);
        var lines = new List<string> { $"checksum valid {pso.ChecksumValid}, blocks {pso.Blocks.Count}" };
        foreach (var (name, node) in Gta6PsoNode.Root(pso).Members())
        {
            var (block, at) = node.Location;
            var span = pso.Block(block);
            var raw = span.Slice(at, Math.Min(24, span.Length - at)).ToArray();
            lines.Add($"member {name:X8} type {node.Member?.Type} at block {block}+0x{at:X}: {Convert.ToHexString(raw)} items {node.Items().Count()}");
        }
        // The texture map's slot layout.
        var map = Gta6PsoNode.Root(pso).Field(TextureMap);
        var (mb, ma) = map.Location;
        var target = pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(pso.Block(mb)[(ma + 8)..]))!.Value;
        var group = pso.Struct(pso.Blocks[target.Block - 1].TypeHash)!;
        var slotMember = Gta6Pso.Element(group.Members[1]);
        var pair = pso.Struct(slotMember.Extra)!;
        lines.Add($"group size {group.Size}, control at {group.Members[0].Offset}, slots at {group.Members[1].Offset}, stride {pso.SizeOf(slotMember)}; table block {target.Block}+0x{target.Offset:X}");
        foreach (var m in pair.Members)
            lines.Add($"  pair member {m.NameHash:X8} {m.Type} at {m.Offset} size {pso.SizeOf(m)}");
        foreach (var m in pso.Struct(pair.Members[1].Extra)?.Members ?? [])
            lines.Add($"    value member {m.NameHash:X8} {m.Type} at {m.Offset} size {pso.SizeOf(m)}");
        for (int i = 0; i < pso.Blocks.Count; i++)
            lines.Add($"block {i + 1}: offset 0x{pso.Blocks[i].Offset:X} type {pso.Blocks[i].TypeHash:X8} {pso.Block(i + 1).Length} bytes");
        return lines;
    }
}
