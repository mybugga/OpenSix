using OpenSix.Core.Crypto;

namespace OpenSix.Core.Archives.Rpf7;

/// <summary>
/// Resolves a path such as <c>E:\GTA V\update\update.rpf\x64\data\gameconfig.xml</c> that may pass through
/// any number of nested archives.
/// </summary>
public sealed class Rpf7Path : IDisposable
{
    readonly List<Rpf7Archive> opened = [];
    bool OwnsArchives { get; init; } = true;

    /// <summary>The innermost archive the path reaches.</summary>
    public Rpf7Archive Archive => opened[^1];

    /// <summary>The outer archive's physical file path.</summary>
    public string DiskPath { get; private init; } = null!;

    /// <summary>The entry the path points at; the root directory when the path ends at an archive.</summary>
    public Rpf7Entry Entry { get; private set; } = null!;

    public static Rpf7Path Open(string fullPath, GtaVKeys? keys) => OpenCore(fullPath, path => Rpf7Archive.Open(path, keys));

    public static Rpf7Path OpenWithConsoleKeys(string fullPath, GtaVKeys? keys, string keyDirectory,
        string? gameEncryptionKeyPath = null, bool enterArchive = true) =>
        OpenCore(fullPath, path => Rpf7Archive.OpenWithConsoleKeys(path, keys, keyDirectory, gameEncryptionKeyPath), enterArchive);

    /// <summary>Opens an entry as a file, including nested archive files, and disposes its archives with the stream.</summary>
    public static Stream OpenFileWithConsoleKeys(string fullPath, GtaVKeys? keys, string keyDirectory,
        out bool isResource, out Rpf7Platform platform, string? gameEncryptionKeyPath = null)
    {
        var location = OpenWithConsoleKeys(fullPath, keys, keyDirectory, gameEncryptionKeyPath, enterArchive: false);
        try
        {
            if (location.Entry is not Rpf7File file)
                throw new InvalidDataException("Specify a file within an RPF7 archive.");
            isResource = file is Rpf7ResourceFile;
            platform = location.Archive.Platform;
            return location.Archive.OpenFile(file, location.Dispose);
        }
        catch
        {
            location.Dispose();
            throw;
        }
    }

    internal static Rpf7Path OpenCore(string fullPath, Func<string, Rpf7Archive> open, bool enterArchive = true,
        Func<Rpf7Archive, Rpf7BinaryFile, Rpf7Archive>? openNested = null, bool ownsArchives = true)
    {
        string absolute = Path.GetFullPath(fullPath.Replace('\\', Path.DirectorySeparatorChar));
        string root = Path.GetPathRoot(absolute)!;
        var parts = absolute[root.Length..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        int consumed = 0;
        string diskPath = root;
        for (int i = 0; i < parts.Length; i++)
        {
            diskPath = Path.Combine(diskPath, parts[i]);
            if (Rpf7Archive.IsArchiveName(parts[i]) && File.Exists(diskPath))
            {
                consumed = i + 1;
                break;
            }
        }
        if (consumed == 0)
            throw new FileNotFoundException($"No .rpf archive found in path: {fullPath}");

        var result = new Rpf7Path { DiskPath = diskPath, OwnsArchives = ownsArchives };
        Rpf7Archive Enter(Rpf7BinaryFile entry) => openNested == null
            ? result.Archive.OpenNested(entry) : openNested(result.Archive, entry);
        try
        {
            result.opened.Add(open(diskPath));
            result.Entry = result.Archive.Root;
            for (int i = consumed; i < parts.Length; i++)
            {
                if (result.Entry is Rpf7BinaryFile nested && Rpf7Archive.IsArchiveName(nested.Name))
                {
                    result.opened.Add(Enter(nested));
                    result.Entry = result.Archive.Root;
                }
                if (result.Entry is not Rpf7Directory dir)
                    throw new FileNotFoundException($"{parts[i]} not found: {result.Entry.Path} is a file.");
                result.Entry = dir.Children.FirstOrDefault(c => string.Equals(c.Name, parts[i], StringComparison.OrdinalIgnoreCase))
                    ?? throw new FileNotFoundException($"{parts[i]} not found in {result.Archive.Name}\\{dir.Path}");
            }
            if (enterArchive && result.Entry is Rpf7BinaryFile last && Rpf7Archive.IsArchiveName(last.Name))
            {
                result.opened.Add(Enter(last));
                result.Entry = result.Archive.Root;
            }
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (OwnsArchives)
            for (int i = opened.Count - 1; i >= 0; i--)
                opened[i].Dispose();
        opened.Clear();
    }
}
