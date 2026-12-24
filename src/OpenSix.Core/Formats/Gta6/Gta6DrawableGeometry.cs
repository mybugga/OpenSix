using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Decodes a GTA VI geometry (grmGeometry) into the interleaved float layout the model viewer draws: position, normal and
/// first texture coordinates. The game stores each vertex element as its own stream, packs positions into 64 bits and
/// splits the triangles into meshlets.
/// </summary>
static class Gta6DrawableGeometry
{
    // Vertex declaration slots; each has an offset into the vertex buffer, a stride and a DXGI format.
    const int SlotCount = 52;
    const int PositionSlot = 0, NormalSlot = 4, PieceSlot = 26, TexCoordSlot = 28;
    const int DeclarationStrides = 0xD0, DeclarationFormats = 0x104, DeclarationCount = 0x138, DeclarationSize = 0x13C;
    const int PackedPositionHeader = 0x80;
    // DXGI formats the streams use.
    const byte Float3 = 6, Float2 = 16, Half2 = 34, Short2 = 38, PackedNormal = 41, UnormNormal = 24;
    // The viewer's layout: float3 position, float3 normal, float2 texture coordinates (GTA V declaration types 6, 6 and 5).
    const uint PositionFlag = 1, NormalFlag = 8, TexCoordFlag = 0x40;

    readonly record struct Stream(int Offset, int Stride, byte Format);

    /// <summary>A vertex buffer decoded into the viewer's layout, ready to be drawn with any of the index buffers that use it.</summary>
    internal sealed record Vertices(int Count, int Stride, uint ComponentFlags, ulong ComponentTypes, byte[] Data, ReadOnlyMemory<ushort> BonePalette,
        Vector3 Minimum, Vector3 Maximum)
    {
        public DrawableGeometry ToGeometry(ushort[] indices, int shaderIndex) => new()
        {
            ShaderIndex = shaderIndex,
            VertexCount = Count,
            Stride = Stride,
            ComponentFlags = ComponentFlags,
            ComponentTypes = ComponentTypes,
            Vertices = Data,
            Indices = indices,
            BonePalette = BonePalette,
        };
    }

    /// <summary>A vertex element of a vertex buffer: its declaration slot, DXGI format, stride and offset in the buffer.</summary>
    internal readonly record struct Element(int Slot, int Format, int Stride, int Offset);

    public static DrawableGeometry Read(Gta6Resource resource, long offset, int shaderIndex)
    {
        var geometry = resource.Slice(offset, 0x50);
        var vertices = ReadVertices(resource, resource.Pointer(geometry[0x08..]));
        return vertices.ToGeometry(ReadTriangles(resource, resource.Pointer(geometry[0x40..]), vertices.Count), shaderIndex);
    }

    /// <summary>
    /// A geometry's texture coordinates of set <paramref name="set"/> (declaration slot 28 + set); null when it has none.
    /// Ped body parts map the garments' body masks with set 2 (see <see cref="Gta6BodyMasks"/>).
    /// </summary>
    internal static Vector2[]? ReadTexCoordSet(Gta6Resource resource, long offset, int set)
    {
        long vertexBufferOffset = resource.Pointer(resource.Slice(offset, 0x50)[0x08..]);
        var (elements, count) = ReadDeclaration(resource, vertexBufferOffset);
        if (Array.FindIndex(elements, element => element.Slot == TexCoordSlot + set) is not (>= 0 and var at))
            return null;
        var vertexBuffer = resource.Slice(vertexBufferOffset, 0x48);
        var vertices = resource.Slice(resource.Pointer(vertexBuffer[0x18..]), Gta6Resource.U32(vertexBuffer[0x08..]) * 4L);
        var element = elements[at];
        return ReadTexCoords(vertices, new Stream(element.Offset, element.Stride, (byte)element.Format), count);
    }

