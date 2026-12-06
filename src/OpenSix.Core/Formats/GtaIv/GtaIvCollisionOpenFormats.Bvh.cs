using System.Numerics;
using static OpenSix.Core.Formats.GtaIv.GtaIvDrawableResourceWriter;

namespace OpenSix.Core.Formats.GtaIv;

public static partial class GtaIvCollisionOpenFormats
{
    internal static (float Volume, Vector3 Inertia, Vector4 Min, Vector4 Max) WriteEmbeddedBvh(
        GtaIvDrawableResourceWriter destination, Block bound, MeshData mesh, Vector4 min, Vector4 max) =>
        new ResourceWriter(destination).WriteBvh(bound, mesh, min, max);

    sealed partial class ResourceWriter
    {
        public (float Volume, Vector3 Inertia, Vector4 Min, Vector4 Max) WriteBvh(Block bound, MeshData mesh, Vector4 min, Vector4 max)
        {
            Vector3[] positions = MeshPositions(mesh);
            var builder = new CollisionBvh(mesh.Polygons, positions, new Bounds(Xyz(min), Xyz(max)));
            var tree = System.Allocate(0x58);
            bound.Word(0xE0, tree.Address);
            min = new Vector4(builder.Bound.Min, min.W);
            max = new Vector4(builder.Bound.Max, max.W);
            bound.Vector(0x10, max);
            bound.Vector(0x20, min);
            builder.Serialize(System, tree, min.W, max.W);
            var (volume, inertia) = WriteMesh(bound, mesh with { Polygons = builder.ReorderedPolygons() }, isBox: false);
            return (volume, inertia, min, max);
        }

        readonly record struct Bounds(Vector3 Min, Vector3 Max)
        {
            public Bounds Union(Bounds other) => new(Vector3.Min(Min, other.Min), Vector3.Max(Max, other.Max));
            public Vector3 Center => Min * 0.5f + Max * 0.5f;
        }

        sealed class CollisionBvh
        {
            const int LeafSize = 4;
            const int SubtreeSize = 128;
            const int RowSize = 16;
            readonly PolygonData[] polygons;
            readonly Primitive[] primitives;
            readonly List<Node> nodes = [];
            readonly List<Subtree> subtrees = [];

            public Bounds Bound { get; }

            public CollisionBvh(PolygonData[] polygons, Vector3[] vertices, Bounds authoredBounds)
            {
                this.polygons = polygons;
                primitives = new Primitive[polygons.Length];
                Bounds global = authoredBounds;
                for (int i = 0; i < polygons.Length; i++)
                {
                    var indices = polygons[i].Vertices;
                    var a = vertices[indices[0]];
                    var b = vertices[indices[1]];
                    var c = vertices[indices[2]];
                    var min = Vector3.Min(a, Vector3.Min(b, c));
                    var max = Vector3.Max(a, Vector3.Max(b, c));
                    if (indices[3] != 0)
                    {
                        min = Vector3.Min(min, vertices[indices[3]]);
                        max = Vector3.Max(max, vertices[indices[3]]);
                    }
                    if (!IsFinite(min) || !IsFinite(max))
                        throw new InvalidDataException("A GTA IV BVH polygon has non-finite vertices.");
                    var bounds = new Bounds(min, max);
                    primitives[i] = new Primitive(i, bounds);
                    global = global.Union(bounds);
                }
                Bound = global;
                if (primitives.Length != 0)
                {
                    int count = BuildNode(0, primitives.Length);
                    if (subtrees.Count == 0)
                        subtrees.Add(new Subtree(0, count));
                }
            }

            int BuildNode(int start, int count)
            {
                int nodeIndex = nodes.Count;
                nodes.Add(default);
                var bounds = primitives[start].Bounds;
                var minCenter = bounds.Center;
                var maxCenter = minCenter;
                for (int i = start + 1; i < start + count; i++)
                {
                    var child = primitives[i].Bounds;
                    bounds = bounds.Union(child);
                    minCenter = Vector3.Min(minCenter, child.Center);
                    maxCenter = Vector3.Max(maxCenter, child.Center);
                }
                if (count <= LeafSize)
                {
                    nodes[nodeIndex] = new Node(bounds, start, count);
                    return 1;
                }

                var spread = maxCenter - minCenter;
                int axis = spread.X >= spread.Y && spread.X >= spread.Z ? 0 : spread.Y >= spread.Z ? 1 : 2;
                Array.Sort(primitives, start, count, Comparer<Primitive>.Create((a, b) =>
                {
                    int comparison = Axis(a.Bounds.Center, axis).CompareTo(Axis(b.Bounds.Center, axis));
                    return comparison == 0 ? a.Index.CompareTo(b.Index) : comparison;
                }));

                int half = count / 2;
                int leftCount = BuildNode(start, half);
                int rightCount = BuildNode(start + half, count - half);
                int length = 1 + leftCount + rightCount;
                nodes[nodeIndex] = new Node(bounds, length, 0);

                // The index stores a preorder skip. Larger trees also index independent traversal windows.
                if (length > SubtreeSize)
                {
                    if (leftCount <= SubtreeSize)
                        subtrees.Add(new Subtree(nodeIndex + 1, nodeIndex + 1 + leftCount));
                    if (rightCount <= SubtreeSize)
                        subtrees.Add(new Subtree(nodeIndex + 1 + leftCount, nodeIndex + length));
                }
                return length;
            }

