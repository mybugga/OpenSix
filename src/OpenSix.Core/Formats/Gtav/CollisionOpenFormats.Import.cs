using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

public static partial class CollisionOpenFormats
{
    public static string? ResourceExtension(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".obn" => ".ybn",
        ".obd" => ".ybd",
        _ => null,
    };

    public static byte[] Import(string path)
    {
        string type = ResourceExtension(path) ?? throw new ArgumentException("Choose an .obn or .obd collision descriptor.", nameof(path));
        path = Path.GetFullPath(path);
        var builder = new Importer(new Rsc7Builder());
        return type == ".ybn" ? builder.Bound(ReadDocument(path)) : builder.Dictionary(path, ReadDocument(path));
    }

    /// <summary>
    /// Adds a drawable's embedded bound from its .bound document to the drawable resource. gtaDrawableImportWorker.ImportBound
    /// (0x192A01C) imports the sidecar as a version 43 phBound.
    /// </summary>
    internal static Rsc7Builder.Block AddEmbeddedBound(Rsc7Builder builder, string document) =>
        new Importer(builder).Embedded(ReadDocument(SplitLines(document)));

    /// <summary>Reads and checks a .bound sidecar, returning its document.</summary>
    internal static string ReadEmbeddedBound(string path)
    {
        string document = File.ReadAllText(path);
        AddEmbeddedBound(new Rsc7Builder(), document);
        return document;
    }

    static IEnumerable<string> SplitLines(string text) => text.Split('\n');

    sealed class Importer(Rsc7Builder resource)
    {
        public byte[] Bound(List<FormatNode> document) => Build(AddBound(document));

        public Rsc7Builder.Block Embedded(List<FormatNode> document) => AddBound(document);

        public byte[] Dictionary(string path, List<FormatNode> document)
        {
            if (document.Count > ushort.MaxValue)
                throw new InvalidDataException("The collision dictionary contains too many entries.");
            var entries = new SortedDictionary<uint, string>();
            string directory = Path.GetDirectoryName(path)!;
            foreach (var file in document)
            {
                string relative = file.Text.Replace('\\', '/');
                if (file.Children != null || !relative.EndsWith(".obn", StringComparison.OrdinalIgnoreCase) ||
                    relative.Split('/').Any(part => part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') ||
                        part.Any(c => char.IsControl(c) || ":*?\"<>|".Contains(c))))
                    throw file.Error("Expected a relative .obn reference inside the collision bundle.");
                string resolved = directory;
                foreach (string part in relative.Split('/'))
                {
                    resolved = Path.Combine(resolved, part);
                    if ((File.GetAttributes(resolved) & FileAttributes.ReparsePoint) != 0)
                        throw file.Error("A collision bundle cannot reference a filesystem link.");
                }
                string name = Path.GetFileNameWithoutExtension(resolved);
                uint hash = name.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? Unsigned(name) : GtaHash.Joaat(name);
                if (!entries.TryAdd(hash, resolved))
                    throw file.Error($"Duplicate bound hash 0x{hash:X8}.");
            }

            var root = resource.Add(new byte[0x40]);
            Put(root.Data, 0, 0x1405715A0UL);
            Put(root.Data, 0x18, 1u);
            PutCount(root.Data, 0x28, entries.Count);
            PutCount(root.Data, 0x38, entries.Count);
            if (entries.Count != 0)
            {
                var hashes = Attach(root, 0x20, entries.Count * 4);
                var bounds = Attach(root, 0x30, entries.Count * 8);
                int index = 0;
                foreach (var (hash, source) in entries)
                {
                    Put(hashes.Data, index * 4, hash);
                    resource.Pointer(bounds, index * 8, AddBound(ReadDocument(source)));
                    index++;
                }
            }
            return Build(root);
        }

