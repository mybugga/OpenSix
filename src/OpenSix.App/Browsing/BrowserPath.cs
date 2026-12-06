using System.IO;

namespace OpenSix.App.Browsing;

internal static class BrowserPath
{
    internal static string? GetFullPath(string path, string? basePath = null)
    {
        path = path.Trim().Trim('"').Replace('|', Path.DirectorySeparatorChar);
        if (string.IsNullOrWhiteSpace(path))
            return null;
        try
        {
            return basePath == null ? Path.GetFullPath(path) : Path.GetFullPath(path, basePath);
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    internal static (string Disk, Stack<string> ArchivePath)? Resolve(string path)
    {
        string disk = Path.TrimEndingDirectorySeparator(path);
        var archivePath = new Stack<string>();
        while (!File.Exists(disk) && !Directory.Exists(disk))
        {
            string? parent = Path.GetDirectoryName(disk);
            if (parent == null)
                return null;
            archivePath.Push(Path.GetFileName(disk));
            disk = parent;
        }

        return archivePath.Count > 0 && Directory.Exists(disk) ? null : (disk, archivePath);
    }
}
