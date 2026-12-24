using System.Buffers.Binary;
using System.Text;
using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A GTA VI localized text database (<c>.zldbmt</c>, resource type 111, in <c>data/lang/&lt;language&gt;_final.rpf</c>):
/// PSO metadata whose root holds one swiss-table map from a label hash to an entry with a UTF-8 string (subtitles and
/// other dialogue lines, with inline <c>~...~</c> markup). The text is stored plainly in a character block.
/// </summary>
public sealed class Gta6TextDatabase
{
    public IReadOnlyList<(uint Hash, string Text)> Entries { get; }

    Gta6TextDatabase(List<(uint, string)> entries) => Entries = entries;

    /// <summary>
    /// Reads the labels and strings when the metadata has a text database's shape: a root structure holding one map
    /// (swiss table) of string hashes to strings, or to pointers to structures holding a string. Null otherwise.
    /// </summary>
    public static Gta6TextDatabase? TryRead(Gta6Pso pso)
    {
        var root = pso.Struct(pso.Blocks[pso.RootIndex - 1].TypeHash);
        if (root is not { Members.Count: 1 } || root.Members[0] is not { Type: Gta6PsoType.SwissMap } map)
            return null;
        var entries = map.Owner.Entries;
        int keyIndex = (int)(map.Extra & 0xFFFF), valueIndex = (int)(map.Extra >> 16);
        if (keyIndex >= entries.Count || valueIndex >= entries.Count || entries[keyIndex].Type != Gta6PsoType.StringHash)
            return null;
        var value = entries[valueIndex];
        if (!IsString(value) && value.Type != Gta6PsoType.Pointer)
            return null;

        var header = pso.Block(pso.RootIndex).Slice(map.Offset, 16);
        uint groups = BinaryPrimitives.ReadUInt32LittleEndian(header), count = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        var result = new List<(uint, string)>((int)Math.Min(count, 1 << 20));
        if (count == 0)
            return new Gta6TextDatabase(result);
        var (slot, used) = pso.SwissTableSlots(BinaryPrimitives.ReadUInt64LittleEndian(header[8..]), groups);
        if (used.Count != count || pso.Struct(slot.Extra) is not { Members.Count: 2 } pair)
            throw new InvalidDataException("The text database's map is invalid.");
        foreach (var (block, at) in used)
        {
            var data = pso.Block(block);
            uint hash = BinaryPrimitives.ReadUInt32LittleEndian(data[(at + pair.Members[0].Offset)..]);
            result.Add((hash, Text(pso, pair.Members[1], block, at + pair.Members[1].Offset)));
        }
        return new Gta6TextDatabase(result);
    }

    static readonly string[] Languages =
        ["american", "brazilian", "chinesesimp", "chinesetrad", "french", "german", "italian", "japanese", "korean", "mexican", "polish", "russian", "spanish"];

    /// <summary>
    /// The languages' archives in data.rpf, in its order, with their paths in its table. The languages known are found
    /// without a name list too; one the game gets later is found when the list has it.
    /// </summary>
    public static List<(string Path, Rpf9Entry Entry)> LanguageArchives(Rpf9Archive data)
    {
        const string end = "_final";
        var known = Languages.Select(language => $"data/lang/{language}{end}").ToDictionary(path => Rpf9Names.Hash(path));
        var found = new List<(string, Rpf9Entry)>();
        foreach (var entry in data.Entries.Where(e => e.IsArchive))
            if (entry.NameHash is ulong hash && known.TryGetValue(hash, out var path))
                found.Add((path, entry));
            else if (entry.Path.EndsWith(end + ".rpf", StringComparison.OrdinalIgnoreCase))
                found.Add((entry.Path[..^4], entry));
        return found;
    }

