using System.Text;
using System.Text.RegularExpressions;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Crypto;

namespace OpenSix.Core.Formats.Meta;

/// <summary>
/// Learns names for meta files from the user's own game: every file and folder name inside the archives (models,
/// textures, maps and so on are named after their files) and the identifiers and values found in the game's XML and
/// text data files. The result is a plain list, one name per line.
/// </summary>
public static partial class MetaNameHarvester
{
    static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".meta", ".xml", ".dat", ".ipl", ".ide", ".txt", ".ini", ".cfg", ".csv", ".gfx.xml",
    };

    const int MaxTextSize = 4 << 20;

    [GeneratedRegex(@"[A-Za-z_][A-Za-z0-9_]{1,127}")]
    private static partial Regex Identifier();

    [GeneratedRegex(@">([^<>\s]{1,128})<")]
    private static partial Regex ElementText();

    [GeneratedRegex(@"=""([^""\s]{1,128})""")]
    private static partial Regex AttributeValue();

    /// <summary>Walks every archive under <paramref name="gameFolder"/> and returns the names found.</summary>
    public static HashSet<string> Harvest(string gameFolder, GtaVKeys? keys, IProgress<string>? progress = null, CancellationToken cancel = default)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var archives = Directory.EnumerateFiles(gameFolder, "*.rpf", SearchOption.AllDirectories).ToList();
        for (int i = 0; i < archives.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            progress?.Report($"{i + 1}/{archives.Count}: {Path.GetRelativePath(gameFolder, archives[i])}");
            try
            {
                using var archive = Rpf7Archive.Open(archives[i], keys);
                Walk(archive, names, cancel);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
            {
                // Unreadable archives (missing keys, damaged files) just contribute nothing.
            }
        }
        return names;
    }

    static void Walk(Rpf7Archive archive, HashSet<string> names, CancellationToken cancel)
    {
        foreach (var entry in archive.Entries.Skip(1))
        {
            cancel.ThrowIfCancellationRequested();
            AddFileName(entry.Name, names);
            if (entry is not Rpf7File file)
                continue;
            if (file is Rpf7BinaryFile binary && Rpf7Archive.IsArchiveName(binary.Name) && !binary.IsCompressed && !binary.IsEncrypted)
            {
                try
                {
                    using var nested = archive.OpenNested(binary);
                    Walk(nested, names, cancel);
                }
                catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException)
                {
                }
                continue;
            }
            if (file is Rpf7BinaryFile text && IsText(text.Name) && text.UncompressedSize <= MaxTextSize)
            {
                try
                {
                    AddText(Encoding.UTF8.GetString(archive.ReadBinary(text)), names);
                }
                catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException)
                {
                }
            }
        }
    }

    static bool IsText(string name) => TextExtensions.Contains(Path.GetExtension(name));

    /// <summary>A file name gives its name without the extension (and the full name, for names with dots).</summary>
    static void AddFileName(string name, HashSet<string> names)
    {
        if (name.Length == 0)
            return;
        names.Add(name);
        int dot = name.IndexOf('.');
        if (dot > 0)
            names.Add(name[..dot]);
        int last = name.LastIndexOf('.');
        if (last > 0 && last != dot)
            names.Add(name[..last]);
    }

    /// <summary>Identifiers, element texts and attribute values of an XML or text data file.</summary>
    public static void AddText(string text, HashSet<string> names)
    {
        foreach (Match m in Identifier().Matches(text))
            names.Add(m.Value);
        foreach (Match m in ElementText().Matches(text))
            names.Add(m.Groups[1].Value);
        foreach (Match m in AttributeValue().Matches(text))
            names.Add(m.Groups[1].Value);
    }

    /// <summary>Writes the names (sorted, one per line) to <paramref name="path"/>.</summary>
    public static void Save(IEnumerable<string> names, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllLines(path, names.Where(name => !name.Any(char.IsControl)).Order(StringComparer.Ordinal), new UTF8Encoding(false));
    }
}
