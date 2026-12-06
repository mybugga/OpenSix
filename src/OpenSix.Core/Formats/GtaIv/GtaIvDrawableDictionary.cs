using System.Buffers.Binary;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.GtaIv;

/// <summary>Reads GTA IV and EFLC PC drawable dictionaries.</summary>
public static class GtaIvDrawableDictionary
{
    public const uint ResourceType = 0x6E;

    public static Drawable LoadModel(byte[] file, uint hash, string? name = null) =>
        WftFragment.LoadMapDrawable(file, name ?? $"0x{hash:X8}", hash);

    public static IReadOnlyList<uint> ReadModelHashes(byte[] file)
    {
        var (system, graphics) = Rsc5Resource.ReadSegments(file);
        RequireDrawableType(file);
        return Array.AsReadOnly(ReadEntries(system.Span, graphics.Span).Select(entry => entry.Hash).ToArray());
    }

    internal static void RequireDrawableType(ReadOnlySpan<byte> file)
    {
        if (BinaryPrimitives.ReadUInt32LittleEndian(file[4..]) != ResourceType)
            throw new InvalidDataException("GTA IV PC drawables use RSC5 resource type 110.");
    }

    internal static (uint Hash, uint Pointer)[] ReadEntries(ReadOnlySpan<byte> system, ReadOnlySpan<byte> graphics) =>
        ReadEntries(system, graphics, system);

    internal static (uint Hash, uint Pointer)[] ReadEntries(ReadOnlySpan<byte> system, ReadOnlySpan<byte> graphics, ReadOnlySpan<byte> header)
    {
        if (header.Length < 0x20)
            throw new InvalidDataException("The WDD header is truncated.");

        int count = BinaryPrimitives.ReadUInt16LittleEndian(header[0x1C..]);
        if (BinaryPrimitives.ReadUInt16LittleEndian(header[0x14..]) != count)
            throw new InvalidDataException("The WDD hash and drawable tables have different counts.");
        if (count == 0)
            return [];

        var hashes = ReadTable(system, graphics, BinaryPrimitives.ReadUInt32LittleEndian(header[0x10..]), count);
        var pointers = ReadTable(system, graphics, BinaryPrimitives.ReadUInt32LittleEndian(header[0x18..]), count);
        var entries = new (uint Hash, uint Pointer)[count];
        for (int index = 0; index < entries.Length; index++)
            entries[index] = (BinaryPrimitives.ReadUInt32LittleEndian(hashes[(index * 4)..]),
                BinaryPrimitives.ReadUInt32LittleEndian(pointers[(index * 4)..]));
        return entries;
    }

    static ReadOnlySpan<byte> ReadTable(ReadOnlySpan<byte> system, ReadOnlySpan<byte> graphics, uint pointer, int count)
    {
        int offset = (int)(pointer & 0x0FFFFFFF);
        var segment = (pointer & 0xF0000000) switch
        {
            0x50000000 => system,
            0x60000000 => graphics,
            _ => throw new InvalidDataException("A WDD table has an invalid segment pointer."),
        };
        if (offset > segment.Length - count * 4)
            throw new InvalidDataException("A WDD table is truncated.");
        return segment.Slice(offset, count * 4);
    }
}

public static partial class WftFragment
{
    public static IReadOnlyList<Drawable> LoadDrawables(byte[] file, string fileName, Func<uint, string?>? resolveName = null)
    {
        string extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (extension is not (".wdr" or ".wdd"))
            throw new ArgumentException("Expected a GTA IV WDR or WDD file name.", nameof(fileName));
        var (system, graphics) = Rsc5Resource.ReadSegments(file);
        GtaIvDrawableDictionary.RequireDrawableType(file);
        return new Reader(system, graphics).ReadDrawableFile(fileName, extension == ".wdd", resolveName);
    }

    sealed partial class Reader
    {
        public IReadOnlyList<Drawable> ReadDrawableFile(string fileName, bool isDictionary, Func<uint, string?>? resolveName)
        {
            IReadOnlyList<Drawable> models = isDictionary
                ? GtaIvDrawableDictionary.ReadEntries(system.Span, graphics.Span).Where(entry => entry.Pointer != 0)
                    .Select(entry => ReadDrawable(entry.Pointer, resolveName?.Invoke(entry.Hash) ?? $"0x{entry.Hash:X8}")).ToArray()
                : [ReadDrawable(0x50000000, Path.GetFileNameWithoutExtension(fileName))];
            if (!models.Any(HasMeshes))
                throw new InvalidDataException("This drawable resource does not contain displayable geometry.");
            return models;
        }
    }
}
