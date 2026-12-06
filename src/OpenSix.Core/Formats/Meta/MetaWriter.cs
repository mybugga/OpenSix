using System.Buffers.Binary;
using System.Text;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Meta;

/// <summary>
/// Writes a value tree back into the binary container it came from, using the original file's schema
///. Data blocks follow OpenIV's layout: the root is block 1, there is one block per type,
/// objects are written depth-first in member order, and an array's element storage is reserved before its elements are
/// written. PSO files get PSIN/PMAP/PSCH/PSIG, optional STRS/STRF and a CHKS checksum; resources become RSC7 meta files.
/// </summary>
public sealed class MetaWriter(MetaFile original)
{
    readonly bool big = original.BigEndian;
    readonly MetaSchema schema = original.Schema;
    readonly List<(uint Type, MemoryStream Data)> blocks = [];

    public byte[] Write(MetaStruct root, IEnumerable<(string Text, bool Final)> strings)
    {
        if (original.IsRdr2)
            throw new InvalidOperationException("Red Dead Redemption 2 metadata is read-only.");
        blocks.Clear();
        var (index, offset) = Allocate(root.TypeHash, root.Info.Size);
        WriteStruct(root, index, offset);
        return original.Container == MetaContainer.Pso ? SerializePso(strings) : SerializeResource();
    }

    // ------------------------------------------------------------------ blocks

    (int Index, int Offset) Allocate(uint type, int size)
    {
        for (int i = blocks.Count - 1; i >= 0; i--)
        {
            if (blocks[i].Type != type)
                continue;
            int at = (int)blocks[i].Data.Length;
            blocks[i].Data.SetLength(at + size);
            return (i + 1, at);
        }
        var data = new MemoryStream();
        data.SetLength(size);
        blocks.Add((type, data));
        return (blocks.Count, 0);
    }

    static uint Pointer(int index, int offset) => (uint)index | (uint)offset << 12;

    Span<byte> At(int index, int offset, int length) => blocks[index - 1].Data.GetBuffer().AsSpan(offset, length);

    void U16(int index, int offset, ushort value)
    {
        if (big) BinaryPrimitives.WriteUInt16BigEndian(At(index, offset, 2), value);
        else BinaryPrimitives.WriteUInt16LittleEndian(At(index, offset, 2), value);
    }

    void U32(int index, int offset, uint value)
    {
        if (big) BinaryPrimitives.WriteUInt32BigEndian(At(index, offset, 4), value);
        else BinaryPrimitives.WriteUInt32LittleEndian(At(index, offset, 4), value);
    }

    void U64(int index, int offset, ulong value)
    {
        if (big) BinaryPrimitives.WriteUInt64BigEndian(At(index, offset, 8), value);
        else BinaryPrimitives.WriteUInt64LittleEndian(At(index, offset, 8), value);
    }

    void F32(int index, int offset, float value) => U32(index, offset, (uint)BitConverter.SingleToInt32Bits(value));

    /// <summary>The block type used for arrays of a primitive: the parser type code in PSO files, the data type code in resources.</summary>
    uint PrimitiveBlockType(MetaMemberInfo element)
    {
        if (!big)
            return element.DataType switch
            {
                MetaDataType.StringPointer64 => (uint)MetaDataType.Pointer64,
                MetaDataType.Enum32 or MetaDataType.Bitset32 => (uint)MetaDataType.U32,
                _ => (uint)element.DataType,
            };
        return element.DataType switch
        {
            MetaDataType.S8 => 1,
            MetaDataType.U8 => 2,
            MetaDataType.S16 => 3,
            MetaDataType.U16 => 4,
            MetaDataType.S32 => 5,
            MetaDataType.U32 or MetaDataType.StringHash or MetaDataType.PartialStringHash or MetaDataType.NsStringHash
                or MetaDataType.LiteralStringHash or MetaDataType.Enum32 or MetaDataType.Bitset32 => 6,
            MetaDataType.Float => 7,
            MetaDataType.Vec2 => 8,
            MetaDataType.Vec3 or MetaDataType.Vec3V => 9,
            MetaDataType.Vec4V => 10,
            MetaDataType.Pointer64 or MetaDataType.StringPointer64 => 12,
            _ => element.ParserType,
        };
    }

    uint CharBlockType => big ? 1u : (uint)MetaDataType.S8;

    // ------------------------------------------------------------------ values

