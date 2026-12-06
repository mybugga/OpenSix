using System.Buffers.Binary;
using System.Text;

namespace OpenSix.Core.Formats.Meta;

public sealed partial class MetaReader
{
    readonly List<string> issues = [];
    int depth;

    public IReadOnlyList<string> Issues => issues;

    MetaStruct ReadRdr2Struct(MetaStructInfo info, byte[] data, int offset)
    {
        if (depth >= 64)
            throw new InvalidDataException("The RDR2 metadata has cyclic or excessively nested structures.");
        depth++;
        try
        {
            var result = new MetaStruct(info);
            foreach (var member in info.Members)
            {
                try
                {
                    result[member] = ReadValue(info, member, data, checked(offset + member.Offset));
                }
                catch (Exception error) when (error is InvalidDataException or ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException)
                {
                    string message = error is InvalidDataException ? error.Message : "The field extends beyond its data block.";
                    issues.Add($"Type 0x{info.Hash:X8}, member 0x{member.NameHash:X8}. {message}");
                    result[member] = new MetaUnreadableValue(message);
                }
            }
            return result;
        }
        finally
        {
            depth--;
        }
    }

    (MetaBlock Block, int Offset)? ResolveRdr2(ReadOnlySpan<byte> data)
    {
        uint low = U32(data);
        // PSO6 swaps the leading word only. The remaining word stays little-endian in both containers.
        ulong pointer = low | ((ulong)BinaryPrimitives.ReadUInt32LittleEndian(data[4..]) << 32);
        if (pointer == 0)
            return null;
        int index = (int)(pointer & 0xFFFFF);
        ulong offset = (pointer >> 20) & 0xFFFFFFFFF;
        if (Fits(index, offset))
            return (file.Blocks[index - 1], (int)offset);

        // Some binary PSO arrays retain the 12-bit content index used by earlier files.
        if (big)
        {
            index = (int)(low & 0xFFF);
            offset = low >> 12;
            if (Fits(index, offset))
                return (file.Blocks[index - 1], (int)offset);
        }
        throw new InvalidDataException($"RDR2 metadata pointer 0x{pointer:X16} lies outside its data blocks.");

        bool Fits(int block, ulong byteOffset) => block > 0 && block <= file.Blocks.Count &&
            byteOffset <= (ulong)file.Blocks[block - 1].Data.Length;
    }

    static string Rdr2Text(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? bytes : bytes[..end]);
    }

    List<object?> ReadRdr2Array(MetaStructInfo owner, MetaMemberInfo element, (MetaBlock Block, int Offset)? target, int count)
    {
        if (target is not { } start)
            throw new InvalidDataException("A nonempty RDR2 array has no data pointer.");
        int stride = Rdr2ElementSize(element);
        var block = start.Block;
        int offset = start.Offset;
        int blockIndex = file.Blocks.IndexOf(block);
        var list = new List<object?>(count);
        for (int i = 0; i < count; i++)
        {
            if (offset > block.Data.Length - stride)
            {
                if (++blockIndex == file.Blocks.Count || file.Blocks[blockIndex].TypeHash != start.Block.TypeHash)
                    throw new InvalidDataException("The RDR2 array extends beyond its data blocks.");
                block = file.Blocks[blockIndex];
                offset = 0;
            }
            list.Add(ReadValue(owner, element, block.Data, offset));
            offset += stride;
        }
        return list;
    }

    int Rdr2ElementSize(MetaMemberInfo element) => element.DataType switch
    {
        MetaDataType.AtBinaryMap64 => 32,
        MetaDataType.InlineBitset when element.Count is > 0 and <= 4096 => ((element.Count + 31) / 32) * 4,
        _ => ElementSize(file.Schema, element),
    };

    List<MetaMapEntry> ReadRdr2Map(MetaStructInfo owner, MetaMemberInfo member, ReadOnlySpan<byte> data)
    {
        int count = U16(data[16..]);
        if (count == 0)
            return [];
        if (data[0] != 1)
            throw new InvalidDataException("The RDR2 map does not have a supported data header.");
        if (Resolve(data[8..]) is not { } target)
            throw new InvalidDataException("The RDR2 map has no data pointer.");
        var pair = big ? file.Schema.Struct(target.Block.TypeHash) : null;
        var key = pair?.Members.ElementAtOrDefault(0) ?? member.Element;
        var value = pair?.Members.ElementAtOrDefault(1) ?? member.MapValue;
        if (key == null || value == null)
            throw new InvalidDataException("The RDR2 map has no key or value description.");
        int keyOffset = pair != null ? key.Offset : 0;
        int valueOffset = pair != null ? value.Offset : 8;
        int size = pair?.Size ?? ((8 + Rdr2ElementSize(value) + 7) & ~7);
        if (size <= 0 || count > (target.Block.Data.Length - target.Offset) / size)
            throw new InvalidDataException("RDR2 map entries extend beyond their data block.");
        var result = new List<MetaMapEntry>(count);
        for (int i = 0; i < count; i++)
        {
            int start = target.Offset + i * size;
            result.Add(new MetaMapEntry(ReadValue(pair ?? owner, key, target.Block.Data, start + keyOffset),
                ReadValue(pair ?? owner, value, target.Block.Data, start + valueOffset))
            {
                KeyMember = key,
                ValueMember = value,
            });
        }
        return result;
    }

    MetaFlags ReadRdr2Flags(MetaMemberInfo member, ReadOnlySpan<byte> data)
    {
        if (member.Count is < 1 or > 4096)
            throw new InvalidDataException("The RDR2 inline bitset has an invalid size.");
        var words = new uint[(member.Count + 31) / 32];
        for (int i = 0; i < words.Length; i++)
            words[i] = U32(data[(i * 4)..]);
        return new MetaFlags(0, BitsetEnum(member), member.Count) { ExtendedWords = words };
    }
}
