using System.Globalization;
using System.Text;
using OpenSix.Core.Formats.Meta;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Writes a GTA VI resource that has no metadata schema of its own (the animation helpers: joint limits, frame filters,
/// secondary motion, motions, ...) as XML in the style OpenSix's PSO and metadata XML use: two-space indents, numbers in a
/// <c>value</c> attribute, vectors as <c>x</c>/<c>y</c>/<c>z</c> attributes, arrays of <c>Item</c>s, unknown hashes as
/// <c>0x…</c>. A part that cannot be read is written as an empty element with an <c>unreadable</c> attribute and listed in
/// the document's issues, so the rest of the file is still shown.
/// </summary>
sealed class Gta6ResourceXml
{
    readonly StringBuilder output = new();
    readonly List<string> issues = [];
    readonly Stack<string> open = new();

    public Gta6AnimationNames Names { get; }

    public Gta6ResourceXml(Gta6AnimationNames names) => Names = names;

    public Gta6PsoDocument Finish()
    {
        if (open.Count != 0)
            throw new InvalidOperationException("An XML element was left open.");
        return new Gta6PsoDocument([.. MetaXmlWriter.Utf8WithBom.GetPreamble(),
            .. Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"no\"?>\r\n" + output)], issues);
    }

    // ------------------------------------------------------------------ elements

    static string Escape(string text) => text.IndexOfAny(['&', '<', '>', '"']) < 0 ? text :
        text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");

    public static string Attr(string name, string value) => $" {name}=\"{Escape(value)}\"";

    public static string Attr(string name, float value) => Attr(name, Float(value));

    public static string Attr(string name, long value) => Attr(name, value.ToString(CultureInfo.InvariantCulture));

    public static string Float(float value) => MetaXmlWriter.FormatFloat(value);

    public static string Hex(uint value) => $"0x{value:X8}";

    void Indent() => output.Append(' ', open.Count * 2);

    public void Open(string name, string attributes = "")
    {
        Indent();
        output.Append('<').Append(name).Append(attributes).Append(">\r\n");
        open.Push(name);
    }

    public void Close()
    {
        string name = open.Pop();
        Indent();
        output.Append("</").Append(name).Append(">\r\n");
    }

    public void Empty(string name, string attributes = "")
    {
        Indent();
        output.Append('<').Append(name).Append(attributes).Append("/>\r\n");
    }

    public void Text(string name, string? text, string attributes = "")
    {
        if (string.IsNullOrEmpty(text))
        {
            Empty(name, attributes);
            return;
        }
        Indent();
        output.Append('<').Append(name).Append(attributes).Append('>').Append(Escape(text)).Append("</").Append(name).Append(">\r\n");
    }

    public void Value(string name, float value) => Empty(name, Attr("value", value));

    public void Value(string name, long value) => Empty(name, Attr("value", value));

    public void Value(string name, bool value) => Empty(name, Attr("value", value ? "true" : "false"));

    /// <summary>A number whose bits matter more than its value (flags, signatures), as <c>0x…</c>.</summary>
    public void HexValue(string name, uint value) => Empty(name, Attr("value", Hex(value)));

    /// <summary>A joaat hash: its name when one is known, otherwise <c>0x…</c>; nothing for 0.</summary>
    public void Hash(string name, uint hash) => Text(name, HashText(hash));

    public string HashText(uint hash) => hash == 0 ? "" : Names.Hash(hash) ?? Hex(hash);

    /// <summary>An archive path hash: the path when it is known, otherwise <c>0x…</c> in 16 digits.</summary>
    public void PathHash(string name, ulong hash) => Text(name, hash == 0 ? "" : Names.Path(hash) ?? $"0x{hash:X16}");

    /// <summary>A bone id: the bone's name when it is known, otherwise <c>0x…</c>; nothing for 0 (the root or mover).</summary>
    public void Bone(string name, uint id) => Text(name, BoneText(id));

    public string BoneText(uint id) => id == 0 ? "" : Names.Bone(id) ?? Hex(id);

    public void Vector(string name, float x, float y) => Empty(name, Attr("x", x) + Attr("y", y));

    public void Vector(string name, float x, float y, float z) => Empty(name, Attr("x", x) + Attr("y", y) + Attr("z", z));

    public void Vector(string name, float x, float y, float z, float w) => Empty(name, Attr("x", x) + Attr("y", y) + Attr("z", z) + Attr("w", w));

    /// <summary>Numbers as RAGE writes plain arrays: <c>content="float_array"</c>, <paramref name="perLine"/> to a line.</summary>
    public void Floats(string name, IReadOnlyList<float> values, int perLine = 8) =>
        Array(name, "float_array", values.Count, perLine, i => Float(values[i]));

    public void Integers(string name, IReadOnlyList<long> values, int perLine = 16) =>
        Array(name, "int_array", values.Count, perLine, i => values[i].ToString(CultureInfo.InvariantCulture));

    public void HexIntegers(string name, IReadOnlyList<uint> values, int perLine = 8) =>
        Array(name, "int_array", values.Count, perLine, i => Hex(values[i]));

    void Array(string name, string content, int count, int perLine, Func<int, string> item)
    {
        if (count == 0)
        {
            Empty(name, Attr("content", content));
            return;
        }
        Open(name, Attr("content", content));
        for (int start = 0; start < count; start += perLine)
        {
            Indent();
            for (int i = start; i < Math.Min(count, start + perLine); i++)
                output.Append(i == start ? "" : " ").Append(item(i));
            output.Append("\r\n");
        }
        Close();
    }

    /// <summary>
    /// Data whose layout is not known, as 32-bit words in hexadecimal (eight to a line), with the offset it starts at in the
    /// resource; pointers show as <c>0x5…</c>/<c>0x6…</c> words.
    /// </summary>
    public void Raw(string name, ReadOnlySpan<byte> data, long offset)
    {
        var words = new uint[data.Length / 4];
        for (int i = 0; i < words.Length; i++)
            words[i] = Gta6Resource.U32(data[(i * 4)..]);
        var attributes = Attr("offset", $"0x{offset:X}") + Attr("content", "int_array");
        if (words.Length == 0)
        {
            Empty(name, attributes);
            return;
        }
        Open(name, attributes);
        for (int start = 0; start < words.Length; start += 8)
        {
            Indent();
            for (int i = start; i < Math.Min(words.Length, start + 8); i++)
                output.Append(i == start ? "" : " ").Append(Hex(words[i]));
            output.Append("\r\n");
        }
        Close();
    }

    /// <summary>
    /// Writes a part of the file; when it cannot be read, whatever it wrote is dropped and replaced by an empty element
    /// with an <c>unreadable</c> attribute, and the reason is added to the issues.
    /// </summary>
    public void Part(string name, Action write)
    {
        int mark = output.Length, depth = open.Count;
        try
        {
            write();
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            output.Length = mark;
            while (open.Count > depth)
                open.Pop();
            Empty(name, Attr("unreadable", error.Message));
            issues.Add($"{name}: {error.Message}");
        }
    }

    /// <summary>Adds an issue without dropping anything (a value outside the range the format is known to use).</summary>
    public void Issue(string message) => issues.Add(message);
}
