using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Crypto;

namespace OpenSix.Core.Packages;

/// <summary>
/// Where package commands apply: the game folder, or an archive in it.
/// Paths are relative to the container and use backslashes; an empty path is the container itself.
/// </summary>
public interface IOivContainer : IDisposable
{
    /// <summary>For logging: the container's location.</summary>
    string Location { get; }

    bool Exists(string path);
    bool IsFolder(string path);

    /// <summary>A file's content as it would be extracted (resources as RSC7 files).</summary>
    byte[] ReadFile(string path);

    /// <summary>Adds a file, or replaces the existing one; missing folders are created.</summary>
    void WriteFile(string path, byte[] data);

    /// <summary>Deletes a file, or a folder with everything in it.</summary>
    void Delete(string path);

    /// <summary>Creates an empty RPF7 archive at <paramref name="path"/>.</summary>
    void CreateArchive(string path);

    /// <summary>Opens the archive at <paramref name="path"/> for editing; dispose it when done.</summary>
    IOivContainer OpenArchive(string path);

    /// <summary>Rebuilds the archive at <paramref name="path"/> without gaps.</summary>
    void Defragment(string path, string tempFolder);
}

/// <summary>Archive settings shared by every archive a package installation opens.</summary>
public sealed record OivArchiveOptions(GtaVKeys? Keys, Rpf7TocMode TocMode);

/// <summary>The game folder: plain files and folders on disk.</summary>
public sealed class OivGameFolder(string root, OivArchiveOptions options) : IOivContainer
{
    public string Root { get; } = Path.GetFullPath(root).TrimEnd('\\');
    public string Location => Root;

    /// <summary>The full path of an item, refusing paths that would leave the game folder.</summary>
    public string FullPath(string path)
    {
        var full = Path.GetFullPath(Path.Combine(Root, path));
        if (!full.Equals(Root, StringComparison.OrdinalIgnoreCase) && !full.StartsWith(Root + "\\", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"\"{path}\" points outside the game folder.");
        return full;
    }

    public bool Exists(string path) => File.Exists(FullPath(path)) || Directory.Exists(FullPath(path));
    public bool IsFolder(string path) => Directory.Exists(FullPath(path));
    public byte[] ReadFile(string path) => File.ReadAllBytes(FullPath(path));

    public void WriteFile(string path, byte[] data)
    {
        var full = FullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        if (File.Exists(full))
        {
            var attributes = File.GetAttributes(full);
            if ((attributes & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(full, attributes & ~FileAttributes.ReadOnly);
        }
        File.WriteAllBytes(full, data);
    }

    public void Delete(string path)
    {
        var full = FullPath(path);
        if (Directory.Exists(full))
            Directory.Delete(full, recursive: true);
        else if (File.Exists(full))
            File.Delete(full);
    }

    public void CreateArchive(string path)
    {
        var full = FullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        Rpf7Editor.Create(full, options.Keys, options.TocMode).Dispose();
    }

    public IOivContainer OpenArchive(string path) =>
        new OivArchive(Rpf7Editor.Open(FullPath(path), options.Keys, options.TocMode), FullPath(path), ownsEditor: true);

    public void Defragment(string path, string tempFolder)
    {
        using var editor = Rpf7Editor.Open(FullPath(path), options.Keys, options.TocMode);
        editor.Defragment(tempFolder);
    }

    /// <summary>Copies a file inside the game folder unless the destination exists (folders are created).</summary>
    public void CopyFile(string from, string to)
    {
        var target = FullPath(to);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(FullPath(from), target, overwrite: false);
    }

    public void Dispose()
    {
    }
}

/// <summary>An RPF7 archive edited in place (nested archives grow inside their parent).</summary>
public sealed class OivArchive(Rpf7Editor editor, string location, bool ownsEditor) : IOivContainer
{
    readonly Rpf7Editor editor = editor;

    public string Location { get; } = location;

    Rpf7Item? Find(string path) => editor.Find(path);

    public bool Exists(string path) => Find(path) != null;
    public bool IsFolder(string path) => Find(path) is Rpf7FolderItem;

    public byte[] ReadFile(string path) =>
        editor.ReadContent(Find(path) as Rpf7FileItem ?? throw new FileNotFoundException($"{path} was not found in {Location}."));

    public void WriteFile(string path, byte[] data) => editor.AddFile(path, data);

    public void Delete(string path)
    {
        if (Find(path) is { } item)
            editor.Delete([item]);
    }

    public void CreateArchive(string path) => editor.CreateNestedArchive(path);

    public IOivContainer OpenArchive(string path)
    {
        if (Find(path) is not Rpf7FileItem { IsArchive: true } item)
            throw new InvalidDataException($"{path} in {Location} is not an archive.");
        return new OivArchive(editor.OpenNested(item), Location + "\\" + path, ownsEditor: true);
    }

    public void Defragment(string path, string tempFolder)
    {
        using var nested = (OivArchive)OpenArchive(path);
        nested.editor.Defragment(tempFolder);
    }

    public void Dispose()
    {
        if (ownsEditor)
            editor.Dispose();
    }
}
