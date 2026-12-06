using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>OpenFormats collision conversions for GTA V Legacy v43 and export of older collision dictionaries.</summary>
public static partial class CollisionOpenFormats
{
    const int Version = 43;
    // The phBound and dictionary workers carry FormatVersion 31 (attributes at 0x1908833 and 0x1908714), and
    // CFormatsFile.CheckVersion (0x936E74) requires both numbers to match.
    const string Header = "Version 43 31";
    const ulong ResourceRoot = 0x50000000;
    static readonly UTF8Encoding TextEncoding = new(encoderShouldEmitUTF8Identifier: true);

    static readonly string[] ChildFlags =
    [
        "UNKNOWN", "MAP_WEAPON", "MAP_DYNAMIC", "MAP_ANIMAL", "MAP_COVER", "MAP_VEHICLE", "VEHICLE_NOT_BVH", "VEHICLE_BVH",
        "VEHICLE_BOX", "PED", "RAGDOLL", "ANIMAL", "ANIMAL_RAGDOLL", "OBJECT", "OBJECT_ENV_CLOTH", "PLANT",
        "PROJECTILE", "EXPLOSION", "PICKUP", "FOLIAGE", "FORKLIFT_FORKS", "TEST_WEAPON", "TEST_CAMERA", "TEST_AI",
        "TEST_SCRIPT", "TEST_VEHICLE_WHEEL", "GLASS", "MAP_RIVER", "SMOKE", "UNSMASHED", "MAP_STAIRS", "MAP_DEEP_SURFACE",
    ];

    static readonly string[] MaterialFlags =
    [
        "FLAG_STAIRS", "FLAG_NOT_CLIMBABLE", "FLAG_SEE_THROUGH", "FLAG_SHOOT_THROUGH", "FLAG_NOT_COVER", "FLAG_WALKABLE_PATH",
        "FLAG_NO_CAM_COLLISION", "FLAG_SHOOT_THROUGH_FX", "FLAG_NO_DECAL", "FLAG_NO_NAVMESH", "FLAG_NO_RAGDOLL",
        "FLAG_VEHICLE_WHEEL", "FLAG_NO_PTFX", "FLAG_TOO_STEEP_FOR_PLAYER", "FLAG_NO_NETWORK_SPAWN", "FLAG_NO_CAM_COLLISION_ALLOW_CLIPPING",
    ];

    public static string? DescriptorExtension(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".ybn" => ".obn",
        ".ybd" => ".obd",
        _ => null,
    };

