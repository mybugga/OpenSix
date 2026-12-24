using System.Buffers.Binary;
using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A native GTA VI audio metadata module (Sounds, type 166; GameObjects, type 581) taken apart to add objects to: the
/// payload (offsets here count from the file's start, as the relocation lists do), the two post-payload tables (kept as
/// they are), the name index, GameObjects' 64-bit name table and the five lists. Objects reference each other through
/// list 4's {name joaat, kind} links by index (kind 1 a GameObject, 2 a sound), at the positions list 5 holds; lists 2
/// and 3 hold positions the loader also relocates (simple sounds' bank fields, reference words). An object ends where
/// the next indexed one starts. Written back, the index is in the game's lookup order (the joaat's low byte, then
/// ascending), as is the 64-bit name table, and the relocation lists ascend.
/// </summary>
internal sealed class Gta6AudioRel
{
    public const uint SoundsType = 166, GameObjectsType = 581;
    public const uint GameObjectLink = 1, SoundLink = 2;
    public const int BankList = 2, ReferenceList = 3, LinkList = 5;
    static readonly int[] RelocationLists = [1, 2, 3, 5];

    readonly byte[] tables;
    readonly Dictionary<uint, int> index = [];
    // GameObjects only: {Murmur3 64 of the lower-case name, offset} per object, in the index's order of objects.
    readonly Dictionary<ulong, int>? longNames;
    readonly List<uint>[] relocations = new List<uint>[6];
    readonly List<(uint Name, uint Kind)> links = [];
    readonly Dictionary<(uint, uint), uint> linkIndex = [];
    List<byte> payload;
    int[] starts = [];

    public uint Type { get; }

