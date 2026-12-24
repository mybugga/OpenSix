using System.Buffers.Binary;
using System.Text;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Member data types in a GTA VI PSO schema (the type byte of an LSCH member). The numbers are RAGE's unified member
/// types (the same as <see cref="Meta.MetaDataType"/> where both have them) plus GTA VI's new containers.
/// </summary>
public enum Gta6PsoType : byte
{
    Bool = 1, Struct = 5, Pointer = 7, UInt64Id = 8,
    /// <summary>A pointer stored with bit 63 set (an owning pointer, by its use in arrays of polymorphic objects).</summary>
    OwnedPointer = 10,
    /// <summary>A 32-bit hash in a 64-bit field (the high word is zero).</summary>
    HashInUInt64 = 12,
    Guid = 13,
    S8 = 16, U8 = 17, S16 = 18, U16 = 19, S32 = 20, U32 = 21, S64 = 22, U64 = 23,
    Float16 = 32, Float = 33, ScalarV = 34, Double = 35,
    Vec2 = 48, Vec2V = 49, Vec3 = 50, Vec3V = 51, Vec4V = 52, Mat33V = 53, Mat34V = 54,
    /// <summary>Inline <c>char[N]</c>; N is the member's <see cref="Gta6PsoMember.Extra"/>.</summary>
    StringMember = 64,
    StringPointer = 66,
    /// <summary>16 bytes: up to 15 characters inline (last byte 0x80 | length), else a pointer and a length.</summary>
    AtString = 68,
    StringHash = 74, PartialStringHash = 75,
    /// <summary>A 32-bit hash in the name namespace given by the member's subtype.</summary>
    NamespacedHash = 77,
    /// <summary>A 64-bit hash (MurmurHash3, like archive paths) in the name namespace given by the subtype.</summary>
    NamespacedHash64 = 79,
    /// <summary>Inline <c>T[N]</c>.</summary>
    ArrayMember = 80,
    /// <summary>{T* data; u16 count; u16 capacity}.</summary>
    AtArray = 82,
    /// <summary>Inline T[N] followed by a u32 count.</summary>
    AtFixedArray = 83,
    /// <summary>{u32 capacity; u32 count} followed by inline T[N].</summary>
    AtRangeArray = 84,
    /// <summary>{T* data; u32 count; u32 capacity}.</summary>
    AtArrayLarge = 86,
    /// <summary>T* whose element count is the sibling member at index <see cref="Gta6PsoMember.Extra"/>.</summary>
    PointerWithCounter = 90,
    /// <summary>{u32 count; u32 capacity; T* data}.</summary>
    AtArray32 = 92,
    /// <summary>{u32 count; u32 capacity; T* data}, the data pointer with bit 63 set (owned).</summary>
    AtArray32Owned = 94,
    Enum8 = 96, Enum16 = 97, Enum32 = 98, Bitset8 = 99, Bitset16 = 100,
    /// <summary>As many u32 words as its bit count (<see cref="Gta6PsoMember.Index"/>) needs: the kits' lists of hidden mesh pieces have 256 bits.</summary>
    Bitset32 = 101,
    /// <summary>{u32* words; u16 word count; u16 bit count}, the words in a u32 block.</summary>
    AtBitset = 103,
    InlineBitset = 104,
    /// <summary>{bool sorted; atArray of key/value pairs}.</summary>
    BinaryMap = 113,
    /// <summary>{u32 slots; u32 count; pair* slots}, open addressing; an all-zero slot is empty.</summary>
    OpenHashMap = 115,
    /// <summary>{u32 groups; u32 count; group* groups}: a swiss table of 16-slot groups of key/value pairs.</summary>
    SwissMap = 117,
    /// <summary>{u32 ?; u32 count; T* data}.</summary>
    SmallSet = 118,
    /// <summary>A swiss table of keys only.</summary>
    SwissSet = 119,
}

/// <summary>One entry of a structure's member list. Pseudo-entries (name 0x100) describe elements, keys and values.</summary>
public sealed class Gta6PsoMember
{
    public const uint PseudoName = 0x100;

    public uint NameHash { get; init; }
    public int Offset { get; init; }
    public Gta6PsoType Type { get; init; }
    public byte Subtype { get; init; }

    /// <summary>The element entry's index for arrays and sets; the bit count for bitsets.</summary>
    public int Index { get; init; }

    /// <summary>
    /// The structure or enum hash; the element count of inline arrays and strings; the counter entry's index for
    /// <see cref="Gta6PsoType.PointerWithCounter"/>; key index | value index &lt;&lt; 16 for maps; the element
    /// index for <see cref="Gta6PsoType.SwissSet"/>.
    /// </summary>
    public uint Extra { get; init; }

    public Gta6PsoStruct Owner { get; internal set; } = null!;
    public bool IsPseudo => NameHash == PseudoName;

    public override string ToString() => $"0x{NameHash:X8} {Type} @{Offset}";
}

public sealed class Gta6PsoStruct
{
    public uint Hash { get; init; }