        Rsc7Builder.Block AddBound(List<FormatNode> fields)
        {
            string typeName = Property(fields, "Type").Value;
            if (!typeName.StartsWith("Bound", StringComparison.OrdinalIgnoreCase) ||
                !Enum.TryParse(typeName.AsSpan(5), ignoreCase: true, out CollisionBoundType type) || !Enum.IsDefined(type))
                throw new InvalidDataException($"Unsupported openFormats collision type '{typeName}'.");
            var (fileType, size) = type switch
            {
                CollisionBoundType.Sphere => (0x14062E108UL, 0x70),
                CollisionBoundType.Capsule => (0x14062BE78UL, 0x80),
                CollisionBoundType.Box => (0x14062BD48UL, 0x70),
                CollisionBoundType.Geometry => (0x14062F268UL, 0x130),
                CollisionBoundType.Bvh => (0x14062FAB8UL, 0x150),
                CollisionBoundType.Composite => (0x14062B5D8UL, 0xB0),
                CollisionBoundType.Disc => (0x140630048UL, 0x80),
                CollisionBoundType.Cylinder => (0x140629678UL, 0x80),
                // No stock plane gives the game's value, so use the one OpenIV writes: CVirtualBase64.Create stores the
                // lowercase JOAAT of the class name. phBoundPlane adds no fields, and its volume and inertia stay 1.
                CollisionBoundType.Plane => (GtaHash.JoaatUtf16("phBoundPlane"), 0x70),
                _ => throw new NotSupportedException($"Collision import for {typeName} has not been verified."),
            };

            var root = resource.Add(new byte[size]);
            byte[] data = root.Data;
            Put(data, 0, fileType);
            data[0x10] = (byte)type;
            Put(data, 0x14, Nonnegative(Property(fields, "Radius").Value));
            var min = ReadVector(Property(fields, "AABBMin").Arguments);
            var max = ReadVector(Property(fields, "AABBMax").Arguments);
            if (min.X > max.X || min.Y > max.Y || min.Z > max.Z)
                throw new InvalidDataException("The collision bound extents are inverted.");
            Put(data, 0x20, max);
            Put(data, 0x30, min);
            Put(data, 0x2C, Nonnegative(Property(fields, "Margin").Value));
            Put(data, 0x3C, 1u);
            Put(data, 0x40, ReadVector(Property(fields, "Centroid").Arguments));
            Put(data, 0x50, ReadVector(Property(fields, "CG").Arguments));
            Put(data, 0x60, Vector3.One);
            Put(data, 0x6C, 1f);

            if (type == CollisionBoundType.Composite)
                AddComposite(root, fields);
            else if (type is CollisionBoundType.Geometry or CollisionBoundType.Bvh)
                AddGeometry(root, fields, type == CollisionBoundType.Bvh);
            else
            {
                ulong material = ReadMaterial(Property(fields, "Material").Group);
                Put(data, 0x4C, (uint)material);
                Put(data, 0x5C, (uint)(material >> 32));
                SetVolumeAndInertia(data, type);
            }
            return root;
        }

        void AddComposite(Rsc7Builder.Block root, List<FormatNode> fields)
        {
            var children = Property(fields, "Children").Table(ushort.MaxValue);
            int count = children.Count;
            var transforms = Property(fields, "ChildTransforms").Table(ushort.MaxValue);
            var flags = Property(fields, "ChildFlags").OptionalTable(ushort.MaxValue);
            if (transforms.Count != count || flags != null && flags.Count != count)
                throw new InvalidDataException("Collision transforms and flags must match the child count.");
            PutCount(root.Data, 0xA0, count);
            if (count == 0)
                return;

            var pointers = Attach(root, 0x70, count * 8);
            var matrices = Attach(root, 0x78, count * 64);
            resource.Pointer(root, 0x80, matrices);
            var extents = Attach(root, 0x88, count * 32);
            var flagTable = flags == null ? null : Attach(root, 0x90, count * 8);
            if (flagTable != null)
                resource.Pointer(root, 0x98, flagTable);
            var childBounds = new Extents[count];
            var childData = new byte[]?[count];
            for (int i = 0; i < count; i++)
            {
                if (children[i].Name != "phBound")
                    throw children[i].Error("Expected a phBound child.");
                var transform = transforms[i];
                if (transform.Name != "Matrix" || Unsigned(transform.Value) != i || transform.Group.Count != 4)
                    throw transform.Error("Expected four rows for the indexed child matrix.");
                var axes = transform.Group.Select(row => ReadVector(row.Words)).ToArray();
                for (int row = 0; row < 4; row++)
                    Put(matrices.Data, i * 64 + row * 16, axes[row]);
                Put(matrices.Data, i * 64 + 0x1C, 1u);
                Put(matrices.Data, i * 64 + 0x2C, 1u);

                if (flags != null && flagTable != null)
                {
                    Put(flagTable.Data, i * 8, ReadFlags(Property(flags[i].Group, "Flags1"), ChildFlags));
                    Put(flagTable.Data, i * 8 + 4, ReadFlags(Property(flags[i].Group, "Flags2"), ChildFlags));
                }
                if (children[i].IsNull)
                    continue;

                var bound = AddBound(children[i].Group);
                childData[i] = bound.Data;
                resource.Pointer(pointers, i * 8, bound);
                var min = Vector(bound.Data.AsSpan(0x30));
                var max = Vector(bound.Data.AsSpan(0x20));
                Put(extents.Data, i * 32, min);
                Put(extents.Data, i * 32 + 0x0C, 1u);
                Put(extents.Data, i * 32 + 0x10, max);
                Put(extents.Data, i * 32 + 0x1C, Float(bound.Data.AsSpan(0x2C)));
                var matrix = new Matrix4x4(axes[0].X, axes[0].Y, axes[0].Z, 0, axes[1].X, axes[1].Y, axes[1].Z, 0,
                    axes[2].X, axes[2].Y, axes[2].Z, 0, axes[3].X, axes[3].Y, axes[3].Z, 1);
                childBounds[i] = Extents.Transform(min, max, matrix);
            }
            if (count > 5 && !children.Any(child => child.IsNull))
                AddBvh(root, 0xA8, childBounds, 1);
            SetCompositeVolumeAndInertia(root.Data, childData, matrices.Data);
        }

