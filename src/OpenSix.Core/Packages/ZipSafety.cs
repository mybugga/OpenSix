using System.Buffers.Binary;
using System.IO.Compression;

namespace OpenSix.Core.Packages;

/// <summary>A ZIP that fails <see cref="ZipSafety"/>'s checks; <see cref="UnsupportedMethod"/> when only its compression method is the problem.</summary>
internal sealed class UnsafeZipException(string reason, bool unsupportedMethod = false) : IOException(reason)
{
    public bool UnsupportedMethod { get; } = unsupportedMethod;
}

/// <summary>
/// The checks a mod package's ZIP passes before anything in it is trusted: its structure (<see cref="ValidateStructure"/>,
/// shared by .oiv and .o6mod) and, for a package whose entries become files, their names and sizes (<see cref="ValidateEntries"/>).
/// </summary>
internal static class ZipSafety
{
    /// <summary>The most a package may unpack to, all entries together.</summary>
    public const long MaxTotalSize = 4L << 30;
    /// <summary>The most one entry may unpack to.</summary>
    public const long MaxEntrySize = 2L << 30;
    /// <summary>The most an entry may grow by when unpacked (a zip bomb grows by thousands).</summary>
    public const int MaxRatio = 200;
    /// <summary>Entries smaller than this unpacked are not held to <see cref="MaxRatio"/>: a small file of one repeated byte compresses that well.</summary>
    public const long RatioFloor = 1L << 20;