    /// <summary>A hash of the layout: structures with the same members have the same signature.</summary>
    public uint Signature { get; init; }

    /// <summary>Bits 8..15: log2 of the alignment. The low byte is set on the anonymous map pair and group types.</summary>
    public uint Flags { get; init; }
    public int Size { get; init; }

    /// <summary>Every entry in file order, pseudo-entries included.</summary>
    public IReadOnlyList<Gta6PsoMember> Entries { get; init; } = [];

    /// <summary>The real members in offset order (the XML element order).</summary>
    public IReadOnlyList<Gta6PsoMember> Members { get; internal set; } = [];

    public int Alignment => 1 << (int)Math.Min((Flags >> 8) & 0xFF, 12);

    /// <summary>Hashes 0x100 up to 0x1000 are anonymous types numbered per file (map pairs and swiss table groups).</summary>
    public bool IsAnonymous => Hash < 0x1000;
}

public sealed class Gta6PsoEnum
{
    public uint Hash { get; init; }
    public uint Signature { get; init; }
    public IReadOnlyList<(uint NameHash, long Value)> Values { get; init; } = [];

    public uint? NameOf(long value)
    {
        foreach (var (name, v) in Values)
            if (v == value)
                return name;
        return null;
    }
}

/// <summary>A data block: the instances of one structure, or the values of one member type (when the hash is below 0x100).</summary>
public sealed record Gta6PsoBlock(uint TypeHash, int Offset, int Length);

/// <summary>
/// A GTA VI (Xbox Series) PSO metadata file (<c>.psin</c>): a resource saved as chunks. PSIN holds the data blocks,
/// LSCH the structures, LENM the enums, LSNS per-namespace name strings (encrypted), LGID a GUID list, LRSC the
/// resource header (root block and counts) and CHKS the size and a checksum. Everything is little-endian except the
/// chunk sizes. Values are read with <see cref="Gta6PsoXml"/>.
/// </summary>
public sealed class Gta6Pso
{
    const uint ResourceMagic = 0x50524430; // "0DRP"
    const byte ResourceVersion = 0x7A;
    const uint ChecksumSeed = 0x3FAC7125;

    readonly byte[] data;
    readonly Dictionary<uint, Gta6PsoStruct> structs = [];
    readonly Dictionary<uint, Gta6PsoEnum> enums = [];

    public IReadOnlyDictionary<uint, Gta6PsoStruct> Structs => structs;
    public IReadOnlyDictionary<uint, Gta6PsoEnum> Enums => enums;
    public IReadOnlyList<Gta6PsoBlock> Blocks { get; }

    /// <summary>1-based index of the root block.</summary>
    public int RootIndex { get; }

    /// <summary>Whether CHKS matches the file (null when the file has no CHKS chunk).</summary>
    public bool? ChecksumValid { get; }

    /// <summary>
    /// LSNS sections, still encrypted: <c>0x101 + n</c> holds the strings of 32-bit hash namespace n, <c>0x202 + n</c>
    /// those of 64-bit namespace n. The retail game reads only namespaces 1 and 30.
    /// </summary>
    public IReadOnlyList<(uint Id, byte[] Data)> NameSections { get; }

    Gta6Pso(byte[] data)
    {
        this.data = data;
        var chunks = Chunks(data);
        if (!chunks.TryGetValue("LRSC", out var header) || !chunks.TryGetValue("PSIN", out var psin) ||
            !chunks.TryGetValue("LSCH", out var schema) || !chunks.TryGetValue("LENM", out var enumChunk))
            throw new InvalidDataException("This is not GTA VI metadata OpenSix can read: a PSO file needs PSIN, LSCH, LENM and LRSC sections.");

        var resource = Body(header);
        if (resource.Length < 0x48 || BinaryPrimitives.ReadUInt32LittleEndian(resource) != ResourceMagic)
            throw new InvalidDataException("The GTA VI PSO resource header is invalid.");
        RootIndex = (int)BinaryPrimitives.ReadUInt32LittleEndian(resource[0x10..]);
        int structCount = BinaryPrimitives.ReadUInt16LittleEndian(resource[0x38..]);
        int enumCount = BinaryPrimitives.ReadUInt16LittleEndian(resource[0x3A..]);
        int blockCount = BinaryPrimitives.ReadUInt16LittleEndian(resource[0x3C..]);

        // The member and value lists follow the structure and enum records, in record order.
        var structTable = Body(schema);
        if ((long)structCount * 32 > structTable.Length)
            throw new InvalidDataException("The GTA VI PSO structure table is truncated.");
        for (int i = 0, member = structCount * 32; i < structCount; i++)
            member += AddStruct(structTable.Slice(i * 32, 32), structTable[member..]) * 16;
        var enumTable = Body(enumChunk);
        if ((long)enumCount * 24 > enumTable.Length)
            throw new InvalidDataException("The GTA VI PSO enum table is truncated.");
        for (int i = 0, value = enumCount * 24; i < enumCount; i++)
            value += AddEnum(enumTable.Slice(i * 24, 24), enumTable[value..]) * 16;
        Blocks = ReadBlocks(psin, blockCount);
        if (RootIndex < 1 || RootIndex > Blocks.Count)
            throw new InvalidDataException("The GTA VI PSO root block index is invalid.");
        NameSections = chunks.TryGetValue("LSNS", out var names) ? ReadNameSections(Body(names)) : [];
        if (chunks.TryGetValue("CHKS", out var check) && check.Length >= 16)
            ChecksumValid = IsChecksumValid(check.Start);
    }

