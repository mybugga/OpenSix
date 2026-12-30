using System.Buffers.Binary;
using System.IO.Compression;

namespace OpenSix.Core.Archives.Rpf9;

/// <summary>New contents for an RPF9 entry, as the game reads it (inflated and decrypted).</summary>
public sealed class Rpf9Replacement
{
    readonly Func<Stream> open;

    internal Rpf9Replacement(Func<Stream> open, long length)
    {
        this.open = open;
        Length = length;
    }

    public long Length { get; }
    /// <summary>For a resource: its page flags, which give the size of its sections; null keeps the replaced entry's.</summary>
    public ulong? ResourceFlags { get; init; }
    /// <summary>For a resource: its type ID; null keeps the replaced entry's.</summary>
    public uint? ResourceKind { get; init; }
    /// <summary>For a resource: the 16 bytes stored before its data; null keeps the replaced entry's.</summary>
    internal byte[]? ResourcePrefix { get; init; }

    public static Rpf9Replacement FromBytes(byte[] data) => new(() => new MemoryStream(data, writable: false), data.Length);

    /// <summary>A resource's data (its system section, then its graphics section), with its page flags and type ID.</summary>
    public static Rpf9Replacement FromResource(byte[] data, ulong resourceFlags, uint kind) =>
        new(() => new MemoryStream(data, writable: false), data.Length) { ResourceFlags = resourceFlags, ResourceKind = kind };

    public static Rpf9Replacement FromFile(string path) => new(() => File.OpenRead(path), new FileInfo(path).Length);

    /// <summary>The new contents, read whole.</summary>
    public byte[] ReadAll()
    {
        var data = new byte[Length];
        using var input = open();
        input.ReadExactly(data);
        return data;
    }

    internal Stream Open() => open();
}

/// <summary>
/// One zlib stream of a stored resource: where it starts in the entry's slot, its exact length, and how much it inflates
/// to. <see cref="Original"/> is the stream's own bytes when known, so a replacement can keep the game's compression of
/// whatever it leaves as it was; it is not part of the stream's identity.
/// </summary>
public readonly record struct Rpf9Stream(long Start, long Length, long Inflated)
{
    public ReadOnlyMemory<byte> Original { get; init; }

    public bool Equals(Rpf9Stream other) => Start == other.Start && Length == other.Length && Inflated == other.Inflated;

    public override int GetHashCode() => HashCode.Combine(Start, Length, Inflated);
}

/// <summary>An entry to replace: the indexes of the nested archives leading to it, then its own index, and its contents.</summary>
public sealed record Rpf9EntryEdit(IReadOnlyList<int> Location, Rpf9Replacement Replacement);

public sealed partial class Rpf9Archive
{
    // Replaced data is written from a 4 KB boundary, as the game's own large entries are.
    const int EditAlignment = 0x1000;
    const int ChainChunkSize = 0x10000;
    const long EditMemoryLimit = 256L * 1024 * 1024;

    /// <summary>
    /// The contents of one of this archive's entries, to put in place of another: inflated and decrypted, and for a
    /// resource its page flags, type and stored prefix with it.
    /// </summary>
    public Rpf9Replacement ReplacementFrom(Rpf9Entry entry)
    {
        if (entry.Compression == Rpf9Compression.Unknown)
            throw new InvalidOperationException($"{entry.Path} is stored in a compression OpenSix can't read.");
        byte[] data = Extract(entry);
        return new Rpf9Replacement(() => new MemoryStream(data, writable: false), data.Length)
        {
            ResourceFlags = entry.ResourceFlags,
            ResourceKind = entry.IsResource ? entry.Flags : null,
            ResourcePrefix = entry.IsResource ? Read(entry.Offset - ResourcePrefixSize, ResourcePrefixSize) : null,
        };
    }