        void AddGeometry(Rsc7Builder.Block root, List<FormatNode> fields, bool bvh)
        {
            var vertexRows = Property(fields, "Vertices").Table(32768);
            var vertices = vertexRows.Select(row => ReadVector(row.Words)).ToArray();
            var polygonRows = Property(fields, "Polygons").Table(32767);
            var materials = Property(fields, "Materials").Table(byte.MaxValue);
            var materialColors = Property(fields, "MaterialColors").OptionalTable(byte.MaxValue);
            var vertexColors = Property(fields, "VertexColors").OptionalTable(32768);
            var shrunkRows = Property(fields, "Shrunk").OptionalTable(32768);
            var shrunk = shrunkRows?.Select(row => ReadVector(row.Words)).ToArray();
            if (!bvh && shrunk == null)
                throw new InvalidDataException("Shrunk vertices are required for BoundGeometry.");
            var center = Property(fields, "GeometryCenter").Arguments;
            var origin = ReadVector(center);
            var quantum = Quantum(Vector(root.Data.AsSpan(0x30)), Vector(root.Data.AsSpan(0x20)), origin);
            byte[] data = root.Data;

            Put(data, 0x90, quantum);
            Put(data, 0x9C, 0f);
            Put(data, 0xA0, origin);
            Put(data, 0xAC, center.Length == 4 ? Numeric(center[3]) : 0f);
            Put(data, 0x84, (uint)vertices.Length);
            Put(data, 0xD0, (uint)vertices.Length);
            Put(data, 0xD4, (uint)polygonRows.Count);
            data[0x120] = (byte)materials.Count;
            data[0x121] = (byte)(materialColors?.Count ?? 0);
            if (bvh)
                Put(data, 0x142, ushort.MaxValue);
            WriteVertices(root, 0xB0, vertices, quantum);
            if (shrunk != null)
            {
                if (shrunk.Length != vertices.Length)
                    throw new InvalidDataException("Shrunk collision vertices must match the vertex count.");
                WriteVertices(root, 0x78, shrunk, quantum);
                if (!bvh && shrunk.Length != 0)
                    AddOctants(root, shrunk);
            }
            WriteColors(root, 0xF8, materialColors);
            if (vertexColors != null && vertexColors.Count != vertices.Length)
                throw new InvalidDataException("Collision vertex colors must match the vertex count.");
            WriteColors(root, 0xB8, vertexColors);
            if (materials.Count != 0)
            {
                var table = Attach(root, 0xF0, Math.Max(4, materials.Count) * 8);
                for (int i = 0; i < materials.Count; i++)
                {
                    if (materials[i].Name != "Material" || Unsigned(materials[i].Value) != i)
                        throw materials[i].Error("Expected an indexed collision material.");
                    Put(table.Data, i * 8, ReadMaterial(materials[i].Group));
                }
            }
            if (polygonRows.Count == 0)
                return;

            var polygons = Attach(root, 0x88, polygonRows.Count * 16);
            var polygonMaterials = Attach(root, 0x118, polygonRows.Count);
            var bounds = new Extents[polygonRows.Count];
            var worldVertices = vertices.Select(vertex => origin + quantum * new Vector3((short)QuantizedVertex(vertex.X, quantum.X),
                (short)QuantizedVertex(vertex.Y, quantum.Y), (short)QuantizedVertex(vertex.Z, quantum.Z))).ToArray();
            var fallback = new Extents(Vector(data.AsSpan(0x30)), Vector(data.AsSpan(0x20)));
            for (int i = 0; i < polygonRows.Count; i++)
            {
                var row = polygonRows[i];
                var material = Unsigned(Property(row.Group, "MaterialIndex").Value);
                if (material >= materials.Count)
                    throw row.Error("The polygon material index lies outside Materials.");
                polygonMaterials.Data[i] = (byte)material;
                bounds[i] = ReadPolygon(polygons.Data, i * 16, row, worldVertices, fallback, polygonRows.Count);
            }
            if (fields.Find(field => field.Name == "ComputePolyNeighbors") is { } compute &&
                bool.TryParse(compute.Value, out bool enabled) && enabled)
                ComputeNeighbors(polygons.Data);
            if (bvh)
                AddBvh(root, 0x130, bounds, 4);
        }

