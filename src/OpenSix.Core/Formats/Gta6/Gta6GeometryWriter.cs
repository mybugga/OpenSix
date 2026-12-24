using System.Buffers.Binary;
using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Encodes a mesh into a GTA VI (Xbox Series) geometry's vertex and index data, in the layout of a geometry the game
/// ships: the same vertex declaration slots, formats and strides (each element its own stream after a 0x80-byte header,
/// positions packed into 64 bits), and triangles split into meshlets of at most 128 vertices and 128 triangles. The
/// reverse of <see cref="Gta6DrawableGeometry"/>.
/// </summary>
public static class Gta6GeometryWriter
{
    public const int SlotCount = 52;
    public const int PositionSlot = 0, NormalSlot = 4, WeightSlot = 16, IndexSlot = 20, TexCoordSlot = 28;
    public const int DeclarationStrides = 0xD0, DeclarationFormats = 0x104, DeclarationCount = 0x138, DeclarationSize = 0x13C;
    public const int StreamHeaderSize = 0x80;
    const int MeshletLimit = 128;

    // DXGI formats the streams use.
    public const byte Float4 = 2, Rgba32Uint = 3, Float3 = 6, Rgba16Uint = 12, Float2 = 16, Unorm10 = 24, Rgba8Unorm = 28,
        Rgba8Uint = 30, Half2 = 34, Short2 = 38, PackedNormal = 41, R16Uint = 57, R8Uint = 62;

    /// <summary>A vertex element: declaration slot, DXGI format and stride.</summary>
    public readonly record struct Element(int Slot, byte Format, int Stride);

    /// <summary>
    /// The layout of a shipped geometry to write others in: its vertex declaration and stream header (copied, with the
    /// offsets and counts redone), and the flags of its index data header.
    /// </summary>
    public sealed class Layout
    {
        public required byte[] Declaration { get; init; }
        public required byte[] StreamHeader { get; init; }
        public required Element[] Elements { get; init; }
        public required uint IndexHeaderFlags { get; init; }

        public Element? Find(int slot) => Array.FindIndex(Elements, element => element.Slot == slot) is >= 0 and var at ? Elements[at] : null;

        internal static Layout Read(Gta6Resource resource, long vertexBufferOffset, long indexDescriptorOffset)
        {
            var vertexBuffer = resource.Slice(vertexBufferOffset, 0x48);
            var declaration = resource.Slice(resource.Pointer(vertexBuffer[0x40..]), DeclarationSize).ToArray();
            var header = resource.Slice(resource.Pointer(vertexBuffer[0x18..]), StreamHeaderSize).ToArray();
            var elements = new List<Element>();
            for (int slot = 0; slot < SlotCount; slot++)
                if (declaration[DeclarationStrides + slot] is > 0 and var stride)
                    elements.Add(new Element(slot, declaration[DeclarationFormats + slot], stride));
            var indexBuffer = resource.Slice(resource.Pointer(resource.Slice(indexDescriptorOffset, 8)), 0x20);
            uint first = Gta6Resource.U32(resource.Slice(resource.Pointer(indexBuffer[0x18..]), 4));
            return new Layout { Declaration = declaration, StreamHeader = header, Elements = [.. elements], IndexHeaderFlags = first & 0xFFFF0000 };
        }
    }

    /// <summary>
    /// A mesh to encode. Influences are eight per vertex (bone table position and weight, the weights of a vertex summing
    /// to 255); <see cref="Raw"/> gives the bytes of elements written as they are (per slot, one stride per vertex).
    /// </summary>
    public sealed class Mesh
    {
        public required Vector3[] Positions { get; init; }
        public required Vector3[] Normals { get; init; }
        /// <summary>Tangent (xyz) and handedness (w, ±1) per vertex.</summary>
        public required Vector4[] Tangents { get; init; }
        public required Vector2[] TexCoords { get; init; }
        public required ushort[] Bones { get; init; }
        public required byte[] Weights { get; init; }
        public required Dictionary<int, byte[]> Raw { get; init; }
        public required ushort[] Indices { get; init; }
        /// <summary>
        /// Store the tangent frames as the game's own clothes have them: normals in the finer layout, and the handedness
        /// bits its way round. Without it they are the other way round, and relief is lit from the wrong side.
        /// </summary>
        public bool GameFrames { get; init; }
        public int VertexCount => Positions.Length;
    }