    /// <summary>
    /// Replaces entries of the archive file at <paramref name="path"/> in place, in archives nested in it too. The table
    /// keeps its layout: each replaced entry's record points at its new data, written after the old data, and the table is
    /// encrypted again with the schedule it was read with. Everything else, the trailer included, is kept as it was. Meant
    /// for a copy in the "mods" folder: the file grows by the new data, and old data stays where it was.
    /// </summary>
    public static void Edit(string path, Rpf9Keys keys, IReadOnlyList<Rpf9EntryEdit> edits)
    {
        using var file = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        EditStream(file, System.IO.Path.GetFileName(path), keys, edits);
    }

    /// <summary>
    /// Replaces entries by overwriting their stored data in place, leaving the table, trailer and every other byte of the
    /// archive untouched. Each replacement must match the entry's uncompressed <see cref="Rpf9Entry.Size"/>. A zlib entry
    /// (file or resource) keeps its chunk layout: every zlib chunk of the new data must compress into its original chunk's
    /// exact length, because the game reads the chunks by its own records, not from the slot. Other entries must compress
    /// (in the entry's own format) to at most <see cref="Rpf9Entry.StoredSize"/>, and any slack at the end of the slot is
    /// zero-filled.
    /// <para>
    /// This mode is for GTA VI archives whose trailer the game validates and uses: the table never changes, so the game
    /// never trips on a mismatched trailer or on a loader count it derives from the table. A resource must keep the entry's
    /// page flags and its zlib chain must fit the slot. Entries of nested archives are edited the same way inside the
    /// nested archive, whose bytes keep their length and go back into its own slot. Payload-encrypted entries are not
    /// supported yet; use <see cref="Edit"/> for them.
    /// </para>
    /// </summary>
    public static void EditInPlace(string path, Rpf9Keys keys, IReadOnlyList<Rpf9EntryEdit> edits)
    {
        using var file = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        EditInPlaceStream(file, System.IO.Path.GetFileName(path), keys, edits);
    }

    static void EditInPlaceStream(Stream file, string name, Rpf9Keys keys, IReadOnlyList<Rpf9EntryEdit> edits)
    {
        if (edits.Any(edit => edit.Location.Count == 0))
            throw new ArgumentException("An edit names no entry.", nameof(edits));
        var archive = new Rpf9Archive(file, 0, file.Length, name, false, new object(), null, keys, null, null);
        if (archive.KeySchedule < 0)
            throw new InvalidOperationException($"{name}'s table can't be decrypted, so its entries can't be replaced.");

        var zeros = new byte[64 * 1024];
        void ZeroTo(long end)
        {
            for (long remaining = end - file.Position; remaining > 0;)
            {
                int n = (int)Math.Min(zeros.Length, remaining);
                file.Write(zeros.AsSpan(0, n));
                remaining -= n;
            }
        }

        foreach (var group in edits.GroupBy(edit => edit.Location[0]))
        {
            var entry = EntryAt(archive, group.Key);
            var nested = group.Where(edit => edit.Location.Count > 1).ToList();
            if (nested.Count > 0)
            {
                if (nested.Count != group.Count())
                    throw new ArgumentException($"{entry.Path} is replaced and edited inside at once.", nameof(edits));
                if (!entry.IsArchive)
                    throw new ArgumentException($"{entry.Path} is not an archive.", nameof(edits));
                // A nested archive is stored as it is (its slot holds exactly its bytes): it is edited in place as a file of
                // its own, which keeps its length, and its bytes go back into the same slot. Its record is not touched.
                if (entry.Compression != Rpf9Compression.None || entry.Encryption != null)
                    throw new NotSupportedException($"{entry.Path} is a nested archive stored compressed or encrypted; it can't be edited in place.");
                // Edited through a window on its slot, so only the entries changed are written (an in-place edit never
                // changes an archive's length, so the window never has to grow).
                long length = entry.Size;
                if (length > entry.StoredSize)
                    throw new InvalidDataException($"{entry.Path} is longer than its slot.");
                long start = entry.Offset;
                var window = new Rpf7.WindowStream(file, () => start, length,
                    _ => throw new InvalidOperationException($"{entry.Path} changed length while being edited in place."));
                EditInPlaceStream(window, System.IO.Path.GetFileName(entry.Path), keys,
                    nested.Select(edit => edit with { Location = edit.Location.Skip(1).ToList() }).ToList());
                continue;
            }
            if (group.Count() > 1)
                throw new ArgumentException($"{entry.Path} is replaced more than once.", nameof(edits));
            var edit = group.First();
            if (entry.IsResource)
            {
                WriteResourceInPlace(file, archive, entry, edit.Replacement);
                continue;
            }
            if (entry.Encryption != null)
                throw new NotSupportedException($"{entry.Path} has payload encryption; in-place edits of encrypted entries are not supported yet.");
            if (entry.Compression == Rpf9Compression.Unknown)
                throw new InvalidOperationException($"{entry.Path} is stored in a compression OpenSix can't read.");
            var replacement = edit.Replacement;
            if (replacement.Length != entry.Size)
                throw new InvalidOperationException(
                    $"{entry.Path}: in-place replacement must match the entry's uncompressed size ({entry.Size:N0} bytes), not {replacement.Length:N0}.");
            if (replacement.ResourceFlags != null || replacement.ResourceKind != null)
                throw new InvalidOperationException($"{entry.Path} is a file, not a resource.");
            if (entry.Compression == Rpf9Compression.Zlib)
            {
                WriteFileChainInPlace(file, archive, entry, replacement);
                continue;
            }

            byte[]? packed = entry.Compression switch
            {
                Rpf9Compression.None => null,
                Rpf9Compression.Deflate => Deflate(replacement),
                _ => ZlibChain(replacement),
            };
            long storedLength = packed?.LongLength ?? Align(replacement.Length, 16);
            if (storedLength > entry.StoredSize)
                throw new InvalidOperationException(
                    $"{entry.Path}: replacement needs {storedLength:N0} bytes once stored, which does not fit the slot ({entry.StoredSize:N0}).");

            file.Position = entry.Offset;
            if (packed != null)
                file.Write(packed);
            else
            {
                using var input = replacement.Open();
                input.CopyTo(file);
                long pad = Align(replacement.Length, 16) - replacement.Length;
                if (pad > 0)
                    file.Write(zeros.AsSpan(0, (int)pad));
            }
            // Zero out the slack so the game never sees stale bytes past the new stream's end.
            ZeroTo(entry.Offset + entry.StoredSize);
        }
        file.Flush();
    }

