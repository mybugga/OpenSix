using System.Globalization;
using System.Numerics;

namespace OpenSix.Core.Formats.GtaIv;

public static partial class NavmeshOpenFormats
{
    sealed record Node(int Line, string[] Tokens, List<Node>? Children);
    readonly record struct SourceLine(int Number, string Text);

    static List<Node> ReadDocument(string text)
    {
        var lines = new List<SourceLine>();
        using var input = new StringReader(text);
        string? line;
        int number = 0;
        while ((line = input.ReadLine()) != null)
        {
            number++;
            int comment = line.IndexOf("//", StringComparison.Ordinal);
            var content = (comment < 0 ? line : line[..comment]).Trim();
            if (content.Length == 0 || content[0] == '#')
                continue;
            var rest = content.AsSpan();
            while (!rest.IsEmpty)
            {
                int brace = rest.IndexOfAny('{', '}');
                var portion = (brace < 0 ? rest : rest[..brace]).Trim();
                if (!portion.IsEmpty)
                    lines.Add(new SourceLine(number, portion.ToString()));
                if (brace < 0)
                    break;
                lines.Add(new SourceLine(number, rest[brace].ToString()));
                rest = rest[(brace + 1)..];
            }
        }

        if (lines.Count < 3 || !Tokens(lines[0].Text.TrimStart('\uFEFF')).SequenceEqual(Tokens(VersionLine), StringComparer.OrdinalIgnoreCase) ||
            lines[1].Text != "{")
            throw new InvalidDataException("The descriptor is missing the version 1 ONV header and body.");
        int index = 2;
        var body = ReadBlock(lines, ref index, 0);
        if (index != lines.Count)
            throw new InvalidDataException($"ONV line {lines[index].Number}: Extra data follows the document.");
        return body;
    }

    static List<Node> ReadBlock(List<SourceLine> source, ref int index, int depth)
    {
        if (depth > MaxSectorDepth + 4)
            throw new InvalidDataException("The ONV descriptor is nested too deeply.");
        var nodes = new List<Node>();
        while (index < source.Count)
        {
            var line = source[index++];
            if (line.Text == "}")
                return nodes;
            if (line.Text == "{")
                throw new InvalidDataException($"ONV line {line.Number}: A block has no field name.");
            List<Node>? children = null;
            if (index < source.Count && source[index].Text == "{")
            {
                index++;
                children = ReadBlock(source, ref index, depth + 1);
            }
            nodes.Add(new Node(line.Number, Tokens(line.Text), children));
        }
        throw new InvalidDataException("The ONV descriptor has an unclosed block.");
    }

    static string[] Tokens(string line) => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    static Dictionary<string, Node> Fields(List<Node> nodes, params string[] required)
    {
        var fields = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in nodes)
        {
            string name = node.Tokens[0];
            if (!required.Contains(name, StringComparer.OrdinalIgnoreCase))
                throw Error(node, $"Unexpected field '{name}'.");
            if (!fields.TryAdd(name, node))
                throw Error(node, $"Duplicate field '{name}'.");
        }
        foreach (string name in required)
            if (!fields.ContainsKey(name))
                throw new InvalidDataException($"The ONV descriptor is missing '{name}'.");
        return fields;
    }

    static List<Node> Group(Node node) => node.Children is { } group && node.Tokens.Length == 1 ? group :
        throw Error(node, $"'{node.Tokens[0]}' requires a block.");

    static bool IsNull(Node node) =>
        node.Children == null && node.Tokens.Length == 2 && node.Tokens[1].Equals("null", StringComparison.OrdinalIgnoreCase);

    static byte[] Rows(Node node, int stride, int columns, EncodeRow encode, int maximum = int.MaxValue)
    {
        int count = ReadArrayCount(node, Math.Min(maximum, 0x10000000 / stride));
        var rows = node.Children ?? [];
        if (rows.Count != count || rows.Any(row => row.Children != null || row.Tokens.Length != columns))
            throw Error(node, $"Expected {count} rows with {columns} values each.");
        var bytes = new byte[count * stride];
        Span<int> values = stackalloc int[columns];
        for (int row = 0; row < rows.Count; row++)
        {
            for (int column = 0; column < columns; column++)
                values[column] = Int(rows[row], rows[row].Tokens[column]);
            encode(values, bytes.AsSpan(row * stride, stride));
        }
        return bytes;
    }

    static byte[] Indices(Node node, int maximum = int.MaxValue)
    {
        int count = ReadArrayCount(node, Math.Min(maximum, 0x10000000 / 2));
        var lines = node.Children ?? [];
        if (lines.Any(line => line.Children != null || line.Tokens.Length > 15) ||
            lines.Sum(line => (long)line.Tokens.Length) != count)
            throw Error(node, $"Expected {count} indices grouped into lines of up to 15.");
        var indices = new byte[count * 2];
        int offset = 0;
        foreach (var line in lines)
            foreach (string token in line.Tokens)
            {
                PutHalf(indices.AsSpan(offset), CheckedRange(Int(line, token), ushort.MaxValue));
                offset += 2;
            }
        return indices;
    }

    static int ReadArrayCount(Node node, int maximum)
    {
        if (node.Tokens.Length != 2)
            throw Error(node, $"'{node.Tokens[0]}' requires an array count.");
        int count = Int(node, node.Tokens[1]);
        if (count < 0 || count > maximum)
            throw Error(node, "The array count exceeds the WNV limit.");
        return count;
    }

    static uint Value(Node node) => node.Children == null && node.Tokens.Length == 2 && TryUInt(node.Tokens[1], out uint value) ?
        value : throw Error(node, $"'{node.Tokens[0]}' requires an unsigned integer.");

    static int Int(Node node, string token)
    {
        if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
            return value;
        if (TryUInt(token, out uint unsigned) && unsigned <= int.MaxValue)
            return (int)unsigned;
        throw Error(node, $"'{token}' is not an integer in the supported range.");
    }

    static bool TryUInt(string token, out uint value)
    {
        var digits = token.AsSpan();
        if (digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return uint.TryParse(digits[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        if (digits.StartsWith("$", StringComparison.Ordinal))
            return uint.TryParse(digits[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        return uint.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    static Vector4 Vector(Node node)
    {
        if (node.Children != null || node.Tokens.Length is not (4 or 5))
            throw Error(node, $"'{node.Tokens[0]}' requires three or four components.");
        return new Vector4(Finite(node, 1), Finite(node, 2), Finite(node, 3), node.Tokens.Length == 5 ? Finite(node, 4) : float.NaN);
    }

    static float Finite(Node node, int index) =>
        float.TryParse(node.Tokens[index], NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && float.IsFinite(value) ?
            value : throw Error(node, $"'{node.Tokens[index]}' is not a finite number.");

    static InvalidDataException Error(Node node, string message) => new($"ONV line {node.Line}: {message}");
}
