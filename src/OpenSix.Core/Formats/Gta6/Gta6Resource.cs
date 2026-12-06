using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Reads a GTA VI (Xbox Series) resource's inflated data: its system section, then its graphics section. Pointers into
/// the system section start at 0x50000000 and pointers into the graphics section (vertex, index and pixel data) at
/// 0x60000000.
/// </summary>
sealed class Gta6Resource
{
    public byte[] Data { get; }
    public ulong Flags { get; }
    public long SystemSize { get; }

    public Gta6Resource(byte[] data, ulong resourceFlags)
    {
        Data = data;
        Flags = resourceFlags;
        SystemSize = (long)(resourceFlags & 0xFFFFFFF0);
        long graphicsSize = (long)((resourceFlags >> 32) & 0xFFFFFFF0);
        if (SystemSize + graphicsSize != data.Length)
            throw new InvalidDataException("The GTA VI resource's size does not match its page flags.");
    }

    public long Offset(ulong pointer) => (pointer >> 28) switch
    {
        5 when (long)(pointer & 0x0FFFFFFF) < SystemSize => (long)(pointer & 0x0FFFFFFF),
        6 when SystemSize + (long)(pointer & 0x0FFFFFFF) < Data.Length => SystemSize + (long)(pointer & 0x0FFFFFFF),
        _ => throw new InvalidDataException($"Invalid GTA VI resource pointer 0x{pointer:X}."),
    };

    /// <summary>The offset a pointer stored in <paramref name="bytes"/> addresses; -1 for a null optional pointer.</summary>
    public long Pointer(ReadOnlySpan<byte> bytes, bool optional = false)
    {
        ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(bytes);
        if (pointer == 0)
            return optional ? -1 : throw new InvalidDataException("A required GTA VI resource pointer is null.");
        return Offset(pointer);
    }

    /// <summary>The bytes from where <paramref name="pointer"/> points to the end of its section.</summary>
    public ReadOnlySpan<byte> ToSectionEnd(ulong pointer)
    {
        long offset = Offset(pointer);
        long end = offset < SystemSize ? SystemSize : Data.Length;
        return Data.AsSpan((int)offset, (int)(end - offset));
    }

    public ReadOnlySpan<byte> Slice(long offset, long length)
    {
        if (offset < 0 || length < 0 || offset > Data.Length - length)
            throw new InvalidDataException("Data in the GTA VI resource lies outside it.");
        return Data.AsSpan((int)offset, (int)length);
    }

    /// <summary>The pointers of an atArray {T** items; u16 count; u16 capacity} at <paramref name="offset"/>.</summary>
    public long[] PointerArray(long offset)
    {
        var array = Slice(offset, 0x10);
        int count = U16(array[8..]);
        if (count > U16(array[10..]))
            throw new InvalidDataException("A GTA VI resource array's count exceeds its capacity.");
        if (count == 0)
            return [];
        var items = Slice(Pointer(array), count * 8);
        var result = new long[count];
        for (int i = 0; i < count; i++)
            result[i] = Pointer(items[(i * 8)..]);
        return result;
    }

    public byte U8(long offset) => Slice(offset, 1)[0];
    public ushort U16(long offset) => U16(Slice(offset, 2));
    public uint U32(long offset) => U32(Slice(offset, 4));
    public ulong U64(long offset) => BinaryPrimitives.ReadUInt64LittleEndian(Slice(offset, 8));
    public float F32(long offset) => F32(Slice(offset, 4));

    /// <summary>The offset the pointer at <paramref name="offset"/> addresses; -1 for a null pointer.</summary>
    public long PointerAt(long offset) => Pointer(Slice(offset, 8), optional: true);

    /// <summary>
    /// An atString (16 bytes): <c>{char* text; u16 length; u16 length + 1}</c>, or the text itself when byte 15 has bit 7 set
    /// (up to 15 characters, the low bits being the length). Null when the pointer is null.
    /// </summary>
    public string? AtString(long offset)
    {
        var value = Slice(offset, 16);
        if ((value[15] & 0x80) != 0)
        {
            int length = value[15] & 0x7F;
            if (length > 15)
                throw new InvalidDataException("A GTA VI resource has an invalid inline string.");
            return Encoding.UTF8.GetString(value[..length]);
        }
        long text = Pointer(value, optional: true);
        if (text < 0)
            return null;
        int declared = U16(value[8..]);
        var bytes = Slice(text, declared + 1);
        if (bytes[declared] != 0)
            throw new InvalidDataException("A GTA VI resource string does not match its length.");
        return Encoding.UTF8.GetString(bytes[..declared]);
    }

    /// <summary>
    /// A pgDictionary at <paramref name="offset"/>: <c>+20 atArray&lt;u32&gt; hashes</c> and <c>+30 atArray&lt;T*&gt; values</c>,
    /// the hashes sorted, each the joaat of the item's name.
    /// </summary>
    public (uint Hash, long Offset)[] Dictionary(long offset)
    {
        var hashes = Slice(offset + 0x20, 0x10);
        int count = U16(hashes[8..]);
        var values = PointerArray(offset + 0x30);
        if (count != values.Length)
            throw new InvalidDataException("A GTA VI dictionary has different numbers of hashes and items.");
        var result = new (uint, long)[count];
        if (count == 0)
            return result;
        var keys = Slice(Pointer(hashes), count * 4);
        for (int i = 0; i < count; i++)
            result[i] = (U32(keys[(i * 4)..]), values[i]);
        return result;
    }

