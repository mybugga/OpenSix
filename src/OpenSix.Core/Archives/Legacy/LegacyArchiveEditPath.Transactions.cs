using System.Security.Cryptography;
using System.Text;

namespace OpenSix.Core.Archives.Legacy;

public sealed partial class LegacyArchiveEditPath
{
    /// <summary>Runs an edit against a disk or nested archive directory. A failed action leaves the disk archive intact.</summary>
    public static T Update<T>(string path, byte[]? key, IReadOnlyDictionary<uint, string>? names,
        Func<LegacyArchiveEditPath, T> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (key != null && key.Length != 32)
            throw new ArgumentException("The game key must be 32 bytes.", nameof(key));
        string fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string? disk = fullPath;
        while (disk != null && (!LegacyArchive.IsArchiveName(disk) || !File.Exists(disk)))
            disk = Path.GetDirectoryName(disk);
        if (disk == null)
            throw new FileNotFoundException($"The archive containing {path} could not be found.", path);

        string remainder = fullPath[disk.Length..].TrimStart('\\', '/').Replace('\\', '/');
        string folder = Path.GetDirectoryName(disk)!;
        string name = Path.GetFileName(disk);
        string lockId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name.ToUpperInvariant())).AsSpan(0, 12));
        using var editLock = new FileStream(Path.Combine(folder, $".opensix-{lockId}.lock"), FileMode.CreateNew,
            FileAccess.Write, FileShare.None, 4096, FileOptions.DeleteOnClose);
        using var original = File.Open(disk, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var originalStamp = File.GetLastWriteTimeUtc(disk);
        long originalLength = original.Length;
        using var archive = LegacyArchive.OpenBorrowed(original, name, key, names);

        string temporary = TemporaryPath(folder);
        bool created = false;
        try
        {
            T result = default!;
            using (var rebuilt = File.Open(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                created = true;
                if (!Rewrite(archive, remainder, rebuilt))
                    return result;
                rebuilt.Flush(flushToDisk: true);
            }
            var current = new FileInfo(disk);
            if (!current.Exists || current.Length != originalLength || current.LastWriteTimeUtc != originalStamp)
                throw new IOException($"{name} changed while the edit was being prepared.");
            File.Replace(temporary, disk, destinationBackupFileName: null);
            return result;

            bool Rewrite(LegacyArchive container, string subPath, Stream output)
            {
                var nested = container.Entries.FirstOrDefault(entry => entry.IsArchive &&
                    (entry.Path.Equals(subPath, StringComparison.OrdinalIgnoreCase) || IsBelow(subPath, entry.Path)));
                if (nested != null)
                {
                    using var child = container.OpenNested(nested);
                    using var newChild = NewSpool();
                    string childPath = subPath[nested.Path.Length..].TrimStart('/');
                    if (!Rewrite(child, childPath, newChild))
                        return false;
                    var parent = new LegacyArchiveEditPath(container, "", key);
                    try
                    {
                        parent.WriteFile(nested.Path, newChild, mustExist: true);
                        parent.WriteAndVerify(output, names);
                    }
                    finally
                    {
                        parent.spool?.Dispose();
                    }
                    return true;
                }

                var edit = new LegacyArchiveEditPath(container, subPath, key);
                try
                {
                    result = action(edit);
                    if (!edit.dirty)
                        return false;
                    edit.WriteAndVerify(output, names);
                    return true;
                }
                finally
                {
                    edit.spool?.Dispose();
                }
            }
        }
        finally
        {
            if (created)
                File.Delete(temporary);
        }
    }

    public static void Rebuild(string path, byte[]? key, IReadOnlyDictionary<uint, string>? names) =>
        Update(path, key, names, edit => edit.dirty = true);

    /// <summary>Creates a new archive and fails if the destination already exists.</summary>
    public static void Create(string path, LegacyArchiveFormat format, byte[]? key = null)
    {
        CheckArchiveExtension(path, format);
        path = Path.GetFullPath(path);
        string temporary = TemporaryPath(Path.GetDirectoryName(path)!);
        bool created = false;
        try
        {
            using (var output = File.Open(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                created = true;
                WriteArchive(output, format, [], [], key, []);
                using var check = LegacyArchive.OpenBorrowed(output, Path.GetFileName(path), key, null);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, path);
        }
        finally
        {
            if (created)
                File.Delete(temporary);
        }
    }

    void WriteAndVerify(Stream output, IReadOnlyDictionary<uint, string>? names)
    {
        WriteArchive(output, Format, entries.Values.ToArray(), header, key, archive.RootTableRow);
        using var check = LegacyArchive.OpenBorrowed(output, archive.Name, key, LegacyArchiveNames.WithLearnedNames(names, learnedNames));
        int expected = Format == LegacyArchiveFormat.Img3 ? entries.Values.Count(e => !e.IsDirectory) : entries.Count;
        int actual = Format == LegacyArchiveFormat.Img3 ? check.Entries.Count(e => !e.IsDirectory) : check.Entries.Count;
        if (check.Format != Format || actual != expected)
            throw new InvalidDataException($"The rebuilt {archive.Name} did not reopen with the expected entry count.");
    }

    static void WriteArchive(Stream output, LegacyArchiveFormat format, IReadOnlyList<LegacyArchiveWriteEntry> entries,
        ReadOnlySpan<byte> header, byte[]? key, ReadOnlySpan<byte> root)
    {
        if (format == LegacyArchiveFormat.Img3)
            LegacyImgWriter.Write(output, entries, header, key);
        else
            LegacyRpfWriter.Write(output, format, entries, header, key, root);
    }

    static string TemporaryPath(string folder) => Path.Combine(folder, $".opensix-edit-{Guid.NewGuid():N}.tmp");
}