    /// <summary>A geometry's encoded data: its vertex buffer and index buffer contents, and the index buffer descriptor's counts.</summary>
    public sealed record Encoded(byte[] Vertices, byte[] Declaration, byte[] Indices, int Meshlets, int Triangles, int References,
        Vector3 Minimum, Vector3 Maximum);

    /// <summary>
    /// Whether the writer fills an element from the mesh itself (positions, normals, tangents, skinning, first texture
    /// coordinates); other elements are taken from <see cref="Mesh.Raw"/>. Slots 9 and 11 hold unit tangents in
    /// R10G10B10A2 with the handedness in w (perpendicular to the normals on every vertex checked).
    /// </summary>
    public static bool IsComputed(Element element) => element.Slot is PositionSlot or NormalSlot or WeightSlot or WeightSlot + 1 or IndexSlot
        or IndexSlot + 1 or TexCoordSlot || IsTangent(element);

    static bool IsTangent(Element element) => element.Slot is 9 or 11 && element.Format == Unorm10;

    public static Encoded Encode(Layout layout, Mesh mesh, Vector3 quantizeMinimum, Vector3 quantizeMaximum)
    {
        int count = mesh.VertexCount;
        if (count is < 1 or > 65536)
            throw new InvalidOperationException($"A GTA VI geometry holds 1 to 65,536 vertices, not {count:N0}.");

        // Streams follow the header in slot order.
        var declaration = (byte[])layout.Declaration.Clone();
        var offsets = new Dictionary<int, int>();
        int at = StreamHeaderSize;
        for (int slot = 0; slot < SlotCount; slot++)
            BinaryPrimitives.WriteUInt32LittleEndian(declaration.AsSpan(slot * 4), StreamHeaderSize);
        // Each stream starts on a 4-byte boundary (as the game's do after 1- and 2-byte blend indices).
        foreach (var element in layout.Elements)
        {
            at = (at + 3) & ~3;
            offsets[element.Slot] = at;
            BinaryPrimitives.WriteUInt32LittleEndian(declaration.AsSpan(element.Slot * 4), (uint)at);
            at += element.Stride * count;
        }
        at = (at + 3) & ~3;
        uint declared = BinaryPrimitives.ReadUInt32LittleEndian(declaration.AsSpan(DeclarationCount));
        BinaryPrimitives.WriteUInt32LittleEndian(declaration.AsSpan(DeclarationCount), (uint)count << 10 | (declared & 0x3FF));
        var data = new byte[at];

        // The header lists the streams in shader input order as (offset / 2) << 8 | code; the codes stay, the offsets move.
        var header = (byte[])layout.StreamHeader.Clone();
        var oldOffsets = new Dictionary<uint, int>();
        for (int slot = 0; slot < SlotCount; slot++)
            if (layout.Declaration[DeclarationStrides + slot] > 0)
                oldOffsets[BinaryPrimitives.ReadUInt32LittleEndian(layout.Declaration.AsSpan(slot * 4))] = slot;
        for (int entry = 0; entry < 0x5C / 4; entry++)
        {
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(entry * 4));
            if (value == 0)
                continue;
            if (!oldOffsets.TryGetValue((value >> 8) * 2, out int slot))
                throw new InvalidDataException("The template geometry's stream header names a stream its declaration lacks.");
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(entry * 4), (uint)(offsets[slot] / 2) << 8 | (value & 0xFF));
        }
        header.CopyTo(data, 0);

        var minimum = new Vector3(float.MaxValue);
        var maximum = new Vector3(float.MinValue);
        foreach (var position in mesh.Positions)
        {
            minimum = Vector3.Min(minimum, position);
            maximum = Vector3.Max(maximum, position);
        }
        foreach (var element in layout.Elements)
        {
            var stream = data.AsSpan(offsets[element.Slot], element.Stride * count);
            if (element.Slot == PositionSlot)
                WritePositions(data, stream, element, mesh.Positions, quantizeMinimum, quantizeMaximum);
            else if (mesh.Raw.TryGetValue(element.Slot, out var raw))
                raw.AsSpan(0, stream.Length).CopyTo(stream);
            else if (element.Slot == NormalSlot)
                WriteNormals(stream, element, mesh);
            else if (IsTangent(element))
                for (int i = 0; i < count; i++)
                    BinaryPrimitives.WriteUInt32LittleEndian(stream[(i * element.Stride)..], PackUnorm10(mesh.GameFrames ? mesh.Tangents[i] with { W = -mesh.Tangents[i].W } : mesh.Tangents[i]));
            else if (element.Slot is WeightSlot or WeightSlot + 1)
                WriteWeights(stream, element, mesh, element.Slot - WeightSlot);
            else if (element.Slot is IndexSlot or IndexSlot + 1)
                WriteBoneIndices(stream, element, mesh, element.Slot - IndexSlot);
            else if (element.Slot == TexCoordSlot)
                WriteTexCoords(stream, element, mesh.TexCoords);
            // Anything else stays zero.
        }

        var (indices, meshlets, triangles, references) = BuildMeshlets(mesh.Positions, mesh.Indices, layout.IndexHeaderFlags);
        return new Encoded(data, declaration, indices, meshlets, triangles, references, minimum, maximum);
    }

    // Positions: 64 bits each after the header's +60 minimum, +6C axis order and +70 scale (one per stored component). The
    // first two components have 24 bits, the third 16; the axis of smallest extent is stored third. Order 0 stores
    // (z, y, x), 1 (z, x, y), 2 (x, y, z).
    static void WritePositions(byte[] data, Span<byte> stream, Element element, Vector3[] positions, Vector3 low, Vector3 high)
    {
        if (element.Format == Float3 && element.Stride >= 12)
        {
            for (int i = 0; i < positions.Length; i++)
                WriteVector(stream[(i * element.Stride)..], positions[i]);
            return;
        }
        if (element.Format != Float2 || element.Stride != 8)
            throw new InvalidDataException($"The template geometry's positions use an unknown format ({element.Format}).");
        var extent = Vector3.Max(high - low, new Vector3(1e-6f));
        (int order, int a, int b, int c) = extent.X <= extent.Y && extent.X <= extent.Z ? (0, 2, 1, 0)
            : extent.Y <= extent.Z ? (1, 2, 0, 1) : (2, 0, 1, 2);
        Span<float> lows = [low.X, low.Y, low.Z];
        Span<float> extents = [extent.X, extent.Y, extent.Z];
        var minimum = new Vector3(lows[a], lows[b], lows[c]);
        var scale = new Vector3(extents[a] / 0xFFFFFF, extents[b] / 0xFFFFFF, extents[c] / 0xFFFF);
        WriteVector(data.AsSpan(0x60), minimum);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x6C), (uint)order);
        WriteVector(data.AsSpan(0x70), scale);
        Span<float> axes = stackalloc float[3];
        for (int i = 0; i < positions.Length; i++)
        {
            (axes[0], axes[1], axes[2]) = (positions[i].X, positions[i].Y, positions[i].Z);
            uint c0 = Quantize(axes[a], minimum.X, scale.X, 0xFFFFFF);
            uint c1 = Quantize(axes[b], minimum.Y, scale.Y, 0xFFFFFF);
            uint c2 = Quantize(axes[c], minimum.Z, scale.Z, 0xFFFF);
            BinaryPrimitives.WriteUInt32LittleEndian(stream[(i * 8)..], c0 << 8 | (c1 & 0xFF));
            BinaryPrimitives.WriteUInt32LittleEndian(stream[(i * 8 + 4)..], c1 >> 8 | c2 << 16);
        }
    }

    static uint Quantize(float value, float minimum, float scale, uint limit) =>
        (uint)Math.Clamp(MathF.Round((value - minimum) / scale), 0, limit);

    // Normals (format 41) in the layout with bit 31 clear: an 8-bit octahedral normal (bits 0-15), the tangent as a 7-bit
    // octahedral pair (bits 16-29), and bit 30 set when the tangent frame is mirrored (as the game's vertices have it
    // whenever the tangent streams' 2-bit w is 0); with GameFrames in the layout with bit 31 set.
    static void WriteNormals(Span<byte> stream, Element element, Mesh mesh)
    {
        for (int i = 0; i < mesh.VertexCount; i++)
        {
            var value = stream[(i * element.Stride)..];
            var normal = mesh.Normals[i];
            switch (element.Format)
            {
                case PackedNormal when mesh.GameFrames:
                    BinaryPrimitives.WriteUInt32LittleEndian(value, PackFrame(normal, mesh.Tangents[i]));
                    break;
                case PackedNormal:
                    var (nx, ny) = Octahedral(normal);
                    var tangent = mesh.Tangents[i];
                    var (tx, ty) = Octahedral(new Vector3(tangent.X, tangent.Y, tangent.Z));
                    uint word = Unorm(nx, 255) | Unorm(ny, 255) << 8 | Unorm(tx, 127) << 16 | Unorm(ty, 127) << 23 | (tangent.W < 0 ? 1u << 30 : 0);
                    BinaryPrimitives.WriteUInt32LittleEndian(value, word);
                    break;
                case Unorm10:
                    BinaryPrimitives.WriteUInt32LittleEndian(value, PackUnorm10(new Vector4(normal, 1)));
                    break;
                case Float3:
                    WriteVector(value, normal);
                    break;
                default:
                    throw new InvalidDataException($"The template geometry's normals use an unknown format ({element.Format}).");
            }
        }
    }

    // Bit 31 set: a 10-bit octahedral normal (bits 0-19), the tangent as an angle round it (bits 20-29, the whole turn in
    // 1023 steps) and bit 30 set for a handedness of +1. The angle counts from the first of two axes made from the normal as
    // it is stored (Duff et al., "Building an Orthonormal Basis, Revisited"), away from the second.
    internal static uint PackFrame(Vector3 normal, Vector4 tangent)
    {
        var (x, y) = Octahedral(normal);
        uint word = Unorm(x, 1023) | Unorm(y, 1023) << 10;
        var (first, second) = FrameAxes(Gta6MeshReshape.UnpackNormal(word));
        var direction = new Vector3(tangent.X, tangent.Y, tangent.Z);
        float turn = MathF.Atan2(-Vector3.Dot(direction, second), Vector3.Dot(direction, first)) / MathF.Tau;
        uint angle = (uint)MathF.Round((turn < 0 ? turn + 1 : turn) * 1023);
        return word | angle << 20 | (tangent.W < 0 ? 0 : 1u << 30) | 1u << 31;
    }

    internal static (Vector3 First, Vector3 Second) FrameAxes(Vector3 normal)
    {
        float sign = normal.Z >= 0 ? 1 : -1, a = -1 / (sign + normal.Z), b = normal.X * normal.Y * a;
        return (new(1 + sign * normal.X * normal.X * a, sign * b, -sign * normal.X), new(b, sign + normal.Y * normal.Y * a, -normal.Y));
    }

    static (float X, float Y) Octahedral(Vector3 value)
    {
        value /= MathF.Abs(value.X) + MathF.Abs(value.Y) + MathF.Abs(value.Z) is > 0 and var sum ? sum : 1;
        if (value.Z >= 0)
            return (value.X, value.Y);
        return ((1 - MathF.Abs(value.Y)) * (value.X >= 0 ? 1 : -1), (1 - MathF.Abs(value.X)) * (value.Y >= 0 ? 1 : -1));
    }

    static uint Unorm(float value, uint max) => (uint)Math.Clamp(MathF.Round((value + 1) / 2 * max), 0, max);

    // R10G10B10A2: a unit vector as unorm (x + 1) / 2, and the handedness in w (3 for +1, 0 for -1).
    static uint PackUnorm10(Vector4 value) =>
        Unorm(value.X, 1023) | Unorm(value.Y, 1023) << 10 | Unorm(value.Z, 1023) << 20 | (value.W < 0 ? 0u : 3u << 30);

    static void WriteWeights(Span<byte> stream, Element element, Mesh mesh, int set)
    {
        if (element.Format != Rgba8Unorm)
            throw new InvalidDataException($"The template geometry's blend weights use an unknown format ({element.Format}).");
        for (int i = 0; i < mesh.VertexCount; i++)
            mesh.Weights.AsSpan(i * 8 + set * 4, 4).CopyTo(stream[(i * element.Stride)..]);
    }

    // Blend indices address the model's bone table. Single-index formats are rigid (the heaviest influence); RGBA32 keeps
    // the index in the low 10 bits of each word, the upper bits left zero (as on some of the game's own vertices).
    static void WriteBoneIndices(Span<byte> stream, Element element, Mesh mesh, int set)
    {
        for (int i = 0; i < mesh.VertexCount; i++)
        {
            var value = stream[(i * element.Stride)..];
            var bones = mesh.Bones.AsSpan(i * 8 + set * 4, 4);
            switch (element.Format)
            {
                case R8Uint:
                    value[0] = checked((byte)bones[0]);
                    break;
                case R16Uint:
                    BinaryPrimitives.WriteUInt16LittleEndian(value, bones[0]);
                    break;
                case Rgba8Uint:
                    for (int k = 0; k < 4; k++)
                        value[k] = checked((byte)bones[k]);
                    break;
                case Rgba16Uint:
                    for (int k = 0; k < 4; k++)
                        BinaryPrimitives.WriteUInt16LittleEndian(value[(k * 2)..], bones[k]);
                    break;
                case Rgba32Uint:
                    for (int k = 0; k < 4; k++)
                        BinaryPrimitives.WriteUInt32LittleEndian(value[(k * 4)..], bones[k] <= 0x3FF ? bones[k]
                            : throw new InvalidOperationException("A GTA VI blend index addresses at most 1,024 bones."));
                    break;
                default:
                    throw new InvalidDataException($"The template geometry's blend indices use an unknown format ({element.Format}).");
            }
        }
    }

    /// <summary>Texture coordinates in one of the formats the game uses: 16-bit integers in 1/8192 units, floats or halves.</summary>
    public static void WriteTexCoords(Span<byte> stream, Element element, IReadOnlyList<Vector2> texCoords)
    {
        for (int i = 0; i < texCoords.Count; i++)
        {
            var value = stream[(i * element.Stride)..];
            var uv = texCoords[i];
            switch (element.Format)
            {
                case Short2:
                    BinaryPrimitives.WriteInt16LittleEndian(value, (short)Math.Clamp(MathF.Round(uv.X * 8192), short.MinValue, short.MaxValue));
                    BinaryPrimitives.WriteInt16LittleEndian(value[2..], (short)Math.Clamp(MathF.Round(uv.Y * 8192), short.MinValue, short.MaxValue));
                    break;
                case Float2:
                    BinaryPrimitives.WriteSingleLittleEndian(value, uv.X);
                    BinaryPrimitives.WriteSingleLittleEndian(value[4..], uv.Y);
                    break;
                case Half2:
                    BinaryPrimitives.WriteHalfLittleEndian(value, (Half)uv.X);
                    BinaryPrimitives.WriteHalfLittleEndian(value[2..], (Half)uv.Y);
                    break;
                default:
                    throw new InvalidDataException($"The template geometry's texture coordinates use an unknown format ({element.Format}).");
            }
        }
    }

    // Index data: {u32 flags << 16 | meshlets; u32 triangles; u32 vertex references}, 16 bytes per meshlet, a u32 per
    // triangle (three 7-bit meshlet-local vertices), then the u16 vertex references, padded to 16 bytes. Meshlet: u32
    // (vertices - 1) | (triangles - 1) << 7 | bit 16 of the reference offset << 14 | f16 bounding sphere radius << 16; u32
    // triangle offset << 16 | reference offset (low 16 bits each); u32 the sphere centre's x | y << 12; u32 its z (bits
    // 12-31, likely a normal cone, are 0 in most of the game's meshlets and left so). The game culls meshlets by the
    // sphere. Each centre coordinate is 0x800 + n for (n + 1/2) / 16 metres in the model's space: in 1,958 meshlets of 48
    // game garments, every vertex lies within the radius of the centre read so.
    const int CentreUnits = 16;

    /// <summary>
    /// A meshlet's bounding sphere from the positions of its vertex references: the centre of their box on the grid the
    /// game keeps it on (each coordinate n for (n + 1/2) / 16 m), and the radius, as half-float bits rounded up, that
    /// reaches every vertex from there.
    /// </summary>
    internal static ((int X, int Y, int Z) Centre, ushort Radius) MeshletSphere(IReadOnlyList<Vector3> positions, IReadOnlyList<ushort> references,
        int first, int count)
    {
        var low = new Vector3(float.MaxValue);
        var high = new Vector3(float.MinValue);
        for (int i = first; i < first + count; i++)
        {
            low = Vector3.Min(low, positions[references[i]]);
            high = Vector3.Max(high, positions[references[i]]);
        }
        static int Quantize(float value) => Math.Clamp((int)MathF.Round(value * CentreUnits - 0.5f), -0x800, 0x7FF);
        var middle = (low + high) / 2;
        var centre = (Quantize(middle.X), Quantize(middle.Y), Quantize(middle.Z));
        var at = new Vector3(centre.Item1 + 0.5f, centre.Item2 + 0.5f, centre.Item3 + 0.5f) / CentreUnits;
        float reach = 0.001f;
        for (int i = first; i < first + count; i++)
            reach = Math.Max(reach, Vector3.Distance(at, positions[references[i]]));
        ushort radius = BitConverter.HalfToUInt16Bits((Half)reach);
        while ((float)BitConverter.UInt16BitsToHalf(radius) < reach)
            radius++;
        return (centre, radius);
    }

    static (byte[] Data, int Meshlets, int Triangles, int References) BuildMeshlets(Vector3[] positions, ushort[] indices, uint headerFlags)
    {
        if (indices.Length % 3 != 0 || indices.Length == 0)
            throw new InvalidOperationException("A geometry needs at least one whole triangle.");
        var meshlets = new List<(int Vertices, int Triangles, int Reference, int Triangle, (int X, int Y, int Z) Centre, ushort Radius)>();
        var triangles = new List<uint>(indices.Length / 3);
        var references = new List<ushort>(indices.Length);
        var local = new Dictionary<ushort, int>();
        int meshletStart = 0, triangleStart = 0;

        void Flush()
        {
            if (local.Count == 0)
                return;
            var (centre, radius) = MeshletSphere(positions, references, meshletStart, references.Count - meshletStart);
            meshlets.Add((local.Count, triangles.Count - triangleStart, meshletStart, triangleStart, centre, radius));
            meshletStart = references.Count;
            triangleStart = triangles.Count;
            local.Clear();
        }

        for (int t = 0; t < indices.Length; t += 3)
        {
            int added = 0;
            for (int k = 0; k < 3; k++)
                if (!local.ContainsKey(indices[t + k]) && (k == 0 || indices[t + k] != indices[t] && (k == 1 || indices[t + k] != indices[t + 1])))
                    added++;
            if (local.Count + added > MeshletLimit || triangles.Count - triangleStart >= MeshletLimit)
                Flush();
            uint packed = 0;
            for (int k = 0; k < 3; k++)
            {
                ushort vertex = indices[t + k];
                if (!local.TryGetValue(vertex, out int number))
                {
                    local.Add(vertex, number = local.Count);
                    references.Add(vertex);
                }
                packed |= (uint)number << (k * 7);
            }
            triangles.Add(packed);
        }
        Flush();
        if (meshlets.Count > 0xFFFF)
            throw new InvalidOperationException("The geometry needs more than 65,535 meshlets.");

        int size = 12 + 16 * meshlets.Count + 4 * triangles.Count + 2 * references.Count;
        var data = new byte[(size + 15) & ~15];
        var span = data.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(span, headerFlags | (uint)meshlets.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], (uint)triangles.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(span[8..], (uint)references.Count);
        for (int m = 0; m < meshlets.Count; m++)
        {
            var (vertexCount, triangleCount, reference, triangle, (x, y, z), radius) = meshlets[m];
            var meshlet = span.Slice(12 + m * 16, 16);
            BinaryPrimitives.WriteUInt32LittleEndian(meshlet, (uint)(vertexCount - 1) | (uint)(triangleCount - 1) << 7 |
                (uint)((reference >> 16) & 1) << 14 | (uint)radius << 16);
            BinaryPrimitives.WriteUInt32LittleEndian(meshlet[4..], (uint)(triangle & 0xFFFF) << 16 | (uint)(reference & 0xFFFF));
            BinaryPrimitives.WriteUInt32LittleEndian(meshlet[8..], (uint)(0x800 + x) | (uint)(0x800 + y) << 12);
            BinaryPrimitives.WriteUInt32LittleEndian(meshlet[12..], (uint)(0x800 + z));
        }
        int at = 12 + 16 * meshlets.Count;
        foreach (uint triangle in triangles)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(span[at..], triangle);
            at += 4;
        }
        foreach (ushort reference in references)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(span[at..], reference);
            at += 2;
        }
        return (data, meshlets.Count, triangles.Count, references.Count);
    }

    static void WriteVector(Span<byte> destination, Vector3 value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(destination, value.X);
        BinaryPrimitives.WriteSingleLittleEndian(destination[4..], value.Y);
        BinaryPrimitives.WriteSingleLittleEndian(destination[8..], value.Z);
    }
}
