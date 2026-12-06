using System.Buffers.Binary;
using System.Text;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Meta;

/// <summary>Which binary container a meta file came in; it is saved back in the same kind.</summary>
public enum MetaContainer
{
    /// <summary>Big-endian PSO chunk file (.ymt, .ymf, .pso, .cut).</summary>
    Pso,

    /// <summary>Little-endian RSC7 "meta" resource (.ymap, .ytyp, resource .ymt).</summary>
    Resource,
}

/// <summary>A data block: the instances of one type (or primitive values) the file stores together.</summary>
public sealed record MetaBlock(uint TypeHash, byte[] Data);

/// <summary>
/// A binary meta file as stored: its own schema, data blocks and root. Values are read
/// with <see cref="MetaReader"/>.
/// </summary>
public sealed class MetaFile
{
    public MetaContainer Container { get; init; }
    public bool BigEndian => Container == MetaContainer.Pso;
    public bool IsRdr2 { get; private init; }
    public MetaSchema Schema { get; } = new();
    public List<MetaBlock> Blocks { get; } = [];

    /// <summary>1-based index of the root block.</summary>
    public int RootIndex { get; set; }

    /// <summary>Plain strings stored with the file (PSO STRF/STRS, resource plain strings): names for its hashes.</summary>
    public List<string> Strings { get; } = [];

    /// <summary>PSO chunks kept as they were (STRE and anything unknown), for saving.</summary>
    public List<(string Tag, byte[] Data)> OpaqueChunks { get; } = [];

    /// <summary>The resource version of a resource container (2 for game meta files).</summary>
    public int ResourceVersion { get; init; } = 2;

    /// <summary>Resource header flags (offset 0x16).</summary>
    public ushort ResourceFlags { get; init; }

    /// <summary>The first 8 bytes of the resource header (a type value and 1), kept for saving.</summary>
    public byte[] ResourceHeaderStart { get; init; } = [0, 0, 0, 0, 1, 0, 0, 0];

    public uint RootType => Blocks[RootIndex - 1].TypeHash;

    public static bool IsPso(ReadOnlySpan<byte> data) => data.Length > 8 && data[..4].SequenceEqual("PSIN"u8);

    /// <summary>Loads a PSO file or an RSC7 meta resource.</summary>
    public static MetaFile Load(byte[] data)
    {
        if (IsPso(data))
            return LoadPso(data);
        if (data.Length >= 16 && BinaryPrimitives.ReadUInt32LittleEndian(data) == Rsc7Resource.Magic)
        {
            var resource = Rsc7Resource.Load(data);
            return LoadResource(resource.Resolve, resource.ReadString, resource.Version, rdr2: false);
        }
        throw new InvalidDataException("Not a PSO file or a meta resource.");
    }

    public static MetaFile LoadRdr2Pso(byte[] data) => IsPso(data) ? LoadPso(data, rdr2: true) :
        throw new InvalidDataException("Not a Red Dead Redemption 2 PSO file.");

    public static MetaFile LoadRdr2Resource(Rsc8Resource resource) => resource.Version == 3
        ? LoadResource(resource.Resolve, resource.ReadString, resource.Version, rdr2: true)
        : throw new InvalidDataException($"Unsupported RDR2 meta resource version {resource.Version}.");

    // ------------------------------------------------------------------ PSO