    /// <summary>
    /// The zlib streams a resource entry is stored as (one per memory chunk), each one's start in the slot, exact length
    /// and inflated size. The game reads each stream from where, and as many bytes as, its own records give (not from the
    /// slot), so an in-place replacement keeps every stream exactly where and as long as it is.
    /// </summary>
    public IReadOnlyList<Rpf9Stream> ResourceStreams(Rpf9Entry entry)
    {
        if (!entry.IsResource || entry.Encryption != null)
            throw new NotSupportedException($"{entry.Path} is not an unencrypted resource.");
        var slot = Read(entry.Offset, checked((int)entry.StoredSize));
        var streams = Rpf9Zlib.Streams(slot, entry.Size)
            ?? throw new NotSupportedException($"{entry.Path} is not stored as a chain of zlib streams.");
        return [.. streams.Select(stream => new Rpf9Stream(stream.Start, stream.Length, stream.Inflated)
        {
            Original = slot.AsMemory((int)stream.Start, (int)stream.Length),
        })];
    }

    /// <summary>
    /// Whether a resource's data can be stored in the given streams (<see cref="ResourceStreams"/>): each stream's part of
    /// the data, compressed, fits the stream's exact length (the rest filled inside the stream). Where a stream's
    /// <see cref="Rpf9Stream.Original"/> is known, the game's own blocks for data left as it was are kept.
    /// </summary>
    public static bool FitsStreams(byte[] data, IReadOnlyList<Rpf9Stream> streams) => LayStreams(data, streams) is not null;

