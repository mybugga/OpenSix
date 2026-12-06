using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.MaxPayne3;

/// <summary>
/// Max Payne 3 PC WBN and WBD export to the <c>Version 40 20</c> OBN and OBD text that OpenIV 4.1's
/// <c>Formats.MP3Collisions.Export</c> workers write. OpenIV has no matching import.
/// </summary>
/// <remarks>
/// OpenIV fills each bound through its RTTI exporter: the Physics4 fields carrying a <c>FormatsProperty</c> attribute,
/// sorted by field offset, followed by the shape worker's own additions. Numbers use <c>CRage.FloatValue</c>, and the
/// writer emits ASCII text with no byte order mark because the workers declare no <c>FormatFileOptions</c>.
/// </remarks>
public static class MaxPayneCollisionOpenFormats
{
    const string VersionLine = "Version 40 20";
    const uint RootPointer = 0x50000000;
    const int MaxDepth = 64;
    const byte Sphere = 0, Capsule = 1, Box = 3, Geometry = 4, CurvedGeometry = 5, Bvh = 8, Composite = 10;

    public static string? DescriptorExtension(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".wbn" => ".obn",
        ".wbd" => ".obd",
        _ => null,
    };

    /// <summary>Writes a standalone bound as OBN, or a physics store as OBD with one OBN per member in a sidecar folder.</summary>
    public static void Export(string descriptorPath, byte[] resource, Func<uint, string?>? resolveName = null)
    {
        bool dictionary = Path.GetExtension(descriptorPath).ToLowerInvariant() switch
        {
            ".obn" => false,
            ".obd" => true,
            _ => throw new ArgumentException("The Max Payne 3 collision descriptor must end in .obn or .obd.", nameof(descriptorPath)),
        };
        if (resource.Length < 12 || Word(resource, 0) != Rsc5Resource.Magic || Word(resource, 4) != MaxPayneCollisionFile.ResourceType)
            throw new InvalidDataException("Max Payne 3 OBN and OBD export requires an RSC5 type 40 collision resource.");
        var (system, graphics) = Rsc5Resource.ReadSegments(resource);
        var reader = new Exporter(system, graphics);
        string path = Path.GetFullPath(descriptorPath);
        if (!dictionary)
        {
            WriteText(path, reader.BoundDocument(RootPointer));
            return;
        }

        // CMP3CollisionDictionaryExportWorker lists "<bundle>\<member>.obn" and writes each member beside it.
        string name = Path.GetFileNameWithoutExtension(path);
        var index = new Node(VersionLine);
        var members = new List<(string File, string Text)>();
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (hash, pointer) in reader.DictionaryEntries())
        {
            string file = MemberName(hash, resolveName) + ".obn";
            if (!files.Add(file))
                throw new InvalidDataException($"The Max Payne 3 collision dictionary repeats the member {file}.");
            members.Add((file, reader.BoundDocument(pointer)));
            index.Add($"{name}\\{file}");
        }

