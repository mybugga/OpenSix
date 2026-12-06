using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Archives.Legacy;

/// <summary>Edits one IMG3 or RPF2–4 directory and commits the containing disk archive after a successful rebuild.</summary>
public sealed partial class LegacyArchiveEditPath
{
    const uint ResourceFlagMask = 0xC0000000;
    static readonly HashSet<string> storedExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".rpf", ".awc", ".gxt", ".sco", ".zip", ".7z", ".rar", ".png", ".wav", ".bik", ".bk2" };

    readonly LegacyArchive archive;
    readonly string directory;
    readonly byte[] header;
    readonly byte[]? key;
    readonly Dictionary<string, LegacyArchiveWriteEntry> entries;
    readonly List<LegacyArchiveName> learnedNames = [];
    FileStream? spool;
    bool dirty;

    public LegacyArchiveFormat Format => archive.Format;
    public IReadOnlyList<LegacyArchiveName> LearnedNames => learnedNames;

    LegacyArchiveEditPath(LegacyArchive archive, string directory, byte[]? key)
    {
        this.archive = archive;
        this.directory = directory;
        this.key = key;
        header = archive.ReadStoredHeader();
        entries = archive.Entries.ToDictionary(entry => entry.Path, LegacyArchiveWriteEntry.FromArchive, StringComparer.OrdinalIgnoreCase);
        if (directory.Length > 0 && (!entries.TryGetValue(directory, out var parent) || !parent.IsDirectory))
            throw new DirectoryNotFoundException($"{directory} was not found in {archive.Name}.");
    }

    public string AddFile(string relativePath, string sourcePath)
    {
        using var file = File.OpenRead(sourcePath);
        return AddFile(relativePath, file);
    }

    public string AddFile(string relativePath, byte[] data)
    {
        using var file = new MemoryStream(data, writable: false);
        return AddFile(relativePath, file);
    }

    string AddFile(string relativePath, Stream data)
    {
        string path = Format == LegacyArchiveFormat.Img3 ? Path.GetFileName(CheckedRelative(relativePath)) : EditPath(relativePath);
        EnsureParent(path);
        return WriteFile(path, data, mustExist: false);
    }

    public string Replace(string relativePath, string sourcePath)
    {
        using var file = File.OpenRead(sourcePath);
        return WriteFile(EditPath(relativePath), file, mustExist: true);
    }

    public string Replace(string relativePath, byte[] data)
    {
        using var file = new MemoryStream(data, writable: false);
        return WriteFile(EditPath(relativePath), file, mustExist: true);
    }

    public string CreateFolder(string relativePath)
    {
        if (Format == LegacyArchiveFormat.Img3)
            throw new InvalidOperationException("IMG3 archives do not store folders.");
        string path = EditPath(relativePath);
        EnsureParent(path);
        if (entries.TryGetValue(path, out var old))
        {
            if (old.IsDirectory)
                return Path.GetFileName(old.Path);
            throw new IOException($"{path} already exists as a file.");
        }
        uint? hash = HashFor(path);
        entries.Add(path, new LegacyArchiveWriteEntry(path) { IsDirectory = true, Hash = hash });
        RememberName(path, hash);
        dirty = true;
        return Path.GetFileName(path);
    }

    public string CreateArchive(string relativePath, LegacyArchiveFormat format)
    {
        CheckArchiveExtension(relativePath, format);
        string path = Format == LegacyArchiveFormat.Img3 ? Path.GetFileName(CheckedRelative(relativePath)) : EditPath(relativePath);
        EnsureParent(path);
        if (entries.ContainsKey(path))
            throw new IOException($"{path} already exists.");
        using var file = NewSpool();
        WriteArchive(file, format, [], [], key, []);
        return WriteFile(path, file, mustExist: false);
    }

    public string Rename(string relativePath, string newName)
    {
        if (!LegacyArchive.IsSafePath(newName, componentOnly: true) || newName.Any(c => c > byte.MaxValue))
            throw new ArgumentException("Choose a valid filename without directory separators.", nameof(newName));
        string path = EditPath(relativePath);
        if (!entries.TryGetValue(path, out var entry))
            throw new FileNotFoundException($"{path} was not found in {archive.Name}.");
        if (Format == LegacyArchiveFormat.Img3 && entry.IsDirectory)
            throw new InvalidOperationException("IMG3 archives do not store folders.");
        string renamed = path[..(path.LastIndexOf('/') + 1)] + newName;
        if (entries.TryGetValue(renamed, out var destination) && !ReferenceEquals(entry, destination))
            throw new IOException($"{renamed} already exists.");
        if (renamed == entry.Path)
            return newName;

        uint? renamedHash = HashFor(renamed, entry.Path);
        var affected = entries.Values.Where(item => item.Path.Equals(path, StringComparison.OrdinalIgnoreCase) ||
            IsBelow(item.Path, path)).ToArray();
        foreach (var item in affected)
            entries.Remove(item.Path);
        foreach (var item in affected)
        {
            string newPath = renamed + item.Path[path.Length..];
            entries.Add(newPath, item with { Path = newPath, Hash = item == entry ? renamedHash : item.Hash });
        }
        RememberName(renamed, renamedHash);
        dirty = true;
        return newName;
    }

    public void Delete(string relativePath)
    {
        string path = EditPath(relativePath);
        if (!entries.Remove(path))
            throw new FileNotFoundException($"{path} was not found in {archive.Name}.");
        foreach (string child in entries.Keys.Where(child => IsBelow(child, path)).ToArray())
            entries.Remove(child);
        dirty = true;
    }

    string WriteFile(string path, Stream source, bool mustExist)
    {
        string requestedName = Path.GetFileName(path);
        entries.TryGetValue(ExistingPath(path), out var old);
        if (old is { IsDirectory: true })
            throw new IOException($"{path} is a folder.");
        if (old == null && mustExist)
            throw new FileNotFoundException($"{path} was not found in {archive.Name}.");
        path = old?.Path ?? path;
        uint? hash = old?.Hash ?? HashFor(path);

        (uint Version, uint Flags)? resource = ReadResourceHeader(source);
        string ext = Path.GetExtension(path);
        bool compress = Format != LegacyArchiveFormat.Img3 && resource == null &&
            (old?.IsCompressed == true || (source.Length >= 60 && !storedExtensions.Contains(ext) &&
              (Format != LegacyArchiveFormat.Rpf3 || ext.Length != 0)));
        bool encrypt = Format is LegacyArchiveFormat.Rpf2 or LegacyArchiveFormat.Rpf3 &&
            BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(20)) == uint.MaxValue;
        if (encrypt && key is not { Length: 32 })
            throw new InvalidOperationException("Editing encrypted archive payloads requires the game key.");

        spool ??= NewSpool();
        long at = spool.Length;
        spool.Position = at;
        source.Position = 0;
        if (compress)
        {
            using var deflate = new DeflateStream(spool, CompressionLevel.Optimal, leaveOpen: true);
            source.CopyTo(deflate);
        }
        else
            source.CopyTo(spool);
        long storedSize = spool.Position - at;
        entries[path] = new LegacyArchiveWriteEntry(path)
        {
            Size = source.Length,
            StoredSize = storedSize,
            IsCompressed = compress,
            IsEncrypted = encrypt,
            IsResource = resource.HasValue,
            ResourceVersion = resource?.Version ?? 0,
            ResourceFlags = resource?.Flags ?? 0,
            Hash = hash,
            WritePayload = output => CopyStagedPayload(output, at, storedSize, encrypt),
        };
        string storedName = Path.GetFileName(path);
        if (hash is { } knownHash && old != null && storedName.Equals($"0x{knownHash:X8}", StringComparison.OrdinalIgnoreCase) &&
            !storedName.Equals(requestedName, StringComparison.OrdinalIgnoreCase))
        {
            RememberName(requestedName, hash);
            storedName = requestedName;
        }
        else if (old == null)
            RememberName(path, hash);
        dirty = true;
        return storedName;
    }

    static (uint Version, uint Flags)? ReadResourceHeader(Stream source)
    {
        Span<byte> bytes = stackalloc byte[12];
        source.Position = 0;
        int read = source.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        if (read < 4 || BinaryPrimitives.ReadUInt32LittleEndian(bytes) != Rsc5Resource.Magic)
            return null;
        if (read != bytes.Length)
            throw new InvalidDataException("The RSC5 resource header is truncated.");
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]);
        if ((flags & ResourceFlagMask) != ResourceFlagMask)
            throw new InvalidDataException("The RSC5 file does not contain archive resource flags.");
        return (BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]), flags);
    }

    void CopyStagedPayload(Stream output, long at, long length, bool encrypt)
    {
        using var aes = encrypt ? Aes.Create() : null;
        if (aes != null)
            aes.Key = key!;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            spool!.Position = at;
            while (length > 0)
            {
                var segment = buffer.AsSpan(0, (int)Math.Min(65536, length));
                spool.ReadExactly(segment);
                if (aes != null)
                {
                    var blocks = segment[..(segment.Length & ~15)];
                    for (int i = 0; i < 16 && !blocks.IsEmpty; i++)
                        aes.EncryptEcb(blocks, blocks, PaddingMode.None);
                }
                output.Write(segment);
                length -= segment.Length;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    void EnsureParent(string path)
    {
        int slash = path.LastIndexOf('/');
        if (slash >= 0 && (!entries.TryGetValue(path[..slash], out var parent) || !parent.IsDirectory))
            throw new DirectoryNotFoundException($"{path[..slash]} was not found in {archive.Name}.");
    }

    string ExistingPath(string path)
    {
        if (Format != LegacyArchiveFormat.Rpf3 || entries.ContainsKey(path))
            return path;
        int at = path.LastIndexOf('/') + 1;
        uint hash = LegacyArchiveNames.GetEntryHash(path[at..]);
        return $"{path[..at]}0x{hash:X8}";
    }

    uint? HashFor(string path, string? oldPath = null)
    {
        if (Format != LegacyArchiveFormat.Rpf3)
            return null;
        string name = Path.GetFileName(path);
        uint hash = LegacyArchiveNames.GetEntryHash(name);
        int directoryEnd = path.LastIndexOf('/') + 1;
        foreach (var entry in entries.Values)
        {
            if (entry.Hash != hash || entry.Path.Equals(oldPath, StringComparison.OrdinalIgnoreCase))
                continue;
            bool sameDirectory = entry.Path.AsSpan(0, entry.Path.LastIndexOf('/') + 1)
                .Equals(path.AsSpan(0, directoryEnd), StringComparison.OrdinalIgnoreCase);
            if (sameDirectory || (!Path.GetFileName(entry.Path).Equals(name, StringComparison.OrdinalIgnoreCase) &&
                !Path.GetFileName(entry.Path).Equals($"0x{hash:X8}", StringComparison.OrdinalIgnoreCase)))
                throw new IOException($"{name} has the same archive hash as {entry.Path}.");
        }
        return hash;
    }

    void RememberName(string path, uint? hash)
    {
        if (hash.HasValue)
            learnedNames.Add(new LegacyArchiveName(archive.Name, hash.Value, Path.GetFileName(path)));
    }

    string EditPath(string relativePath)
    {
        string relative = CheckedRelative(relativePath);
        return directory.Length == 0 ? relative : $"{directory}/{relative}";
    }

    static string CheckedRelative(string value)
    {
        string path = value.Replace('\\', '/');
        if (!LegacyArchive.IsSafePath(path, componentOnly: false) || path.Any(c => c > byte.MaxValue))
            throw new ArgumentException("Choose a valid legacy archive path.", nameof(value));
        return path;
    }

    static bool IsBelow(string candidate, string parent) => candidate.Length > parent.Length &&
        candidate[parent.Length] == '/' && candidate.StartsWith(parent, StringComparison.OrdinalIgnoreCase);

    static void CheckArchiveExtension(string path, LegacyArchiveFormat format)
    {
        string extension = format == LegacyArchiveFormat.Img3 ? ".img" : ".rpf";
        if (!path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"The archive name must end in {extension}.", nameof(path));
    }

    static FileStream NewSpool() => new(Path.Combine(Path.GetTempPath(), $"opensix-legacy-{Guid.NewGuid():N}.tmp"),
        FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.DeleteOnClose);
}