    /// <summary>
    /// A text database (inflated resource data) with <paramref name="labels"/> added (or, for labels it has, their text
    /// replaced), in place of nothing it holds: the entries (16 bytes, a string pointer at +8) and their text go in two new
    /// blocks after the data, the block table (with them) after those, all in the spare room of the system section, and
    /// each label in a free slot of the map. The map is the game's swiss table keyed by the label itself: its group is
    /// (label &gt;&gt; 7) mod the group count (then the next groups in turn), its control byte label &amp; 0x7F (global.zldbmt:
    /// 36,819 of 36,888 labels sit in their first group). Pointers are a block index and an offset in it (offset &lt;&lt; 20).
    /// When the system section has too little room (the item text has 8 bytes), it grows: the new blocks go after the old
    /// data, or at the boundary of the section's two memory chunks when they would cross it, and the page map's chunk
    /// count follows (as <see cref="Gta6Pso.AppendToResourceBlock"/> grows a block).
    /// </summary>
    /// <returns>The data and its page flags (the given ones unless the system section grew).</returns>
    public static (byte[] Data, ulong Flags) AddLabels(byte[] data, ulong flags, IReadOnlyDictionary<uint, string> labels)
    {
        var pso = Gta6Pso.LoadResource(data, flags);
        if (TryRead(pso) == null)
            throw new InvalidDataException("The resource is not a text database.");
        var output = (byte[])data.Clone();
        var resource = new Gta6Resource(data, flags);
        long systemSize = resource.SystemSize;
        var header = data.AsSpan(0, 0x60);
        int structCount = BinaryPrimitives.ReadUInt16LittleEndian(header[0x48..]), enumCount = BinaryPrimitives.ReadUInt16LittleEndian(header[0x4A..]);
        int blockCount = BinaryPrimitives.ReadUInt16LittleEndian(header[0x4C..]);

        // The end of everything the data holds.
        long end = 0x60;
        void Extend(long at, long length) => end = Math.Max(end, at + length);
        long structs = resource.Pointer(header[0x28..], optional: true), enums = resource.Pointer(header[0x30..], optional: true);
        long table = resource.Pointer(header[0x38..]);
        if (structs >= 0)
            for (int i = 0; i < structCount; i++)
            {
                Extend(structs + i * 32, 32);
                int members = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)(structs + i * 32 + 30)));
                if (members > 0)
                    Extend(resource.Pointer(data.AsSpan((int)(structs + i * 32 + 16), 8)), members * 16L);
            }
        if (enums >= 0)
            for (int i = 0; i < enumCount; i++)
            {
                Extend(enums + i * 24, 24);
                long values = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)(enums + i * 24 + 16)));
                if (values > 0)
                    Extend(resource.Pointer(data.AsSpan((int)(enums + i * 24 + 8), 8)), values * 16);
            }
        Extend(table, blockCount * 16L);
        foreach (var block in pso.Blocks)
            Extend(block.Offset, block.Length);

        var root = pso.Struct(pso.Blocks[pso.RootIndex - 1].TypeHash)!;
        var map = root.Members[0];
        long mapAt = pso.Blocks[pso.RootIndex - 1].Offset + map.Offset;
        uint groups = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)mapAt)), count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)mapAt + 4));
        var storage = pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan((int)mapAt + 8))) ?? throw new InvalidDataException("The text database's map has no data.");
        var group = pso.Struct(pso.Blocks[storage.Block - 1].TypeHash)!;
        var (control, slots) = (group.Members[0], group.Members[1]);
        var slot = Gta6Pso.Element(slots);
        int stride = pso.SizeOf(slot);
        var pair = pso.Struct(slot.Extra)!;
        if (map.Owner.Entries[(int)(map.Extra >> 16)].Type != Gta6PsoType.Pointer)
            throw new NotSupportedException("Only text databases whose labels point to entries can take new labels.");
        // The entry and text types, from a label the map has.
        var (_, used) = pso.SwissTableSlots(BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan((int)mapAt + 8)), groups);
        if (used.Count == 0)
            throw new NotSupportedException("An empty text database can't take new labels yet.");
        var sample = pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(pso.Block(used[0].Block)[(used[0].Offset + pair.Members[1].Offset)..]))
            ?? throw new InvalidDataException("A label of the text database points nowhere.");
        uint entryType = pso.Blocks[sample.Block - 1].TypeHash;
        var entryInfo = pso.Struct(entryType) ?? throw new InvalidDataException("The text database's entry type is unknown.");
        var textMember = entryInfo.Members.First(m => m.Type == Gta6PsoType.StringPointer);
        var sampleText = pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(pso.Block(sample.Block)[(sample.Offset + textMember.Offset)..]))
            ?? throw new InvalidDataException("A text database entry has no text.");
        uint charsType = pso.Blocks[sampleText.Block - 1].TypeHash;

        // New blocks: the entries, then the text, then the block table.
        var ordered = labels.ToList();
        var text = new List<byte>();
        var textOffsets = new List<int>();
        foreach (var (_, value) in ordered)
        {
            textOffsets.Add(text.Count);
            text.AddRange(Encoding.UTF8.GetBytes(value));
            text.Add(0);
        }
        long entriesAt = 0, textAt = 0, tableAt = 0, newEnd = 0;
        void Place(long from)
        {
            entriesAt = (from + 15) & ~15L;
            textAt = (entriesAt + ordered.Count * (long)entryInfo.Size + 15) & ~15L;
            tableAt = (textAt + text.Count + 15) & ~15L;
            newEnd = tableAt + (blockCount + 2) * 16L;
        }
        Place(end);
        ulong newFlags = flags;
        if (newEnd > systemSize)
        {
            long newSystem = 0;
            for (int round = 0; round < 4; round++)
            {
                newSystem = (newEnd + 15) & ~15L;
                var chunks = Archives.Rpf9.Rpf9Archive.ResourceChunks(newSystem);
                long boundary = chunks.Count > 1 ? chunks[0] : 0;
                if (boundary == 0 || entriesAt >= boundary || newEnd <= boundary)
                    break;
                Place(boundary);
            }
            if (newSystem > 0x0FFFFFFF)
                throw new NotSupportedException("The text database's system section can't grow that large.");
            output = new byte[newSystem + (data.Length - systemSize)];
            data.AsSpan(0, (int)systemSize).CopyTo(output);
            data.AsSpan((int)systemSize).CopyTo(output.AsSpan((int)newSystem));
            long pageMap = resource.Pointer(data.AsSpan(0x08, 8), optional: true);
            if (pageMap >= 0)
                output[pageMap + 8] = (byte)Archives.Rpf9.Rpf9Archive.ResourceChunks(newSystem).Count;
            newFlags = (flags & 0xFFFF_FFFF_0000_000FUL) | (ulong)newSystem;
        }
        int entriesBlock = blockCount + 1, textBlock = blockCount + 2;
        for (int i = 0; i < ordered.Count; i++)
        {
            long entry = entriesAt + i * (long)entryInfo.Size;
            Array.Clear(output, (int)entry, entryInfo.Size);
            BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan((int)(entry + textMember.Offset)), (ulong)textOffsets[i] << 20 | (uint)textBlock);
        }
        text.ToArray().CopyTo(output, textAt);
        data.AsSpan((int)table, blockCount * 16).CopyTo(output.AsSpan((int)tableAt));
        void Record(int index, uint type, long at, long length)
        {
            var record = output.AsSpan((int)(tableAt + index * 16L), 16);
            BinaryPrimitives.WriteUInt32LittleEndian(record, type);
            BinaryPrimitives.WriteUInt32LittleEndian(record[4..], (uint)length);
            BinaryPrimitives.WriteUInt64LittleEndian(record[8..], 0x5000_0000UL | (ulong)at);
        }
        Record(blockCount, entryType, entriesAt, ordered.Count * (long)entryInfo.Size);
        Record(blockCount + 1, charsType, textAt, text.Count);
        BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan(0x38), 0x5000_0000UL | (ulong)tableAt);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(0x4C), (ushort)(blockCount + 2));

        // Each label in its slot: its own when the map has it, else the first free one from its group on.
        long groupsAt = pso.Blocks[storage.Block - 1].Offset + storage.Offset;
        for (int i = 0; i < ordered.Count; i++)
        {
            uint label = ordered[i].Key;
            ulong pointer = (ulong)(i * entryInfo.Size) << 20 | (uint)entriesBlock;
            long place = -1;
            for (uint step = 0; step < groups && place < 0; step++)
            {
                long at = groupsAt + (long)((label >> 7) % groups + step) % groups * group.Size;
                for (int j = 0; j < 16 && place < 0; j++)
                {
                    byte c = output[at + control.Offset + j];
                    long slotAt = at + slots.Offset + j * stride;
                    if ((c & 0x80) == 0 && BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan((int)(slotAt + pair.Members[0].Offset))) == label)
                        place = slotAt;
                }
                for (int j = 0; j < 16 && place < 0; j++)
                    if (output[at + control.Offset + j] == 0x80)
                    {
                        output[at + control.Offset + j] = (byte)(label & 0x7F);
                        place = at + slots.Offset + j * stride;
                        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan((int)(place + pair.Members[0].Offset)), label);
                        count++;
                    }
            }
            if (place < 0)
                throw new InvalidDataException("The text database's map is full.");
            BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan((int)(place + pair.Members[1].Offset)), pointer);
        }
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan((int)mapAt + 4), count);
        return (output, newFlags);
    }

    static bool IsString(Gta6PsoMember member) =>
        member.Type is Gta6PsoType.StringPointer or Gta6PsoType.AtString or Gta6PsoType.StringMember;

    static string Text(Gta6Pso pso, Gta6PsoMember member, int block, int at)
    {
        var data = pso.Block(block)[at..];
        switch (member.Type)
        {
            case Gta6PsoType.StringPointer:
                return pso.PointedString(BinaryPrimitives.ReadUInt64LittleEndian(data));
            case Gta6PsoType.AtString:
                return pso.AtString(data[..16]);
            case Gta6PsoType.StringMember:
                return Gta6Pso.CString(data[..(int)member.Extra]);
        }
        // A pointer to an entry structure: its first string member.
        if (pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(data)) is not { } target)
            return "";
        var entry = pso.Struct(pso.Blocks[target.Block - 1].TypeHash);
        var text = entry?.Members.FirstOrDefault(IsString) ??
            throw new InvalidDataException("A text database entry holds no string.");
        if (target.Offset + entry.Size > pso.Block(target.Block).Length)
            throw new InvalidDataException("A text database entry extends beyond its data block.");
        return Text(pso, text, target.Block, target.Offset + text.Offset);
    }

    /// <summary>
    /// The entries as "label = text" lines with a blank line after each, the layout of OpenSix's GTA V text tables;
    /// ordered by label (ordinal), so unnamed <c>0x…</c> labels come first. Line breaks in the text are written as <c>\n</c>.
    /// </summary>
    public string ToText(Func<uint, string?>? resolveLabel = null)
    {
        var labelled = Entries.Select(entry => (Label: resolveLabel?.Invoke(entry.Hash) ?? FormattableString.Invariant($"0x{entry.Hash:X8}"), entry.Text))
            .OrderBy(entry => entry.Label, StringComparer.Ordinal);
        var output = new StringBuilder();
        foreach (var (label, text) in labelled)
            output.Append(label).Append(" = ").Append(text.Replace("\r", "\\r").Replace("\n", "\\n")).Append("\r\n\r\n");
        return output.ToString();
    }
}