    // Each stream's part of the data as a zlib stream of the original stream's exact length; null when one does not fit.
    static byte[][]? LayStreams(byte[] data, IReadOnlyList<Rpf9Stream> streams)
    {
        if (streams.Sum(stream => stream.Inflated) != data.LongLength)
            return null;
        var laid = new byte[streams.Count][];
        long at = 0;
        for (int i = 0; i < streams.Count; i++)
        {
            if (Rpf9Zlib.StreamOfLength(data.AsSpan((int)at, (int)streams[i].Inflated), streams[i].Length, streams[i].Original.Span) is not { } stream)
                return null;
            laid[i] = stream;
            at += streams[i].Inflated;
        }
        return laid;
    }

    /// <summary>
    /// Writes a resource into its own slot: the same page flags (so the same inflated size and section sizes) and the
    /// 16-byte prefix (kept as it is unless the replacement gives one). The game takes each zlib stream's offset and
    /// length from its own records, not from the slot, so each stream of the new data goes exactly where the original's
    /// was and is exactly as long (compressed, then filled inside the stream with empty blocks); the bytes between the
    /// streams stay as they were. The record (offset, stored size, flags, kind) is not touched.
    /// </summary>
    static void WriteResourceInPlace(Stream file, Rpf9Archive archive, Rpf9Entry entry, Rpf9Replacement replacement)
    {
        if (entry.Encryption != null)
            throw new NotSupportedException($"{entry.Path} has payload encryption; in-place edits of encrypted entries are not supported yet.");
        ulong flags = entry.ResourceFlags!.Value;
        if (replacement.ResourceFlags is ulong given && given != flags)
            throw new InvalidOperationException(
                $"{entry.Path}: an in-place resource must keep the entry's page flags (0x{flags:X}), not 0x{given:X}.");
        if (replacement.ResourceKind is uint kind && kind != entry.Flags)
            throw new InvalidOperationException($"{entry.Path}: an in-place resource must keep the entry's type ({entry.Flags}), not {kind}.");
        long size = (long)(flags & 0xFFFFFFF0) + (long)((flags >> 32) & 0xFFFFFFF0);
        if (replacement.Length != size)
            throw new InvalidOperationException(
                $"{entry.Path}: in-place replacement must match the resource's sections ({size:N0} bytes), not {replacement.Length:N0}.");
        var streams = archive.ResourceStreams(entry);
        var data = ReadAll(replacement, replacement.Length);
        var slot = archive.Read(entry.Offset, checked((int)entry.StoredSize));
        if (LayStreams(data, streams) is not { } laid)
            throw new InvalidOperationException(
                $"{entry.Path}: the new data does not compress into the original streams' lengths ({string.Join(", ", streams.Select(stream => stream.Length.ToString("N0")))} bytes).");
        for (int i = 0; i < streams.Count; i++)
            laid[i].CopyTo(slot, streams[i].Start);
        if (replacement.ResourcePrefix is { } prefix)
        {
            file.Position = entry.Offset - ResourcePrefixSize;
            file.Write(prefix);
        }
        file.Position = entry.Offset;
        file.Write(slot);
    }

    /// <summary>
    /// Writes a zlib file into its own slot chunk for chunk. As for resources, the game reads each chunk from where, and
    /// as many bytes as, its own records give (DirectStorage requests with the original chunk's offset and length): a
    /// slot packed afresh, with chunks of other lengths, fails to inflate there (larp logs <c>dstorage: request failed
    /// ... hr=0x8007000d</c>) and the game waits on the file forever. So each zlib chunk of the new data is made exactly
    /// as long as the original's and goes where it was, and each chunk stored as it is (the incompressible tail of a
    /// .psin, 64 KB each) is overwritten as it is. The bytes between chunks stay as they were.
    /// </summary>
    static void WriteFileChainInPlace(Stream file, Rpf9Archive archive, Rpf9Entry entry, Rpf9Replacement replacement)
    {
        var slot = archive.Read(entry.Offset, checked((int)entry.StoredSize));
        var chunks = Rpf9Zlib.Chunks(slot, entry.Size)
            ?? throw new NotSupportedException($"{entry.Path} is not stored as a chain OpenSix can map, so it can't be replaced in place.");
        var data = ReadAll(replacement, replacement.Length);
        long at = 0;
        foreach (var chunk in chunks)
        {
            var part = data.AsSpan((int)at, (int)chunk.Inflated);
            if (chunk.Compressed)
            {
                var stream = Rpf9Zlib.StreamOfLength(part, chunk.Length, slot.AsSpan((int)chunk.Start, (int)chunk.Length))
                    ?? throw new InvalidOperationException(
                        $"{entry.Path}: the 64 KB chunk at 0x{at:X} does not compress into its original {chunk.Length:N0} bytes.");
                stream.CopyTo(slot, chunk.Start);
            }
            else
                part.CopyTo(slot.AsSpan((int)chunk.Start));
            at += chunk.Inflated;
        }
        file.Position = entry.Offset;
        file.Write(slot);
    }