    public static void Export(byte[] bytes, string sourcePath, string destinationPath)
    {
        string? extension = DescriptorExtension(sourcePath);
        if (extension == null || !extension.Equals(Path.GetExtension(destinationPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose the matching .obn or .obd extension for the collision resource.");
        var resource = Rsc7Resource.Load(bytes);
        if (resource.Version != Version && (resource.Version is not (40 or 42) || extension != ".obd"))
            throw new InvalidDataException($"Unsupported collision resource version {resource.Version}.");
        var exporter = new Exporter(resource);
        destinationPath = Path.GetFullPath(destinationPath);
        if (extension == ".obn")
        {
            WriteText(destinationPath, exporter.BoundDocument(ResourceRoot));
            return;
        }

        string name = Path.GetFileNameWithoutExtension(destinationPath);
        var sidecars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var index = new FormatText();
        foreach (var (hash, address) in CollisionBound.ReadDictionaryEntries(resource))
        {
            string file = $"0x{hash:X8}.obn";
            if (!sidecars.TryAdd(file, exporter.BoundDocument(address)))
                throw new InvalidDataException($"The collision dictionary repeats the hash in {file}.");
            index.Line($"{name}\\{file}");
        }
        string sidecarsPath = Path.Combine(Path.GetDirectoryName(destinationPath)!, name);
        if ((Directory.CreateDirectory(sidecarsPath).Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("A collision bundle cannot be exported into a linked sidecar folder.");
        foreach (var (file, text) in sidecars)
            WriteText(Path.Combine(sidecarsPath, file), text);
        WriteText(destinationPath, index.Complete());
    }

    /// <summary>
    /// The .bound sidecar of a drawable's embedded bound. gtaDrawableExportWorker.ExportBound (0x1921364) exports it as a
    /// version 43 resource object, so it is the same document as an OBN.
    /// </summary>
    internal static string DescribeEmbeddedBound(Rsc7Resource resource, ulong pointer) => new Exporter(resource).BoundDocument(pointer);

    static void WriteText(string destination, string contents)
    {
        string pending = Path.Combine(Path.GetDirectoryName(destination)!, $".opensix-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = File.Open(pending, FileMode.CreateNew, FileAccess.Write))
            using (var output = new StreamWriter(stream, TextEncoding))
                output.Write(contents);
            File.Move(pending, destination, overwrite: true);
        }
        finally
        {
            File.Delete(pending);
        }
    }

    sealed class Exporter(Rsc7Resource resource)
    {
        readonly HashSet<ulong> active = [];
        readonly bool legacyDictionary = resource.Version == 40;
        readonly CollisionBound.GeometryLayout geometry = CollisionBound.GetGeometryLayout(resource.Version);

        public string BoundDocument(ulong pointer)
        {
            var text = new FormatText();
            WriteBound(text, pointer);
            return text.Complete();
        }

        void WriteBound(FormatText text, ulong pointer)
        {
            if (active.Count >= 128 || !active.Add(pointer))
                throw new InvalidDataException("The collision bound hierarchy is cyclic or too deep.");
            var root = resource.Resolve(pointer, legacyDictionary ? 0x80 : 0x70);
            var type = (CollisionBoundType)root[0x10];
            if (type == CollisionBoundType.Unknown || !Enum.IsDefined(type))
                throw new InvalidDataException($"Unsupported collision bound type {root[0x10]}.");
            if (legacyDictionary && type is not (CollisionBoundType.Geometry or CollisionBoundType.Bvh))
                throw new NotSupportedException($"Version 40 collision export does not support {type} bounds.");
            text.Line(type == CollisionBoundType.Bvh ? "Type BoundBVH" : $"Type Bound{type}");
            text.Line($"Radius {Number(Float(root[0x14..]))}");
            text.Line($"AABBMax {VectorText(Vector(root[0x20..]))}");
            text.Line($"AABBMin {VectorText(Vector(root[0x30..]))}");
            text.Line($"Centroid {VectorText(Vector(root[0x40..]))}");
            text.Line($"CG {VectorText(Vector(root[0x50..]))}");
            text.Line($"Margin {Number(Float(root[(legacyDictionary ? 0x70 : 0x2C)..]))}");

            if (type == CollisionBoundType.Composite)
                WriteComposite(text, resource.Resolve(pointer, 0xB0));
            else if (type is CollisionBoundType.Geometry or CollisionBoundType.Bvh)
                WriteGeometry(text, resource.Resolve(pointer, geometry.Size), type);
            else
            {
                text.Open("Material");
                WriteMaterial(text, U32(root[0x4C..]) | (ulong)U32(root[0x5C..]) << 32);
                text.Close();
            }
            active.Remove(pointer);
        }

        void WriteComposite(FormatText text, ReadOnlySpan<byte> root)
        {
            int count = U16(root[0xA0..]);
            if (U16(root[0xA2..]) > count)
                throw new InvalidDataException("The collision child count exceeds its capacity.");
            var children = Table(Pointer(root[0x70..]), count, 8);
            var transforms = Table(Pointer(root[0x78..]), count, 64);
            ulong flagsPointer = Pointer(root[0x90..]);
            text.Open($"Children {count}");
            for (int i = 0; i < count; i++)
            {
                ulong child = Pointer(children[(i * 8)..]);
                if (child == 0)
                    text.Line("phBound null");
                else
                {
                    text.Open("phBound");
                    WriteBound(text, child);
                    text.Close();
                }
            }
            text.Close();

            text.Open($"ChildTransforms {count}");
            for (int i = 0; i < count; i++)
            {
                text.Open($"Matrix {i}");
                for (int row = 0; row < 4; row++)
                    text.Line(VectorText(Vector(transforms[(i * 64 + row * 16)..])));
                text.Close();
            }
            text.Close();
            if (flagsPointer == 0)
            {
                text.Line("ChildFlags null");
                return;
            }

            var flags = Table(flagsPointer, count, 8);
            text.Open($"ChildFlags {count}");
            for (int i = 0; i < count; i++)
            {
                text.Open("Item");
                text.Line($"Flags1 {Flags(U32(flags[(i * 8)..]), ChildFlags, 32)}");
                text.Line($"Flags2 {Flags(U32(flags[(i * 8 + 4)..]), ChildFlags, 32)}");
                text.Close();
            }
            text.Close();
        }

        void WriteGeometry(FormatText text, ReadOnlySpan<byte> root, CollisionBoundType type)
        {
            int vertexCount = ReadCount(root[geometry.Counts..]);
            int polygonCount = ReadCount(root[(geometry.Counts + 4)..]);
            int materialCount = root[geometry.MaterialCount];
            int materialColorCount = root[geometry.MaterialCount + 1];
            var polygonRows = Table(Pointer(root[geometry.Polygons..]), polygonCount, 16);
            var polygonMaterials = Table(Pointer(root[geometry.PolygonMaterials..]), polygonCount, 1);
            ulong shrunk = Pointer(root[geometry.Shrunk..]);
            ulong vertexColors = Pointer(root[geometry.VertexColors..]);
            ulong materialColors = Pointer(root[geometry.MaterialColors..]);
            if (legacyDictionary)
            {
                if (vertexColors is not (0 or ulong.MaxValue) || materialColors is not (0 or ulong.MaxValue) || materialColorCount != 0)
                    throw new NotSupportedException("Version 40 collision export does not support vertex or material color tables.");
                if (type == CollisionBoundType.Geometry && shrunk is 0 or ulong.MaxValue)
                    throw new InvalidDataException("A version 40 geometry bound is missing its shrunk vertices.");
            }

            var center = root[geometry.Origin..];
            // The fourth component in stock v40 centers is unused and can contain a NaN.
            text.Line($"GeometryCenter {VectorText(Vector(center))} {Number(legacyDictionary ? 0 : Float(center[12..]))}");
            text.Open($"Polygons {polygonCount}");
            for (int i = 0; i < polygonCount; i++)
            {
                var polygon = polygonRows[(i * 16)..];
                byte materialIndex = polygonMaterials[i];
                if (legacyDictionary)
                {
                    if ((polygon[0] & 7) != 0)
                        throw new NotSupportedException("Version 40 collision export only supports triangle polygons.");
                    if (materialIndex >= materialCount)
                        throw new InvalidDataException("A version 40 polygon material index lies outside its palette.");
                }
                WritePolygon(text, polygon, materialIndex);
            }
            text.Close();

            var quantum = Vector(root[geometry.Quantum..]);
            WriteVertices(text, "Vertices", Pointer(root[geometry.Positions..]), vertexCount, quantum);
            WriteColors(text, "VertexColors", vertexColors, vertexCount);
            WriteVertices(text, "Shrunk", shrunk, vertexCount, quantum);
            var materials = Table(Pointer(root[geometry.Materials..]), materialCount, 8);
            text.Open($"Materials {materialCount}");
            for (int i = 0; i < materialCount; i++)
            {
                ulong material = Pointer(materials[(i * 8)..]);
                if (legacyDictionary && material >> 48 != 0)
                    throw new NotSupportedException("A version 40 material contains bits outside the openFormats material fields.");
                text.Open($"Material {i}");
                WriteMaterial(text, material);
                text.Close();
            }
            text.Close();
            WriteColors(text, "MaterialColors", materialColors, materialColorCount);
        }

        void WriteVertices(FormatText text, string label, ulong pointer, int count, Vector3 quantum)
        {
            if (pointer is 0 or ulong.MaxValue)
            {
                text.Line($"{label} null");
                return;
            }
            var vertices = Table(pointer, count, 6);
            text.Open($"{label} {count}");
            for (int i = 0; i < count; i++)
            {
                var xyz = vertices[(i * 6)..];
                text.Line(VectorText(quantum * new Vector3(I16(xyz), I16(xyz[2..]), I16(xyz[4..]))));
            }
            text.Close();
        }

        void WriteColors(FormatText text, string label, ulong pointer, int count)
        {
            if (pointer is 0 or ulong.MaxValue)
            {
                text.Line($"{label} null");
                return;
            }
            var colors = Table(pointer, count, 4);
            text.Open($"{label} {count}");
            for (int i = 0; i < count; i++)
            {
                int at = i * 4;
                text.Line($"{colors[at]} {colors[at + 1]} {colors[at + 2]} {colors[at + 3]}");
            }
            text.Close();
        }

        ReadOnlySpan<byte> Table(ulong pointer, int count, int stride)
        {
            if (count == 0)
                return [];
            var bytes = resource.ResolveToEnd(pointer);
            if (count > bytes.Length / stride)
                throw new InvalidDataException("A collision table extends beyond its resource segment.");
            return bytes[..(count * stride)];
        }
    }

    static void WritePolygon(FormatText text, ReadOnlySpan<byte> polygon, byte material)
    {
        string kind = (polygon[0] & 7) switch
        {
            0 => "Tri",
            1 => "Sphere",
            2 => "Capsule",
            3 => "Box",
            4 => "Cylinder",
            _ => throw new InvalidDataException($"Unsupported collision polygon type {polygon[0] & 7}."),
        };
        text.Open(kind);
        if (kind == "Tri")
        {
            text.Line($"Vertices {U16(polygon[4..])} {U16(polygon[6..])} {U16(polygon[8..])}");
            text.Line($"Siblings {Sibling(polygon[10..])} {Sibling(polygon[12..])} {Sibling(polygon[14..])}");
        }
        else if (kind == "Box")
            text.Line($"Vertices {U16(polygon[4..])} {U16(polygon[6..])} {U16(polygon[8..])} {U16(polygon[10..])}");
        else
        {
            text.Line(kind == "Sphere" ? $"Center {U16(polygon[2..])}" : $"CenterTop {U16(polygon[2..])}");
            if (kind != "Sphere")
                text.Line($"CenterBottom {U16(polygon[8..])}");
            text.Line($"Radius {Number(Float(polygon[4..]))}");
        }
        text.Line($"MaterialIndex {material}");
        text.Close();
    }

    static void WriteMaterial(FormatText text, ulong material)
    {
        text.Line($"MaterialIndex {material & 255}");
        text.Line($"ProcId {(material >> 8) & 255}");
        text.Line($"RoomId {(material >> 16) & 31}");
        text.Line($"PedDensity {(material >> 21) & 7}");
        text.Line($"PolyFlags {Flags((uint)(material >> 24) & 65535, MaterialFlags, 16)}");
        text.Line($"MaterialColorIndex {(material >> 40) & 255}");
    }

    static string Flags(uint flags, string[] names, int width) => flags == 0 ? "FORMATS_EMPTY_FLAGS" :
        string.Join(' ', Enumerable.Range(0, width).Where(bit => (flags & (1u << bit)) != 0)
            .Select(bit => bit < names.Length ? names[bit] : $"FORMATS_UNKNOWN_FLAG_{bit}"));

    static int Sibling(ReadOnlySpan<byte> bytes) => U16(bytes) is ushort.MaxValue ? -1 : U16(bytes);
    static short I16(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadInt16LittleEndian(bytes);
    static ushort U16(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16LittleEndian(bytes);
    static uint U32(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32LittleEndian(bytes);
    static int ReadCount(ReadOnlySpan<byte> bytes) => U32(bytes) is uint count && count <= int.MaxValue ? (int)count :
        throw new InvalidDataException("A collision table contains too many rows.");
    static ulong Pointer(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt64LittleEndian(bytes);
    static float Float(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadSingleLittleEndian(bytes);
    static Vector3 Vector(ReadOnlySpan<byte> bytes) => new(Float(bytes), Float(bytes[4..]), Float(bytes[8..]));
    static string Number(float value) => FormattableString.Invariant($"{value:R}");
    static string VectorText(Vector3 value) => FormattableString.Invariant($"{value.X:R} {value.Y:R} {value.Z:R}");

    sealed class FormatText
    {
        readonly StringBuilder text = new(Header + "\r\n{\r\n");
        int depth = 1;

        public void Line(string value) => text.Append('\t', depth).Append(value).Append("\r\n");

        public void Open(string value)
        {
            Line(value);
            Line("{");
            depth++;
        }

        public void Close()
        {
            depth--;
            Line("}");
        }

        public string Complete()
        {
            Close();
            return text.ToString();
        }
    }
}
