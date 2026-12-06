using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public class GtaIvCollisionBvhTests
{
    const int PolygonCount = 513;
    const int TileWidth = 16;

    [Theory]
    [InlineData(LegacyArchiveFormat.Rpf2, "rpf", false)]
    [InlineData(LegacyArchiveFormat.Img3, "img", true)]
    public void TraversesTheSerializedTreeAndEverySubtreeWindow(LegacyArchiveFormat format, string archiveExtension, bool dictionary)
    {
        var directory = Directory.CreateTempSubdirectory("opensix-iv-bvh-");
        try
        {
            string descriptor = Path.Combine(directory.FullName, dictionary ? "tiles.obd" : "tiles.obn");
            File.WriteAllText(descriptor, CreateDescriptor(dictionary));
            byte[] imported = GtaIvCollisionOpenFormats.Import(descriptor);
            string archive = Path.Combine(directory.FullName, "physics." + archiveExtension);
            string entryName = dictionary ? "tiles.wbd" : "tiles.wbn";
            LegacyArchiveEditPath.Create(archive, format);
            LegacyArchiveEditPath.Update(archive, null, null, edit => edit.AddFile(entryName, imported));
            using var store = LegacyArchive.Open(archive);
            var entry = Assert.Single(store.Entries);
            Assert.True(entry.IsResource);
            byte[] resource = store.Extract(entry);

            var bound = dictionary ? Assert.Single(CollisionBound.LoadGtaIvDictionary(resource)).Bound : CollisionBound.LoadGtaIv(resource);
            Assert.Equal(CollisionBoundType.Bvh, bound.Type);
            Assert.Equal(PolygonCount * 2, bound.Polygons.Count);
            Assert.Equal(Vector3.Zero, bound.BoundsMin);
            Assert.Equal(new Vector3(PolygonCount * TileWidth, 4, 0), bound.BoundsMax);
            VerifyTree(resource, dictionary);

            string reexport = Path.Combine(directory.FullName, "roundtrip" + Path.GetExtension(descriptor));
            GtaIvCollisionOpenFormats.Export(reexport, resource);
            byte[] rebuilt = GtaIvCollisionOpenFormats.Import(reexport);
            VerifyTree(rebuilt, dictionary);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    internal static string CreateDescriptor(bool dictionary)
    {
        var text = new StringBuilder("Version 32 11\r\n{\r\n");
        text.AppendLine(dictionary ? "phBound 0x79CC7312" : "phBound");
        text.AppendLine("{").AppendLine("Type BoundBVH").AppendLine("CentroidPresent 0").AppendLine("CGPresent 0")
            .AppendLine("Radius 9000").AppendLine("WorldRadius 9000").AppendLine("AABBMin 1 0 0").AppendLine("AABBMax 2 4 0")
            .AppendLine("Margin 0.04 0.04 0.04").AppendLine("VertexScale 1 1 1").AppendLine("VertexOffset 0 0 0");
        text.AppendLine(FormattableString.Invariant($"Polygons {PolygonCount}")).AppendLine("{");
        var byTile = new int[PolygonCount];
        for (int i = 0; i < PolygonCount; i++)
            byTile[i * 37 % PolygonCount] = i;
        for (int i = 0; i < PolygonCount; i++)
        {
            int tile = i * 37 % PolygonCount;
            int start = tile * 4;
            int next = tile + 1 < PolygonCount ? byTile[tile + 1] : -1;
            int previous = tile > 0 ? byTile[tile - 1] : -1;
            text.AppendLine(FormattableString.Invariant($"Polygon {i}")).AppendLine("{")
                .AppendLine(FormattableString.Invariant($"Material {tile % 2}"))
                .AppendLine(FormattableString.Invariant($"Vertices {start} {start + 1} {start + 2} {start + 3}"))
                .AppendLine(FormattableString.Invariant($"Siblings -1 {next} -1 {previous}")).AppendLine("}");
        }
        text.AppendLine("}").AppendLine(FormattableString.Invariant($"Vertices {PolygonCount * 4}")).AppendLine("{");
        for (int i = 0; i < PolygonCount; i++)
        {
            int x = i * TileWidth;
            text.AppendLine(FormattableString.Invariant($"{x} 0 0")).AppendLine(FormattableString.Invariant($"{x + TileWidth} 0 0"))
                .AppendLine(FormattableString.Invariant($"{x + TileWidth} 4 0")).AppendLine(FormattableString.Invariant($"{x} 4 0"));
        }
        return text.AppendLine("}").AppendLine("Materials 2").AppendLine("{").AppendLine("12 1 42").AppendLine("34 2 43")
            .AppendLine("}").AppendLine("}").AppendLine("}").ToString();
    }

    static void VerifyTree(byte[] bytes, bool dictionary)
    {
        var (segment, _) = Rsc5Resource.ReadSegments(bytes);
        var system = segment.Span;
        int bound = dictionary ? Offset(Word(system, Offset(Word(system, 0x18)))) : Offset(Word(system, 8));
        int acceleration = Offset(Word(system, bound + 0xE0));
        var header = system.Slice(acceleration, 0x58);
        int count = checked((int)Word(header, 4));
        int subtreeCount = Half(header, 0x54);
        Assert.True(count > 128);
        Assert.True(subtreeCount > 1);
        Assert.Equal((uint)count, Word(header, 8));
        Assert.Equal(subtreeCount, Half(header, 0x56));
        Assert.Equal(0xCDCDCDCDu, Word(header, 0x0C));
        Vector3 origin = Vector(header, 0x10);
        Vector3 upper = Vector(header, 0x20);
        Vector3 reciprocal = Vector(header, 0x30);
        Vector3 quantum = Vector(header, 0x40);
        Assert.Equal(new Vector2(0, 0), new Vector2(origin.X, origin.Y));
        Assert.Equal(PolygonCount * TileWidth, upper.X);
        Assert.True(origin.Z < 0 && upper.Z > 0);
        Assert.True(float.IsFinite(reciprocal.Z) && reciprocal.Z > 0);
        Assert.Equal(1, reciprocal.Z * quantum.Z, precision: 5);

        int nodeTable = Offset(Word(header, 0));
        int subtreeTable = Offset(Word(header, 0x50));
        int polygonTable = Offset(Word(system, bound + 0x8C));
        int vertexTable = Offset(Word(system, bound + 0xB0));
        var nodes = new TreeNode[count];
        for (int i = 0; i < count; i++)
        {
            var row = system.Slice(nodeTable + i * 16, 16);
            nodes[i] = new TreeNode(ReadExtents(row, origin, reciprocal), Half(row, 12), row[14]);
            Assert.Equal(0xCD, row[15]);
        }
        var windows = new Window[subtreeCount];
        for (int i = 0; i < subtreeCount; i++)
        {
            var row = system.Slice(subtreeTable + i * 16, 16);
            var window = new Window(ReadExtents(row, origin, reciprocal), Half(row, 12), Half(row, 14));
            Assert.InRange(window.End - window.Start, 1, 128);
            Assert.InRange(window.Start, 0, count - 1);
            Assert.InRange(window.End, window.Start + 1, count);
            Assert.Equal(nodes[window.Start].Bounds, window.Bounds);
            windows[i] = window;
        }

        var tiles = new int[PolygonCount];
        var adjacency = new (short Next, short Previous)[PolygonCount];
        for (int i = 0; i < PolygonCount; i++)
        {
            var row = system.Slice(polygonTable + i * 32, 32);
            int vertexIndex = Half(row, 0x10);
            int tile = BinaryPrimitives.ReadInt16LittleEndian(system[(vertexTable + 6 * vertexIndex)..]) / TileWidth;
            Assert.Equal(tile % 2, row[0x0C]);
            tiles[i] = tile;
            adjacency[i] = (SignedHalf(row, 0x1A), SignedHalf(row, 0x1E));
        }
        Assert.Equal(Enumerable.Range(0, PolygonCount), tiles.Order());
        Assert.NotEqual(37, tiles[1]);
        for (int i = 0; i < PolygonCount; i++)
        {
            int tile = tiles[i];
            var (next, previous) = adjacency[i];
            Assert.Equal(tile + 1 < PolygonCount ? tile + 1 : -1, next == -1 ? -1 : tiles[next]);
            Assert.Equal(tile > 0 ? tile - 1 : -1, previous == -1 ? -1 : tiles[previous]);
        }

        var visited = new List<int>();
        Assert.Equal(count, ValidateNode(0, count, visited));
        Assert.Equal(Enumerable.Range(0, PolygonCount), visited.Order());
        visited.Clear();
        foreach (var window in windows)
            Assert.Equal(window.End, ValidateNode(window.Start, window.End, visited));
        Assert.Equal(Enumerable.Range(0, PolygonCount), visited.Order());

        foreach (int tile in new[] { 0, 1, PolygonCount / 2, PolygonCount - 2, PolygonCount - 1 })
        {
            float x = tile * TileWidth;
            var query = new Extents(new Vector3(x + 4, 1, -0.001f), new Vector3(x + 10, 2, 0.001f));
            Assert.Equal(tile, Assert.Single(MatchingTiles(Walk(0, count, query), query)));
            var candidates = windows.Where(window => window.Bounds.Overlaps(query)).SelectMany(window => Walk(window.Start, window.End, query));
            Assert.Equal(tile, Assert.Single(MatchingTiles(candidates, query)));
        }
        Assert.Empty(Walk(0, count, new Extents(new Vector3(-20), new Vector3(-10))));

        int ValidateNode(int index, int limit, List<int> leaves)
        {
            var node = nodes[index];
            if (node.Count != 0)
            {
                Assert.InRange(node.Count, 1, 4);
                Assert.InRange((int)node.Item + node.Count, 1, PolygonCount);
                for (int i = node.Item; i < node.Item + node.Count; i++)
                {
                    Assert.True(node.Bounds.Contains(Tile(tiles[i]), tolerance: 0.001f));
                    leaves.Add(i);
                }
                return index + 1;
            }

            int end = index + node.Item;
            Assert.InRange(end, index + 3, limit);
            Assert.True(node.Bounds.Contains(nodes[index + 1].Bounds));
            int right = ValidateNode(index + 1, end, leaves);
            Assert.True(node.Bounds.Contains(nodes[right].Bounds));
            Assert.Equal(end, ValidateNode(right, end, leaves));
            return end;
        }

        IEnumerable<int> Walk(int start, int end, Extents query)
        {
            int index = start;
            while (index < end)
            {
                var node = nodes[index];
                bool match = node.Bounds.Overlaps(query);
                if (node.Count != 0 && match)
                    for (int i = node.Item; i < node.Item + node.Count; i++)
                        yield return i;
                index += node.Count == 0 && !match ? node.Item : 1;
            }
        }

        IEnumerable<int> MatchingTiles(IEnumerable<int> candidates, Extents query) => candidates.Select(i => tiles[i])
            .Where(tile => Tile(tile).Overlaps(query));
    }

    static Extents Tile(int tile) => new(new Vector3(tile * TileWidth, 0, 0), new Vector3((tile + 1) * TileWidth, 4, 0));

    static Extents ReadExtents(ReadOnlySpan<byte> data, Vector3 origin, Vector3 reciprocal)
    {
        var min = new Vector3(Half(data, 0), Half(data, 2), Half(data, 4));
        var max = new Vector3(Half(data, 6), Half(data, 8), Half(data, 10));
        Assert.True(min.X <= max.X && min.Y <= max.Y && min.Z <= max.Z);
        return new Extents(origin + min / reciprocal, origin + max / reciprocal);
    }

    static Vector3 Vector(ReadOnlySpan<byte> data, int offset) => new(Single(data, offset), Single(data, offset + 4), Single(data, offset + 8));
    static float Single(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadSingleLittleEndian(data[offset..]);
    static uint Word(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    static ushort Half(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
    static short SignedHalf(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadInt16LittleEndian(data[offset..]);
    static int Offset(uint pointer)
    {
        Assert.Equal(0x50000000u, pointer & 0xF0000000);
        return (int)(pointer & 0x0FFFFFFF);
    }

    readonly record struct TreeNode(Extents Bounds, ushort Item, byte Count);
    readonly record struct Window(Extents Bounds, int Start, int End);
    readonly record struct Extents(Vector3 Min, Vector3 Max)
    {
        public bool Overlaps(Extents other) => Min.X <= other.Max.X && Max.X >= other.Min.X && Min.Y <= other.Max.Y &&
            Max.Y >= other.Min.Y && Min.Z <= other.Max.Z && Max.Z >= other.Min.Z;

        public bool Contains(Extents other, float tolerance = 0) => Min.X <= other.Min.X + tolerance && Max.X + tolerance >= other.Max.X &&
            Min.Y <= other.Min.Y + tolerance && Max.Y + tolerance >= other.Max.Y && Min.Z <= other.Min.Z + tolerance && Max.Z + tolerance >= other.Max.Z;
    }
}
