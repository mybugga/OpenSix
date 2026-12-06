using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Xml;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A GTA VI (Xbox Series) ray-tracing BVH resource for one drawable (<c>.zbdr</c>, resource type 15) or fragment
/// (<c>.zbft</c>, 17): one acceleration structure, or a few (each with its own transform) for some props. The system
/// section is <c>{pgBase; u64 count; {u32 size; u32}* sizes; graphics data; two 16-byte runtime slots per structure;
/// float[3][4]* transforms; u64 hash}</c>; the structures follow one another in the graphics section.
/// </summary>
public sealed class Gta6RayTracingBvh
{
    public const uint DrawableKind = 15, DictionaryKind = 16, FragmentKind = 17;

    /// <summary>The 64-bit value after the transform pointer: not a name or archive hash (perhaps of the source geometry).</summary>
    public ulong Hash { get; private init; }
    public IReadOnlyList<Gta6BvhStructure> Structures { get; private init; } = [];

    /// <summary>Whether a resource kind is one of the BVH resources (<c>.zbdr</c>, <c>.zbdd</c>, <c>.zbft</c>).</summary>
    public static bool IsBvhResourceKind(uint kind) => kind is DrawableKind or DictionaryKind or FragmentKind;

    public static Gta6RayTracingBvh Load(byte[] data, ulong resourceFlags)
    {
        var resource = new Gta6Resource(data, resourceFlags);
        var root = resource.Slice(0, 0x50);
        ulong count = BinaryPrimitives.ReadUInt64LittleEndian(root[0x10..]);
        if (count is 0 or > 4096)
            throw new InvalidDataException($"The BVH resource claims {count} structures.");
        var sizes = resource.Slice(resource.Pointer(root[0x18..]), (long)count * 8).ToArray();
        var transforms = resource.Slice(resource.Pointer(root[0x38..]), (long)count * 48).ToArray();
        long graphics = resource.Pointer(root[0x20..]);
        var structures = new List<Gta6BvhStructure>();
        for (int i = 0; i < (int)count; i++)
        {
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(sizes.AsSpan(i * 8)), word = BinaryPrimitives.ReadUInt32LittleEndian(sizes.AsSpan(i * 8 + 4));
            var transform = Enumerable.Range(0, 12).Select(k => Gta6Resource.F32(transforms.AsSpan(i * 48 + k * 4))).ToArray();
            // A part with size 0 has no data of its own (its word is then just index << 18).
            structures.Add(size == 0 ? Gta6BvhStructure.Empty(word, transform) : Gta6BvhStructure.Read(resource, graphics, size, word, transform));
            graphics += size;
        }
        return new Gta6RayTracingBvh { Hash = BinaryPrimitives.ReadUInt64LittleEndian(root[0x40..]), Structures = structures };
    }

    /// <summary>
    /// The resource as XML: for each structure its header values, counts and levels, the leaves per geometry and, for
    /// trees of at most <paramref name="treeLimit"/> nodes, the tree itself.
    /// </summary>
    public byte[] ToXml(string? name = null, int treeLimit = 4096)
    {
        var output = new MemoryStream();
        using (var xml = XmlWriter.Create(output, new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(true) }))
        {
            xml.WriteStartElement("RayTracingBvh");
            if (name != null)
                xml.WriteAttributeString("name", name);
            xml.WriteAttributeString("hash", $"0x{Hash:X16}");
            xml.WriteAttributeString("structures", Structures.Count.ToString(CultureInfo.InvariantCulture));
            foreach (var structure in Structures)
                structure.WriteXml(xml, treeLimit);
            xml.WriteEndElement();
        }
        return output.ToArray();
    }
}

/// <summary>
/// One ray-tracing acceleration structure as XboxBvhBuilder.dll stores it "dehydrated": the BVH4 tree's topology only.
/// The game rehydrates it on the GPU (the builder's Box16/Box32/LeafRehydration shaders), reloading the triangles from
/// the matching drawable's vertex and index buffers and computing every box from them, so the file holds no positions
/// and every node box is zero. What it does hold: the bounds of the whole tree, the tree itself (box nodes with up to
/// four children, by level), and for every leaf the geometry and the one or two triangles (a pair) it holds.
/// </summary>
public sealed class Gta6BvhStructure
{
    const int HeaderSize = 0x40, NodeSize = 64, Box16Chunk = 0x1000, Box32Chunk = 0x2000, LeafChunk = 2048;
    const uint NoTriangle = 0xFFFFFF;

