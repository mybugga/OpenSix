using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;
using Document = OpenSix.Core.Formats.GtaIv.WftOpenFormats.Document;

namespace OpenSix.Core.Formats.GtaIv;

/// <summary>OpenFormats collision conversions for PC GTA IV and Episodes from Liberty City.</summary>
public static partial class GtaIvCollisionOpenFormats
{
    const string VersionLine = "Version 32 11";
    const uint RootPointer = 0x50000000;
    internal const int MaxDepth = 128;
    const byte Sphere = 0, Capsule = 1, Box = 3, Geometry = 4, CurvedGeometry = 5, Bvh = 10, Composite = 12;

    public static void Export(string descriptorPath, byte[] resource, Func<uint, string?>? resolveName = null)
    {
        bool dictionary = IsDictionaryDescriptor(descriptorPath);
        if (resource.Length >= 8 && Word(resource, 0) == Rsc5Resource.Magic && Word(resource, 4) != CollisionBound.GtaIvResourceVersion)
            throw new InvalidDataException("GTA IV OBN and OBD export requires an RSC5 type 32 resource.");
        var (system, graphics) = Rsc5Resource.ReadSegments(resource);
        string document = new Exporter(system, graphics).Write(dictionary, resolveName);
        string path = Path.GetFullPath(descriptorPath);
        string pending = Path.Combine(Path.GetDirectoryName(path)!, $".opensix-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)))
                writer.Write(document);
            File.Move(pending, path, overwrite: true);
        }
        finally
        {
            File.Delete(pending);
        }
    }

