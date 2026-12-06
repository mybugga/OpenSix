using System.Globalization;
using System.Numerics;
using System.Text;
using System.Xml;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A GTA VI navmesh spatial octree (<c>.zsp</c>, resource type 100, the game's "SpatialNav" store, in
/// <c>navmeshes.rpf/levels/americas/navmeshes/spatial*.rpf</c>), one per navmesh tile and named like it. A hashed octree
/// over a cube from <see cref="Origin"/> with <see cref="Extent"/> sides: each node is a location code (root 1, child =
/// parent &lt;&lt; 3 | octant) that a swiss table maps to a 32-bit cell word. Leaves either touch the tile's navmesh
/// surface or lie in the open space above it; space with no node is not navigable.
/// </summary>
public sealed class Gta6NavmeshSpatial
{
    public const uint ResourceKind = 100;
    const int GroupSize = 0x110;

    public uint AreaId { get; }
    public int GridX => (int)(AreaId % Gta6Navmesh.GridSize);
    public int GridY => (int)(AreaId / Gta6Navmesh.GridSize);
    /// <summary>The cube's lower corner: the tile's corner on the ground plane and a height below the tile's surface.</summary>
    public Vector3 Origin { get; }
    /// <summary>The cube's side in metres along x, y and z (128 for most tiles; 256 … 4096 where the surface is taller).</summary>
    public Vector3 Extent { get; }
    /// <summary>The nodes in cell order (depth first), each with its location code and cell word.</summary>
    public IReadOnlyList<Gta6SpatialNode> Nodes { get; }

    Gta6NavmeshSpatial(uint areaId, Vector3 origin, Vector3 extent, Gta6SpatialNode[] nodes)
    {
        AreaId = areaId;
        Origin = origin;
        Extent = extent;
        Nodes = nodes;
    }

    public static Gta6NavmeshSpatial Load(byte[] data, ulong resourceFlags)
    {
        var resource = new Gta6Resource(data, resourceFlags);
        var header = resource.Slice(0, 0x58);
        uint groups = Gta6Resource.U32(header[0x10..]);
        int count = checked((int)Gta6Resource.U32(header[0x14..]));
        if (count != Gta6Resource.U32(header[0x50..]) || (groups & (groups - 1)) != 0 || count > groups * 16L)
            throw new InvalidDataException("The spatial octree's table header is invalid.");
        var extent = new Vector3(Gta6Resource.U32(header[0x28..]), Gta6Resource.U32(header[0x2C..]), Gta6Resource.U32(header[0x30..]));
        var origin = Gta6Resource.ReadVector3(header[0x40..]);
        if (!float.IsFinite(origin.X) || !float.IsFinite(origin.Y) || !float.IsFinite(origin.Z))
            throw new InvalidDataException("The spatial octree's origin is invalid.");

        var cells = count == 0 ? [] : resource.Slice(resource.Pointer(header[0x20..]), count * 4L);
        var nodes = new Gta6SpatialNode[count];
        var seen = new bool[count];
        if (count > 0)
        {
            // Swiss table groups: 16 control bytes (0x80 = empty, else the low 7 bits of the key's murmur3 fmix64 hash),
            // then 16 slots {u64 location code; u64 cell index}.
            var table = resource.Slice(resource.Pointer(header[0x18..]), groups * (long)GroupSize);
            int found = 0;
            for (int group = 0; group < groups; group++)
            {
                var block = table.Slice(group * GroupSize, GroupSize);
                for (int slot = 0; slot < 16; slot++)
                {
                    if ((block[slot] & 0x80) != 0)
                        continue;
                    ulong code = BitConverter.ToUInt64(block[(16 + slot * 16)..]);
                    ulong index = BitConverter.ToUInt64(block[(24 + slot * 16)..]);
                    int depth = Depth(code);
                    if (index >= (ulong)count || seen[index] || depth < 0)
                        throw new InvalidDataException("The spatial octree has an invalid node.");
                    seen[index] = true;
                    nodes[index] = new Gta6SpatialNode(code, depth, Gta6Resource.U32(cells[(int)(index * 4)..]));
                    found++;
                }
            }
            if (found != count)
                throw new InvalidDataException("The spatial octree's table holds a different number of nodes than its header.");
        }
        return new Gta6NavmeshSpatial(Gta6Resource.U32(header[0x34..]), origin, extent, nodes);
    }

    /// <summary>A location code's depth: the root is 1, each level adds three bits; -1 when the marker bit is misplaced.</summary>
    static int Depth(ulong code)
    {
        if (code == 0)
            return -1;
        int bits = 63 - BitOperations.LeadingZeroCount(code);
        return bits % 3 == 0 ? bits / 3 : -1;
    }

    /// <summary>
    /// A node's lower corner (world coordinates) and side. The game's traversal (<c>sub_142579B40</c>) puts a child in
    /// the upper half of an axis when the octant's bit for it is clear: bit 1 is x, bit 0 is y and bit 2 is z.
    /// </summary>
    public (Vector3 Minimum, Vector3 Size) Bounds(Gta6SpatialNode node)
    {
        var minimum = Origin;
        var size = Extent;
        for (int level = node.Depth - 1; level >= 0; level--)
        {
            int octant = (int)(node.Code >> (level * 3)) & 7;
            size /= 2;
            minimum += new Vector3((octant & 2) == 0 ? size.X : 0, (octant & 1) == 0 ? size.Y : 0, (octant & 4) == 0 ? size.Z : 0);
        }
        return (minimum, size);
    }

    /// <summary>The octree as XML: nodes nested under their parents, with their bounds and decoded cell words.</summary>
    public byte[] ToXml()
    {
        var byCode = Nodes.ToDictionary(node => node.Code);
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { Indent = true, IndentChars = "  ", Encoding = new UTF8Encoding(true) }))
        {
            writer.WriteStartElement("SpatialNav");
            writer.WriteAttributeString("area", AreaId.ToString(CultureInfo.InvariantCulture));
            writer.WriteAttributeString("cell", $"{GridX}, {GridY}");
            writer.WriteAttributeString("nodes", Nodes.Count.ToString(CultureInfo.InvariantCulture));
            writer.WriteAttributeString("leaves", Nodes.Count(node => node.IsLeaf).ToString(CultureInfo.InvariantCulture));
            writer.WriteAttributeString("origin", Format(Origin));
            writer.WriteAttributeString("extent", Format(Extent));
            if (byCode.TryGetValue(1, out var root))
                Node(root);
            foreach (var orphan in Nodes.Where(node => node.Code != 1 && !byCode.ContainsKey(node.Code >> 3)))
                Node(orphan);
            writer.WriteEndElement();

            void Node(Gta6SpatialNode node)
            {
                var (minimum, size) = Bounds(node);
                writer.WriteStartElement(node.IsLeaf ? "Leaf" : "Node");
                writer.WriteAttributeString("code", $"0x{node.Code:X}");
                writer.WriteAttributeString("depth", node.Depth.ToString(CultureInfo.InvariantCulture));
                writer.WriteAttributeString("min", Format(minimum));
                writer.WriteAttributeString("size", size.X.ToString("0.###", CultureInfo.InvariantCulture));
                if (node.IsLeaf)
                {
                    writer.WriteAttributeString("kind", node.TouchesSurface ? "surface" : "open");
                    if (node.TouchesSurface)
                        writer.WriteAttributeString("mask", $"0x{node.SurfaceMask:X}");
                    else
                        writer.WriteAttributeString("band", node.Band.ToString(CultureInfo.InvariantCulture));
                }
                else
                    writer.WriteAttributeString("children", $"0x{node.ChildMask:X2}");
                writer.WriteAttributeString("value", $"0x{node.Value:X8}");
                for (ulong octant = 0; octant < 8; octant++)
                    if (byCode.TryGetValue(node.Code << 3 | octant, out var child))
                        Node(child);
                writer.WriteEndElement();
            }
        }
        return stream.ToArray();
    }

    static string Format(Vector3 value) => string.Create(CultureInfo.InvariantCulture, $"{value.X:0.###}, {value.Y:0.###}, {value.Z:0.###}");
}

/// <summary>
/// An octree node: its location code, depth (root 0) and 32-bit cell word. Bit 0 marks a leaf. An inner node's bits
/// 8..15 are the octants the traversal visits. A leaf with bit 1 set touches the navmesh surface and keeps a 4-bit mask
/// in bits 11..14 (all set: the query treats it as full); a leaf without it lies in open space above the surface, with
/// a band (0, 2, 4, 6, rising with height) in bits 16..31.
/// </summary>
public readonly record struct Gta6SpatialNode(ulong Code, int Depth, uint Value)
{
    public bool IsLeaf => (Value & 1) != 0;
    public bool TouchesSurface => (Value & 3) == 3;
    public int ChildMask => (int)(Value >> 8) & 0xFF;
    public int SurfaceMask => (int)(Value >> 11) & 0xF;
    public int Band => (int)(Value >> 16);
}