    /// <summary>The 3×4 transform (rows) applied to the geometry, as the BVH build's instance transform.</summary>
    public float[] Transform { get; private init; } = [];
    /// <summary>The two words of the system section's size record: the BVH's size and a second, unknown word.</summary>
    public uint StoredSize { get; private init; }
    public uint SizeRecordWord { get; private init; }

    public uint HeaderFlags { get; private init; }
    /// <summary>True when the structure is stored dehydrated (header flag bit 24), as every one in the game is.</summary>
    public bool IsDehydrated => (HeaderFlags & 0x1000000) != 0;
    public uint HeaderCount { get; private init; }
    public uint HeaderChecksum { get; private init; }
    public uint HeaderWord38 { get; private init; }
    public uint HeaderWord3C { get; private init; }
    /// <summary>The size of the acceleration structure from its header (the graphics data before it is a 256-byte prefix).</summary>
    public long StructureSize { get; private init; }
    public Vector3 BoundsMin { get; private init; }
    public Vector3 BoundsMax { get; private init; }
    public uint RootPointer { get; private init; }

    public IReadOnlyList<Gta6BvhLeaf> Leaves { get; private init; } = [];
    public IReadOnlyList<Gta6BvhBoxNode> BoxNodes { get; private init; } = [];
    /// <summary>Per tree level, deepest first as stored: the number of 128-byte (float) and 64-byte (half) box nodes.</summary>
    public IReadOnlyList<(int Box32, int Box16)> Levels { get; private init; } = [];
    public int Depth { get; private init; }
    public int TriangleCount => Leaves.Sum(leaf => leaf.Triangle1 == null ? 1 : 2);
    public IReadOnlyList<string> Issues { get; private init; } = [];

    /// <summary>
    /// Reads the structure whose data starts at <paramref name="start"/> (a resource offset): a 256-byte prefix whose
    /// +0x20 and +0x28 give the end and size of the structure proper, then the structure (a 64-byte header first).
    /// </summary>
    /// <summary>True for a part stored without an acceleration structure (size 0).</summary>
    public bool IsEmpty { get; private init; }

    internal static Gta6BvhStructure Empty(uint sizeWord, float[] transform) =>
        new() { IsEmpty = true, SizeRecordWord = sizeWord, Transform = transform };

    internal static Gta6BvhStructure Read(Gta6Resource resource, long start, uint storedSize, uint sizeWord, float[] transform)
    {
        var prefix = resource.Slice(start, 0x30);
        long end = BinaryPrimitives.ReadInt64LittleEndian(prefix[0x20..]), size = BinaryPrimitives.ReadInt64LittleEndian(prefix[0x28..]);
        if (size < HeaderSize || end < size || end > storedSize)
            throw new InvalidDataException("The BVH's acceleration structure lies outside its data.");
        var structure = resource.Slice(start + end - size, size);
        var issues = new List<string>();
        var bvh = new Reader(structure, issues).Read();
        return new Gta6BvhStructure
        {
            Transform = transform,
            StoredSize = storedSize,
            SizeRecordWord = sizeWord,
            HeaderFlags = Gta6Resource.U32(structure),
            HeaderCount = Gta6Resource.U32(structure[4..]),
            HeaderChecksum = Gta6Resource.U32(structure[8..]),
            HeaderWord38 = Gta6Resource.U32(structure[0x38..]),
            HeaderWord3C = Gta6Resource.U32(structure[0x3C..]),
            StructureSize = size,
            BoundsMin = Gta6Resource.ReadVector3(structure[0x10..]),
            BoundsMax = Gta6Resource.ReadVector3(structure[0x1C..]),
            RootPointer = Gta6Resource.U32(structure[0x30..]),
            Leaves = bvh.Leaves,
            BoxNodes = bvh.Boxes,
            Levels = bvh.Levels,
            Depth = bvh.Depth,
            Issues = issues,
        };
    }