    /// <summary>The piece of the mesh each vertex is in: the red channel of the second vertex colour (declaration slot 26); null when it has none.</summary>
    internal static byte[]? ReadPieces(Gta6Resource resource, long offset)
    {
        long vertexBufferOffset = resource.Pointer(resource.Slice(offset, 0x50)[0x08..]);
        var (elements, count) = ReadDeclaration(resource, vertexBufferOffset);
        if (Array.FindIndex(elements, element => element.Slot == PieceSlot) is not (>= 0 and var at))
            return null;
        var vertexBuffer = resource.Slice(vertexBufferOffset, 0x48);
        var vertices = resource.Slice(resource.Pointer(vertexBuffer[0x18..]), Gta6Resource.U32(vertexBuffer[0x08..]) * 4L);
        var numbers = new byte[count];
        for (int i = 0; i < count; i++)
            numbers[i] = vertices[elements[at].Offset + i * elements[at].Stride];
        return numbers;
    }

    /// <summary>The elements a vertex buffer's declaration lists, and its vertex count.</summary>
    internal static (Element[] Elements, int Count) ReadDeclaration(Gta6Resource resource, long vertexBufferOffset)
    {
        var vertexBuffer = resource.Slice(vertexBufferOffset, 0x48);
        if (Gta6Resource.U16(vertexBuffer[0x0C..]) != 4 || Gta6Resource.U16(vertexBuffer[0x0E..]) != 9)
            throw new InvalidDataException("The geometry's vertex buffer is not a GTA VI vertex buffer.");
        long vertexSize = Gta6Resource.U32(vertexBuffer[0x08..]) * 4L;
        var declaration = resource.Slice(resource.Pointer(vertexBuffer[0x40..]), DeclarationSize);
        int count = (int)(Gta6Resource.U32(declaration[DeclarationCount..]) >> 10);
        if (count is < 1 or > 65536)
            throw new InvalidDataException("The geometry has an invalid vertex count.");
        var elements = new List<Element>();
        for (int slot = 0; slot < SlotCount; slot++)
        {
            int streamStride = declaration[DeclarationStrides + slot];
            if (streamStride == 0)
                continue;
            var element = new Element(slot, declaration[DeclarationFormats + slot], streamStride, (int)Gta6Resource.U32(declaration[(slot * 4)..]));
            if (element.Offset < 0 || (long)element.Offset + (long)streamStride * count > vertexSize)
                throw new InvalidDataException("A vertex stream lies outside the geometry's vertex buffer.");
            elements.Add(element);
        }
        return ([.. elements], count);
    }

    /// <summary>Decodes a vertex buffer (grcVertexBuffer: +08 size in 4-byte units, +18 data, +40 declaration).</summary>
    internal static Vertices ReadVertices(Gta6Resource resource, long vertexBufferOffset)
    {
        var (elements, count) = ReadDeclaration(resource, vertexBufferOffset);
        var vertexBuffer = resource.Slice(vertexBufferOffset, 0x48);
        var vertices = resource.Slice(resource.Pointer(vertexBuffer[0x18..]), Gta6Resource.U32(vertexBuffer[0x08..]) * 4L);
        var streams = new Stream?[SlotCount];
        foreach (var element in elements)
            streams[element.Slot] = new Stream(element.Offset, element.Stride, (byte)element.Format);

        var positions = ReadPositions(vertices, streams[PositionSlot] ?? throw new InvalidDataException("The geometry has no positions."), count);
        var normals = streams[NormalSlot] is { } normalStream ? ReadNormals(vertices, normalStream, count) : null;
        var texCoords = streams[TexCoordSlot] is { } uvStream ? ReadTexCoords(vertices, uvStream, count) : null;
        var skin = ReadSkin(vertices, streams, count);
        return PackVertices(positions, skin, normals, texCoords);
    }

    /// <summary>
    /// Packs vertices into the viewer's layout: position, then (when skinned) four weights summing to 255 and four slots of
    /// <paramref name="skin"/>'s palette, then the normal and the texture coordinates when given.
    /// </summary>
    internal static DrawableGeometry Pack(int shaderIndex, Vector3[] positions, (byte[] Weights, byte[] Slots, ushort[] Palette)? skin,
        Vector3[]? normals, Vector2[]? texCoords, ushort[] indices) =>
        PackVertices(positions, skin, normals, texCoords).ToGeometry(indices, shaderIndex);

