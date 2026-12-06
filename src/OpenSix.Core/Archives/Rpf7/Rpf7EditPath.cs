using OpenSix.Core.Crypto;

namespace OpenSix.Core.Archives.Rpf7;

/// <summary>
/// Opens editors along a path such as <c>E:\GTA V\update\update.rpf\x64\data\lang\american_rel.rpf\folder</c>:
/// the archive on disk, then every nested archive the path passes through, ending at a folder or file.
/// Disposing closes the editors innermost first.
/// </summary>
public sealed class Rpf7EditPath : IDisposable
{
    readonly List<Rpf7Editor> editors = [];

    /// <summary>The innermost archive the path reaches.</summary>
    public Rpf7Editor Editor => editors[^1];

    /// <summary>The folder or file the path points at; the archive root when the path ends at an archive.</summary>
    public Rpf7Item Item { get; private set; } = null!;

    /// <summary>The archive file on disk at the start of the chain.</summary>
    public string DiskArchive { get; private set; } = "";

    public static Rpf7EditPath Open(string fullPath, GtaVKeys? keys, Rpf7TocMode tocMode = Rpf7TocMode.Open)
    {
        var parts = fullPath.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        int consumed = 0;
        string diskPath = "";
        for (int i = 0; i < parts.Length; i++)
        {
            diskPath = i == 0 ? parts[0] + (parts[0].EndsWith(':') ? "\\" : "") : Path.Combine(diskPath, parts[i]);
            if (Rpf7Archive.IsArchiveName(parts[i]) && File.Exists(diskPath))
            {
                consumed = i + 1;
                break;
            }
        }
        if (consumed == 0)
            throw new FileNotFoundException($"No .rpf archive found in path: {fullPath}");

        var result = new Rpf7EditPath { DiskArchive = diskPath };
        try
        {
            result.editors.Add(Rpf7Editor.Open(diskPath, keys, tocMode));
            result.Item = result.Editor.Root;
            for (int i = consumed; i < parts.Length; i++)
            {
                if (result.Item is Rpf7FileItem nested && nested.IsArchive)
                {
                    result.editors.Add(result.Editor.OpenNested(nested));
                    result.Item = result.Editor.Root;
                }
                if (result.Item is not Rpf7FolderItem folder || folder.FindChild(parts[i]) is not { } next)
                    throw new FileNotFoundException($"{parts[i]} not found in {result.Editor.Name}\\{result.Item.Path}");
                result.Item = next;
            }
            if (result.Item is Rpf7FileItem last && last.IsArchive)
            {
                result.editors.Add(result.Editor.OpenNested(last));
                result.Item = result.Editor.Root;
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
        for (int i = editors.Count - 1; i >= 0; i--)
            editors[i].Dispose();
        editors.Clear();
    }
}