    /// <summary>
    /// Decodes the dehydrated tree. Node pointers are <c>(offset / 64) &lt;&lt; 3 | type</c> from the header (types 0 and 1
    /// leaves, 4 a 64-byte half-float box, 5 a 128-byte float box). Box nodes lie level by level, deepest first; the
    /// level table at the end gives each level's float and half box ranges. Within a level, every 64 nodes (one
    /// rehydration thread group) share one compressed block at the group's first node: a word per node (child count in
    /// the top byte), then the child pointers of all of them in node order. Leaves come in groups of 2048: arrays of
    /// 24-bit geometry indices, 8-bit geometry flags, 24-bit first and second triangle indices (0xFFFFFF for none) and
    /// 8-bit triangle flags.
    /// </summary>
    sealed class Reader(ReadOnlySpan<byte> structure, List<string> issues)
    {
        readonly byte[] data = structure.ToArray();
        public List<Gta6BvhLeaf> Leaves = [];
        public List<Gta6BvhBoxNode> Boxes = [];
        public List<(int, int)> Levels = [];
        public int Depth;
        readonly Dictionary<long, Gta6BvhBoxNode> boxesByOffset = [];
        readonly Dictionary<long, int> leavesByOffset = [];

        uint U32(long offset) => offset >= 0 && offset + 4 <= data.Length ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)offset))
            : throw new InvalidDataException("The BVH's data lies outside its acceleration structure.");
        uint U24(long offset) => offset >= 0 && offset + 3 <= data.Length ? data[offset] | (uint)data[offset + 1] << 8 | (uint)data[offset + 2] << 16
            : throw new InvalidDataException("The BVH's leaf data lies outside its acceleration structure.");

        public Reader Read()
        {
            long boxStart = U32(0x28), leafStart = U32(0x34);
            int leafCount = (int)U32(0x0C);
            if (leafStart < HeaderSize || boxStart < leafStart || leafStart + (long)leafCount * NodeSize > boxStart)
                throw new InvalidDataException("The BVH's node offsets are not valid.");
            ReadLeaves(leafStart, leafCount);
            ReadLevels(boxStart);
            uint root = U32(0x30);
            Depth = Visit(root, 1);
            if (Boxes.Any(box => box.Depth == 0))
                issues.Add($"{Boxes.Count(box => box.Depth == 0)} box nodes are not reached from the root.");
            int unreached = Leaves.Count(leaf => leaf.Depth == 0);
            if (unreached != 0)
                issues.Add($"{unreached} leaves are not reached from the root.");
            return this;
        }

        void ReadLeaves(long start, int count)
        {
            for (int group = 0; group * LeafChunk < count; group++)
            {
                int n = Math.Min(LeafChunk, count - group * LeafChunk);
                long chunk = start + (long)group * LeafChunk * NodeSize;
                for (int i = 0; i < n; i++)
                {
                    uint second = U24(chunk + 7L * n + 3 * i);
                    int index = group * LeafChunk + i;
                    var leaf = new Gta6BvhLeaf(index, U24(chunk + 3 * i), data[chunk + 3L * n + i], U24(chunk + 4L * n + 3 * i),
                        second == NoTriangle ? null : second, data[chunk + 10L * n + i]) { NodeIndex = (uint)(start / NodeSize + index) };
                    leavesByOffset[start + (long)index * NodeSize] = Leaves.Count;
                    Leaves.Add(leaf);
                }
            }
        }

        void ReadLevels(long boxStart)
        {
            long size = data.Length;
            // No levels when the root is a leaf (a one-leaf tree).
            int levels = (int)U32(size - 4);
            if (levels is < 0 or > 64 || levels > 0 && size - 4 - (2L * levels + 1) * 4 < boxStart)
                throw new InvalidDataException("The BVH's level table is not valid.");
            long table = size - 4 - (2L * levels + 1) * 4;
            for (int level = 0; level < levels; level++)
            {
                long box32 = boxStart + U32(table + level * 8L), box16 = boxStart + U32(table + level * 8L + 4), next = boxStart + U32(table + level * 8L + 8);
                if (box16 < box32 || next < box16 || next > table || (box16 - box32) % 128 != 0 || (next - box16) % NodeSize != 0)
                    throw new InvalidDataException($"The BVH's level {level} has an invalid node range.");
                ReadBoxes(box32, box16, 128, Box32Chunk, true, level);
                ReadBoxes(box16, next, NodeSize, Box16Chunk, false, level);
                Levels.Add(((int)((box16 - box32) / 128), (int)((next - box16) / NodeSize)));
            }
        }

        void ReadBoxes(long start, long end, int nodeSize, int chunkSize, bool full, int level)
        {
            int perChunk = chunkSize / nodeSize;
            for (long chunk = start; chunk < end; chunk += chunkSize)
            {
                int n = (int)Math.Min(perChunk, (end - chunk) / nodeSize);
                long children = chunk + 4L * n;
                for (int i = 0; i < n; i++)
                {
                    uint word = U32(chunk + 4L * i);
                    int count = (int)(word >> 24);
                    if (count > 4)
                        throw new InvalidDataException($"A BVH box node has {count} children.");
                    var pointers = new uint[count];
                    for (int c = 0; c < count; c++)
                        pointers[c] = U32(children + 4L * c);
                    children += 4L * count;
                    var box = new Gta6BvhBoxNode(PointerOf(chunk + (long)i * nodeSize, full ? 5u : 4u), full, level, word & 0xFFFFFF, pointers);
                    boxesByOffset[chunk + (long)i * nodeSize] = box;
                    Boxes.Add(box);
                }
            }
        }

        static uint PointerOf(long offset, uint type) => (uint)(offset / NodeSize << 3) | type;

        int Visit(uint pointer, int depth)
        {
            long offset = (long)(pointer >> 3) * NodeSize;
            uint type = pointer & 7;
            if (type is 0 or 1)
            {
                if (!leavesByOffset.TryGetValue(offset, out int index))
                    throw new InvalidDataException($"A BVH node points at a missing leaf (0x{pointer:X}).");
                if (Leaves[index].Depth != 0)
                    throw new InvalidDataException("A BVH leaf is reached twice.");
                Leaves[index] = Leaves[index] with { Depth = depth };
                return depth;
            }
            if (type is not (4 or 5) || !boxesByOffset.TryGetValue(offset, out var box) || box.Full != (type == 5))
                throw new InvalidDataException($"A BVH node pointer is not valid (0x{pointer:X}).");
            if (box.Depth != 0)
                throw new InvalidDataException("A BVH box node is reached twice.");
            box.Depth = depth;
            int deepest = depth;
            foreach (uint child in box.Children)
                deepest = Math.Max(deepest, Visit(child, depth + 1));
            return deepest;
        }
    }

    internal void WriteXml(XmlWriter xml, int treeLimit)
    {
        xml.WriteStartElement("AccelerationStructure");
        if (IsEmpty)
        {
            xml.WriteAttributeString("empty", "true");
            xml.WriteAttributeString("sizeRecordWord", Hex(SizeRecordWord));
            Element(xml, "Transform", TransformText());
            xml.WriteEndElement();
            return;
        }
        xml.WriteAttributeString("dehydrated", IsDehydrated ? "true" : "false");
        Element(xml, "Transform", TransformText());
        xml.WriteStartElement("Header");
        xml.WriteAttributeString("flags", Hex(HeaderFlags));
        xml.WriteAttributeString("count", HeaderCount.ToString(CultureInfo.InvariantCulture));
        xml.WriteAttributeString("checksum", Hex(HeaderChecksum));
        xml.WriteAttributeString("unknown38", Hex(HeaderWord38));
        xml.WriteAttributeString("unknown3C", Hex(HeaderWord3C));
        xml.WriteAttributeString("size", Hex((ulong)StructureSize));
        xml.WriteAttributeString("storedSize", Hex(StoredSize));
        xml.WriteAttributeString("sizeRecordWord", Hex(SizeRecordWord));
        xml.WriteEndElement();
        xml.WriteStartElement("Bounds");
        xml.WriteAttributeString("min", Vector(BoundsMin));
        xml.WriteAttributeString("max", Vector(BoundsMax));
        xml.WriteEndElement();
        xml.WriteStartElement("Statistics");
        xml.WriteAttributeString("leafNodes", Leaves.Count.ToString(CultureInfo.InvariantCulture));
        xml.WriteAttributeString("triangles", TriangleCount.ToString(CultureInfo.InvariantCulture));
        xml.WriteAttributeString("geometries", Leaves.Select(leaf => leaf.Geometry).Distinct().Count().ToString(CultureInfo.InvariantCulture));
        xml.WriteAttributeString("box32Nodes", BoxNodes.Count(box => box.Full).ToString(CultureInfo.InvariantCulture));
        xml.WriteAttributeString("box16Nodes", BoxNodes.Count(box => !box.Full).ToString(CultureInfo.InvariantCulture));
        xml.WriteAttributeString("depth", Depth.ToString(CultureInfo.InvariantCulture));
        xml.WriteEndElement();
        xml.WriteStartElement("Levels");
        for (int level = Levels.Count - 1; level >= 0; level--)
        {
            xml.WriteStartElement("Level");
            xml.WriteAttributeString("depth", (Levels.Count - level).ToString(CultureInfo.InvariantCulture));
            xml.WriteAttributeString("box32", Levels[level].Box32.ToString(CultureInfo.InvariantCulture));
            xml.WriteAttributeString("box16", Levels[level].Box16.ToString(CultureInfo.InvariantCulture));
            xml.WriteEndElement();
        }
        xml.WriteEndElement();
        xml.WriteStartElement("Geometries");
        foreach (var geometry in Leaves.GroupBy(leaf => leaf.Geometry).OrderBy(group => group.Key))
        {
            xml.WriteStartElement("Geometry");
            xml.WriteAttributeString("index", geometry.Key.ToString(CultureInfo.InvariantCulture));
            xml.WriteAttributeString("leafNodes", geometry.Count().ToString(CultureInfo.InvariantCulture));
            xml.WriteAttributeString("triangles", geometry.Sum(leaf => leaf.Triangle1 == null ? 1 : 2).ToString(CultureInfo.InvariantCulture));
            xml.WriteAttributeString("flags", string.Join(" ", geometry.Select(leaf => leaf.GeometryFlags).Distinct().Order().Select(flag => $"0x{flag:X2}")));
            xml.WriteEndElement();
        }
        xml.WriteEndElement();
        if (Issues.Count != 0)
        {
            xml.WriteStartElement("Issues");
            foreach (string issue in Issues)
                Element(xml, "Issue", issue);
            xml.WriteEndElement();
        }
        if (Leaves.Count + BoxNodes.Count <= treeLimit)
        {
            var boxes = BoxNodes.ToDictionary(box => box.Pointer);
            var leaves = Leaves.ToDictionary(leaf => leaf.NodeIndex);
            xml.WriteStartElement("Tree");
            WriteNode(xml, RootPointer, boxes, leaves);
            xml.WriteEndElement();
        }
        else
            xml.WriteComment($" The tree ({Leaves.Count + BoxNodes.Count:N0} nodes) is too large to list. ");
        xml.WriteEndElement();
    }

    static void WriteNode(XmlWriter xml, uint pointer, Dictionary<uint, Gta6BvhBoxNode> boxes, Dictionary<uint, Gta6BvhLeaf> leaves)
    {
        if ((pointer & 7) is 0 or 1)
        {
            var leaf = leaves[pointer >> 3];
            xml.WriteStartElement("Leaf");
            xml.WriteAttributeString("geometry", leaf.Geometry.ToString(CultureInfo.InvariantCulture));
            xml.WriteAttributeString("triangles", leaf.Triangle1 is uint second ? $"{leaf.Triangle0} {second}" : leaf.Triangle0.ToString(CultureInfo.InvariantCulture));
            xml.WriteAttributeString("flags", $"0x{leaf.TriangleFlags:X2}");
            xml.WriteEndElement();
            return;
        }
        var box = boxes[pointer];
        xml.WriteStartElement(box.Full ? "Box32" : "Box16");
        if (box.Mask != 0)
            xml.WriteAttributeString("mask", Hex(box.Mask));
        foreach (uint child in box.Children)
            WriteNode(xml, child, boxes, leaves);
        xml.WriteEndElement();
    }

    string TransformText() => string.Join("  ", Enumerable.Range(0, 3).Select(row => string.Join(" ", Transform.Skip(row * 4).Take(4).Select(Float))));

    static void Element(XmlWriter xml, string name, string value)
    {
        xml.WriteStartElement(name);
        xml.WriteString(value);
        xml.WriteEndElement();
    }

    static string Hex(ulong value) => $"0x{value:X}";
    static string Float(float value) => value.ToString("R", CultureInfo.InvariantCulture);
    static string Vector(Vector3 value) => $"{Float(value.X)} {Float(value.Y)} {Float(value.Z)}";
}

