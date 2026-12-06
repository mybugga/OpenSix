using System.Text;

namespace OpenSix.Core.Formats.MaxPayne3;

/// <summary>Indexed surface names from the installed Max Payne 3 materials table.</summary>
public sealed class MaxPayneCollisionMaterials
{
    readonly string?[] names;

    MaxPayneCollisionMaterials(string?[] names) => this.names = names;

    public string? FindName(byte id) => id < names.Length ? names[id] : null;

    public static MaxPayneCollisionMaterials Read(Stream data)
    {
        using var input = new StreamReader(data, Encoding.Latin1, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        _ = input.ReadLine(); // The first physical row is the table header.
        var names = new List<string?>();
        while (names.Count <= byte.MaxValue && input.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#'))
                continue;

            // Native lookup is the zero-based index of each data row, independent of its remaining columns.
            string row = line.Replace('\t', ' ').Trim();
            int end = row.IndexOf(' ');
            names.Add(end > 0 ? row[..end].ToUpperInvariant() : null);
        }
        return new(names.ToArray());
    }
}