        void AddOctants(Rsc7Builder.Block root, Vector3[] vertices)
        {
            var counts = Attach(root, 0xC0, 8 * 4);
            var pointers = Attach(root, 0xC8, 8 * 8);
            for (int octant = 0; octant < 8; octant++)
            {
                var direction = new Vector3((octant & 1) == 0 ? 1 : -1, (octant & 2) == 0 ? 1 : -1, (octant & 4) == 0 ? 1 : -1);
                var coordinates = vertices.Select((point, index) => (Point: point * direction, Index: index)).ToArray();
                var ranks = coordinates.Select(vertex => vertex.Point.Y).Distinct().OrderDescending().ToArray();
                var at = ranks.Select((value, rank) => (value, rank)).ToDictionary(row => row.value, row => row.rank + 1);
                float[] highest = new float[ranks.Length + 1];
                Array.Fill(highest, float.NegativeInfinity);
                var selected = new List<int>();
                // Keep vertices that cannot be dominated along all three axes of this octant.
                foreach (var item in coordinates.OrderByDescending(row => row.Point.X).ThenByDescending(row => row.Point.Y)
                             .ThenByDescending(row => row.Point.Z))
                {
                    int rank = at[item.Point.Y];
                    float limit = float.NegativeInfinity;
                    for (int query = rank; query > 0; query -= query & -query)
                        limit = Math.Max(limit, highest[query]);
                    if (limit >= item.Point.Z)
                        continue;
                    selected.Add(item.Index);
                    for (int update = rank; update < highest.Length; update += update & -update)
                        highest[update] = Math.Max(highest[update], item.Point.Z);
                }
                selected.Sort();
                Put(counts.Data, octant * 4, (uint)selected.Count);
                var indices = Attach(pointers, octant * 8, selected.Count * 4);
                for (int i = 0; i < selected.Count; i++)
                    Put(indices.Data, i * 4, (uint)selected[i]);
            }
        }

        static void ComputeNeighbors(byte[] polygons)
        {
            var edges = new Dictionary<(int, int), (int Polygon, int Side)>();
            for (int at = 0; at < polygons.Length; at += 16)
            {
                if ((polygons[at] & 7) != 0)
                    continue;
                for (int side = 0; side < 3; side++)
                {
                    int a = U16(polygons.AsSpan(at + 4 + side * 2)) & 0x7FFF;
                    int b = U16(polygons.AsSpan(at + 4 + (side + 1) % 3 * 2)) & 0x7FFF;
                    Put(polygons, at + 10 + side * 2, ushort.MaxValue);
                    if (a == b)
                        continue;
                    var edge = a < b ? (a, b) : (b, a);
                    if (edges.Remove(edge, out var other))
                    {
                        Put(polygons, at + 10 + side * 2, (ushort)other.Polygon);
                        Put(polygons, other.Polygon * 16 + 10 + other.Side * 2, (ushort)(at / 16));
                    }
                    else
                        edges.Add(edge, (at / 16, side));
                }
            }
        }