/// <summary>
/// A GTA VI BVH dictionary (<c>.zbdd</c>, resource type 16): the ray-tracing structures of a drawable dictionary's
/// drawables. It holds no BVH itself (no graphics section); each entry maps joaat(drawable name) to the 64-bit archive
/// name hash of a <c>.zbdr</c> beside it in the same archive.
/// </summary>
public sealed class Gta6RayTracingBvhDictionary
{
    public IReadOnlyList<(uint NameHash, ulong BvhHash)> Entries { get; private init; } = [];

    public static Gta6RayTracingBvhDictionary Load(byte[] data, ulong resourceFlags)
    {
        var resource = new Gta6Resource(data, resourceFlags);
        var root = resource.Slice(0, 0x40);
        int count = Gta6Resource.U16(root[0x28..]);
        if (count != Gta6Resource.U16(root[0x38..]))
            throw new InvalidDataException("The BVH dictionary's name and entry counts differ.");
        var items = resource.PointerArray(0x30);
        var names = count == 0 ? default : resource.Slice(resource.Pointer(root[0x20..]), count * 4);
        var entries = new (uint, ulong)[count];
        for (int i = 0; i < count; i++)
            entries[i] = (Gta6Resource.U32(names[(i * 4)..]), BinaryPrimitives.ReadUInt64LittleEndian(resource.Slice(items[i] + 0x10, 8)));
        return new Gta6RayTracingBvhDictionary { Entries = entries };
    }