    static bool IsDictionaryDescriptor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".obn" => false,
        ".obd" => true,
        _ => throw new ArgumentException("The GTA IV collision descriptor must end in .obn or .obd.", nameof(path)),
    };

    static string BoundTypeName(byte type) => type switch
    {
        Sphere => "BoundSphere",
        Capsule => "BoundCapsule",
        Box => "BoundBox",
        Geometry => "BoundGeometry",
        CurvedGeometry => "BoundCurvedGeometry",
        Bvh => "BoundBVH",
        Composite => "BoundComposite",
        _ => throw new NotSupportedException($"GTA IV OBN and OBD conversion does not support bound type {type}."),
    };

    static string MemberName(uint hash, Func<uint, string?>? resolveName)
    {
        string? name = resolveName?.Invoke(hash);
        if (name is { Length: > 0 } && IsMemberName(name) &&
            !name.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && GtaHash.JoaatUtf16(name) == hash)
            return name;
        return FormattableString.Invariant($"0x{hash:X8}");
    }

    static bool IsMemberName(string name) => name.All(character => character is > ' ' and <= '~' &&
        character is not ('{' or '}' or '"' or ';' or '#')) && !name.Contains("//", StringComparison.Ordinal);

    internal static void WriteEmbeddedGeometryFields(Document output, ReadOnlyMemory<byte> system, ReadOnlyMemory<byte> graphics,
        uint pointer, bool bvh) => new Exporter(system, graphics, output).WriteGeometry(pointer, bvh ? Bvh : Geometry);

    internal static void WriteEmbeddedBoundFields(Document output, ReadOnlyMemory<byte> system, ReadOnlyMemory<byte> graphics, uint pointer) =>
        new Exporter(system, graphics, output).WriteBound(pointer, title: null);

    sealed class Exporter(ReadOnlyMemory<byte> system, ReadOnlyMemory<byte> graphics, Document? output = null)
    {
        readonly Document text = output ?? new(VersionLine);
        readonly HashSet<uint> active = [];

        public string Write(bool dictionary, Func<uint, string?>? resolveName)
        {
            if (dictionary)
            {
                var root = ReadRows(RootPointer, 1, 0x20);
                int count = Half(root, 0x1C);
                if (Half(root, 0x14) != count || Half(root, 0x16) < count || Half(root, 0x1E) < count)
                    throw new InvalidDataException("The WBD dictionary has inconsistent hash and bound counts.");
                var hashes = ReadRows(Word(root, 0x10), count, 4);
                var bounds = ReadRows(Word(root, 0x18), count, 4);
                var written = new HashSet<uint>();
                for (int i = 0; i < count; i++)
                {
                    uint pointer = Word(bounds, i * 4);
                    if (pointer == 0)
                        continue;
                    uint hash = Word(hashes, i * 4);
                    if (!written.Add(hash))
                        throw new InvalidDataException(FormattableString.Invariant($"The WBD dictionary repeats the hash 0x{hash:X8}."));
                    WriteBound(pointer, "phBound " + MemberName(hash, resolveName));
                }
            }
            else
            {
                var root = ReadRows(RootPointer, 1, 12);
                WriteBound(Word(root, 8), "phBound");
            }
            return text.Finish();
        }

        public void WriteBound(uint pointer, string? title)
        {
            if (active.Count >= MaxDepth || !active.Add(pointer))
                throw new InvalidDataException("The GTA IV collision hierarchy is cyclic or too deep.");
            var bound = ReadRows(pointer, 1, 0x80);
            byte type = bound[4];
            if (title != null)
                text.Open(title);
            text.Line("Type " + BoundTypeName(type));
            text.Line(FormattableString.Invariant($"CentroidPresent {bound[5]}"));
            text.Line(FormattableString.Invariant($"CGPresent {bound[6]}"));
            WriteScalar("Radius", bound[8..]);
            WriteScalar("WorldRadius", bound[0x0C..]);
            text.Line("AABBMax " + VectorText(bound[0x10..]));
            text.Line("AABBMin " + VectorText(bound[0x20..]));
            if (bound[5] != 0)
                text.Line("Centroid " + VectorText(bound[0x30..]));
            if (bound[6] != 0)
                text.Line("CenterOfMass " + VectorText(bound[0x50..]));
            if (type is not (Sphere or Capsule))
                text.Line("Margin " + VectorText(bound[0x70..], includeW: false));

            switch (type)
            {
                case Sphere:
                    text.Line("Material " + MaterialText(ReadRows(pointer, 1, 0x94)[0x90..]));
                    break;
                case Capsule:
                    var capsule = ReadRows(pointer, 1, 0xD4);
                    text.Line("Material " + MaterialText(capsule[0xD0..]));
                    WriteScalar("CapsuleRadius", capsule[0x80..]);
                    WriteScalar("CapsuleHeight", capsule[0x90..]);
                    break;
                case Box:
                    var box = ReadRows(pointer, 1, 0x224);
                    text.Line("VertexScale " + VectorText(box[0x90..]));
                    text.Line("VertexOffset " + VectorText(box[0xA0..]));
                    text.Line("Material " + MaterialText(box[0x220..]));
                    break;
                case Geometry or Bvh:
                    WriteGeometry(pointer, type);
                    break;
                case CurvedGeometry:
                    WriteGeometry(pointer, type);
                    WriteCurvedEdges(pointer);
                    break;
                case Composite:
                    WriteComposite(pointer);
                    break;
            }
            if (title != null)
                text.Close();
            active.Remove(pointer);
        }

        void WriteComposite(uint pointer)
        {
            var header = ReadRows(pointer, 1, 0x94);
            int count = Half(header, 0x90);
            if (count > Half(header, 0x92))
                throw new InvalidDataException("The GTA IV collision composite is missing child transforms.");
            var children = ReadRows(Word(header, 0x80), count, 4);
            var matrices = ReadRows(Word(header, 0x84), count, 64);
            text.Open(FormattableString.Invariant($"Children {count}"));
            for (int i = 0; i < count; i++)
            {
                uint child = Word(children, i * 4);
                if (child != 0)
                    WriteBound(child, FormattableString.Invariant($"phBound {i}"));
            }
            text.Close();
            text.Open(FormattableString.Invariant($"ChildTransforms {count}"));
            for (int i = 0; i < count; i++)
            {
                text.Open(FormattableString.Invariant($"Matrix {i}"));
                for (int row = 0; row < 4; row++)
                    text.Line(VectorText(matrices[(i * 64 + row * 16)..], includeW: false));
                text.Close();
            }
            text.Close();
        }

        public void WriteGeometry(uint pointer, byte type)
        {
            var geometry = ReadRows(pointer, 1, 0xD9);
            text.Line("VertexScale " + VectorText(geometry[0x90..]));
            text.Line("VertexOffset " + VectorText(geometry[0xA0..]));
            int vertexCount = Count(geometry, 0xC8);
            int polygonCount = Count(geometry, 0xCC);
            int materialCount = geometry[0xD8];
            var polygons = ReadRows(Word(geometry, 0x8C), polygonCount, 32);
            text.Open(FormattableString.Invariant($"Polygons {polygonCount}"));
            for (int i = 0; i < polygonCount; i++)
            {
                var row = polygons.Slice(i * 32, 32);
                text.Open(FormattableString.Invariant($"Polygon {i}"));
                text.Line(FormattableString.Invariant($"Material {row[0x0C]}"));
                text.Line("Vertices " + IndexText(row[0x10..]));
                text.Line("Siblings " + IndexText(row[0x18..]));
                text.Close();
            }
            text.Close();
            WriteVertices("Vertices", Word(geometry, 0xB0), vertexCount);
            if (type == Geometry)
            {
                uint shrunk = Word(geometry, 0x84);
                if (shrunk == 0)
                    text.Line("Shrunk empty");
                else
                    WriteVertices("Shrunk", shrunk, vertexCount);
            }
            var materials = ReadRows(Word(geometry, 0xD0), materialCount, 4);
            text.Open(FormattableString.Invariant($"Materials {materialCount}"));
            for (int i = 0; i < materialCount; i++)
                text.Line(MaterialText(materials[(i * 4)..]));
            text.Close();
        }

        void WriteVertices(string field, uint pointer, int count)
        {
            var vertices = ReadRows(pointer, count, 6);
            text.Open(FormattableString.Invariant($"{field} {count}"));
            for (int i = 0; i < count; i++)
            {
                var vertex = vertices[(i * 6)..];
                text.Line(FormattableString.Invariant($"{SignedHalf(vertex, 0)} {SignedHalf(vertex, 2)} {SignedHalf(vertex, 4)}"));
            }
            text.Close();
        }

        void WriteCurvedEdges(uint pointer)
        {
            const int stride = 0x30;
            var header = ReadRows(pointer, 1, 0xF0);
            int count = Count(header, 0xEC);
            int vertices = Count(header, 0xC8);
            var rows = ReadRows(Word(header, 0xE4), count, stride);
            text.Open(FormattableString.Invariant($"CurvedEdges {count}"));
            for (int i = 0; i < count; i++)
            {
                var row = rows.Slice(i * stride, stride);
                uint a = Word(row, 0x24), b = Word(row, 0x28);
                if (a >= vertices || b >= vertices)
                    throw new InvalidDataException("A GTA IV curved edge refers to a missing vertex.");
                text.Open("edge");
                text.Line("unk_V " + VectorText(row));
                text.Line("unk_V2 " + VectorText(row[0x10..]));
                WriteScalar("unk_F", row[0x20..]);
                text.Line(FormattableString.Invariant($"Vertices {a} {b}"));
                text.Close();
            }
            text.Close();
        }

        ReadOnlySpan<byte> ReadRows(uint pointer, int count, int stride)
        {
            if (count == 0)
                return [];
            var segment = (pointer >> 28) switch
            {
                5 => system.Span,
                6 => graphics.Span,
                _ => throw new InvalidDataException("A GTA IV collision pointer is outside the resource segments."),
            };
            int offset = (int)(pointer & 0x0FFFFFFF);
            if (offset > segment.Length || count > (segment.Length - offset) / stride)
                throw new InvalidDataException("A GTA IV collision table is truncated.");
            return segment.Slice(offset, count * stride);
        }

        static int Count(ReadOnlySpan<byte> data, int offset) => Word(data, offset) <= int.MaxValue ? (int)Word(data, offset) :
            throw new InvalidDataException("The GTA IV collision table count is too large.");

        static string MaterialText(ReadOnlySpan<byte> row) => FormattableString.Invariant($"{row[0]} {row[1]} {Half(row, 2)}");
        static string IndexText(ReadOnlySpan<byte> row) => FormattableString.Invariant(
            $"{SignedHalf(row, 0)} {SignedHalf(row, 2)} {SignedHalf(row, 4)} {SignedHalf(row, 6)}");
        void WriteScalar(string name, ReadOnlySpan<byte> field) => text.Line(name + " " + FormatNumber(Float(field, 0)));

        static string VectorText(ReadOnlySpan<byte> field, bool includeW = true)
        {
            string text = $"{FormatNumber(Float(field, 0))} {FormatNumber(Float(field, 4))} {FormatNumber(Float(field, 8))}";
            if (includeW && !float.IsNaN(Float(field, 12)))
                text += " " + FormatNumber(Float(field, 12));
            return text;
        }

        static string FormatNumber(float value) => float.IsFinite(value) ? value.ToString("R", CultureInfo.InvariantCulture) :
            throw new InvalidDataException("A GTA IV collision property contains a non-finite number.");
    }

    static uint Word(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    static ushort Half(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
    static short SignedHalf(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadInt16LittleEndian(data[offset..]);
    static float Float(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadSingleLittleEndian(data[offset..]);
}