    public Gta6AudioRel(byte[] data)
    {
        Type = Word(data, 0);
        if (data.Length < 12 || Type is not (SoundsType or GameObjectsType) || Word(data, 4) > data.Length - 8)
            throw new InvalidDataException("Expected a native GTA VI Sounds or GameObjects REL file.");
        int end = 8 + (int)Word(data, 4);
        payload = [.. data.AsSpan(0, end)];
        int at = end;
        for (int table = 0; table < 2; table++)
            at += 4 + (int)Count(data, at, 1);
        tables = data.AsSpan(end, at - end).ToArray();
        uint entries = Count(data, at, 8);
        for (int i = 0; i < entries; i++)
            index[Word(data, at + 4 + 8 * i)] = 8 + (int)Word(data, at + 8 + 8 * i);
        at += 4 + 8 * (int)entries;
        if (Type == GameObjectsType)
        {
            uint names = Count(data, at, 12);
            longNames = [];
            for (int i = 0; i < names; i++)
                longNames[BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(at + 4 + 12 * i))] = 8 + (int)Word(data, at + 12 + 12 * i);
            at += 4 + 12 * (int)names;
        }
        foreach (int list in RelocationLists.Prepend(4).Order())
        {
            int width = list == 4 ? 8 : 4;
            uint count = Count(data, at, width);
            if (list == 4)
                for (int i = 0; i < count; i++)
                    AddLink(Word(data, at + 4 + 8 * i), Word(data, at + 8 + 8 * i));
            else
                relocations[list] = [.. Enumerable.Range(0, (int)count).Select(i => Word(data, at + 4 + 4 * i))];
            at += 4 + width * (int)count;
        }
        if (at != data.Length)
            throw new InvalidDataException("The REL has data after its lists.");
        Sort();
    }

    public bool Has(uint name) => index.ContainsKey(name);

    /// <summary>The file offset of the object <paramref name="name"/>.</summary>
    public int At(uint name) => index.TryGetValue(name, out int at) ? at : throw new InvalidDataException($"The REL has no object 0x{name:X8}.");

    /// <summary>The object's length: up to the next indexed object, or the payload's end.</summary>
    public int Length(int at)
    {
        int next = Array.BinarySearch(starts, at + 1);
        next = next < 0 ? ~next : next;
        return (next < starts.Length ? starts[next] : payload.Count) - at;
    }

    public byte ByteAt(int at) => payload[at];

    public uint WordAt(int at) => (uint)(payload[at] | payload[at + 1] << 8 | payload[at + 2] << 16 | payload[at + 3] << 24);

    public void SetWord(int at, uint value)
    {
        for (int i = 0; i < 4; i++)
            payload[at + i] = (byte)(value >> (8 * i));
    }

    /// <summary>The positions of a relocation list inside the object at <paramref name="at"/>.</summary>
    public IEnumerable<int> Relocations(int list, int at)
    {
        int end = at + Length(at);
        return relocations[list].Where(word => word >= at && word < end).Select(word => (int)word);
    }

    /// <summary>The {name, kind} a link index names; null for an empty link (0xFFFFFFFF).</summary>
    public (uint Name, uint Kind)? Link(uint link) => link < links.Count ? links[(int)link] : null;

    /// <summary>The index of the link to {<paramref name="name"/>, <paramref name="kind"/>}, added when there is none.</summary>
    public uint LinkTo(uint name, uint kind) => linkIndex.TryGetValue((name, kind), out uint link) ? link : AddLink(name, kind);

    /// <summary>Leaves the link at <paramref name="at"/> empty, as the game's own records do: all ones, and not relocated.</summary>
    public void ClearLink(int at)
    {
        SetWord(at, uint.MaxValue);
        relocations[LinkList].Remove((uint)at);
    }

    /// <summary>
    /// Appends a copy of the object at <paramref name="from"/> named <paramref name="name"/> (its 64-bit name
    /// <paramref name="fullName"/> in GameObjects), its relocations copied with it; gives the copy's offset.
    /// </summary>
    public int Copy(int from, uint name, string fullName)
    {
        int length = Length(from);
        var moved = RelocationLists.Select(list => (list, Relocations(list, from).ToArray())).ToArray();
        int at = Append(name, fullName, [.. payload.GetRange(from, length)]);
        foreach (var (list, words) in moved)
            foreach (int word in words)
                relocations[list].Add((uint)(word - from + at));
        return at;
    }

    /// <summary>Appends a new object (on four bytes), indexed as <paramref name="name"/>; gives its offset.</summary>
    public int Append(uint name, string fullName, byte[] bytes, params (int List, int Offset)[] relocated)
    {
        if (index.ContainsKey(name))
            throw new InvalidOperationException($"The REL already has an object 0x{name:X8} ({fullName}).");
        while (payload.Count % 4 != 0)
            payload.Add(0);
        int at = payload.Count;
        payload.AddRange(bytes);
        index[name] = at;
        if (longNames != null)
            longNames[Rpf9Names.Hash(fullName)] = at;
        foreach (var (list, offset) in relocated)
            relocations[list].Add((uint)(at + offset));
        Sort();
        return at;
    }

    public byte[] Write()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var head = payload.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(4), (uint)(head.Length - 8));
        writer.Write(head);
        writer.Write(tables);
        writer.Write(index.Count);
        foreach (var (name, at) in index.OrderBy(entry => ((ulong)(entry.Key & 0xFF) << 32) | entry.Key))
        {
            writer.Write(name);
            writer.Write(at - 8);
        }
        if (longNames != null)
        {
            writer.Write(longNames.Count);
            foreach (var (name, at) in longNames.OrderBy(entry => (entry.Key & 0xFF, entry.Key)))
            {
                writer.Write(name);
                writer.Write(at - 8);
            }
        }
        for (int list = 1; list <= 5; list++)
        {
            if (list == 4)
            {
                writer.Write(links.Count);
                foreach (var (name, kind) in links)
                {
                    writer.Write(name);
                    writer.Write(kind);
                }
                continue;
            }
            var words = relocations[list].Distinct().Order().ToArray();
            writer.Write(words.Length);
            foreach (uint word in words)
                writer.Write(word);
        }
        writer.Flush();
        return stream.ToArray();
    }

    uint AddLink(uint name, uint kind)
    {
        uint link = (uint)links.Count;
        links.Add((name, kind));
        linkIndex.TryAdd((name, kind), link);
        return link;
    }

    void Sort() => starts = [.. index.Values.Distinct().Order()];

    static uint Count(byte[] data, int at, int width)
    {
        uint count = Word(data, at);
        if (count > (data.Length - at - 4) / width)
            throw new InvalidDataException("A REL table or list extends beyond the input.");
        return count;
    }

    static uint Word(byte[] data, int at) => at >= 0 && at <= data.Length - 4 ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at))
        : throw new InvalidDataException("The REL is truncated.");
}
