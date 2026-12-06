using System.Buffers.Binary;
using System.Text;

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