    // A resource (.zmap, .ztyp, .zmt, .zldbmt, ...) holds the same metadata, as the game loads it: {u64 0; page map*},
    // then the LRSC body at 0x10 with real pointers to the structure, enum and block tables and to the name sections, and
    // each record pointing to its members, values or data (blocks lie in either section). Pointers inside the data keep
    // the block encoding.
    Gta6Pso(Gta6Resource resource)
    {
        data = resource.Data;
        var header = resource.Slice(0, 0x60);
        if (!IsResourceHeader(header))
            throw new InvalidDataException("The GTA VI resource does not hold PSO metadata.");
        RootIndex = (int)BinaryPrimitives.ReadUInt32LittleEndian(header[0x20..]);
        int structCount = BinaryPrimitives.ReadUInt16LittleEndian(header[0x48..]);
        int enumCount = BinaryPrimitives.ReadUInt16LittleEndian(header[0x4A..]);
        int blockCount = BinaryPrimitives.ReadUInt16LittleEndian(header[0x4C..]);

        if (structCount != 0)
        {
            var records = resource.Slice(resource.Pointer(header[0x28..]), structCount * 32L);
            for (int i = 0; i < structCount; i++)
            {
                var record = records.Slice(i * 32, 32);
                int members = BinaryPrimitives.ReadUInt16LittleEndian(record[30..]);
                AddStruct(record, members == 0 ? [] : resource.Slice(resource.Pointer(record[16..]), members * 16L));
            }
        }
        if (enumCount != 0)
        {
            var records = resource.Slice(resource.Pointer(header[0x30..]), enumCount * 24L);
            for (int i = 0; i < enumCount; i++)
            {
                var record = records.Slice(i * 24, 24);
                long values = BinaryPrimitives.ReadUInt32LittleEndian(record[16..]);
                AddEnum(record, values == 0 ? [] : resource.Slice(resource.Pointer(record[8..]), values * 16));
            }
        }
        var blocks = new List<Gta6PsoBlock>(blockCount);
        if (blockCount != 0)
        {
            var table = resource.Slice(resource.Pointer(header[0x38..]), blockCount * 16L);
            for (int i = 0; i < blockCount; i++)
            {
                var record = table.Slice(i * 16, 16);
                uint size = BinaryPrimitives.ReadUInt32LittleEndian(record[4..]);
                long at = resource.Pointer(record[8..], optional: true);
                if (at < 0 && size != 0)
                    throw new InvalidDataException($"GTA VI PSO block {i + 1} has no data.");
                at = Math.Max(at, 0);
                resource.Slice(at, size);
                blocks.Add(new Gta6PsoBlock(BinaryPrimitives.ReadUInt32LittleEndian(record), (int)at, (int)size));
            }
        }
        Blocks = blocks;
        if (RootIndex < 1 || RootIndex > Blocks.Count)
            throw new InvalidDataException("The GTA VI PSO root block index is invalid.");
        long names = resource.Pointer(header[0x40..], optional: true);
        NameSections = names < 0 ? [] : ReadNameSections(resource.Slice(names, resource.SystemSize - names));
    }

    /// <summary>True for a GTA VI PSO (PSIN followed by an LSCH schema), as opposed to the RDR2-style PSIN/PMAP layout.</summary>
    public static bool IsGta6Pso(ReadOnlySpan<byte> data)
    {
        if (data.Length < 16 || !data.StartsWith("PSIN"u8))
            return false;
        long position = 0;
        for (int i = 0; i < 4 && position + 8 <= data.Length; i++)
        {
            var tag = data.Slice((int)position, 4);
            if (tag.SequenceEqual("LSCH"u8))
                return true;
            if (tag.SequenceEqual("PMAP"u8))
                return false;
            uint size = BinaryPrimitives.ReadUInt32BigEndian(data[((int)position + 4)..]);
            if (size < 8)
                return false;
            position += size;
        }
        return false;
    }

    public static Gta6Pso Load(byte[] data)
    {
        try
        {
            return new Gta6Pso(data);
        }
        catch (Exception error) when (error is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException)
        {
            throw new InvalidDataException("The GTA VI PSO file contains an invalid table or range.", error);
        }
    }

    /// <summary>The resource type ID of text databases (<c>.zldbmt</c>), which <see cref="Gta6TextDatabase"/> reads.</summary>
    public const uint TextDatabaseKind = 111;

