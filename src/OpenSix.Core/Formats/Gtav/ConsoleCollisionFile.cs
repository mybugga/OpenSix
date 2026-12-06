using System.Buffers.Binary;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>GTA V version 42 collision bounds for PlayStation 3 and Xbox 360.</summary>
public sealed class ConsoleCollisionFile
{
    public const uint ResourceVersion = 42;
    const uint Root = 0x50000000;

    public IReadOnlyList<CollisionDictionaryEntry> Entries { get; }
    public IReadOnlyList<string> Issues { get; }

    ConsoleCollisionFile(IReadOnlyList<CollisionDictionaryEntry> entries, IReadOnlyList<string> issues) =>
        (Entries, Issues) = (entries, issues);

    public static ConsoleCollisionFile Load(byte[] file, Rpf7Platform platform, bool dictionary)
    {
        if (file.Length < 16 || Word(file) != Rsc7Resource.Magic || Word(file.AsSpan(4)) != ResourceVersion)
            throw new InvalidDataException("A PlayStation 3 or Xbox 360 collision file requires a big-endian RSC7 version 42 resource.");
        var resource = platform switch
        {
            Rpf7Platform.PlayStation3 => Rsc7Resource.LoadBigEndian(file),
            Rpf7Platform.Xbox360 => Rsc7Resource.LoadXbox360(file),
            _ => throw new ArgumentOutOfRangeException(nameof(platform)),
        };
        var issues = new List<string>();
        var reader = new CollisionBound.ConsoleBoundsReader(resource, issues);
        if (!dictionary)
            return new([new CollisionDictionaryEntry(0, reader.Read(Root))], issues);

        // Console physics stores use pgDictionary32 with parallel hash and bound pointer arrays.
        ConsoleDictionaryHeader.Read(resource, Root, allowShiftedLayout: false,
            out var hashes, out var pointers, "console collision dictionary");
        var entries = new List<CollisionDictionaryEntry>();
        for (int offset = 0; offset < pointers.Length; offset += 4)
        {
            uint pointer = Word(pointers[offset..]);
            if (pointer is 0 or uint.MaxValue)
                continue;
            uint hash = Word(hashes[offset..]);
            try
            {
                entries.Add(new(hash, reader.Read(pointer)));
            }
            catch (Exception error) when (error is InvalidDataException or OverflowException)
            {
                issues.Add($"0x{hash:X8}: {error.Message}");
            }
        }
        return new(entries, issues);
    }

    static uint Word(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32BigEndian(bytes);
}