    static void EditStream(Stream file, string name, Rpf9Keys keys, IReadOnlyList<Rpf9EntryEdit> edits)
    {
        if (edits.Any(edit => edit.Location.Count == 0))
            throw new ArgumentException("An edit names no entry.", nameof(edits));
        var archive = new Rpf9Archive(file, 0, file.Length, name, false, new object(), null, keys, null, null);
        if (archive.KeySchedule < 0)
            throw new InvalidOperationException($"{name}'s table can't be decrypted, so its entries can't be replaced.");

        var replacements = new SortedDictionary<int, Rpf9Replacement>();
        var temporary = new List<string>();
        try
        {
            foreach (var group in edits.GroupBy(edit => edit.Location[0]))
            {
                var entry = EntryAt(archive, group.Key);
                var direct = group.Where(edit => edit.Location.Count == 1).ToList();
                var nested = group.Where(edit => edit.Location.Count > 1).ToList();
                if (direct.Count > 1 || (direct.Count == 1 && nested.Count > 0))
                    throw new ArgumentException($"{entry.Path} is replaced more than once.", nameof(edits));
                if (direct.Count == 1)
                {
                    replacements[entry.Index] = direct[0].Replacement;
                    continue;
                }
                if (!entry.IsArchive)
                    throw new ArgumentException($"{entry.Path} is not an archive.", nameof(edits));
                // The nested archive is edited as a file of its own, which then replaces its entry.
                string copy = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"opensix-rpf9-edit-{Guid.NewGuid():N}.rpf");
                temporary.Add(copy);
                using (var output = new FileStream(copy, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    using (var input = archive.OpenFile(entry))
                        input.CopyTo(output);
                    EditStream(output, System.IO.Path.GetFileName(entry.Path), keys,
                        nested.Select(edit => edit with { Location = edit.Location.Skip(1).ToList() }).ToList());
                }
                replacements[entry.Index] = Rpf9Replacement.FromFile(copy);
            }
            archive.WriteReplacements(file, replacements);
        }
        finally
        {
            foreach (string copy in temporary)
                File.Delete(copy);
        }
    }

    static Rpf9Entry EntryAt(Rpf9Archive archive, int index)
    {
        if (index < 0 || index >= archive.Entries.Count)
            throw new ArgumentOutOfRangeException(nameof(index), $"{archive.Name} has no entry {index}.");
        var entry = archive.Entries[index];
        if (entry.RecordAt < 0)
            throw new InvalidOperationException($"{entry.Path} has no record in the table.");
        return entry;
    }

    void WriteReplacements(Stream file, IReadOnlyDictionary<int, Rpf9Replacement> replacements)
    {
        long payloadStart = Header.PayloadStart;
        long dataEnd = Header.TrailerSize < Length - payloadStart ? Length - Header.TrailerSize : Length;
        byte[] trailer = Read(dataEnd, (int)(Length - dataEnd));
        byte[] table = Read(Rpf9Header.Size, (int)(payloadStart - Rpf9Header.Size));
        var cipher = keys.Cipher(KeySchedule);
        cipher.DecryptCbc(table);

        long at = Align(dataEnd, EditAlignment);
        foreach (var (index, replacement) in replacements)
        {
            var entry = Entries[index];
            long stored = entry.IsResource ? WriteResource(file, at, entry, replacement, table) : WriteFile(file, at, entry, replacement, table);
            at = Align(at + stored, EditAlignment);
        }
        // The trailer stays last: the header gives its size, and readers find the data's end from it.
        file.Position = at;
        file.Write(trailer);
        file.SetLength(at + trailer.Length);
        cipher.EncryptCbc(table);
        file.Position = Rpf9Header.Size;
        file.Write(table);
        file.Flush();
    }