    // The resource types that hold PSO metadata: zmt (11), zmap (73), ztyp (74), zas (87), zascd (108), zldbmt (111),
    // zkit (113) and zcov (115). Every resource of these types in the Xbox Series dump has the 0DRP header; no other
    // type has it.
    static readonly HashSet<uint> MetadataResourceKinds = [11, 73, 74, 87, 108, TextDatabaseKind, 113, 115];

    /// <summary>True for the GTA VI resource types (an RPF9 resource record's kind) that hold PSO metadata.</summary>
    public static bool IsMetadataResourceKind(uint kind) => MetadataResourceKinds.Contains(kind);

    /// <summary>
    /// True when a GTA VI resource's data holds PSO metadata: the resources the game loads through its parser
    /// (<c>.zmap</c>, <c>.ztyp</c>, <c>.zmt</c>, <c>.zldbmt</c> and others) have <c>0DRP</c> at 0x10.
    /// </summary>
    public static bool IsResourceHeader(ReadOnlySpan<byte> data) =>
        data.Length >= 0x60 && BinaryPrimitives.ReadUInt32LittleEndian(data[0x10..]) == ResourceMagic && data[0x14] == ResourceVersion;

    /// <summary>Reads the PSO metadata a GTA VI resource holds, from its inflated data and its two page-flag words.</summary>
    public static Gta6Pso LoadResource(byte[] data, ulong resourceFlags)
    {
        try
        {
            return new Gta6Pso(new Gta6Resource(data, resourceFlags));
        }
        catch (Exception error) when (error is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException)
        {
            throw new InvalidDataException("The GTA VI resource contains an invalid table or range.", error);
        }
    }

    readonly record struct Chunk(int Start, int Length);