    static Vertices PackVertices(Vector3[] positions, (byte[] Weights, byte[] Slots, ushort[] Palette)? skin, Vector3[]? normals, Vector2[]? texCoords)
    {
        int count = positions.Length;
        int stride = 12 + (skin != null ? 8 : 0) + (normals != null ? 12 : 0) + (texCoords != null ? 8 : 0);
        var packed = new byte[count * stride];
        for (int i = 0; i < count; i++)
        {
            var vertex = packed.AsSpan(i * stride, stride);
            Write(vertex, positions[i]);
            int at = 12;
            if (skin != null)
            {
                skin.Value.Weights.AsSpan(i * 4, 4).CopyTo(vertex[at..]);
                skin.Value.Slots.AsSpan(i * 4, 4).CopyTo(vertex[(at + 4)..]);
                at += 8;
            }
            if (normals != null)
            {
                Write(vertex[at..], normals[i]);
                at += 12;
            }
            if (texCoords != null)
            {
                BinaryPrimitives.WriteSingleLittleEndian(vertex[at..], texCoords[i].X);
                BinaryPrimitives.WriteSingleLittleEndian(vertex[(at + 4)..], texCoords[i].Y);
            }
        }
        var minimum = new Vector3(float.MaxValue);
        var maximum = new Vector3(float.MinValue);
        foreach (var position in positions)
        {
            minimum = Vector3.Min(minimum, position);
            maximum = Vector3.Max(maximum, position);
        }
        return new Vertices(count, stride,
            PositionFlag | (skin != null ? SkinFlags : 0) | (normals != null ? NormalFlag : 0) | (texCoords != null ? TexCoordFlag : 0),
            6UL | (skin != null ? SkinTypes : 0) | (normals != null ? 6UL << 12 : 0) | (texCoords != null ? 5UL << 24 : 0),
            packed, skin?.Palette ?? default, minimum, maximum);
    }

    // Blend indices (slots 20 and 21, the second set on 8-weight vertices) address the drawable's skeleton directly: R8 or
    // R16 for a rigid vertex (weight 1), RGBA8 or RGBA16, or RGBA32 with the bone in the low 10 bits of each word.
    // Weights (slots 16 and 17) are RGBA8 unorm. The viewer's layout holds four weights and four palette slots per vertex,
    // as GTA V's packed skins, so each vertex keeps its four heaviest bones (renormalized) and the geometry gets a palette
    // of the bones it uses. A geometry using more than 256 bones keeps its bind pose (null).
    const int WeightSlot = 16, IndexSlot = 20;
    const byte R8Uint = 62, R16Uint = 57, Rgba8Uint = 30, Rgba16Uint = 12, Rgba32Uint = 3, Rgba8Unorm = 28;
    // Slot 1 (weights) as GTA V's type 8 and slot 2 (indices) as type 9: four bytes each.
    const uint SkinFlags = 2 | 4;
    const ulong SkinTypes = 8UL << 4 | 9UL << 8;