    static MetaFile LoadPso(byte[] data, bool rdr2 = false)
    {
        var file = new MetaFile { Container = MetaContainer.Pso, IsRdr2 = rdr2 };
        byte[]? psin = null, pmap = null, psch = null, psig = null;
        int position = 0;
        while (position + 8 <= data.Length)
        {
            string tag = Encoding.ASCII.GetString(data, position, 4);
            int size = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position + 4)), (uint)(data.Length - position));
            if (size < 8)
                throw new InvalidDataException($"Bad PSO chunk size at 0x{position:X}.");
            var chunk = data.AsSpan(position, size).ToArray();
            switch (tag)
            {
                case "PSIN": psin = chunk; break;
                case "PMAP": pmap = chunk; break;
                case "PSCH": psch = chunk; break;
                case "PSIG": psig = chunk; break;
                case "STRF":
                case "STRS":
                    ReadStrings(chunk.AsSpan(8), file.Strings);
                    break;
                case "CHKS":
                    break;
                default:
                    file.OpaqueChunks.Add((tag, chunk));
                    break;
            }
            position += size;
        }
        if (psin == null || pmap == null || psch == null)
            throw new InvalidDataException("A PSO file needs PSIN, PMAP and PSCH chunks.");

        ReadPsoSchema(psch, file.Schema, rdr2);
        if (psig != null)
        {
            for (int i = 0; i < file.Schema.Order.Count && 8 + i * 4 + 4 <= psig.Length; i++)
            {
                uint signature = BinaryPrimitives.ReadUInt32BigEndian(psig.AsSpan(8 + i * 4));
                var hash = file.Schema.Order[i];
                if (file.Schema.Struct(hash) is { } s)
                    s.Signature = signature;
                else if (file.Schema.Enum(hash) is { } e)
                    e.Signature = signature;
            }
        }

        int start = rdr2 ? 24 : 16;
        if (pmap.Length < start)
            throw new InvalidDataException("The PSO block table is truncated.");
        file.RootIndex = (int)BinaryPrimitives.ReadUInt32BigEndian(pmap.AsSpan(8));
        int count = BinaryPrimitives.ReadUInt16BigEndian(pmap.AsSpan(rdr2 ? 16 : 12));
        if (count > (pmap.Length - start) / 16)
            throw new InvalidDataException("The PSO block count exceeds its table.");
        for (int i = 0; i < count; i++)
        {
            var entry = pmap.AsSpan(start + i * 16, 16);
            uint type = BinaryPrimitives.ReadUInt32BigEndian(entry);
            int offset = (int)BinaryPrimitives.ReadUInt32BigEndian(entry[4..]);
            int length = (int)BinaryPrimitives.ReadUInt32BigEndian(entry[12..]);
            if (offset < 0 || length < 0 || offset > psin.Length - length)
                throw new InvalidDataException($"PSO block {i + 1} lies outside PSIN.");
            file.Blocks.Add(new MetaBlock(type, psin.AsSpan(offset, length).ToArray()));
        }
        if (file.RootIndex < 1 || file.RootIndex > file.Blocks.Count)
            throw new InvalidDataException("The PSO root block index is invalid.");
        return file;
    }

    static void ReadStrings(ReadOnlySpan<byte> data, List<string> into)
    {
        while (data.Length > 0)
        {
            int end = data.IndexOf((byte)0);
            if (end < 0)
                end = data.Length;
            if (end > 0)
                into.Add(Packages.OivPackage.AnsiEncoding.GetString(data[..end]));
            data = end < data.Length ? data[(end + 1)..] : [];
        }
    }

    static void ReadPsoSchema(byte[] psch, MetaSchema schema, bool rdr2)
    {
        int count = (int)BinaryPrimitives.ReadUInt32BigEndian(psch.AsSpan(8));
        for (int i = 0; i < count; i++)
        {
            uint hash = BinaryPrimitives.ReadUInt32BigEndian(psch.AsSpan(12 + i * 8));
            int offset = (int)BinaryPrimitives.ReadUInt32BigEndian(psch.AsSpan(16 + i * 8));
            var d = psch.AsSpan(offset);
            schema.Order.Add(hash);
            switch (d[0])
            {
                case 0:
                {
                    int entries = BinaryPrimitives.ReadUInt16BigEndian(d[2..]);
                    var info = new MetaStructInfo { Hash = hash, Size = (int)BinaryPrimitives.ReadUInt32BigEndian(d[4..]), Flags = d[1] };
                    for (int m = 0; m < entries; m++)
                    {
                        var e = d.Slice(12 + m * 12, 12);
                        var parser = (PsoParserType)e[4];
                        byte subtype = (byte)(e[5] & 0x3F);
                        int memberOffset = BinaryPrimitives.ReadUInt16BigEndian(e[6..]) | (e[5] >> 6) << 16;
                        uint extra = BinaryPrimitives.ReadUInt32BigEndian(e[8..]);
                        ushort first = (ushort)(extra >> 16), second = (ushort)extra;
                        var dataType = rdr2 ? MetaSchema.FromRdr2Parser(parser, subtype) : MetaSchema.FromParser(parser, subtype);
                        int elementIndex = second;
                        if (rdr2 && elementIndex >= entries)
                            elementIndex &= 0xFFF;
                        info.Entries.Add(new MetaMemberInfo
                        {
                            NameHash = BinaryPrimitives.ReadUInt32BigEndian(e),
                            DataType = dataType,
                            ParserType = (byte)parser,
                            Subtype = subtype,
                            Offset = memberOffset,
                            Extra = extra,
                            ReferenceHash = parser is PsoParserType.Struct or PsoParserType.Enum ? extra : 0,
                            Count = parser switch
                            {
                                PsoParserType.Array or PsoParserType.Bitset or PsoParserType.String => first,
                                _ => 0,
                            },
                            ElementIndex = parser switch
                            {
                                PsoParserType.Array or PsoParserType.Bitset => elementIndex,
                                PsoParserType.Map => first,
                                _ => -1,
                            },
                            ValueIndex = parser == PsoParserType.Map ? second : -1,
                        });
                    }
                    info.Resolve();
                    schema.Structs[hash] = info;
                    break;
                }
                case 1:
                {
                    int values = BinaryPrimitives.ReadUInt16BigEndian(d[2..]);
                    var info = new MetaEnumInfo { Hash = hash };
                    int stride = rdr2 ? 16 : 8;
                    for (int v = 0; v < values; v++)
                    {
                        var value = d.Slice(4 + v * stride, stride);
                        info.Values.Add((BinaryPrimitives.ReadUInt32BigEndian(value), BinaryPrimitives.ReadInt32BigEndian(value[(stride - 4)..])));
                    }
                    schema.Enums[hash] = info;
                    break;
                }
                default:
                    throw new InvalidDataException($"Unknown PSO schema entry kind {d[0]}.");
            }
        }
    }

    // ------------------------------------------------------------------ resource

    const uint ResourceMagic = 0x50524430; // "0DRP"

    delegate ReadOnlySpan<byte> ResolveResource(ulong pointer, int length);

    static MetaFile LoadResource(ResolveResource resolve, Func<ulong, string> readString, int version, bool rdr2)
    {
        var header = resolve(0x50000000, rdr2 ? 0x50 : 0x70);
        if (BinaryPrimitives.ReadUInt32LittleEndian(header[0x10..]) != ResourceMagic)
            throw new InvalidDataException("Not a meta resource.");
        var file = new MetaFile
        {
            Container = MetaContainer.Resource,
            ResourceVersion = version,
            IsRdr2 = rdr2,
            ResourceFlags = BinaryPrimitives.ReadUInt16LittleEndian(header[0x16..]),
            ResourceHeaderStart = header[..8].ToArray(),
            RootIndex = (int)BinaryPrimitives.ReadUInt32LittleEndian(header[(rdr2 ? 0x20 : 0x1C)..]),
        };
        int shift = rdr2 ? 8 : 0;
        ulong structPtr = BinaryPrimitives.ReadUInt64LittleEndian(header[(0x20 + shift)..]);
        ulong enumPtr = BinaryPrimitives.ReadUInt64LittleEndian(header[(0x28 + shift)..]);
        ulong contentPtr = BinaryPrimitives.ReadUInt64LittleEndian(header[(0x30 + shift)..]);
        ulong stringsPtr = BinaryPrimitives.ReadUInt64LittleEndian(header[(0x38 + shift)..]);
        int structCount = BinaryPrimitives.ReadUInt16LittleEndian(header[0x48..]);
        int enumCount = BinaryPrimitives.ReadUInt16LittleEndian(header[0x4A..]);
        int contentCount = BinaryPrimitives.ReadUInt16LittleEndian(header[0x4C..]);

        for (int i = 0; i < structCount; i++)
        {
            var d = resolve(structPtr + (ulong)(i * 32), 32);
            var info = new MetaStructInfo
            {
                Hash = BinaryPrimitives.ReadUInt32LittleEndian(d),
                Signature = BinaryPrimitives.ReadUInt32LittleEndian(d[4..]),
                Flags = d[8],
                Alignment = d[9],
                Size = (int)BinaryPrimitives.ReadUInt32LittleEndian(d[24..]),
            };
            ulong fields = BinaryPrimitives.ReadUInt64LittleEndian(d[16..]);
            int fieldCount = BinaryPrimitives.ReadUInt16LittleEndian(d[30..]);
            for (int f = 0; f < fieldCount; f++)
            {
                var e = resolve(fields + (ulong)(f * 16), 16);
                var type = (MetaDataType)e[8];
                if (rdr2 && type == MetaDataType.Vec2V)
                    type = MetaDataType.Vec3V;
                var extra = e[9..16].ToArray();
                int index16(int at) => BinaryPrimitives.ReadUInt16LittleEndian(extra.AsSpan(at));
                uint u32(int at) => BinaryPrimitives.ReadUInt32LittleEndian(extra.AsSpan(at));
                bool isArray = type is MetaDataType.AtArray64 or MetaDataType.AtArray32 or MetaDataType.AtFixedArray or MetaDataType.ArrayMember
                    or MetaDataType.ArrayPointer64 or MetaDataType.ArrayPointer64WithCount or MetaDataType.AtArray64_32BitIdx;
                bool isBitset = type is >= MetaDataType.Bitset8 and <= MetaDataType.AtBitset64;
                bool isMap = type is MetaDataType.AtBinaryMap64 or MetaDataType.AtBinaryMap32;
                bool isString = type is >= MetaDataType.StringMember and <= MetaDataType.NsStringHash;
                info.Entries.Add(new MetaMemberInfo
                {
                    NameHash = BinaryPrimitives.ReadUInt32LittleEndian(e),
                    Offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(e[4..]),
                    DataType = type,
                    ResourceExtra = extra,
                    ReferenceHash = type is MetaDataType.Struct or MetaDataType.Pointer64 or MetaDataType.Enum8 or MetaDataType.Enum16 or MetaDataType.Enum32
                        ? u32(3)
                        : isBitset ? u32(3) : 0,
                    Count = isArray ? (type == MetaDataType.ArrayPointer64WithCount ? 0 : (int)u32(3))
                        : isBitset ? index16(1)
                        : isString ? (int)u32(3)
                        : 0,
                    ElementIndex = isArray ? index16(1) : isMap ? index16(3) : -1,
                    ValueIndex = isMap ? index16(5) : -1,
                    CounterIndex = type == MetaDataType.ArrayPointer64WithCount ? index16(3) : -1,
                    Subtype = isArray ? extra[0] : (byte)0,
                });
            }
            info.Resolve();
            file.Schema.Structs[info.Hash] = info;
            file.Schema.Order.Add(info.Hash);
        }
        for (int i = 0; i < enumCount; i++)
        {
            var d = resolve(enumPtr + (ulong)(i * 24), 24);
            var info = new MetaEnumInfo
            {
                Hash = BinaryPrimitives.ReadUInt32LittleEndian(d),
                Signature = BinaryPrimitives.ReadUInt32LittleEndian(d[4..]),
            };
            ulong values = BinaryPrimitives.ReadUInt64LittleEndian(d[8..]);
            int count = BinaryPrimitives.ReadUInt16LittleEndian(d[16..]);
            for (int v = 0; v < count; v++)
            {
                var e = rdr2 ? resolve(values + (ulong)(v * 16), 16) : resolve(values + (ulong)(v * 8), 8);
                info.Values.Add(rdr2
                    ? (BinaryPrimitives.ReadUInt32LittleEndian(e[8..]), BinaryPrimitives.ReadInt32LittleEndian(e))
                    : (BinaryPrimitives.ReadUInt32LittleEndian(e), BinaryPrimitives.ReadInt32LittleEndian(e[4..])));
            }
            file.Schema.Enums[info.Hash] = info;
            file.Schema.Order.Add(info.Hash);
        }
        for (int i = 0; i < contentCount; i++)
        {
            var e = resolve(contentPtr + (ulong)(i * 16), 16);
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(e);
            int size = (int)BinaryPrimitives.ReadUInt32LittleEndian(e[4..]);
            ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(e[8..]);
            file.Blocks.Add(new MetaBlock(type, size == 0 ? [] : resolve(pointer, size).ToArray()));
        }
        if (stringsPtr != 0)
        {
            if (rdr2)
                file.Strings.Add(readString(stringsPtr));
            else
                ReadResourceStrings(resolve, readString, stringsPtr, file.Strings);
        }
        if (file.RootIndex < 1 || file.RootIndex > file.Blocks.Count)
            throw new InvalidDataException("The meta root index is invalid.");
        return file;
    }

    /// <summary>The plain strings section: a pointer to a list of string pointers and its count (best effort).</summary>
    static void ReadResourceStrings(ResolveResource resolve, Func<ulong, string> readString, ulong pointer, List<string> into)
    {
        try
        {
            var d = resolve(pointer, 16);
            ulong list = BinaryPrimitives.ReadUInt64LittleEndian(d);
            int count = BinaryPrimitives.ReadUInt16LittleEndian(d[8..]);
            for (int i = 0; i < count; i++)
            {
                ulong s = BinaryPrimitives.ReadUInt64LittleEndian(resolve(list + (ulong)(i * 8), 8));
                if (s != 0)
                    into.Add(readString(s));
            }
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentOutOfRangeException)
        {
        }
    }
}
