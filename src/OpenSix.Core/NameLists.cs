using System.IO.Compression;
using System.Text;

namespace OpenSix.Core;

/// <summary>
/// The name lists OpenSix keeps in the Names folder of its data folder (GTA VI archive paths, bone names, script
/// tables). They come from the user's own game files and are never shipped. A local build can embed the user's lists
/// (the opt-in <c>OpenSixEmbedNames</c> MSBuild switch, see <c>EmbeddedNames.targets</c>); a list in the Names folder is
/// then read from the user's file when there is one, else from the embedded copy, else there is none. Builds without
/// the switch embed nothing.
/// </summary>
public static class NameLists
{
    /// <summary>The manifest resource name of an embedded list is this, the list's file name and <c>.gz</c>.</summary>
    public const string ResourcePrefix = "OpenSix.Names.";
    const string ResourceSuffix = ".gz";

    /// <summary>The folder the lists are kept in.</summary>
    public static string Folder => Path.Combine(AppDataFolder.Path, "Names");

    /// <summary>The file names of the lists embedded in this build; none without the switch.</summary>
    public static IReadOnlyList<string> Embedded { get; } = typeof(NameLists).Assembly.GetManifestResourceNames()
        .Where(name => name.StartsWith(ResourcePrefix, StringComparison.Ordinal) && name.EndsWith(ResourceSuffix, StringComparison.Ordinal))
        .Select(name => name[ResourcePrefix.Length..^ResourceSuffix.Length])
        .ToArray();

    /// <summary>The embedded copy of a list, decompressed, or null when this build has none.</summary>
    public static Stream? OpenEmbedded(string fileName) => OpenEmbedded(typeof(NameLists).Assembly.GetManifestResourceStream, fileName);

    /// <summary>The list <paramref name="fileName"/> from a set of manifest resources, decompressed, or null.</summary>
    internal static Stream? OpenEmbedded(Func<string, Stream?> resources, string fileName) =>
        resources(ResourcePrefix + fileName + ResourceSuffix) is { } stream ? new GZipStream(stream, CompressionMode.Decompress) : null;

    /// <summary>
    /// Opens a list: the file at <paramref name="path"/> when it exists; for a list in the Names folder, else the
    /// embedded copy of the same name; else null.
    /// </summary>
    public static Stream? Open(string path) => Open(path, InFolder(path) ? OpenEmbedded : null);

    /// <summary>Opens the file at <paramref name="path"/> when it exists, else what <paramref name="embedded"/> gives for its file name.</summary>
    internal static Stream? Open(string path, Func<string, Stream?>? embedded)
    {
        if (File.Exists(path))
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        return embedded?.Invoke(Path.GetFileName(path));
    }

    /// <summary>True when <see cref="Open(string)"/> finds the list, in the user's file or the embedded copy.</summary>
    public static bool Exists(string path) => File.Exists(path) || (InFolder(path) && Embedded.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase));

    /// <summary>True when the list <see cref="Open(string)"/> finds is the embedded copy.</summary>
    public static bool IsEmbedded(string path) => !File.Exists(path) && Exists(path);

    /// <summary>The lines of a list (see <see cref="Open(string)"/>); none when it is missing or can't be read.</summary>
    public static string[] ReadAllLines(string path) => ReadAllLines(path, InFolder(path) ? OpenEmbedded : null);

    internal static string[] ReadAllLines(string path, Func<string, Stream?>? embedded)
    {
        try
        {
            using var stream = Open(path, embedded);
            if (stream == null)
                return [];
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var lines = new List<string>();
            while (reader.ReadLine() is { } line)
                lines.Add(line);
            return [.. lines];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return [];
        }
    }

    /// <summary>The first line of a list, or null.</summary>
    public static string? ReadFirstLine(string path)
    {
        try
        {
            using var stream = Open(path);
            if (stream == null)
                return null;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadLine();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>True for a path directly in the Names folder: only those lists fall back to an embedded copy.</summary>
    static bool InFolder(string path)
    {
        if (Embedded.Count == 0)
            return false;
        try
        {
            string? folder = Path.GetDirectoryName(Path.GetFullPath(path));
            return folder != null && string.Equals(folder.TrimEnd('\\', '/'), Path.GetFullPath(Folder).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