        static Extents ReadPolygon(byte[] output, int at, FormatNode node, Vector3[] vertices, Extents fallback, int polygonCount)
        {
            var fields = node.Group;
            switch (node.Name)
            {
                case "Tri":
                    var face = Property(fields, "Vertices").Arguments;
                    if (face.Length != 3)
                        throw node.Error("A triangle needs three vertex indices.");
                    ushort a = Index(face[0], vertices.Length, signedFlag: true);
                    ushort b = Index(face[1], vertices.Length, signedFlag: true);
                    ushort c = Index(face[2], vertices.Length, signedFlag: true);
                    var av = vertices[a & 0x7FFF];
                    var bv = vertices[b & 0x7FFF];
                    var cv = vertices[c & 0x7FFF];
                    float area = Vector3.Cross(bv - av, cv - av).Length() * 0.5f;
                    Put(output, at, BitConverter.SingleToUInt32Bits(area) & ~7u);
                    Put(output, at + 4, a);
                    Put(output, at + 6, b);
                    Put(output, at + 8, c);
                    var siblings = Property(fields, "Siblings").Arguments;
                    if (siblings.Length != 3)
                        throw node.Error("A triangle needs three sibling indices.");
                    for (int i = 0; i < 3; i++)
                        Put(output, at + 10 + i * 2, siblings[i] == "-1" ? ushort.MaxValue : Index(siblings[i], polygonCount));
                    return new Extents(Vector3.Min(Vector3.Min(av, bv), cv), Vector3.Max(Vector3.Max(av, bv), cv));
                case "Box":
                    output[at] = 3;
                    var corners = Property(fields, "Vertices").Arguments;
                    if (corners.Length != 4)
                        throw node.Error("A polygon box needs four vertex indices.");
                    for (int i = 0; i < 4; i++)
                        Put(output, at + 4 + i * 2, Index(corners[i], vertices.Length));
                    Put(output, at + 12, uint.MaxValue);
                    return fallback;
                case "Sphere" or "Capsule" or "Cylinder":
                    bool sphere = node.Name == "Sphere";
                    output[at] = sphere ? (byte)1 : node.Name == "Capsule" ? (byte)2 : (byte)4;
                    ushort top = Index(Property(fields, sphere ? "Center" : "CenterTop").Value, vertices.Length);
                    ushort bottom = sphere ? top : Index(Property(fields, "CenterBottom").Value, vertices.Length);
                    float radius = Nonnegative(Property(fields, "Radius").Value);
                    Put(output, at + 2, top);
                    Put(output, at + 4, radius);
                    if (!sphere)
                        Put(output, at + 8, bottom);
                    return new Extents(Vector3.Min(vertices[top], vertices[bottom]) - new Vector3(radius),
                        Vector3.Max(vertices[top], vertices[bottom]) + new Vector3(radius));
                default:
                    throw node.Error($"Unsupported collision polygon '{node.Name}'.");
            }
        }

        void AddBvh(Rsc7Builder.Block root, int pointer, Extents[] primitives, int leafSize)
        {
            if (primitives.Length > short.MaxValue)
                throw new InvalidDataException("A collision BVH cannot address this many primitives.");
            var global = primitives.Aggregate(Extents.Union);
            var center = global.Min * 0.5f + global.Max * 0.5f;
            var scale = Vector3.Max((global.Max - global.Min) / 65532f, new Vector3(1e-10f));
            var rootBox = Attach(root, pointer, 0x80);
            var nodes = new List<(Extents Bounds, short Item, byte Count)>();
            var trees = new List<(Extents Bounds, short First, short End)>();
            int perTree = 32 * leafSize;
            for (int first = 0; first < primitives.Length; first += perTree)
            {
                int start = nodes.Count;
                var tree = BuildNode(first, Math.Min(perTree, primitives.Length - first));
                if (nodes.Count > short.MaxValue)
                    throw new InvalidDataException("The collision BVH has too many nodes.");
                trees.Add((tree, (short)start, (short)nodes.Count));
            }

            var nodeTable = Attach(rootBox, 0, nodes.Count * 16);
            var treeTable = Attach(rootBox, 0x70, trees.Count * 16);
            Put(rootBox.Data, 8, (uint)nodes.Count);
            Put(rootBox.Data, 12, (uint)nodes.Count);
            PutCount(rootBox.Data, 0x78, trees.Count);
            Put(rootBox.Data, 0x20, global.Min);
            Put(rootBox.Data, 0x30, global.Max);
            Put(rootBox.Data, 0x40, center);
            Put(rootBox.Data, 0x50, Vector3.One / scale);
            Put(rootBox.Data, 0x60, scale);
            for (int i = 0x2C; i <= 0x6C; i += 16)
                Put(rootBox.Data, i, 0xFFC00000u);

            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                WriteExtents(nodeTable.Data, i * 16, node.Bounds);
                Put(nodeTable.Data, i * 16 + 12, (ushort)node.Item);
                nodeTable.Data[i * 16 + 14] = node.Count;
            }
            for (int i = 0; i < trees.Count; i++)
            {
                var tree = trees[i];
                WriteExtents(treeTable.Data, i * 16, tree.Bounds);
                Put(treeTable.Data, i * 16 + 12, (ushort)tree.First);
                Put(treeTable.Data, i * 16 + 14, (ushort)tree.End);
            }

