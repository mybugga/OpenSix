using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace OpenSix.Core.Archives.Legacy;

internal static class LegacyImgWriter
{
    const uint ResourceMask = 0xC0000000;
    const ushort ResourceMarker = 0x2000;
    const int SectorSize = 2048;
    const int HeaderSize = 20;
    const int RowSize = 16;

    public static void Write(Stream output, IReadOnlyList<LegacyArchiveWriteEntry> entries,
        ReadOnlySpan<byte> originalHeader, byte[]? key)
    {
        if (!originalHeader.IsEmpty && originalHeader.Length != HeaderSize)
            throw new InvalidDataException("The original IMG3 header is incomplete.");
        bool encrypted = originalHeader.IsEmpty ? key != null :
            BinaryPrimitives.ReadUInt32LittleEndian(originalHeader) != LegacyArchive.Img3Magic;
        if (encrypted && key is not { Length: 32 })
            throw new InvalidOperationException("Writing an encrypted IMG3 needs its 32-byte game key.");

        var files = entries.Where(entry => !entry.IsDirectory)
            .OrderBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        int namesStart = checked(files.Length * RowSize);
        int tableSize = namesStart;
        foreach (var file in files)
        {
            if (!LegacyArchive.IsSafePath(file.Path, componentOnly: false) || file.Path.Any(c => c > byte.MaxValue))
                throw new InvalidDataException($"The filename {file.Path} cannot be stored in an IMG3 archive.");
            if (file.IsCompressed || file.IsEncrypted || file.Size != file.StoredSize)
                throw new InvalidDataException($"The payload for {file.Path} must contain its complete IMG3 file bytes.");
            tableSize = checked(tableSize + file.Path.Length + 1);
        }

        byte[] table = new byte[tableSize];
        var offsets = new long[files.Length];
        int nameOffset = namesStart;
        long position = Align((long)HeaderSize + tableSize);
        for (int i = 0; i < files.Length; i++)
        {
            var file = files[i];
            offsets[i] = position;
            position += WriteRow(table.AsSpan(i * RowSize, RowSize), file, position);
            nameOffset += Encoding.Latin1.GetBytes(file.Path.Replace('/', '\\'), table.AsSpan(nameOffset)) + 1;
        }

        Span<byte> header = stackalloc byte[HeaderSize];
        BinaryPrimitives.WriteUInt32LittleEndian(header, LegacyArchive.Img3Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], 3);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..], (uint)files.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(header[12..], (uint)tableSize);
        BinaryPrimitives.WriteUInt16LittleEndian(header[16..], RowSize);
        ushort layout = originalHeader.IsEmpty ? (ushort)0xE9 : BinaryPrimitives.ReadUInt16LittleEndian(originalHeader[18..]);
        BinaryPrimitives.WriteUInt16LittleEndian(header[18..], layout);

        if (encrypted)
        {
            using var aes = Aes.Create();
            aes.Key = key!;
            Encrypt(aes, header[..16]);
            Encrypt(aes, table.AsSpan(0, table.Length & ~15));
        }

        output.SetLength(0);
        output.Position = 0;
        output.Write(header);
        output.Write(table);
        for (int i = 0; i < files.Length; i++)
        {
            var file = files[i];
            output.Position = offsets[i];
            file.CopyStoredTo(output);
            if (output.Position - offsets[i] != file.StoredSize)
                throw new InvalidDataException($"The stored payload size for {file.Path} changed while writing the archive.");
        }
        output.SetLength(position);
    }

    static long WriteRow(Span<byte> row, LegacyArchiveWriteEntry file, long offset)
    {
        if (file.StoredSize < 0 || file.StoredSize > (long)ushort.MaxValue * SectorSize)
            throw new InvalidDataException($"The payload for {file.Path} exceeds the IMG3 file size limit.");
        if (offset / SectorSize > uint.MaxValue)
            throw new InvalidDataException("The IMG3 archive exceeds its sector address range.");

        long allocated = Align(file.StoredSize);
        ushort padding = (ushort)(allocated - file.StoredSize);
        if (file.IsResource)
        {
            if ((file.ResourceFlags & ResourceMask) != ResourceMask)
                throw new InvalidDataException($"The IMG3 resource flags for {file.Path} are invalid.");
            BinaryPrimitives.WriteUInt32LittleEndian(row, file.ResourceFlags);
            BinaryPrimitives.WriteUInt32LittleEndian(row[4..], file.ResourceVersion);
            padding |= ResourceMarker;
            if (file.TableRow is { Length: RowSize } previous &&
                (BinaryPrimitives.ReadUInt32LittleEndian(previous) & ResourceMask) == ResourceMask)
            {
                long previousSize = SectorSize * (long)BinaryPrimitives.ReadUInt16LittleEndian(previous.AsSpan(12));
                ushort previousPadding = BinaryPrimitives.ReadUInt16LittleEndian(previous.AsSpan(14));
                if (previousSize - (previousPadding & ~ResourceMarker) == file.StoredSize)
                {
                    allocated = previousSize;
                    padding = previousPadding;
                }
            }
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(row, (uint)file.StoredSize);
        }
        BinaryPrimitives.WriteUInt32LittleEndian(row[8..], (uint)(offset / SectorSize));
        BinaryPrimitives.WriteUInt16LittleEndian(row[12..], (ushort)(allocated / SectorSize));
        BinaryPrimitives.WriteUInt16LittleEndian(row[14..], padding);
        return allocated;
    }

    static long Align(long size) => (size + SectorSize - 1) & ~(SectorSize - 1L);

    static void Encrypt(Aes aes, Span<byte> blocks)
    {
        if (blocks.IsEmpty)
            return;
        for (int i = 0; i < 16; i++)
            aes.EncryptEcb(blocks, blocks, PaddingMode.None);
    }
}