    void WriteStruct(MetaStruct value, int index, int offset)
    {
        foreach (var member in value.Info.Members)
            WriteValue(value.Info, member, value[member], index, offset + member.Offset, value);
    }

    void WriteValue(MetaStructInfo owner, MetaMemberInfo member, object? value, int index, int at, MetaStruct? ownerValue)
    {
        switch (member.DataType)
        {
            case MetaDataType.Bool:
                At(index, at, 1)[0] = value is true ? (byte)1 : (byte)0;
                break;
            case MetaDataType.S8 or MetaDataType.U8:
                At(index, at, 1)[0] = unchecked((byte)(long)(value ?? 0L));
                break;
            case MetaDataType.S16 or MetaDataType.U16:
                U16(index, at, unchecked((ushort)(long)(value ?? 0L)));
                break;
            case MetaDataType.S32 or MetaDataType.U32:
                U32(index, at, unchecked((uint)(long)(value ?? 0L)));
                break;
            case MetaDataType.S64:
                U64(index, at, unchecked((ulong)(long)(value ?? 0L)));
                break;
            case MetaDataType.U64:
                U64(index, at, (ulong)(value ?? 0UL));
                break;
            case MetaDataType.Float or MetaDataType.ScalarV:
                F32(index, at, (float)(value ?? 0f));
                break;
            case MetaDataType.Float16:
                U16(index, at, BitConverter.HalfToUInt16Bits((Half)(float)(value ?? 0f)));
                break;
            case MetaDataType.Double:
                U64(index, at, (ulong)BitConverter.DoubleToInt64Bits((double)(value ?? 0d)));
                break;
            case MetaDataType.Vec2 or MetaDataType.Vec2V or MetaDataType.Vec3 or MetaDataType.Vec3V or MetaDataType.Vec4V
                or MetaDataType.Mat33V or MetaDataType.Mat34V or MetaDataType.Mat44V:
            {
                var v = (float[]?)value ?? [];
                for (int i = 0; i < v.Length; i++)
                    F32(index, at + i * 4, v[i]);
                if (member.DataType == MetaDataType.Vec3V)
                    F32(index, at + 12, 0); // the 4th lane of a VEC3V is written as 0
                break;
            }
            case MetaDataType.StringMember:
            {
                var bytes = Packages.OivPackage.AnsiEncoding.GetBytes((string?)value ?? "");
                var target = At(index, at, member.Count);
                target.Clear();
                bytes.AsSpan(0, Math.Min(bytes.Length, member.Count)).CopyTo(target);
                break;
            }
            case MetaDataType.StringPointer64:
                U32(index, at, WriteChars((string?)value ?? "", out _));
                U32(index, at + 4, 0);
                break;
            case MetaDataType.AtString64:
            {
                var text = (string?)value ?? "";
                U32(index, at, WriteChars(text, out int length));
                U32(index, at + 4, 0);
                U16(index, at + 8, (ushort)length);
                U16(index, at + 10, (ushort)(length == 0 ? 0 : length + 1));
                U32(index, at + 12, 0);
                break;
            }
            case MetaDataType.StringHash or MetaDataType.PartialStringHash or MetaDataType.NsStringHash or MetaDataType.LiteralStringHash:
                U32(index, at, value is MetaHash h ? h.Value : 0);
                break;
            case MetaDataType.Enum8 or MetaDataType.Enum16 or MetaDataType.Enum32:
            {
                int number = value is MetaEnumValue e ? e.Value : 0;
                if (member.DataType == MetaDataType.Enum8)
                    At(index, at, 1)[0] = unchecked((byte)number);
                else if (member.DataType == MetaDataType.Enum16)
                    U16(index, at, unchecked((ushort)number));
                else
                    U32(index, at, unchecked((uint)number));
                break;
            }
            case MetaDataType.Bitset8 or MetaDataType.Bitset16 or MetaDataType.Bitset32:
            {
                ulong bits = value is MetaFlags f ? f.Bits : 0;
                if (member.DataType == MetaDataType.Bitset8)
                    At(index, at, 1)[0] = (byte)bits;
                else if (member.DataType == MetaDataType.Bitset16)
                    U16(index, at, (ushort)bits);
                else
                    U32(index, at, (uint)bits);
                break;
            }
            case MetaDataType.Struct:
                if (value is MetaStruct inline)
                    WriteStruct(inline, index, at);
                break;
            case MetaDataType.Pointer64:
            {
                uint pointer = 0;
                if (value is MetaStruct target)
                {
                    var (ti, to) = Allocate(target.TypeHash, target.Info.Size);
                    pointer = Pointer(ti, to);
                    U32(index, at, pointer);
                    WriteStruct(target, ti, to);
                }
                else
                {
                    U32(index, at, 0);
                }
                U32(index, at + 4, 0);
                break;
            }
            case MetaDataType.AtArray64 or MetaDataType.AtArray64_32BitIdx:
            {
                var items = (List<object?>?)value ?? [];
                var element = member.Element!;
                if (items.Count == 0)
                {
                    At(index, at, 16).Clear();
                    break;
                }
                int size = MetaReader.ElementSize(schema, element);
                uint type = element.DataType == MetaDataType.Struct ? element.ReferenceHash : PrimitiveBlockType(element);
                var (ei, eo) = Allocate(type, items.Count * size);
                U32(index, at, Pointer(ei, eo));
                U32(index, at + 4, 0);
                if (member.DataType == MetaDataType.AtArray64)
                {
                    U16(index, at + 8, (ushort)items.Count);
                    U16(index, at + 10, (ushort)items.Count);
                    U32(index, at + 12, 0);
                }
                else
                {
                    U32(index, at + 8, (uint)items.Count);
                    U32(index, at + 12, (uint)items.Count);
                }
                for (int i = 0; i < items.Count; i++)
                    WriteValue(owner, element, items[i], ei, eo + i * size, null);
                break;
            }
            case MetaDataType.AtFixedArray or MetaDataType.ArrayMember:
            {
                var items = (List<object?>?)value ?? [];
                var element = member.Element!;
                int size = MetaReader.ElementSize(schema, element);
                for (int i = 0; i < Math.Min(items.Count, member.Count); i++)
                    WriteValue(owner, element, items[i], index, at + i * size, null);
                if (member.DataType == MetaDataType.AtFixedArray)
                    U32(index, at + member.Count * size, (uint)member.Count);
                break;
            }
            case MetaDataType.ArrayPointer64WithCount:
            {
                var bytes = (byte[]?)value ?? [];
                if (bytes.Length == 0)
                {
                    U32(index, at, 0);
                    U32(index, at + 4, 0);
                    break;
                }
                var (bi, bo) = Allocate(big ? 17u : (uint)MetaDataType.U8, bytes.Length);
                bytes.CopyTo(At(bi, bo, bytes.Length));
                U32(index, at, Pointer(bi, bo));
                U32(index, at + 4, 0);
                break;
            }
        }
    }