    /// <summary>
    /// The used slots of a swiss table (<c>{u32 groups; u32 count; Group* table}</c> at <paramref name="offset"/>): each group
    /// is 16 control bytes (bit 7 set for an empty slot) followed by 16 slots of <paramref name="slotSize"/> bytes.
    /// </summary>
    public List<long> SwissSlots(long offset, int slotSize)
    {
        uint groups = U32(offset), count = U32(offset + 4);
        var used = new List<long>((int)Math.Min(count, 1 << 16));
        if (groups == 0)
            return count == 0 ? used : throw new InvalidDataException("A GTA VI swiss table has entries but no groups.");
        long table = Pointer(Slice(offset + 8, 8));
        long groupSize = 16 + 16L * slotSize;
        var all = Slice(table, groups * groupSize);
        for (long g = 0; g < groups; g++)
            for (int j = 0; j < 16; j++)
                if ((all[(int)(g * groupSize + j)] & 0x80) == 0)
                    used.Add(table + g * groupSize + 16 + j * slotSize);
        if (used.Count != count)
            throw new InvalidDataException($"A GTA VI swiss table holds {used.Count} entries, its header says {count}.");
        return used;
    }

    /// <summary>
    /// An atMap: <c>{Entry** buckets; u16 bucket count; ...; u16 entry count at +10}</c>, Entry <c>{u64 key; T* value; Entry*
    /// next}</c>. Entries in bucket order; a null value gives -1.
    /// </summary>
    public List<(ulong Key, long Value)> Map(long offset)
    {
        int buckets = U16(offset + 8), count = U16(offset + 0x10);
        var entries = new List<(ulong, long)>(count);
        long table = buckets == 0 ? -1 : PointerAt(offset);
        if (table < 0 && count != 0)
            throw new InvalidDataException("A GTA VI map has entries but no buckets.");
        var visited = new HashSet<long>();
        for (int i = 0; table >= 0 && i < buckets; i++)
            for (long entry = PointerAt(table + i * 8L); entry >= 0; entry = PointerAt(entry + 0x10))
            {
                if (!visited.Add(entry) || visited.Count > count)
                    throw new InvalidDataException("A GTA VI map exceeds its declared entry count or repeats a link.");
                entries.Add((U64(entry), PointerAt(entry + 8)));
            }
        if (entries.Count != count)
            throw new InvalidDataException("A GTA VI map has fewer entries than declared.");
        return entries;
    }

    /// <summary>A key set: the atMap header, Entry <c>{u64 key; Entry* next}</c>.</summary>
    public List<ulong> KeySet(long offset)
    {
        int buckets = U16(offset + 8), count = U16(offset + 0x10);
        var keys = new List<ulong>(count);
        long table = buckets == 0 ? -1 : PointerAt(offset);
        var visited = new HashSet<long>();
        for (int i = 0; table >= 0 && i < buckets; i++)
            for (long entry = PointerAt(table + i * 8L); entry >= 0; entry = PointerAt(entry + 8))
            {
                if (!visited.Add(entry) || visited.Count > count)
                    throw new InvalidDataException("A GTA VI key set exceeds its declared entry count or repeats a link.");
                keys.Add(U64(entry));
            }
        if (keys.Count != count)
            throw new InvalidDataException("A GTA VI key set has fewer entries than declared.");
        return keys;
    }

    long[]? boundaries;

    /// <summary>
    /// The size of the object at <paramref name="offset"/> as far as the layout shows it: up to the next place any pointer in
    /// the resource points at (or the section's end), at most <paramref name="max"/> bytes. For showing objects whose size
    /// is not known.
    /// </summary>
    public int ExtentOf(long offset, int max)
    {
        if (boundaries == null)
        {
            var targets = new SortedSet<long> { SystemSize, Data.Length };
            for (long at = 0; at + 8 <= Data.Length; at += 8)
            {
                ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(Data.AsSpan((int)at, 8)) & ~(1UL << 63);
                if (pointer >> 28 is 5 or 6 && pointer >> 32 == 0)
                {
                    long target = (pointer >> 28) == 5 ? (long)(pointer & 0x0FFFFFFF) : SystemSize + (long)(pointer & 0x0FFFFFFF);
                    if (target < Data.Length)
                        targets.Add(target);
                }
            }
            boundaries = [.. targets];
        }
        int index = Array.BinarySearch(boundaries, offset + 1);
        long next = boundaries[index < 0 ? ~index : index];
        return (int)Math.Min(max, next - offset);
    }

    public string ReadString(long offset)
    {
        var rest = Slice(offset, Math.Min(512, Data.Length - offset));
        int end = rest.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? rest : rest[..end]);
    }

    public static ushort U16(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16LittleEndian(bytes);
    public static short I16(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadInt16LittleEndian(bytes);
    public static uint U32(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32LittleEndian(bytes);
    public static float F32(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadSingleLittleEndian(bytes);
    public static Vector3 ReadVector3(ReadOnlySpan<byte> bytes) => new(F32(bytes), F32(bytes[4..]), F32(bytes[8..]));
}