    static readonly int[] KnownMethods = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 12, 14, 18, 19, 97, 98];

    /// <summary>
    /// Structural checks done before trusting the ZIP: end-of-central-directory within the last 64 KB, a complete central
    /// directory, local headers where it says, known methods, no ZIP64, no encryption, and only Stored/Deflate in use.
    /// </summary>
    public static void ValidateStructure(Stream stream)
    {
        long length = stream.Length;
        if (length < 22)
            throw new UnsafeZipException("too short");
        int tail = (int)Math.Min(length, 65536 + 22);
        var buffer = new byte[tail];
        stream.Position = length - tail;
        stream.ReadExactly(buffer);
        int eocd = -1;
        for (int i = tail - 22; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(i)) == 0x06054B50)
            {
                eocd = i;
                break;
            }
        }
        if (eocd < 0)
            throw new UnsafeZipException("end of central directory not found");
        int entries = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(eocd + 10));
        uint dirSize = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(eocd + 12));
        uint dirOffset = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(eocd + 16));
        if (dirOffset == 0xFFFFFFFF || dirSize == 0xFFFFFFFF || entries == 0xFFFF || dirOffset + (long)dirSize > length)
            throw new UnsafeZipException("ZIP64 or truncated central directory");

        var directory = new byte[dirSize];
        stream.Position = dirOffset;
        stream.ReadExactly(directory);
        int pos = 0;
        Span<byte> local = stackalloc byte[30];
        for (int i = 0; i < entries; i++)
        {
            if (pos + 46 > directory.Length || BinaryPrimitives.ReadUInt32LittleEndian(directory.AsSpan(pos)) != 0x02014B50)
                throw new UnsafeZipException("bad central directory record");
            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(directory.AsSpan(pos + 8));
            ushort method = BinaryPrimitives.ReadUInt16LittleEndian(directory.AsSpan(pos + 10));
            int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(directory.AsSpan(pos + 28));
            int extraLength = BinaryPrimitives.ReadUInt16LittleEndian(directory.AsSpan(pos + 30));
            int commentLength = BinaryPrimitives.ReadUInt16LittleEndian(directory.AsSpan(pos + 32));
            uint localOffset = BinaryPrimitives.ReadUInt32LittleEndian(directory.AsSpan(pos + 42));
            if (!KnownMethods.Contains(method))
                throw new UnsafeZipException($"unknown compression method {method}");
            if ((flags & 1) != 0)
                throw new UnsafeZipException("encrypted entries are not supported");
            if (localOffset + 30L > length)
                throw new UnsafeZipException("local header out of range");
            stream.Position = localOffset;
            stream.ReadExactly(local);
            if (BinaryPrimitives.ReadUInt32LittleEndian(local) != 0x04034B50)
                throw new UnsafeZipException("bad local header");
            if (method is not (0 or 8))
                throw new UnsafeZipException($"method {method}", unsupportedMethod: true);
            pos += 46 + nameLength + extraLength + commentLength;
        }
    }

    /// <summary>Where the data of the files under a folder starts in a ZIP that passed <see cref="ValidateStructure"/>; they must be stored as they are.</summary>
    public static Dictionary<string, long> StoredFiles(Stream stream, string folder)
    {
        ValidateStructure(stream);
        var tail = new byte[(int)Math.Min(stream.Length, 65536 + 22)];
        stream.Position = stream.Length - tail.Length;
        stream.ReadExactly(tail);
        int end = tail.AsSpan().LastIndexOf("PK\x05\x06"u8);
        var directory = new byte[BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(end + 12))];
        stream.Position = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(end + 16));
        stream.ReadExactly(directory);
        var files = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        Span<byte> local = stackalloc byte[30];
        for (int at = 0; at < directory.Length;)
        {
            var record = directory.AsSpan(at);
            int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(record[28..]);
            string name = System.Text.Encoding.UTF8.GetString(record.Slice(46, nameLength));
            if (name.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
            {
                if (BinaryPrimitives.ReadUInt16LittleEndian(record[10..]) != 0)
                    throw new UnsafeZipException($"\"{name}\" is not stored as it is");
                uint header = BinaryPrimitives.ReadUInt32LittleEndian(record[42..]);
                stream.Position = header;
                stream.ReadExactly(local);
                files[name] = header + local.Length + BinaryPrimitives.ReadUInt16LittleEndian(local[26..]) + BinaryPrimitives.ReadUInt16LittleEndian(local[28..]);
            }
            at += 46 + nameLength + BinaryPrimitives.ReadUInt16LittleEndian(record[30..]) + BinaryPrimitives.ReadUInt16LittleEndian(record[32..]);
        }
        return files;
    }

    /// <summary>
    /// The entries' names and sizes, for a package whose entries are unpacked: no <c>..</c>, absolute paths or drive letters,
    /// no two entries of one name (ignoring case and slash style), at most <see cref="MaxEntrySize"/> each and
    /// <see cref="MaxTotalSize"/> together, and none growing more than <see cref="MaxRatio"/> times.
    /// </summary>
    public static void ValidateEntries(ZipArchive zip)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            string name = entry.FullName.Replace('\\', '/');
            if (!IsSafeName(name))
                throw new UnsafeZipException($"unsafe entry name \"{entry.FullName}\"");
            if (!names.Add(name.TrimEnd('/')))
                throw new UnsafeZipException($"two entries named \"{entry.FullName}\"");
            if (entry.Length > MaxEntrySize)
                throw new UnsafeZipException($"\"{entry.FullName}\" unpacks to more than {MaxEntrySize >> 30} GB");
            total += entry.Length;
            if (total > MaxTotalSize)
                throw new UnsafeZipException($"the entries unpack to more than {MaxTotalSize >> 30} GB");
            if (entry.Length >= RatioFloor && entry.Length > (long)MaxRatio * Math.Max(1, entry.CompressedLength))
                throw new UnsafeZipException($"\"{entry.FullName}\" grows more than {MaxRatio} times when unpacked");
        }
    }

    /// <summary>A relative path of plain parts: not empty, no <c>.</c> or <c>..</c> parts, no root, drive or other <c>:</c>.</summary>
    public static bool IsSafeName(string name)
    {
        name = name.Replace('\\', '/');
        if (name.Length == 0 || name.StartsWith('/') || name.Contains(':') || name.Contains('\0'))
            return false;
        return name.TrimEnd('/').Split('/').All(part => part.Length > 0 && part != "." && part != "..");
    }

    /// <summary>An entry's bytes, refusing more than its declared size (a central directory can understate it).</summary>
    public static byte[] Read(ZipArchiveEntry entry)
    {
        using var input = entry.Open();
        var data = new byte[entry.Length];
        input.ReadExactly(data);
        if (input.ReadByte() >= 0)
            throw new UnsafeZipException($"\"{entry.FullName}\" unpacks to more than its stated size");
        return data;
    }

    /// <summary>Copies an entry to a file, refusing more than its declared size (nothing is left behind when it fails).</summary>
    public static void Extract(ZipArchiveEntry entry, string path)
    {
        try
        {
            using var input = entry.Open();
            using var output = File.Create(path);
            var buffer = new byte[1 << 20];
            long left = entry.Length;
            int read;
            while ((read = input.Read(buffer, 0, (int)Math.Min(buffer.Length, left + 1))) > 0)
            {
                if (read > left)
                    throw new UnsafeZipException($"\"{entry.FullName}\" unpacks to more than its stated size");
                output.Write(buffer, 0, read);
                left -= read;
            }
            if (left > 0)
                throw new UnsafeZipException($"\"{entry.FullName}\" is cut short");
        }
        catch
        {
            File.Delete(path);
            throw;
        }
    }
}