    long WriteFile(Stream file, long at, Rpf9Entry entry, Rpf9Replacement replacement, byte[] table)
    {
        if (replacement.ResourceFlags != null || replacement.ResourceKind != null)
            throw new InvalidOperationException($"{entry.Path} is a file, not a resource.");
        // Stored the way the entry was: as a zlib chain (also for the codec OpenSix doesn't read), one raw DEFLATE stream,
        // or as it is. Data that doesn't get smaller is stored as it is, which readers tell by its stored size.
        byte[]? packed = entry.Compression switch
        {
            Rpf9Compression.None => null,
            Rpf9Compression.Deflate => Deflate(replacement),
            _ => ZlibChain(replacement),
        };
        if (packed != null && packed.LongLength >= replacement.Length)
            packed = null;
        long stored = packed?.LongLength ?? Align(replacement.Length, 16);
        WriteStored(file, at, entry, packed, replacement);

        var record = table.AsSpan(entry.RecordAt, RecordSize);
        ulong location = BinaryPrimitives.ReadUInt64LittleEndian(record);
        BinaryPrimitives.WriteUInt64LittleEndian(record, (location & ~0xFF_FFFF_FFFFUL) | (ulong)(at / 16));
        BinaryPrimitives.WriteUInt64LittleEndian(record[8..], (ulong)(stored / 16));
        BinaryPrimitives.WriteUInt64LittleEndian(record[16..], (ulong)replacement.Length);
        return stored;
    }

    long WriteResource(Stream file, long at, Rpf9Entry entry, Rpf9Replacement replacement, byte[] table)
    {
        ulong flags = replacement.ResourceFlags ?? entry.ResourceFlags!.Value;
        long size = (long)(flags & 0xFFFFFFF0) + (long)((flags >> 32) & 0xFFFFFFF0);
        if (size != replacement.Length)
            throw new InvalidOperationException(
                $"The new contents of {entry.Path} are {replacement.Length:N0} bytes; its page flags give {size:N0}.");
        byte[] prefix = replacement.ResourcePrefix ?? Read(entry.Offset - ResourcePrefixSize, ResourcePrefixSize);
        byte[] chain = ResourceChain(replacement, flags);
        file.Position = at;
        file.Write(prefix);
        WriteStored(file, at + ResourcePrefixSize, entry, chain, replacement);
        long stored = ResourcePrefixSize + chain.LongLength;

        var record = table.AsSpan(entry.RecordAt, ResourceRecordSize);
        BinaryPrimitives.WriteUInt64LittleEndian(record, flags);
        BinaryPrimitives.WriteUInt32LittleEndian(record[8..], checked((uint)(stored / 16)));
        BinaryPrimitives.WriteUInt32LittleEndian(record[12..], checked((uint)(at / 16)));
        BinaryPrimitives.WriteUInt32LittleEndian(record[16..], replacement.ResourceKind ?? entry.Flags);
        return stored;
    }

    /// <summary>
    /// Writes an entry's stored bytes (<paramref name="packed"/>, or the contents as they are, padded to 16 bytes), with
    /// the parts its crypt row covers encrypted again.
    /// </summary>
    void WriteStored(Stream file, long at, Rpf9Entry entry, byte[]? packed, Rpf9Replacement replacement)
    {
        file.Position = at;
        if (entry.Encryption is { } encryption)
        {
            var cipher = keys.PayloadCipher(encryption.KeyId)
                ?? throw new InvalidOperationException($"{entry.Path} is encrypted with a key OpenSix doesn't have.");
            byte[] data = packed ?? ReadAll(replacement, Align(replacement.Length, 16));
            foreach (var (start, end) in encryption.Ranges(data.LongLength, 0, data.LongLength))
                cipher.Apply(encryption.Iv, start, data.AsSpan((int)start, (int)(end - start)));
            file.Write(data);
            return;
        }
        if (packed != null)
        {
            file.Write(packed);
            return;
        }
        using (var input = replacement.Open())
            input.CopyTo(file);
        Span<byte> zeros = stackalloc byte[16];
        zeros.Clear();
        file.Write(zeros[..(int)(Align(replacement.Length, 16) - replacement.Length)]);
    }

