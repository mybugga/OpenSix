using System.Buffers.Binary;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

static class ConsoleDictionaryHeader
{
    public static int Read(Rsc7Resource resource, uint address, bool allowShiftedLayout,
        out ReadOnlySpan<byte> hashes, out ReadOnlySpan<byte> entries, string description)
    {
        // On disk this x32 dictionary starts with the instance data. Native relocation
        // supplies the four-byte Delphi class pointer when building the in-memory object.
        if (TryRead(resource, address, fieldOffset: 0, out hashes, out entries))
            return 0;
        // Standalone readers also accepted resources with four leading bytes per object.
        if (allowShiftedLayout && TryRead(resource, address, fieldOffset: 4, out hashes, out entries))
            return 4;
        throw new InvalidDataException($"The {description} has inconsistent counts or invalid array pointers.");
    }

    static bool TryRead(Rsc7Resource resource, uint address, int fieldOffset,
        out ReadOnlySpan<byte> hashes, out ReadOnlySpan<byte> entries)
    {
        hashes = entries = [];
        try
        {
            var arrays = resource.Resolve(address, 0x20 + fieldOffset)[(0x10 + fieldOffset)..];
            int count = BinaryPrimitives.ReadUInt16BigEndian(arrays[12..]);
            if (count != BinaryPrimitives.ReadUInt16BigEndian(arrays[4..]) ||
                count > BinaryPrimitives.ReadUInt16BigEndian(arrays[6..]) ||
                count > BinaryPrimitives.ReadUInt16BigEndian(arrays[14..]))
                return false;
            if (count == 0)
                return true;
            hashes = resource.Resolve(BinaryPrimitives.ReadUInt32BigEndian(arrays), count * 4);
            entries = resource.Resolve(BinaryPrimitives.ReadUInt32BigEndian(arrays[8..]), count * 4);
            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }
}