            Extents BuildNode(int start, int count)
            {
                int node = nodes.Count;
                var box = primitives[start];
                nodes.Add(default);
                if (count <= leafSize)
                {
                    for (int i = start + 1; i < start + count; i++)
                        box = Extents.Union(box, primitives[i]);
                    nodes[node] = (box, (short)start, (byte)count);
                    return box;
                }
                int left = count / 2;
                box = Extents.Union(BuildNode(start, left), BuildNode(start + left, count - left));
                nodes[node] = (box, (short)(nodes.Count - node), 0);
                return box;
            }

            void WriteExtents(byte[] bytes, int at, Extents box)
            {
                var min = (box.Min - center) / scale;
                var max = (box.Max - center) / scale;
                Put(bytes, at, Quantized(MathF.Floor(min.X)));
                Put(bytes, at + 2, Quantized(MathF.Floor(min.Y)));
                Put(bytes, at + 4, Quantized(MathF.Floor(min.Z)));
                Put(bytes, at + 6, Quantized(MathF.Ceiling(max.X)));
                Put(bytes, at + 8, Quantized(MathF.Ceiling(max.Y)));
                Put(bytes, at + 10, Quantized(MathF.Ceiling(max.Z)));
            }
        }

        void WriteVertices(Rsc7Builder.Block parent, int pointer, Vector3[] vertices, Vector3 scale)
        {
            if (vertices.Length == 0)
                return;
            var table = Attach(parent, pointer, vertices.Length * 6).Data;
            for (int i = 0; i < vertices.Length; i++)
            {
                Put(table, i * 6, QuantizedVertex(vertices[i].X, scale.X));
                Put(table, i * 6 + 2, QuantizedVertex(vertices[i].Y, scale.Y));
                Put(table, i * 6 + 4, QuantizedVertex(vertices[i].Z, scale.Z));
            }
        }

        void WriteColors(Rsc7Builder.Block parent, int pointer, List<FormatNode>? rows)
        {
            if (rows is not { Count: > 0 })
                return;
            var table = Attach(parent, pointer, rows.Count * 4).Data;
            for (int i = 0; i < rows.Count; i++)
            {
                string[] color = rows[i].Words;
                if (color.Length != 4)
                    throw rows[i].Error("A collision color needs four byte components.");
                for (int j = 0; j < 4; j++)
                    table[i * 4 + j] = (byte)Unsigned(color[j], byte.MaxValue);
            }
        }

        Rsc7Builder.Block Attach(Rsc7Builder.Block parent, int at, int size)
        {
            var block = resource.Add(new byte[size]);
            resource.Pointer(parent, at, block);
            return block;
        }