    static byte[] ReadAll(Rpf9Replacement replacement, long length)
    {
        if (length > EditMemoryLimit)
            throw new InvalidOperationException("The new contents are too large for an encrypted entry.");
        var data = new byte[length];
        using var input = replacement.Open();
        input.ReadExactly(data.AsSpan(0, (int)replacement.Length));
        return data;
    }

    /// <summary>
    /// The contents as the game stores compressed entries: a zlib stream for each 64 KB, each padded with zeros to the
    /// next 16-byte boundary (see <see cref="Rpf9Zlib"/>).
    /// </summary>
    static byte[] ZlibChain(Rpf9Replacement replacement)
    {
        if (replacement.Length > EditMemoryLimit)
            throw new InvalidOperationException("The new contents are too large to compress.");
        var output = new MemoryStream();
        var chunk = new byte[ChainChunkSize];
        using var input = replacement.Open();
        for (long done = 0; done < replacement.Length;)
        {
            int count = (int)Math.Min(ChainChunkSize, replacement.Length - done);
            input.ReadExactly(chunk.AsSpan(0, count));
            using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
                zlib.Write(chunk, 0, count);
            output.Write(new byte[Align(output.Length, 16) - output.Length]);
            done += count;
        }
        return output.ToArray();
    }

    /// <summary>
    /// A resource as the game stores it: one zlib stream per memory chunk the resource is loaded into, each padded with
    /// zeros to the next 16-byte boundary. Each section (system, then graphics) is one chunk when it is at most 64 KB or a
    /// multiple of 64 KB, otherwise two: its largest multiple of 64 KB, then the rest (as every game resource checked has
    /// them, e.g. a 0x57E70-byte graphics section as 0x50000 and 0x7E70).
    /// </summary>
    internal static byte[] ResourceChain(Rpf9Replacement replacement, ulong flags)
    {
        if (replacement.Length > EditMemoryLimit)
            throw new InvalidOperationException("The new contents are too large to compress.");
        long system = (long)(flags & 0xFFFFFFF0), graphics = (long)((flags >> 32) & 0xFFFFFFF0);
        if (system + graphics != replacement.Length)
            throw new InvalidOperationException("The resource's data does not match its page flags.");
        var data = new byte[replacement.Length];
        using (var input = replacement.Open())
            input.ReadExactly(data);
        var output = new MemoryStream();
        long at = 0;
        foreach (long section in (long[])[system, graphics])
            foreach (long chunk in ResourceChunks(section))
            {
                using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
                    zlib.Write(data, (int)at, (int)chunk);
                output.Write(new byte[Align(output.Length, 16) - output.Length]);
                at += chunk;
            }
        return output.ToArray();
    }

    /// <summary>The memory chunks a resource section of <paramref name="size"/> bytes is loaded into (see <see cref="ResourceChain"/>).</summary>
    public static IReadOnlyList<long> ResourceChunks(long size)
    {
        const long unit = 0x10000;
        if (size == 0)
            return [];
        if (size <= unit || size % unit == 0)
            return [size];
        return [size / unit * unit, size % unit];
    }

    static byte[] Deflate(Rpf9Replacement replacement)
    {
        if (replacement.Length > EditMemoryLimit)
            throw new InvalidOperationException("The new contents are too large to compress.");
        var output = new MemoryStream();
        using (var input = replacement.Open())
        using (var deflate = new DeflateStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
            input.CopyTo(deflate);
        output.Write(new byte[Align(output.Length, 16) - output.Length]);
        return output.ToArray();
    }

    static long Align(long value, long alignment) => (value + alignment - 1) / alignment * alignment;
}
