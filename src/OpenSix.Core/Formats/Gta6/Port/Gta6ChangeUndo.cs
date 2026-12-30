using System.Buffers.Binary;
using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// Puts files of a mods folder back as they were when a change of them fails or is cancelled. Each file is noted before it is
/// changed, by the little that changing it loses; disposing takes everything back unless the change was kept
/// (<see cref="Keep"/>).
/// </summary>
internal sealed class Gta6ChangeUndo(string modsFolder) : IDisposable
{
    readonly List<Action> steps = [];

    /// <summary>The change is whole: nothing is taken back.</summary>
    public void Keep()
    {
        steps.Clear();
        Gta6TextureEdits.Collect(modsFolder);
    }

    /// <summary>An archive that is only appended to.</summary>
    public void Archive(string relative)
    {
        string path = Path.Combine(modsFolder, relative);
        if (Rpf9Overlay.Snapshot(path) is { } back)
        {
            steps.Add(back);
            return;
        }
        long end = Rpf9Redirect.DataEnd(path);
        steps.Add(() => Rpf9Redirect.Truncate(path, end));
    }

    /// <summary>A small file, whether it is there yet or not.</summary>
    public void SmallFile(string relative)
    {
        string path = Path.Combine(modsFolder, relative);
        if (NewFile(relative))
            return;
        byte[] before = File.ReadAllBytes(path);
        steps.Add(() => File.WriteAllBytes(path, before));
    }

    /// <summary>A file that may not be there yet; one that is stays as it is by itself.</summary>
    public bool NewFile(string relative)
    {
        string path = Path.Combine(modsFolder, relative);
        if (File.Exists(path))
            return false;
        steps.Add(() => File.Delete(path));
        return true;
    }

    /// <summary>A texture database that textures are added to (<see cref="Gta6TexturePack.AddTextures"/>), and its records.</summary>
    public void TextureDatabase(string relative)
    {
        SmallFile(Gta6ModsPaths.TextureEdits);
        NewCopy(Gta6ModsPaths.TextureBackup(relative, Gta6AddonParts.BeforeAddonsSuffix));
        if (NewCopy(relative))
            return;
        // Adding rewrites the block table and the index, which come first, and moves the rest down; new blocks go after it.
        string path = Path.Combine(modsFolder, relative);
        if (Gta6LooseFile.Snapshot(path) is { } back)
        {
            steps.Add(back);
            return;
        }
        long dataStart = Gta6AddonParts.DataStart(path), length = new FileInfo(path).Length;
        byte[] head;
        using (var file = File.OpenRead(path))
        {
            var row = new byte[8];
            file.Position = 16 + row.Length;
            file.ReadExactly(row);
            head = new byte[(BinaryPrimitives.ReadUInt64LittleEndian(row) & 0xFFFFFF) * 256];
            file.Position = 0;
            file.ReadExactly(head);
        }
        steps.Add(() => Gta6LooseFile.Compose(path, Gta6LooseFile.Segment.Of(head),
            Gta6LooseFile.Segment.Range(path, head.Length + Gta6AddonParts.DataStart(path) - dataStart, length - head.Length)));
    }

    // As NewFile, for one that may need no copy.
    bool NewCopy(string relative)
    {
        string path = Path.Combine(modsFolder, relative);
        if (Gta6LooseFile.Exists(path))
            return false;
        steps.Add(() => Gta6LooseFile.Delete(path));
        return true;
    }

    /// <summary>Takes the change back, the last file first. One that can't be written keeps data nothing uses.</summary>
    public void Dispose()
    {
        if (steps.Count == 0)
            return;
        steps.Insert(0, () => Gta6TextureEdits.Collect(modsFolder));
        foreach (var step in Enumerable.Reverse(steps))
            try
            {
                step();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        steps.Clear();
    }
}
