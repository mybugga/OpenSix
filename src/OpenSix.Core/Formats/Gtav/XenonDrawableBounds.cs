using System.Buffers.Binary;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>Collision bounds stored in a GTA V Xbox 360 drawable or drawable dictionary.</summary>
public sealed class XenonDrawableBounds
{
    public const uint ResourceVersion = 164;
    const uint Root = 0x50000000;

    public IReadOnlyList<CollisionDictionaryEntry> Entries { get; }
    public IReadOnlyList<string> Issues { get; }

    XenonDrawableBounds(List<CollisionDictionaryEntry> entries, List<string> issues) => (Entries, Issues) = (entries, issues);

    public static XenonDrawableBounds Load(byte[] file, string fileName)
    {
        var (resource, drawables) = Open(file, fileName);
        return Read(resource, drawables);
    }

    internal readonly record struct Entry(uint Address, uint Hash, string Name);

    internal static (Rsc7Resource Resource, Entry[] Drawables) Open(byte[] file, string fileName)
    {
        bool dictionary = Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".xdr" or ".ydr" => false,
            ".xdd" or ".ydd" => true,
            _ => throw new InvalidDataException("Unrecognized Xbox 360 drawable extension."),
        };
        if (file.Length < 16 || Word(file) != Rsc7Resource.Magic || Word(file.AsSpan(4)) != ResourceVersion)
            throw new InvalidDataException("An Xbox 360 drawable requires a big-endian RSC7 version 164 resource.");

        var resource = Rsc7Resource.LoadXbox360(file);
        if (!dictionary)
            return (resource, [new Entry(Root, 0, Path.GetFileNameWithoutExtension(fileName))]);

        return (resource, ReadDictionary(resource, Root));
    }

    internal static Entry[] ReadDictionary(Rsc7Resource resource, uint address)
    {
        var header = resource.Resolve(address, 0x20);
        int count = Half(header[0x1C..]);
        if (Half(header[0x14..]) != count || Half(header[0x16..]) < count || Half(header[0x1E..]) < count)
            throw new InvalidDataException("The Xbox 360 drawable dictionary has inconsistent array counts.");
        if (count == 0)
            return [];
        var hashes = resource.Resolve(Word(header[0x10..]), count * 4);
        var drawables = resource.Resolve(Word(header[0x18..]), count * 4);
        var entries = new Entry[count];
        for (int i = 0; i < count; i++)
        {
            uint hash = Word(hashes[(i * 4)..]);
            entries[i] = new(Word(drawables[(i * 4)..]), hash, $"0x{hash:X8}");
        }
        return entries;
    }

    internal static XenonDrawableBounds Read(Rsc7Resource resource, Entry[] drawables)
    {
        var entries = new List<CollisionDictionaryEntry>();
        var issues = new List<string>();
        var reader = new CollisionBound.ConsoleBoundsReader(resource, issues);
        foreach (var drawable in drawables)
        {
            if (drawable.Address is 0 or uint.MaxValue)
                continue;
            try
            {
                // The native Xenon model viewer reads this gtaDrawable pointer as a phBound_x32.
                uint address = Word(resource.Resolve((ulong)drawable.Address + 0x8C, 4));
                if (address is not (0 or uint.MaxValue))
                    entries.Add(new(drawable.Hash, reader.Read(address)));
            }
            catch (Exception error) when (error is InvalidDataException or OverflowException)
            {
                issues.Add($"{drawable.Name}: {error.Message}");
            }
        }
        return new(entries, issues);
    }

    static ushort Half(ReadOnlySpan<byte> source) => BinaryPrimitives.ReadUInt16BigEndian(source);
    static uint Word(ReadOnlySpan<byte> source) => BinaryPrimitives.ReadUInt32BigEndian(source);
}