        string sidecars = Path.Combine(Path.GetDirectoryName(path)!, name);
        if ((Directory.CreateDirectory(sidecars).Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("A collision bundle cannot be exported into a linked sidecar folder.");
        foreach (var (file, text) in members)
            WriteText(Path.Combine(sidecars, file), text);
        WriteText(path, index.Render());
    }

    static string MemberName(uint hash, Func<uint, string?>? resolveName)
    {
        string? name = resolveName?.Invoke(hash);
        if (name is { Length: > 0 } && !name.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
            name.All(character => character is > ' ' and <= '~' && Path.GetInvalidFileNameChars().AsSpan().IndexOf(character) < 0 &&
                character is not ('{' or '}')) && !name.EndsWith('.') && GtaHash.JoaatUtf16(name) == hash)
            return name;
        return string.Create(CultureInfo.InvariantCulture, $"0x{hash:X8}");
    }

    static void WriteText(string destination, string contents)
    {
        string pending = Path.Combine(Path.GetDirectoryName(destination)!, $".opensix-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(pending, Encoding.ASCII.GetBytes(contents));
            File.Move(pending, destination, overwrite: true);
        }
        finally
        {
            File.Delete(pending);
        }
    }

    sealed class Exporter(ReadOnlyMemory<byte> system, ReadOnlyMemory<byte> graphics)
    {
        readonly HashSet<uint> active = [];

        public IEnumerable<(uint Hash, uint Pointer)> DictionaryEntries()
        {
            // pgDictionary32: parallel hash and bound arrays with u16 count and capacity.
            var root = ReadRows(RootPointer, 1, 0x20).ToArray();
            int count = Half(root, 0x1C);
            if (Half(root, 0x14) != count || Half(root, 0x16) < count || Half(root, 0x1E) < count)
                throw new InvalidDataException("The Max Payne 3 WBD has inconsistent hash and bound counts.");
            var hashes = ReadRows(Word(root, 0x10), count, 4).ToArray();
            var bounds = ReadRows(Word(root, 0x18), count, 4).ToArray();
            for (int i = 0; i < count; i++)
            {
                uint pointer = Word(bounds, i * 4);
                if (Assigned(pointer))
                    yield return (Word(hashes, i * 4), pointer);
            }
        }

        public string BoundDocument(uint pointer)
        {
            var root = new Node(VersionLine);
            WriteBound(root, pointer);
            return root.Render();
        }

        void WriteBound(Node output, uint pointer)
        {
            if (active.Count >= MaxDepth || !active.Add(pointer))
                throw new InvalidDataException("The Max Payne 3 collision hierarchy is cyclic or too deep.");
            // Physics4 phBound, offsets without the Delphi VMT that OpenIV's class layout adds.
            var bound = ReadRows(pointer, 1, 0x74);
            byte type = bound[8];
            output.Add("Type " + type switch
            {
                Sphere => "BoundSphere",
                Capsule => "BoundCapsule",
                Box => "BoundBox",
                Geometry => "BoundGeometry",
                CurvedGeometry => "BoundCurvedGeometry",
                Bvh => "BoundBVH",
                Composite => "BoundComposite",
                _ => throw new NotSupportedException($"Max Payne 3 OBN export does not support bound type {type}."),
            });
            output.Add("Radius " + Number(bound, 0x0C));
            output.Add("AABBMax " + Vector(bound, 0x10));
            output.Add("AABBMin " + Vector(bound, 0x20));
            // phBoundExportWorker.Export deletes these when m_bPresentFlags lacks bit 0 or bit 1.
            if ((bound[9] & 1) != 0)
                output.Add("Centroid " + Vector(bound, 0x30));
            if ((bound[9] & 2) != 0)
                output.Add("CenterOfGravity " + Vector(bound, 0x40));
            output.Add("Margin " + Vector(bound, 0x60));

            switch (type)
            {
                case Capsule:
                    // The attributed fields are exported, then phBoundCapsuleExportWorker appends the same two values again.
                    var capsule = ReadRows(pointer, 1, 0x78);
                    for (int pass = 0; pass < 2; pass++)
                    {
                        output.Add("CapsuleRadius " + Number(capsule, 0x70));
                        output.Add("CapsuleHeight " + Number(capsule, 0x74));
                    }
                    break;
                case Geometry or CurvedGeometry or Bvh:
                    WriteGeometry(output, pointer, type);
                    break;
                case Composite:
                    WriteComposite(output, pointer);
                    break;
            }
            active.Remove(pointer);
        }

        void WriteComposite(Node output, uint pointer)
        {
            var header = ReadRows(pointer, 1, 0x8C);
            int count = Half(header, 0x88);
            if (count > Half(header, 0x8A))
                throw new InvalidDataException("The Max Payne 3 collision composite is missing child transforms.");
            var children = ReadRows(Word(header, 0x70), count, 4).ToArray();
            var matrices = ReadRows(Word(header, 0x74), count, 64).ToArray();
            var childNodes = output.Add(Invariant($"Children {count}"));
            for (int i = 0; i < count; i++)
            {
                uint child = Word(children, i * 4);
                if (Assigned(child))
                    WriteBound(childNodes.Add(Invariant($"phBound {i}")), child);
            }
            var transforms = output.Add(Invariant($"ChildTransforms {count}"));
            for (int i = 0; i < count; i++)
            {
                var matrix = transforms.Add(Invariant($"Matrix {i}"));
                for (int row = 0; row < 4; row++)
                    matrix.Add(Vector(matrices, i * 64 + row * 16));
            }
        }

        void WriteGeometry(Node output, uint pointer, byte type)
        {
            var geometry = ReadRows(pointer, 1, 0xBD);
            int vertexCount = Count(geometry, 0xA4);
            int polygonCount = Count(geometry, 0xA8);
            int materialCount = geometry[0xBC];
            uint shrink = Word(geometry, 0x74);
            uint vertices = Word(geometry, 0xA0);
            uint polygons = Word(geometry, 0x7C);
            uint materials = Word(geometry, 0xB0);
            if (type == Geometry)
            {
                if (Assigned(shrink))
                    WriteVertices(output.Add(Invariant($"Shrink {vertexCount}")), shrink, vertexCount);
                else
                    output.Add("Shrink empty");
            }

            var rows = ReadRows(polygons, polygonCount, 16).ToArray();
            var polygonNodes = output.Add(Invariant($"Polygons {polygonCount}"));
            for (int i = 0; i < polygonCount; i++)
            {
                // ExportPolygon reads every row as a phPolyPoly, whatever its primitive type.
                int at = i * 16;
                var polygon = polygonNodes.Add(Invariant($"Poly {i}"));
                polygon.Add(Invariant($"Vertices {Half(rows, at + 4) & 0x7FFF} {Half(rows, at + 6) & 0x7FFF} {Half(rows, at + 8) & 0x7FFF}"));
                polygon.Add(Invariant($"Siblings {SignedHalf(rows, at + 10)} {SignedHalf(rows, at + 12)} {SignedHalf(rows, at + 14)}"));
            }
            output.Add("Quantum " + Vector(geometry, 0x80));
            output.Add("GeometryCenter " + Vector(geometry, 0x90));
            WriteVertices(output.Add(Invariant($"Vertices {vertexCount}")), vertices, vertexCount);

            // ExportMaterial keeps only phMaterial.PhysMaterial, the low byte, and pads two zeros.
            var materialRows = ReadRows(materials, materialCount, 8).ToArray();
            var materialNodes = output.Add(Invariant($"Materials {materialCount}"));
            for (int i = 0; i < materialCount; i++)
                materialNodes.Add(Invariant($"{materialRows[i * 8]} 0 0"));
        }

        void WriteVertices(Node output, uint pointer, int count)
        {
            var rows = ReadRows(pointer, count, 6).ToArray();
            for (int i = 0; i < count; i++)
                output.Add(Invariant($"{SignedHalf(rows, i * 6)} {SignedHalf(rows, i * 6 + 2)} {SignedHalf(rows, i * 6 + 4)}"));
        }

        ReadOnlySpan<byte> ReadRows(uint pointer, int count, int stride)
        {
            if (count == 0)
                return [];
            var segment = (pointer >> 28) switch
            {
                5 => system.Span,
                6 => graphics.Span,
                _ => throw new InvalidDataException("A Max Payne 3 collision pointer is outside the resource segments."),
            };
            int offset = (int)(pointer & 0x0FFFFFFF);
            if (offset > segment.Length || count > (segment.Length - offset) / stride)
                throw new InvalidDataException("A Max Payne 3 collision table is truncated.");
            return segment.Slice(offset, count * stride);
        }

        static int Count(ReadOnlySpan<byte> data, int offset) => Word(data, offset) <= int.MaxValue ? (int)Word(data, offset) :
            throw new InvalidDataException("The Max Payne 3 collision table count is too large.");
    }

    /// <summary>One openFormats node. A block is written only when the node has children, as CFormatsCustomNode.ExportTo does.</summary>
    sealed class Node(string text)
    {
        readonly List<Node> children = [];

        public Node Add(string line)
        {
            var node = new Node(line);
            children.Add(node);
            return node;
        }

        public string Render()
        {
            var output = new StringBuilder();
            Write(output, 0);
            return output.ToString();
        }

        void Write(StringBuilder output, int depth)
        {
            output.Append('\t', depth).Append(text).Append("\r\n");
            if (children.Count == 0)
                return;
            output.Append('\t', depth).Append("{\r\n");
            foreach (var child in children)
                child.Write(output, depth + 1);
            output.Append('\t', depth).Append("}\r\n");
        }
    }

    static bool Assigned(uint pointer) => pointer is not (0 or uint.MaxValue);
    static string Number(ReadOnlySpan<byte> data, int offset) => VehicleRecordingOpenFormats.FormatFloat(Float(data, offset));
    static string Vector(ReadOnlySpan<byte> data, int offset) =>
        $"{Number(data, offset)} {Number(data, offset + 4)} {Number(data, offset + 8)}";
    static string Invariant(FormattableString value) => FormattableString.Invariant(value);
    static uint Word(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    static ushort Half(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
    static short SignedHalf(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadInt16LittleEndian(data[offset..]);
    static float Float(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadSingleLittleEndian(data[offset..]);
}