    /// <summary>Stores text and its terminating zero in the character block; returns the pointer (0 for empty text).</summary>
    uint WriteChars(string text, out int length)
    {
        var bytes = Packages.OivPackage.AnsiEncoding.GetBytes(text);
        length = bytes.Length;
        if (bytes.Length == 0)
            return 0;
        var (ci, co) = Allocate(CharBlockType, bytes.Length + 1);
        bytes.CopyTo(At(ci, co, bytes.Length));
        At(ci, co + bytes.Length, 1)[0] = 0;
        return Pointer(ci, co);
    }

    // ------------------------------------------------------------------ PSO container

    static void BE32(MemoryStream s, uint value)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, value);
        s.Write(b);
    }

    static void BE16(MemoryStream s, ushort value)
    {
        Span<byte> b = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(b, value);
        s.Write(b);
    }

    static void Chunk(MemoryStream output, string tag, Action<MemoryStream> body)
    {
        var content = new MemoryStream();
        body(content);
        output.Write(Encoding.ASCII.GetBytes(tag));
        BE32(output, (uint)(content.Length + 8));
        content.Position = 0;
        content.CopyTo(output);
    }

    byte[] SerializePso(IEnumerable<(string Text, bool Final)> strings)
    {
        var output = new MemoryStream();
        var offsets = new List<int>();

        // PSIN: 8 filler bytes, then every block at a 16-byte boundary (measured from the chunk start), padded with 'p'.
        Chunk(output, "PSIN", s =>
        {
            s.Write("pppppppp"u8);
            foreach (var (_, data) in blocks)
            {
                while ((s.Length + 8) % 16 != 0)
                    s.WriteByte(0x70);
                offsets.Add((int)s.Length + 8);
                s.Write(data.GetBuffer(), 0, (int)data.Length);
            }
            while ((s.Length + 8) % 16 != 0)
                s.WriteByte(0x70);
        });

        Chunk(output, "PMAP", s =>
        {
            BE32(s, 1); // the root is always block 1
            BE16(s, (ushort)blocks.Count);
            s.Write("pp"u8);
            for (int i = 0; i < blocks.Count; i++)
            {
                BE32(s, blocks[i].Type);
                BE32(s, (uint)offsets[i]);
                BE32(s, 0);
                BE32(s, (uint)blocks[i].Data.Length);
            }
        });

        var order = schema.Order.Where(schema.Structs.ContainsKey).Concat(schema.Order.Where(schema.Enums.ContainsKey)).ToList();
        Chunk(output, "PSCH", s =>
        {
            BE32(s, (uint)order.Count);
            int descriptorOffset = 8 + 4 + order.Count * 8;
            var descriptors = new MemoryStream();
            foreach (var hash in order)
            {
                BE32(s, hash);
                BE32(s, (uint)(descriptorOffset + descriptors.Length));
                if (schema.Struct(hash) is { } info)
                {
                    descriptors.WriteByte(0);
                    descriptors.WriteByte(info.Flags);
                    BE16(descriptors, (ushort)info.Entries.Count);
                    BE32(descriptors, (uint)info.Size);
                    BE32(descriptors, 0);
                    foreach (var e in info.Entries)
                    {
                        BE32(descriptors, e.NameHash);
                        descriptors.WriteByte(e.ParserType);
                        descriptors.WriteByte((byte)(e.Subtype | (e.Offset >> 16) << 6));
                        BE16(descriptors, (ushort)e.Offset);
                        BE32(descriptors, e.Extra);
                    }
                }
                else
                {
                    var en = schema.Enum(hash)!;
                    descriptors.WriteByte(1);
                    descriptors.WriteByte(0);
                    BE16(descriptors, (ushort)en.Values.Count);
                    foreach (var (name, value) in en.Values)
                    {
                        BE32(descriptors, name);
                        BE32(descriptors, unchecked((uint)value));
                    }
                }
            }
            descriptors.Position = 0;
            descriptors.CopyTo(s);
        });

        Chunk(output, "PSIG", s =>
        {
            foreach (var hash in order)
                BE32(s, schema.Struct(hash)?.Signature ?? schema.Enum(hash)?.Signature ?? 0);
        });

        var list = strings.DistinctBy(x => x.Text).ToList();
        foreach (var (tag, final) in new[] { ("STRS", false), ("STRF", true) })
        {
            var texts = list.Where(x => x.Final == final).Select(x => x.Text).ToList();
            if (texts.Count == 0)
                continue;
            Chunk(output, tag, s =>
            {
                foreach (var text in texts)
                {
                    s.Write(Packages.OivPackage.AnsiEncoding.GetBytes(text));
                    s.WriteByte(0);
                }
                while ((s.Length + 8) % 4 != 0)
                    s.WriteByte(0);
            });
        }

        // CHKS: file size and checksum (computed with both fields zero), then the platform letter and "ppp".
        long chksAt = output.Length;
        Chunk(output, "CHKS", s =>
        {
            BE32(s, 0);
            BE32(s, 0);
            s.Write("yppp"u8);
        });
        var bytes = output.ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan((int)chksAt + 8), 0);
        uint checksum = Checksum(bytes);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan((int)chksAt + 8), (uint)bytes.Length);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan((int)chksAt + 12), checksum);
        return bytes;
    }

    /// <summary>PSO checksum: one-at-a-time over the file from seed 0x3FAC7125, adding each byte as a signed value.</summary>
    public static uint Checksum(ReadOnlySpan<byte> data)
    {
        uint h = 0x3FAC7125;
        foreach (byte b in data)
        {
            h += unchecked((uint)(sbyte)b);
            h += h << 10;
            h ^= h >> 6;
        }
        h += h << 3;
        h ^= h >> 11;
        h += h << 15;
        return h;
    }

    // ------------------------------------------------------------------ resource container

    byte[] SerializeResource()
    {
        var builder = new Rsc7Builder();
        var header = builder.Add(new byte[0x70]);
        var pagesInfo = builder.Add(new byte[0x10 + 8 * 2]);
        original.ResourceHeaderStart.CopyTo(header.Data, 0);
        builder.Pointer(header, 0x08, pagesInfo);
        var h = header.Data.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(h[0x10..], 0x50524430); // "0DRP"
        h[0x14] = (byte)'y';
        BinaryPrimitives.WriteUInt16LittleEndian(h[0x16..], original.ResourceFlags);
        BinaryPrimitives.WriteUInt32LittleEndian(h[0x1C..], 1);

        var structs = schema.Order.Where(schema.Structs.ContainsKey).Select(x => schema.Structs[x]).ToList();
        var enums = schema.Order.Where(schema.Enums.ContainsKey).Select(x => schema.Enums[x]).ToList();
        BinaryPrimitives.WriteUInt16LittleEndian(h[0x48..], (ushort)structs.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(h[0x4A..], (ushort)enums.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(h[0x4C..], (ushort)blocks.Count);

        if (structs.Count > 0)
        {
            var table = builder.Add(new byte[structs.Count * 32]);
            builder.Pointer(header, 0x20, table);
            for (int i = 0; i < structs.Count; i++)
            {
                var s = structs[i];
                var d = table.Data.AsSpan(i * 32, 32);
                BinaryPrimitives.WriteUInt32LittleEndian(d, s.Hash);
                BinaryPrimitives.WriteUInt32LittleEndian(d[4..], s.Signature);
                d[8] = s.Flags;
                d[9] = s.Alignment;
                BinaryPrimitives.WriteUInt32LittleEndian(d[24..], (uint)s.Size);
                BinaryPrimitives.WriteUInt16LittleEndian(d[30..], (ushort)s.Entries.Count);
                if (s.Entries.Count == 0)
                    continue;
                var fields = builder.Add(new byte[s.Entries.Count * 16]);
                builder.Pointer(table, i * 32 + 16, fields);
                for (int f = 0; f < s.Entries.Count; f++)
                {
                    var e = s.Entries[f];
                    var fd = fields.Data.AsSpan(f * 16, 16);
                    BinaryPrimitives.WriteUInt32LittleEndian(fd, e.NameHash);
                    BinaryPrimitives.WriteUInt32LittleEndian(fd[4..], (uint)e.Offset);
                    fd[8] = (byte)e.DataType;
                    (e.ResourceExtra ?? new byte[7]).CopyTo(fd[9..]);
                }
            }
        }
        if (enums.Count > 0)
        {
            var table = builder.Add(new byte[enums.Count * 24]);
            builder.Pointer(header, 0x28, table);
            for (int i = 0; i < enums.Count; i++)
            {
                var en = enums[i];
                var d = table.Data.AsSpan(i * 24, 24);
                BinaryPrimitives.WriteUInt32LittleEndian(d, en.Hash);
                BinaryPrimitives.WriteUInt32LittleEndian(d[4..], en.Signature);
                BinaryPrimitives.WriteUInt16LittleEndian(d[16..], (ushort)en.Values.Count);
                if (en.Values.Count == 0)
                    continue;
                var values = builder.Add(new byte[en.Values.Count * 8]);
                builder.Pointer(table, i * 24 + 8, values);
                for (int v = 0; v < en.Values.Count; v++)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(values.Data.AsSpan(v * 8), en.Values[v].NameHash);
                    BinaryPrimitives.WriteInt32LittleEndian(values.Data.AsSpan(v * 8 + 4), en.Values[v].Value);
                }
            }
        }
        var content = builder.Add(new byte[blocks.Count * 16]);
        builder.Pointer(header, 0x30, content);
        for (int i = 0; i < blocks.Count; i++)
        {
            var (type, data) = blocks[i];
            var d = content.Data.AsSpan(i * 16, 16);
            BinaryPrimitives.WriteUInt32LittleEndian(d, type);
            BinaryPrimitives.WriteUInt32LittleEndian(d[4..], (uint)data.Length);
            var block = builder.Add(data.ToArray());
            builder.Pointer(content, i * 16 + 8, block);
        }

        // The pages-info block lists every page, so its size depends on the layout it is part of.
        for (int attempt = 0; attempt < 8; attempt++)
        {
            var layout = builder.Arrange();
            int needed = 0x10 + 8 * (layout.SystemPages + layout.GraphicsPages);
            if (pagesInfo.Data.Length == needed)
            {
                pagesInfo.Data[8] = (byte)layout.SystemPages;
                pagesInfo.Data[9] = (byte)layout.GraphicsPages;
                return builder.Build(original.ResourceVersion, layout);
            }
            pagesInfo.Data = new byte[needed];
        }
        throw new InvalidDataException("Could not settle the resource page layout.");
    }
}