    /// <summary>The entries as XML, names given by <paramref name="name"/> (drawables) and <paramref name="bvh"/> (archive entries).</summary>
    public byte[] ToXml(Func<uint, string?>? name = null, Func<ulong, string?>? bvh = null)
    {
        var output = new MemoryStream();
        using (var xml = XmlWriter.Create(output, new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(true) }))
        {
            xml.WriteStartElement("RayTracingBvhDictionary");
            xml.WriteAttributeString("count", Entries.Count.ToString(CultureInfo.InvariantCulture));
            foreach (var (nameHash, bvhHash) in Entries)
            {
                xml.WriteStartElement("Item");
                xml.WriteAttributeString("name", name?.Invoke(nameHash) ?? $"0x{nameHash:X8}");
                xml.WriteAttributeString("bvh", bvh?.Invoke(bvhHash) ?? $"0x{bvhHash:X16}");
                xml.WriteEndElement();
            }
            xml.WriteEndElement();
        }
        return output.ToArray();
    }
}

/// <summary>A BVH leaf node: one triangle of a geometry, or a pair of them.</summary>
public sealed record Gta6BvhLeaf(int Index, uint Geometry, byte GeometryFlags, uint Triangle0, uint? Triangle1, byte TriangleFlags)
{
    /// <summary>The leaf's node index from the structure's header (its offset / 64), as node pointers give it.</summary>
    public uint NodeIndex { get; init; }
    /// <summary>The leaf's depth in the tree (1 = the root); 0 when no box node points at it.</summary>
    public int Depth { get; init; }
}

/// <summary>A BVH box node: a 128-byte float box (<see cref="Full"/>) or a 64-byte half-float one, with up to four children.</summary>
public sealed class Gta6BvhBoxNode(uint pointer, bool full, int level, uint mask, uint[] children)
{
    public uint Pointer { get; } = pointer;
    public bool Full { get; } = full;
    /// <summary>The stored level, 0 being the deepest.</summary>
    public int Level { get; } = level;
    /// <summary>The low 24 bits of the node's word (0 in all files checked so far).</summary>
    public uint Mask { get; } = mask;
    public IReadOnlyList<uint> Children { get; } = children;
    public int Depth { get; internal set; }
}