    static Dictionary<string, Chunk> Chunks(byte[] data)
    {
        var chunks = new Dictionary<string, Chunk>();
        int position = 0;
        while (position + 8 <= data.Length)
        {
            string tag = Encoding.ASCII.GetString(data, position, 4);
            uint size = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position + 4));
            if (size < 8 || size > data.Length - position)
                throw new InvalidDataException($"Bad GTA VI PSO chunk size at 0x{position:X}.");
            chunks.TryAdd(tag, new Chunk(position, (int)size));
            position += (int)size;
        }
        return chunks;
    }

    ReadOnlySpan<byte> Body(Chunk chunk) => data.AsSpan(chunk.Start + 8, chunk.Length - 8);

    // A 32-byte structure record {hash, signature, u64 flags, members*, u32 size, u16, u16 member count} and its members,
    // 16 bytes each {name, offset, u8 type, u8 subtype, u16 index, u32 extra}. Returns the member count.
    int AddStruct(ReadOnlySpan<byte> record, ReadOnlySpan<byte> members)
    {
        int count = BinaryPrimitives.ReadUInt16LittleEndian(record[30..]);
        if (count * 16 > members.Length)
            throw new InvalidDataException("The GTA VI PSO member table is truncated.");
        var entries = new Gta6PsoMember[count];
        for (int m = 0; m < count; m++)
        {
            var e = members.Slice(m * 16, 16);
            entries[m] = new Gta6PsoMember
            {
                NameHash = BinaryPrimitives.ReadUInt32LittleEndian(e),
                Offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(e[4..]),
                Type = (Gta6PsoType)e[8],
                Subtype = e[9],
                Index = BinaryPrimitives.ReadUInt16LittleEndian(e[10..]),
                Extra = BinaryPrimitives.ReadUInt32LittleEndian(e[12..]),
            };
        }
        var info = new Gta6PsoStruct
        {
            Hash = BinaryPrimitives.ReadUInt32LittleEndian(record),
            Signature = BinaryPrimitives.ReadUInt32LittleEndian(record[4..]),
            Flags = BinaryPrimitives.ReadUInt32LittleEndian(record[8..]),
            Size = (int)BinaryPrimitives.ReadUInt32LittleEndian(record[24..]),
            Entries = entries,
        };
        foreach (var entry in entries)
            entry.Owner = info;
        info.Members = entries.Where(e => !e.IsPseudo).OrderBy(e => e.Offset).ToArray();
        structs.TryAdd(info.Hash, info);
        return count;
    }

    // A 24-byte enum record {hash, signature, values*, u32 value count, u32} and its values, 16 bytes each
    // {s64 value, name hash, u32}. Returns the value count.
    int AddEnum(ReadOnlySpan<byte> record, ReadOnlySpan<byte> values)
    {
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(record[16..]);
        if (count > values.Length / 16)
            throw new InvalidDataException("The GTA VI PSO enum values are truncated.");
        var list = new (uint, long)[count];
        for (int v = 0; v < count; v++)
            list[v] = (BinaryPrimitives.ReadUInt32LittleEndian(values[(v * 16 + 8)..]), BinaryPrimitives.ReadInt64LittleEndian(values[(v * 16)..]));
        var info = new Gta6PsoEnum
        {
            Hash = BinaryPrimitives.ReadUInt32LittleEndian(record),
            Signature = BinaryPrimitives.ReadUInt32LittleEndian(record[4..]),
            Values = list,
        };
        enums.TryAdd(info.Hash, info);
        return (int)count;
    }

    // PSIN: a table of 16-byte records {type hash, size, pointer}, then each block's data. The chunk starts 16-byte
    // aligned, and so do the data and every block.
    List<Gta6PsoBlock> ReadBlocks(Chunk psin, int count)
    {
        int body = psin.Start + 8, end = psin.Start + psin.Length;
        if (body + (long)count * 16 > end)
            throw new InvalidDataException("The GTA VI PSO block table is truncated.");
        var blocks = new List<Gta6PsoBlock>(count);
        long position = psin.Start + ((8 + count * 16 + 15) & ~15);
        for (int i = 0; i < count; i++)
        {
            var record = data.AsSpan(body + i * 16, 16);
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(record);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(record[4..]);
            if (position + size > end)
                throw new InvalidDataException($"GTA VI PSO block {i + 1} lies outside PSIN.");
            blocks.Add(new Gta6PsoBlock(type, (int)position, (int)size));
            position += (size + 15) & ~15L;
        }
        return blocks;
    }

    static List<(uint, byte[])> ReadNameSections(ReadOnlySpan<byte> body)
    {
        var sections = new List<(uint, byte[])>();
        if (body.Length < 4)
            return sections;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(body);
        if (count > 1024 || 4 + count * 8 > body.Length)
            throw new InvalidDataException("The GTA VI PSO name section table is invalid.");
        int position = 4 + (int)count * 8;
        for (int i = 0; i < count; i++)
        {
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(body[(4 + i * 8)..]);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(body[(8 + i * 8)..]);
            if (size > body.Length - position)
                throw new InvalidDataException("A GTA VI PSO name section lies outside LSNS.");
            sections.Add((id, body.Slice(position, (int)size).ToArray()));
            position += (int)size;
        }
        return sections;
    }

    /// <summary>
    /// A copy of a PSO file (PSIN first) with <paramref name="removed"/> bytes at <paramref name="at"/> in block
    /// <paramref name="block"/> replaced by <paramref name="inserted"/>: the block's size in the PSIN table, the PSIN size,
    /// the blocks after it (moved, as blocks lie one after another, each 16-byte aligned) and the CHKS chunk follow.
    /// Pointers (block index and offset) into other blocks stay valid; <paramref name="pointers"/> gives the file offsets of
    /// 64-bit pointers into this block past the change, which move with it.
    /// </summary>
    public static byte[] SpliceBlock(byte[] file, int block, int at, int removed, ReadOnlySpan<byte> inserted, IEnumerable<int>? pointers = null)
    {
        var pso = Load(file);
        if (!file.AsSpan(0, 4).SequenceEqual("PSIN"u8))
            throw new NotSupportedException("Only PSO files that start with PSIN can be resized.");
        var info = pso.Blocks[block - 1];
        if (at < 0 || removed < 0 || at + removed > info.Length)
            throw new ArgumentOutOfRangeException(nameof(at));
        int newLength = info.Length - removed + inserted.Length;
        int oldPadded = (info.Length + 15) & ~15, newPadded = (newLength + 15) & ~15, delta = newPadded - oldPadded;
        var output = new byte[file.Length + delta];
        file.AsSpan(0, info.Offset + at).CopyTo(output);
        inserted.CopyTo(output.AsSpan(info.Offset + at));
        file.AsSpan(info.Offset + at + removed, info.Length - at - removed).CopyTo(output.AsSpan(info.Offset + at + inserted.Length));
        file.AsSpan(info.Offset + oldPadded).CopyTo(output.AsSpan(info.Offset + newPadded));
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(8 + (block - 1) * 16 + 4), (uint)newLength);
        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(4), (uint)(BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(4)) + delta));
        int shift = inserted.Length - removed;
        foreach (int place in pointers ?? [])
        {
            int moved = place >= info.Offset + oldPadded ? place + delta : place >= info.Offset + at + removed ? place + shift : place;
            ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(output.AsSpan(moved));
            if ((int)(pointer & 0xFFFFF) == block && (long)((pointer & ~(1UL << 63)) >> 20) >= at + removed)
                BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan(moved), pointer + ((ulong)(long)shift << 20));
        }
        UpdateChecksum(output);
        if (Load(output).ChecksumValid != true)
            throw new InvalidDataException("The resized PSO file's checksum does not verify.");
        return output;
    }

    /// <summary>
    /// A copy of a PSO file (PSIN first) with other data blocks: the PSIN chunk made anew, the root's number and the count of
    /// blocks in the LRSC chunk, everything else as it was. Its checksum is not updated.
    /// </summary>
    internal static byte[] WithBlocks(byte[] file, IReadOnlyList<(uint Type, byte[] Data)> blocks, int root)
    {
        if (!file.AsSpan(0, 4).SequenceEqual("PSIN"u8))
            throw new NotSupportedException("Only PSO files that start with PSIN can get new blocks.");
        var output = new List<byte>(file.Length + blocks.Sum(b => b.Data.Length + 16));
        output.AddRange(file.AsSpan(0, 8));
        Span<byte> record = stackalloc byte[16];
        foreach (var (type, data) in blocks)
        {
            // The last eight bytes are the pointer the game sets when it has loaded the block; the files keep them filled.
            record.Fill(0xAA);
            BinaryPrimitives.WriteUInt32LittleEndian(record, type);
            BinaryPrimitives.WriteUInt32LittleEndian(record[4..], (uint)data.Length);
            output.AddRange(record);
        }
        output.AddRange(new byte[-output.Count & 15]);
        foreach (var (_, data) in blocks)
        {
            output.AddRange(data);
            output.AddRange(new byte[-output.Count & 15]);
        }
        int end = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(4)), added = output.Count - end;
        output.AddRange(file.AsSpan(end));
        byte[] made = [.. output];
        BinaryPrimitives.WriteUInt32BigEndian(made.AsSpan(4), (uint)(end + added));
        int header = Chunks(made)["LRSC"].Start + 8;
        BinaryPrimitives.WriteUInt32LittleEndian(made.AsSpan(header + 0x10), (uint)root);
        BinaryPrimitives.WriteUInt16LittleEndian(made.AsSpan(header + 0x3C), checked((ushort)blocks.Count));
        return made;
    }

    /// <summary>
    /// A copy of a PSO resource (<see cref="LoadResource"/>) with <paramref name="bytes"/> added at the end of block
    /// <paramref name="block"/>, and its new page flags. The block moves, whole, to the end of the system section, which
    /// grows by it: its record in the block table points at the new place with the new size, so every pointer into it
    /// (block index and offset) stays valid, and nothing else moves (the graphics section follows the system section, its
    /// pointers relative to its own start). Gives where in the block the new bytes start. The old place is left as it was,
    /// no longer part of any block.
    /// </summary>
    /// <remarks>
    /// The page flags' low word is the system size (16-byte units; its low 4 bits are kept), the high word the graphics
    /// size. The game loads each section into memory chunks, its largest multiple of 64 KB and then the rest
    /// (<see cref="Archives.Rpf9.Rpf9Archive.ResourceChunks"/>), whose count the page map (pointed to at +0x08) holds at +8
    /// (+9 for the graphics section), so the moved block never crosses the new boundary between the two chunks. pmp700's
    /// vehicleinfo (system 0x21F40: chunks 0x20000 and 0x1F40, page map count 2) has its blocks in the first chunk and its
    /// schema records from 0x20000 on, with no room between them for more.
    /// </remarks>
    public static (byte[] Data, ulong Flags, int At) AppendToResourceBlock(byte[] data, ulong flags, int block, ReadOnlySpan<byte> bytes, int alignment = 1)
    {
        var resource = new Gta6Resource(data, flags);
        var pso = LoadResource(data, flags);
        if (block < 1 || block > pso.Blocks.Count)
            throw new ArgumentOutOfRangeException(nameof(block));
        var info = pso.Blocks[block - 1];
        long systemSize = resource.SystemSize, graphicsSize = data.Length - systemSize;
        int added = Align(info.Length, alignment);
        int length = added + bytes.Length;

        // After the old data, 16-byte aligned, and not across the chunk boundary of the grown section.
        long first = (systemSize + 15) & ~15L, at = first, newSystem = 0;
        bool placed = false;
        for (int round = 0; round < 4 && !placed; round++)
        {
            newSystem = (at + length + 15) & ~15L;
            var chunks = Archives.Rpf9.Rpf9Archive.ResourceChunks(newSystem);
            long boundary = chunks.Count > 1 ? chunks[0] : 0;
            placed = boundary == 0 || at >= boundary || at + length <= boundary;
            if (!placed)
                at = boundary;
        }
        // A long block can cross the boundary wherever it goes: then the section is filled up to one chunk, a multiple of 64 KB.
        if (!placed)
            (at, newSystem) = (first, (first + length + 0xFFFF) & ~0xFFFFL);
        if (newSystem > 0x0FFFFFFF)
            throw new NotSupportedException("The resource's system section can't grow that large.");

        var output = new byte[newSystem + graphicsSize];
        data.AsSpan(0, (int)systemSize).CopyTo(output);
        data.AsSpan((int)systemSize).CopyTo(output.AsSpan((int)newSystem));
        data.AsSpan(info.Offset, info.Length).CopyTo(output.AsSpan((int)at));
        bytes.CopyTo(output.AsSpan((int)at + added));

        // The block's record {type, size, pointer} in the table (header +0x38).
        long record = resource.Pointer(data.AsSpan(0x38, 8)) + (block - 1) * 16L;
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan((int)record + 4), checked((uint)length));
        BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan((int)record + 8), 0x5000_0000UL | (ulong)at);
        long pageMap = resource.Pointer(data.AsSpan(0x08, 8), optional: true);
        if (pageMap >= 0)
            output[pageMap + 8] = (byte)Archives.Rpf9.Rpf9Archive.ResourceChunks(newSystem).Count;
        ulong newFlags = (flags & 0xFFFF_FFFF_0000_000FUL) | (ulong)newSystem;

        var check = LoadResource(output, newFlags);
        if (check.Blocks[block - 1].Offset != at || check.Blocks[block - 1].Length != length || check.Blocks.Count != pso.Blocks.Count)
            throw new InvalidDataException("The grown resource's block table does not read back.");
        return (output, newFlags, added);
    }

    /// <summary>Recomputes a PSO file's CHKS chunk (its size and checksum) after its data was edited; no-op without one.</summary>
    public static void UpdateChecksum(byte[] data)
    {
        if (!Chunks(data).TryGetValue("CHKS", out var chunk))
            return;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(chunk.Start + 8), (uint)data.Length);
        uint hash = ChecksumSeed;
        for (int i = 0; i < data.Length; i++)
        {
            int value = i >= chunk.Start + 8 && i < chunk.Start + 16 ? 0 : (sbyte)data[i];
            hash += (uint)value;
            hash += hash << 10;
            hash ^= hash >> 6;
        }
        hash += hash << 3;
        hash ^= hash >> 11;
        hash += hash << 15;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(chunk.Start + 12), hash);
    }

    // CHKS {u32 file size, u32 checksum} (big-endian): one-at-a-time hash of the whole file over signed bytes, seeded,
    // with those 8 bytes taken as zero.
    bool IsChecksumValid(int chunk)
    {
        uint size = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(chunk + 8));
        uint expected = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(chunk + 12));
        if (size != data.Length)
            return false;
        uint hash = ChecksumSeed;
        for (int i = 0; i < data.Length; i++)
        {
            int value = i >= chunk + 8 && i < chunk + 16 ? 0 : (sbyte)data[i];
            hash += (uint)value;
            hash += hash << 10;
            hash ^= hash >> 6;
        }
        hash += hash << 3;
        hash ^= hash >> 11;
        hash += hash << 15;
        return hash == expected;
    }

    // ------------------------------------------------------------------ data access

    /// <summary>The bytes of a block (1-based index).</summary>
    public ReadOnlySpan<byte> Block(int index)
    {
        var block = Blocks[index - 1];
        return data.AsSpan(block.Offset, block.Length);
    }

    public Gta6PsoStruct? Struct(uint hash) => structs.GetValueOrDefault(hash);
    public Gta6PsoEnum? Enum(uint hash) => enums.GetValueOrDefault(hash);

    /// <summary>
    /// A block pointer: the low 20 bits are the 1-based block index, bits 20 to 62 the byte offset in it. Bit 63 marks
    /// owning pointers (<see cref="Gta6PsoType.OwnedPointer"/>, and the data of <see cref="Gta6PsoType.AtArray32Owned"/>).
    /// </summary>
    public (int Block, int Offset)? Resolve(ulong pointer)
    {
        pointer &= ~(1UL << 63);
        if (pointer == 0)
            return null;
        int index = (int)(pointer & 0xFFFFF);
        ulong offset = pointer >> 20;
        if (index < 1 || index > Blocks.Count || offset > (ulong)Blocks[index - 1].Length)
            throw new InvalidDataException($"GTA VI PSO pointer 0x{pointer:X} lies outside the data blocks.");
        return (index, (int)offset);
    }

    /// <summary>A NUL-terminated UTF-8 string (all of <paramref name="bytes"/> when there is no NUL).</summary>
    public static string CString(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? bytes : bytes[..end]);
    }

    /// <summary>The string a <c>char*</c> addresses; empty for a null pointer.</summary>
    public string PointedString(ulong pointer)
    {
        if (Resolve(pointer) is not { } target)
            return "";
        return CString(Block(target.Block)[target.Offset..]);
    }

    /// <summary>
    /// An atString: up to 15 characters inline, the last byte 0x80 | length; otherwise {char* data; u16 length; u16
    /// capacity; u32}.
    /// </summary>
    public string AtString(ReadOnlySpan<byte> d)
    {
        if ((d[15] & 0x80) != 0)
            return Encoding.UTF8.GetString(d[..Math.Min(d[15] & 0x7F, 15)]);
        int length = BinaryPrimitives.ReadUInt16LittleEndian(d[8..]);
        if (length == 0 || Resolve(BinaryPrimitives.ReadUInt64LittleEndian(d)) is not { } target)
            return "";
        var data = Block(target.Block)[target.Offset..];
        return CString(data[..Math.Min(length, data.Length)]);
    }

    /// <summary>
    /// The used slots of a swiss table (<see cref="Gta6PsoType.SwissMap"/> or <see cref="Gta6PsoType.SwissSet"/>) whose
    /// groups <paramref name="pointer"/> addresses: each group is an anonymous structure of 16 control bytes (bit 7 set:
    /// empty) and 16 slots. Gives the slot description (a key/value pair structure for maps) and each used slot's place.
    /// </summary>
    public (Gta6PsoMember Slot, List<(int Block, int Offset)> Used) SwissTableSlots(ulong pointer, uint groups)
    {
        if (Resolve(pointer) is not { } target)
            throw new InvalidDataException("A swiss table has no data.");
        var group = Struct(Blocks[target.Block - 1].TypeHash);
        if (group is not { Members.Count: 2 })
            throw new InvalidDataException("The table's storage is not a group structure.");
        var (control, slots) = (group.Members[0], group.Members[1]);
        var slot = Element(slots);
        int stride = SizeOf(slot);
        var block = Block(target.Block);
        if ((long)groups * group.Size > block.Length - target.Offset)
            throw new InvalidDataException("A swiss table extends beyond its data block.");
        var used = new List<(int, int)>();
        for (int g = 0; g < groups; g++)
        {
            int start = target.Offset + g * group.Size;
            for (int j = 0; j < 16; j++)
                if ((block[start + control.Offset + j] & 0x80) == 0)
                    used.Add((target.Block, start + slots.Offset + j * stride));
        }
        return (slot, used);
    }

    /// <summary>The entry an array, set or pointer member's elements are described by.</summary>
    public static Gta6PsoMember Element(Gta6PsoMember member)
    {
        int index = member.Type == Gta6PsoType.SwissSet ? (int)(member.Extra & 0xFFFF) : member.Index;
        var entries = member.Owner.Entries;
        if (index >= entries.Count)
            throw new InvalidDataException($"Member 0x{member.NameHash:X8} has no element description.");
        return entries[index];
    }

    /// <summary>The bytes one value of a member takes (the stride of an array of it).</summary>
    public int SizeOf(Gta6PsoMember member) => member.Type switch
    {
        Gta6PsoType.Bool or Gta6PsoType.S8 or Gta6PsoType.U8 or Gta6PsoType.Enum8 or Gta6PsoType.Bitset8 => 1,
        Gta6PsoType.S16 or Gta6PsoType.U16 or Gta6PsoType.Float16 or Gta6PsoType.Enum16 or Gta6PsoType.Bitset16 => 2,
        Gta6PsoType.S32 or Gta6PsoType.U32 or Gta6PsoType.Float or Gta6PsoType.StringHash or Gta6PsoType.PartialStringHash or
            Gta6PsoType.NamespacedHash or Gta6PsoType.Enum32 => 4,
        Gta6PsoType.Bitset32 => Math.Max(1, (member.Index + 31) / 32) * 4,
        Gta6PsoType.Pointer or Gta6PsoType.OwnedPointer or Gta6PsoType.UInt64Id or Gta6PsoType.HashInUInt64 or Gta6PsoType.S64 or Gta6PsoType.U64 or Gta6PsoType.Double or
            Gta6PsoType.Vec2 or Gta6PsoType.StringPointer or Gta6PsoType.NamespacedHash64 or Gta6PsoType.PointerWithCounter => 8,
        Gta6PsoType.Vec3 => 12,
        Gta6PsoType.Guid or Gta6PsoType.ScalarV or Gta6PsoType.Vec2V or Gta6PsoType.Vec3V or Gta6PsoType.Vec4V or
            Gta6PsoType.AtString or Gta6PsoType.AtArray or Gta6PsoType.AtArray32 or Gta6PsoType.OpenHashMap or
            Gta6PsoType.SwissMap or Gta6PsoType.SmallSet or Gta6PsoType.SwissSet or Gta6PsoType.AtBitset or
            Gta6PsoType.AtArray32Owned or Gta6PsoType.AtArrayLarge => 16,
        Gta6PsoType.BinaryMap => 24,
        Gta6PsoType.Mat33V => 48,
        Gta6PsoType.Mat34V => 64,
        Gta6PsoType.StringMember => (int)member.Extra,
        Gta6PsoType.InlineBitset => (member.Index + 31) / 32 * 4,
        Gta6PsoType.Struct => Struct(member.Extra)?.Size ?? throw new InvalidDataException($"Unknown structure 0x{member.Extra:X8}."),
        Gta6PsoType.ArrayMember => checked((int)member.Extra * SizeOf(Element(member))),
        Gta6PsoType.AtFixedArray => Align(checked((int)member.Extra * SizeOf(Element(member)) + 4), AlignmentOf(Element(member))),
        Gta6PsoType.AtRangeArray => Align(checked(8 + (int)member.Extra * SizeOf(Element(member))), AlignmentOf(Element(member))),
        _ => throw new InvalidDataException($"Unsupported GTA VI PSO member type {(byte)member.Type}."),
    };

    int AlignmentOf(Gta6PsoMember member) => member.Type switch
    {
        Gta6PsoType.Struct => Math.Max(4, Struct(member.Extra)?.Alignment ?? 4),
        Gta6PsoType.ArrayMember or Gta6PsoType.AtFixedArray or Gta6PsoType.AtRangeArray => AlignmentOf(Element(member)),
        Gta6PsoType.Bitset32 or Gta6PsoType.InlineBitset => 4,
        _ => Math.Clamp(SizeOf(member), 4, 16),
    };

    static int Align(int value, int alignment) => (value + alignment - 1) / alignment * alignment;
}