    static (byte[] Weights, byte[] Slots, ushort[] Palette)? ReadSkin(ReadOnlySpan<byte> vertices, Stream?[] streams, int count)
    {
        if (streams[IndexSlot] == null)
            return null;
        var bones = new int[count * 8];
        var weights = new float[count * 8];
        bones.AsSpan().Fill(-1);
        for (int set = 0; set < 2; set++)
        {
            if (streams[IndexSlot + set] is not { } indexStream)
                continue;
            var weightStream = streams[WeightSlot + set];
            if (weightStream is { Format: not Rgba8Unorm })
                return null;
            for (int i = 0; i < count; i++)
            {
                var value = vertices[(indexStream.Offset + i * indexStream.Stride)..];
                int at = i * 8 + set * 4;
                switch (indexStream.Format)
                {
                    case R8Uint:
                        bones[at] = value[0];
                        break;
                    case R16Uint:
                        bones[at] = Gta6Resource.U16(value);
                        break;
                    case Rgba8Uint:
                        for (int k = 0; k < 4; k++)
                            bones[at + k] = value[k];
                        break;
                    case Rgba16Uint:
                        for (int k = 0; k < 4; k++)
                            bones[at + k] = Gta6Resource.U16(value[(k * 2)..]);
                        break;
                    case Rgba32Uint:
                        for (int k = 0; k < 4; k++)
                            bones[at + k] = (int)(Gta6Resource.U32(value[(k * 4)..]) & 0x3FF);
                        break;
                    default:
                        return null;
                }
                if (indexStream.Format is R8Uint or R16Uint || weightStream == null)
                {
                    weights[at] = 1;
                    continue;
                }
                var weight = vertices[(weightStream.Value.Offset + i * weightStream.Value.Stride)..];
                for (int k = 0; k < 4; k++)
                    weights[at + k] = weight[k] / 255f;
            }
        }

        var palette = new List<ushort>();
        var slotOf = new Dictionary<int, int>();
        var packedWeights = new byte[count * 4];
        var packedSlots = new byte[count * 4];
        Span<int> order = stackalloc int[8];
        for (int i = 0; i < count; i++)
        {
            // The four heaviest influences, scaled so their weights sum to 255.
            for (int k = 0; k < 8; k++)
                order[k] = k;
            var vertexWeights = weights.AsSpan(i * 8, 8);
            for (int a = 1; a < 8; a++)
                for (int b = a; b > 0 && vertexWeights[order[b]] > vertexWeights[order[b - 1]]; b--)
                    (order[b], order[b - 1]) = (order[b - 1], order[b]);
            float total = 0;
            for (int k = 0; k < 4; k++)
                if (bones[i * 8 + order[k]] >= 0)
                    total += vertexWeights[order[k]];
            if (total <= 0)
                continue;
            int remaining = 255;
            for (int k = 0; k < 4; k++)
            {
                int bone = bones[i * 8 + order[k]];
                float share = vertexWeights[order[k]];
                if (bone < 0 || share <= 0)
                    continue;
                int scaled = k == 3 ? remaining : Math.Min(remaining, (int)MathF.Round(share / total * 255));
                if (!slotOf.TryGetValue(bone, out int slot))
                {
                    if (palette.Count == 256)
                        return null;
                    slotOf.Add(bone, slot = palette.Count);
                    palette.Add((ushort)bone);
                }
                packedWeights[i * 4 + k] = (byte)scaled;
                packedSlots[i * 4 + k] = (byte)slot;
                remaining -= scaled;
            }
            // Rounding leftovers go to the heaviest bone.
            packedWeights[i * 4] += (byte)remaining;
        }
        return palette.Count == 0 ? null : (packedWeights, packedSlots, palette.ToArray());
    }

    // Positions are R32G32B32_FLOAT, or 64-bit fixed point after a 0x80-byte header: +60 the minimum (three floats),
    // +6C the axis order, +70 the scale of each component. Bits 8-31 of the first word hold the first component, bits 0-7
    // of the first word and 0-15 of the second the second, bits 16-31 of the second the third. The axis order maps the
    // three components to x, y and z: 0 = (z, y, x), 1 = (z, x, y), 2 = (x, y, z).
    static Vector3[] ReadPositions(ReadOnlySpan<byte> vertices, Stream stream, int count)
    {
        var result = new Vector3[count];
        if (stream.Format == Float3 && stream.Stride >= 12)
        {
            for (int i = 0; i < count; i++)
                result[i] = Gta6Resource.ReadVector3(vertices[(stream.Offset + i * stream.Stride)..]);
            return result;
        }
        if (stream.Format != Float2 || stream.Stride != 8 || stream.Offset != PackedPositionHeader)
            throw new InvalidDataException($"The geometry's positions use an unknown format ({stream.Format}).");
        var minimum = Gta6Resource.ReadVector3(vertices[0x60..]);
        var scale = Gta6Resource.ReadVector3(vertices[0x70..]);
        (int a, int b, int c) = Gta6Resource.U32(vertices[0x6C..]) switch
        {
            0 => (2, 1, 0),
            1 => (2, 0, 1),
            2 => (0, 1, 2),
            uint order => throw new InvalidDataException($"The geometry's positions use an unknown axis order ({order})."),
        };
        Span<float> axes = stackalloc float[3];
        for (int i = 0; i < count; i++)
        {
            var packed = vertices.Slice(stream.Offset + i * 8, 8);
            uint low = Gta6Resource.U32(packed), high = Gta6Resource.U32(packed[4..]);
            axes[a] = minimum.X + (low >> 8) * scale.X;
            axes[b] = minimum.Y + ((low & 0xFF) | (high & 0xFFFF) << 8) * scale.Y;
            axes[c] = minimum.Z + (high >> 16) * scale.Z;
            result[i] = new Vector3(axes[0], axes[1], axes[2]);
            if (!float.IsFinite(result[i].X) || !float.IsFinite(result[i].Y) || !float.IsFinite(result[i].Z))
                throw new InvalidDataException("The geometry contains non-finite vertex positions.");
        }
        return result;
    }

