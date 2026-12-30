using System.Buffers.Binary;
using System.IO.Compression;
using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// New contents for an entry of an archive, of any size, the way the game stores an entry of its kind: the bytes to put into
/// the archive file, and the record and chunk items the larp plugin gives the entry (<see cref="Rpf9Redirect"/>).
/// </summary>
/// <param name="Name">The entry's name, for people.</param>
/// <param name="Stored">The bytes to put into the archive, a multiple of 16: for a resource with the 16 before its data.</param>
/// <param name="Record">The entry's record with the new sizes, still without its offset.</param>
/// <param name="Items">The chunk items; none for an entry without a chunk list.</param>
/// <param name="Flags">A resource's page flags.</param>
sealed record Gta6StoredEntry(string Name, ulong ArchiveId, Rpf9TablePlace Place, byte[] Stored, byte[] Record, byte[] Items, ulong? Flags)
{
    const int PrefixSize = 16;

    /// <summary>
    /// Encodes <paramref name="data"/> for <paramref name="entry"/>. A resource keeps its page flags and its type unless
    /// <paramref name="flags"/> and <paramref name="kind"/> give new ones (<paramref name="wholeChunks"/>: <see cref="Gta6AddonParts.Chain"/>).
    /// </summary>
    public static Gta6StoredEntry Of(Rpf9Archive archive, Rpf9Entry entry, byte[] data, ulong? flags = null, uint? kind = null, bool wholeChunks = false)
    {
        string name = entry.Path;
        if (data.Length == 0)
            throw new InvalidDataException($"{name} can't be replaced by an empty file.");
        var place = archive.TablePlace(entry);
        var table = archive.DecryptedTable();
        if (!entry.IsResource)
        {
            var (stored, items) = FileData(entry, place, data);
            Encrypt(entry, stored, archive.Keys);
            byte[] record = table.AsSpan(place.RecordAt, Rpf9Archive.RecordSize).ToArray();
            BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(8), (ulong)(stored.Length / 16));
            BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(16), (ulong)data.Length);
            return new(name, archive.Header.ArchiveId, place, stored, record, items, null);
        }
        else
        {
            ulong pages = flags ?? entry.ResourceFlags!.Value;
            long size = (long)(pages & 0xFFFFFFF0) + (long)((pages >> 32) & 0xFFFFFFF0);
            if (size != data.LongLength)
                throw new InvalidDataException($"The new contents are {data.LongLength:N0} bytes; {name}'s sections are {size:N0}. " +
                    "A resource is replaced by one with the same section sizes, such as a copy exported from OpenSix and edited.");
            if (place.ChunkRowAt < 0)
                throw new NotSupportedException($"{name} has no chunk list.");
            var (chain, streams) = Gta6AddonParts.Chain(data, pages, wholeChunks);
            Encrypt(entry, chain, archive.Keys);
            byte[] record = table.AsSpan(place.RecordAt, Rpf9Archive.ResourceRecordSize).ToArray();
            BinaryPrimitives.WriteUInt64LittleEndian(record, pages);
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(8), checked((uint)((PrefixSize + chain.Length) / 16)));
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(16), kind ?? entry.Flags);
            return new(name, archive.Header.ArchiveId, place, [.. archive.ReadStored(entry.Offset - PrefixSize, PrefixSize), .. chain], record,
                [.. streams.SelectMany(stream => Rpf9Redirect.ChunkItem(stream.Inflated, stream.Stored))], pages);
        }
    }

    // A file is a chain of 64 KB chunks when it has a chunk list; without one it is a single stream, or stored as it is.
    static (byte[] Stored, byte[] Items) FileData(Rpf9Entry entry, Rpf9TablePlace place, byte[] data) => (entry.Compression, place.ChunkRowAt >= 0) switch
    {
        (Rpf9Compression.Zlib, true) => Gta6AddonParts.FileChain(data),
        (Rpf9Compression.None, true) => Gta6AddonParts.FileChain(data, compress: false),
        (Rpf9Compression.None, false) => (Padded(data), []),
        (Rpf9Compression.Deflate, false) => (Padded(Deflated(data)), []),
        _ => throw new NotSupportedException($"{entry.Path} is stored in a way OpenSix can't write yet."),
    };

    static byte[] Deflated(byte[] data)
    {
        var deflated = new MemoryStream();
        using (var deflate = new DeflateStream(deflated, CompressionLevel.SmallestSize, leaveOpen: true))
            deflate.Write(data);
        return deflated.ToArray();
    }

    static byte[] Padded(byte[] data)
    {
        var padded = new byte[(data.Length + 15) & ~15];
        data.CopyTo(padded, 0);
        return padded;
    }

    // An encrypted entry keeps its crypt row: the ranges it gives are laid over the stored bytes by their number, so the new
    // ones are encrypted the same way, with the entry's key and IV.
    static void Encrypt(Rpf9Entry entry, byte[] stored, Rpf9Keys keys)
    {
        if (entry.Encryption is not { } encryption)
            return;
        var cipher = keys.PayloadCipher(encryption.KeyId)
            ?? throw new NotSupportedException($"{entry.Path} is encrypted with a key OpenSix doesn't have.");
        foreach (var (start, end) in encryption.Ranges(stored.LongLength, 0, stored.LongLength))
            cipher.Apply(encryption.Iv, start, stored.AsSpan((int)start, (int)(end - start)));
    }

    /// <summary>
    /// Appends the bytes to the archive file at <paramref name="path"/>, in which the entry's archive starts at
    /// <paramref name="start"/>, and gives the redirect to them and where they are.
    /// </summary>
    public (Rpf9Redirect Redirect, long At) AppendTo(string path, long start)
    {
        byte[] record = Record.ToArray();
        long at = Rpf9Redirect.Append(path, Stored, record, start);
        return (new(ArchiveId, Place.RecordAt, Place.ChunkRowAt, record, Place.Row.Length > 7 ? Place.Row[7] : (byte)0, Items), at);
    }
}