        byte[] Build(Rsc7Builder.Block root)
        {
            var pages = Attach(root, 8, 0x18);
            for (int attempt = 0; attempt < 8; attempt++)
            {
                var layout = resource.Arrange();
                if (layout.SystemPages > byte.MaxValue)
                    throw new InvalidDataException("The collision resource requires too many pages.");
                int length = 0x10 + layout.SystemPages * 8;
                if (pages.Data.Length == length)
                {
                    pages.Data[8] = (byte)layout.SystemPages;
                    return resource.Build(Version, layout);
                }
                pages.Data = new byte[length];
            }
            throw new InvalidDataException("The collision resource cannot be packed into pages.");
        }
    }

    /// <summary>
    /// CalculateGeometryQuantum (0x1916128): the larger distance from the geometry center to either AABB corner, per axis,
    /// divided by 32766. An axis without extent keeps a tiny step so that its zero coordinates still quantize.
    /// </summary>
    static Vector3 Quantum(Vector3 min, Vector3 max, Vector3 center)
    {
        var extent = Vector3.Max(Vector3.Abs(min - center), Vector3.Abs(max - center));
        var quantum = new Vector3((float)(extent.X / 32766.0), (float)(extent.Y / 32766.0), (float)(extent.Z / 32766.0));
        return Vector3.Max(quantum, new Vector3(1e-10f));
    }

    // phBoundGeometryImportWorker.ImportVertex (0x1917E68): Round (to even) of the extended quotient, clamped by CheckRange.
    static ushort QuantizedVertex(float value, float quantum) => Quantized((float)Math.Round(value / (double)quantum));

    readonly record struct Extents(Vector3 Min, Vector3 Max)
    {
        public static Extents Union(Extents a, Extents b) => new(Vector3.Min(a.Min, b.Min), Vector3.Max(a.Max, b.Max));

        public static Extents Transform(Vector3 min, Vector3 max, Matrix4x4 matrix)
        {
            var low = new Vector3(float.MaxValue);
            var high = new Vector3(float.MinValue);
            for (int corner = 0; corner < 8; corner++)
            {
                var point = Vector3.Transform(new Vector3((corner & 1) == 0 ? min.X : max.X,
                    (corner & 2) == 0 ? min.Y : max.Y, (corner & 4) == 0 ? min.Z : max.Z), matrix);
                low = Vector3.Min(low, point);
                high = Vector3.Max(high, point);
            }
            return new Extents(low, high);
        }
    }

    static ulong ReadMaterial(List<FormatNode> fields) =>
        Unsigned(Property(fields, "MaterialIndex").Value, 255) |
        (ulong)Unsigned(Property(fields, "ProcId").Value, 255) << 8 |
        (ulong)Unsigned(Property(fields, "RoomId").Value, 31) << 16 |
        (ulong)Unsigned(Property(fields, "PedDensity").Value, 7) << 21 |
        (ulong)ReadFlags(Property(fields, "PolyFlags"), MaterialFlags) << 24 |
        (ulong)Unsigned(Property(fields, "MaterialColorIndex").Value, 255) << 40;

    static uint ReadFlags(FormatNode node, string[] names)
    {
        uint value = 0;
        foreach (string name in node.Arguments)
        {
            if (name == "FORMATS_EMPTY_FLAGS")
                continue;
            int bit = Array.FindIndex(names, item => item.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (bit < 0 || bit >= names.Length)
                throw node.Error($"Unknown collision flag '{name}'.");
            value |= 1u << bit;
        }
        return value;
    }

    static ushort Index(string text, int count, bool signedFlag = false)
    {
        ushort index = (ushort)Unsigned(text, ushort.MaxValue);
        if ((signedFlag ? index & 0x7FFF : index) >= count)
            throw new InvalidDataException($"Collision index {text} is outside its table.");
        return index;
    }

    static ushort Quantized(float value) => (ushort)(short)Math.Clamp(value, short.MinValue, short.MaxValue);

    static uint Unsigned(string text, uint limit = uint.MaxValue)
    {
        bool hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || text.StartsWith('$');
        var digits = hex ? text.AsSpan(text[0] == '$' ? 1 : 2) : text.AsSpan();
        return uint.TryParse(digits, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture, out uint value) &&
            value <= limit ? value : throw new InvalidDataException($"Expected a collision integer from 0 through {limit}, found '{text}'.");
    }

    static float Numeric(string text) => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) &&
        float.IsFinite(value) ? value : throw new InvalidDataException($"Expected a finite collision number, found '{text}'.");

    static float Nonnegative(string text) => Numeric(text) is float value && value >= 0 ? value :
        throw new InvalidDataException($"Collision dimensions must be nonnegative, found '{text}'.");

    static Vector3 ReadVector(string[] words) => words.Length is 3 or 4 ? new(Numeric(words[0]), Numeric(words[1]), Numeric(words[2])) :
        throw new InvalidDataException("Expected three coordinates in a collision vector.");

    static void Put(byte[] bytes, int at, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), value);
    static void Put(byte[] bytes, int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at), value);
    static void Put(byte[] bytes, int at, ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(at), value);
    static void Put(byte[] bytes, int at, float value) => BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(at), value);

    static void Put(byte[] bytes, int at, Vector3 value)
    {
        Put(bytes, at, value.X);
        Put(bytes, at + 4, value.Y);
        Put(bytes, at + 8, value.Z);
    }

    static void PutCount(byte[] bytes, int at, int count)
    {
        Put(bytes, at, (ushort)count);
        Put(bytes, at + 2, (ushort)count);
    }

    static FormatNode Property(List<FormatNode> fields, string name) =>
        fields.SingleOrDefault(field => field.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ??
        throw new InvalidDataException($"The collision descriptor is missing {name}.");

    internal sealed record FormatNode(string Text, int Line)
    {
        public string[] Words { get; } = Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        public string Name => Words[0];
        public string[] Arguments => Words[1..];
        public string Value => Words.Length == 2 ? Words[1] : throw Error($"{Name} requires one value.");
        public List<FormatNode>? Children { get; set; }
        public List<FormatNode> Group => Children ?? throw Error($"{Name} requires a block.");
        public bool IsNull => Children == null && Words is [_, "null"];

        // OpenIV's writer omits the braces of a node without children, so an empty table can be a bare "Name 0".
        public List<FormatNode> Table(int limit)
        {
            uint count = Unsigned(Value, (uint)limit);
            if (Children == null && count == 0)
                return [];
            return count == Group.Count ? Group : throw Error($"{Name} has an incorrect row count.");
        }

        public List<FormatNode>? OptionalTable(int limit) => IsNull ? null : Table(limit);

        public InvalidDataException Error(string message) => new($"Line {Line}. {message}");
    }

    // OpenIV writes and requires Version 43 31. Earlier OpenSix builds wrote Version 43 32.
    static List<FormatNode> ReadDocument(string path) => ReadDocument(File.ReadLines(path));

    static List<FormatNode> ReadDocument(IEnumerable<string> lines) => ReadDocument(lines,
        words => words is ["Version", "43", "31" or "32"], "Expected a Version 43 31 openFormats collision descriptor.");

    /// <summary>Reads the brace tree of an openFormats collision descriptor whose version line passes <paramref name="acceptVersion"/>.</summary>
    internal static List<FormatNode> ReadDocument(string path, Func<string[], bool> acceptVersion, string versionError) =>
        ReadDocument(File.ReadLines(path), acceptVersion, versionError);

    static List<FormatNode> ReadDocument(IEnumerable<string> lines, Func<string[], bool> acceptVersion, string versionError)
    {
        var root = new FormatNode(Header, 1);
        var frames = new Stack<FormatNode>();
        FormatNode? current = null;
        bool header = false;
        int number = 0;
        foreach (string original in lines)
        {
            number++;
            string line = original.Trim();
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal))
                continue;
            if (!header)
            {
                if (!acceptVersion(line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
                    throw new InvalidDataException(versionError);
                current = root;
                header = true;
                continue;
            }

            int start = 0;
            for (int i = 0; i <= line.Length; i++)
            {
                if (i < line.Length && line[i] is not ('{' or '}'))
                    continue;
                string field = line[start..i].Trim();
                if (field.Length != 0)
                {
                    if (!frames.TryPeek(out var parent))
                        throw new InvalidDataException($"Unexpected text outside the collision descriptor block at line {number}.");
                    current = new FormatNode(field, number);
                    parent.Children!.Add(current);
                }
                if (i < line.Length && line[i] == '{')
                {
                    if (current == null || current.Children != null || frames.Count >= 132)
                        throw new InvalidDataException($"Unexpected collision descriptor block at line {number}.");
                    current.Children = [];
                    frames.Push(current);
                    current = null;
                }
                else if (i < line.Length && line[i] == '}')
                {
                    if (!frames.TryPop(out _))
                        throw new InvalidDataException($"Unexpected closing brace at line {number}.");
                    current = null;
                }
                start = i + 1;
            }
        }
        return frames.Count == 0 && root.Children != null ? root.Children :
            throw new InvalidDataException("The collision descriptor has an incomplete block.");
    }
}