    // Normals are usually octahedral, packed with the tangent frame into 32 bits (format 41) in one of two layouts that bit
    // 31 picks: set, x and y are 10 bits each (bits 0-9 and 10-19) and the tangent frame fills bits 20-30; clear, x and y
    // are 8 bits each (bits 0-7 and 8-15), followed by the tangent as two 7-bit octahedral coordinates. All are unsigned,
    // mapped to -1 to 1. Props and vehicles use the 10-bit layout almost everywhere; ped parts use both.
    static Vector3[]? ReadNormals(ReadOnlySpan<byte> vertices, Stream stream, int count)
    {
        if (stream.Format is not (PackedNormal or UnormNormal or Float3))
            return null;
        var result = new Vector3[count];
        for (int i = 0; i < count; i++)
        {
            var value = vertices[(stream.Offset + i * stream.Stride)..];
            if (stream.Format == Float3)
            {
                result[i] = Normalize(Gta6Resource.ReadVector3(value));
                continue;
            }
            uint word = Gta6Resource.U32(value);
            if (stream.Format == UnormNormal)
            {
                result[i] = Normalize(new Vector3(Unorm10(word), Unorm10(word >> 10), Unorm10(word >> 20)));
                continue;
            }
            float x, y;
            if ((word & 0x8000_0000) != 0)
                (x, y) = (Unorm10(word), Unorm10(word >> 10));
            else
                (x, y) = (Unorm8(word), Unorm8(word >> 8));
            float z = 1 - MathF.Abs(x) - MathF.Abs(y);
            if (z < 0)
                (x, y) = ((1 - MathF.Abs(y)) * (x >= 0 ? 1 : -1), (1 - MathF.Abs(x)) * (y >= 0 ? 1 : -1));
            result[i] = Normalize(new Vector3(x, y, z));
        }
        return result;
    }

    // Texture coordinates are 16-bit integers in 1/8192 units (the position header's last float, 4, is their range), or
    // floats.
    static Vector2[]? ReadTexCoords(ReadOnlySpan<byte> vertices, Stream stream, int count)
    {
        if (stream.Format is not (Short2 or Float2 or Half2))
            return null;
        var result = new Vector2[count];
        for (int i = 0; i < count; i++)
        {
            var value = vertices[(stream.Offset + i * stream.Stride)..];
            result[i] = stream.Format switch
            {
                Short2 => new Vector2(BinaryPrimitives.ReadInt16LittleEndian(value) / 8192f, BinaryPrimitives.ReadInt16LittleEndian(value[2..]) / 8192f),
                Half2 => new Vector2((float)BinaryPrimitives.ReadHalfLittleEndian(value), (float)BinaryPrimitives.ReadHalfLittleEndian(value[2..])),
                _ => new Vector2(Gta6Resource.F32(value), Gta6Resource.F32(value[4..])),
            };
        }
        return result;
    }