            public PolygonData[] ReorderedPolygons()
            {
                var destination = new int[primitives.Length];
                for (int i = 0; i < primitives.Length; i++)
                    destination[primitives[i].Index] = i;
                return primitives.Select(primitive =>
                {
                    var polygon = polygons[primitive.Index];
                    var siblings = (short[])polygon.Siblings.Clone();
                    int edgeCount = polygon.Vertices[3] == 0 ? 3 : 4;
                    for (int edge = 0; edge < edgeCount; edge++)
                        if (siblings[edge] >= 0)
                            siblings[edge] = checked((short)destination[siblings[edge]]);
                    return polygon with { Siblings = siblings };
                }).ToArray();
            }

            public void Serialize(Segment segment, Block tree, float minW, float maxW)
            {
                var min = Bound.Min;
                var max = Bound.Max;
                ExpandFlatAxis(ref min.X, ref max.X);
                ExpandFlatAxis(ref min.Y, ref max.Y);
                ExpandFlatAxis(ref min.Z, ref max.Z);
                var range = max - min;
                var quantize = new Vector3(ushort.MaxValue) / range;
                var step = range / ushort.MaxValue;
                if (!IsFinite(quantize) || !IsFinite(step) || quantize.X <= 0 || quantize.Y <= 0 || quantize.Z <= 0)
                    throw new InvalidDataException("The GTA IV BVH dimensions cannot be quantized.");

                tree.Word(0x0C, 0xCDCDCDCD);
                tree.Vector(0x10, new Vector4(min, minW));
                tree.Vector(0x20, new Vector4(max, maxW));
                tree.Vector(0x30, new Vector4(quantize, PaddedCoordinate));
                tree.Vector(0x40, new Vector4(step, PaddedCoordinate));
                if (nodes.Count == 0)
                    return;

                var nodeTable = segment.Allocate(nodes.Count * RowSize);
                var treeTable = segment.Allocate(subtrees.Count * RowSize);
                tree.Word(0, nodeTable.Address);
                tree.Word(4, (uint)nodes.Count);
                tree.Word(8, (uint)nodes.Count);
                tree.Word(0x50, treeTable.Address);
                tree.Half(0x54, subtrees.Count);
                tree.Half(0x56, subtrees.Count);
                for (int i = 0; i < nodes.Count; i++)
                {
                    var node = nodes[i];
                    int offset = i * RowSize;
                    WriteExtents(nodeTable, offset, node.Bounds, min, quantize);
                    nodeTable.Half(offset + 12, node.Item);
                    nodeTable.Data[offset + 14] = (byte)node.Count;
                    nodeTable.Data[offset + 15] = 0xCD;
                }
                for (int i = 0; i < subtrees.Count; i++)
                {
                    var subtree = subtrees[i];
                    int offset = i * RowSize;
                    WriteExtents(treeTable, offset, nodes[subtree.Start].Bounds, min, quantize);
                    treeTable.Half(offset + 12, subtree.Start);
                    treeTable.Half(offset + 14, subtree.End);
                }
            }

            static void WriteExtents(Block table, int offset, Bounds bounds, Vector3 origin, Vector3 quantize)
            {
                for (int axis = 0; axis < 3; axis++)
                {
                    double min = (Axis(bounds.Min, axis) - (double)Axis(origin, axis)) * Axis(quantize, axis);
                    double max = (Axis(bounds.Max, axis) - (double)Axis(origin, axis)) * Axis(quantize, axis);
                    table.Half(offset + 2 * axis, Quantized(min));
                    table.Half(offset + 2 * axis + 6, Quantized(max + 1));
                }
            }

            static int Quantized(double value) => (int)Math.Clamp(Math.Floor(value), 0, ushort.MaxValue);
            static float Axis(Vector3 point, int axis) => axis == 0 ? point.X : axis == 1 ? point.Y : point.Z;
            static bool IsFinite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

            static void ExpandFlatAxis(ref float min, ref float max)
            {
                if (max - min >= 0.001f)
                    return;
                float padding = MathF.Max(0.001f, MathF.Max(MathF.Abs(min), MathF.Abs(max)) * 1e-6f);
                min -= padding;
                max += padding;
            }

            readonly record struct Primitive(int Index, Bounds Bounds);
            readonly record struct Node(Bounds Bounds, int Item, int Count);
            readonly record struct Subtree(int Start, int End);
        }
    }
}