    // The index buffer descriptor: +00 index buffer, +08 u16 meshlets, +0A u16 triangles (low 16 bits), +0C bits 8-30
    // the number of vertex references. Index data: {u32 flags << 16 | meshlets; u32 triangles; u32 vertex references},
    // 16-byte meshlets {u32 (triangles - 1) << 7 | (vertices - 1), bit 14 = bit 16 of the vertex offset; u32 triangle
    // offset << 16 | vertex offset (low 16 bits each); 8 bytes of culling data}, then each triangle as three 7-bit
    // meshlet-local vertices, then the vertex references (u16 vertex indices). Meshlets follow one another.
    internal static ushort[] ReadTriangles(Gta6Resource resource, long descriptorOffset, int vertexCount)
    {
        var descriptor = resource.Slice(descriptorOffset, 0x10);
        var buffer = resource.Slice(resource.Pointer(descriptor), 0x20);
        if (Gta6Resource.U16(buffer[0x0C..]) != 4 || Gta6Resource.U16(buffer[0x0E..]) != 8)
            throw new InvalidDataException("The geometry's index buffer is not a GTA VI index buffer.");
        var data = resource.Slice(resource.Pointer(buffer[0x18..]), Gta6Resource.U32(buffer[0x08..]) * 4L);
        if (data.Length < 12)
            throw new InvalidDataException("The geometry's index buffer is too small.");
        int meshlets = Gta6Resource.U16(data), triangles = checked((int)Gta6Resource.U32(data[4..]));
        int references = checked((int)Gta6Resource.U32(data[8..]));
        if (meshlets != Gta6Resource.U16(descriptor[0x08..]) || (ushort)triangles != Gta6Resource.U16(descriptor[0x0A..]) ||
            references != (int)((Gta6Resource.U32(descriptor[0x0C..]) >> 8) & 0x7FFFFF))
            throw new InvalidDataException("The geometry's index buffer does not match its descriptor.");
        long triangleStart = 12 + 16L * meshlets, referenceStart = triangleStart + 4L * triangles;
        if (referenceStart + 2L * references > data.Length)
            throw new InvalidDataException("The geometry's meshlets lie outside its index buffer.");

        var indices = new ushort[checked(triangles * 3)];
        int triangle = 0, reference = 0;
        for (int m = 0; m < meshlets; m++)
        {
            var meshlet = data.Slice(12 + m * 16, 16);
            uint header = Gta6Resource.U32(meshlet), offsets = Gta6Resource.U32(meshlet[4..]);
            int meshletTriangles = (int)((header >> 7) & 0x7F) + 1, meshletVertices = (int)(header & 0x7F) + 1;
            if (offsets != ((uint)(triangle & 0xFFFF) << 16 | (uint)(reference & 0xFFFF)) || ((header >> 14) & 1) != ((reference >> 16) & 1) ||
                triangle + meshletTriangles > triangles || reference + meshletVertices > references)
                throw new InvalidDataException("The geometry's meshlets are not stored in order.");
            for (int t = 0; t < meshletTriangles; t++, triangle++)
            {
                uint packed = Gta6Resource.U32(data[(int)(triangleStart + triangle * 4L)..]);
                for (int corner = 0; corner < 3; corner++)
                {
                    int local = (int)((packed >> (corner * 7)) & 0x7F);
                    if (local >= meshletVertices)
                        throw new InvalidDataException("A triangle refers to a vertex outside its meshlet.");
                    int vertex = Gta6Resource.U16(data[(int)(referenceStart + (reference + local) * 2L)..]);
                    if (vertex >= vertexCount)
                        throw new InvalidDataException("A triangle refers to a vertex outside the vertex buffer.");
                    indices[triangle * 3 + corner] = (ushort)vertex;
                }
            }
            reference += meshletVertices;
        }
        if (triangle != triangles)
            throw new InvalidDataException("The geometry's meshlets do not hold all of its triangles.");
        return indices;
    }

    static float Unorm10(uint value) => (value & 0x3FF) / 1023f * 2 - 1;

    static float Unorm8(uint value) => (value & 0xFF) / 255f * 2 - 1;

    static Vector3 Normalize(Vector3 value) => value.LengthSquared() > 0 ? Vector3.Normalize(value) : Vector3.UnitZ;

    static void Write(Span<byte> destination, Vector3 value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(destination, value.X);
        BinaryPrimitives.WriteSingleLittleEndian(destination[4..], value.Y);
        BinaryPrimitives.WriteSingleLittleEndian(destination[8..], value.Z);
    }
}
