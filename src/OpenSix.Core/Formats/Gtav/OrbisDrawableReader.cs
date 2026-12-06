using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

static partial class OrbisDrawableReader
{
    const uint Position = 1;
    const uint Blend = 6;
    const uint Normal = 8;
    const uint Color = 0x30;
    const uint Uv = 0x40;
    const uint AllUv = 0x3FC0;
    const uint Directions = 0x3C000;
    const int NoMaterial = ushort.MaxValue;

    public static uint[] ReadDictionary(Rsc7Resource resource, ulong pointer, List<Drawable> drawables, List<string> issues,
        Dictionary<Drawable, CollisionBound>? bounds = null)
    {
        var dictionary = resource.Resolve(pointer, 0x40);
        int count = U16(dictionary[0x38..]);
        if (count != U16(dictionary[0x28..]) || count > U16(dictionary[0x2A..]) || count > U16(dictionary[0x3A..]))
            throw new InvalidDataException("The PlayStation 4 drawable dictionary has inconsistent array counts.");
        if (count == 0)
            return [];
        var hashes = resource.Resolve(Pointer(dictionary[0x20..]), count * 4);
        var pointers = resource.Resolve(Pointer(dictionary[0x30..]), count * 8);
        var result = new uint[count];
        for (int i = 0; i < count; i++)
        {
            result[i] = U32(hashes[(i * 4)..]);
            TryRead(resource, Pointer(pointers[(i * 8)..]), $"0x{result[i]:X8}", drawables, issues, bounds);
        }
        return result;
    }

    public static void TryRead(Rsc7Resource resource, ulong pointer, string name, List<Drawable> drawables, List<string> issues,
        Dictionary<Drawable, CollisionBound>? bounds = null)
    {
        try
        {
            var collision = bounds == null ? null : ReadStandaloneCollision(resource, pointer, name, issues);
            var drawable = Read(resource, pointer, name, issues, hasCollision: collision != null);
            if (collision != null)
                bounds!.Add(drawable, collision);
            drawables.Add(drawable);
        }
        catch (Exception error) when (error is InvalidDataException or OverflowException)
        {
            issues.Add($"{name}: {error.Message}");
        }
    }

    internal static Drawable Read(Rsc7Resource resource, ulong pointer, string name, List<string> issues, bool hasCollision = false)
    {
        var root = resource.Resolve(pointer, 0x70);
        ulong skeleton = Pointer(root[0x18..]);
        var bindPose = skeleton == 0 ? null : new OrbisBindPose(resource, skeleton);
        var (embedded, shaders) = OrbisShaderReader.Read(resource, Pointer(root[0x10..]), name, issues);
        var drawable = new Drawable
        {
            Name = name,
            BoundsMin = Vector(root[0x30..]),
            BoundsMax = Vector(root[0x40..]),
            EmbeddedTextures = embedded,
        };
        drawable.Shaders.AddRange(shaders);
        if (!Finite(drawable.BoundsMin) || !Finite(drawable.BoundsMax))
            throw new InvalidDataException("The drawable has non-finite bounds.");

        for (int lod = 0; lod < drawable.Lods.Length; lod++)
        {
            ulong list = Pointer(root[(0x50 + lod * 8)..]);
            if (list == 0)
                continue;
            var models = ReadPointerArray(resource, resource.Resolve(list, 0x10));
            for (int i = 0; i < models.Length; i += 8)
            {
                var model = resource.Resolve(Pointer(models[i..]), 0x28);
                var geometries = ReadPointerArray(resource, model[8..]);
                var materials = ReadMaterialIndices(resource, Pointer(model[0x20..]), geometries.Length / 8, name, issues);
                for (int geometry = 0; geometry < geometries.Length / 8; geometry++)
                {
                    int material = materials.IsEmpty ? NoMaterial : U16(materials[(geometry * 2)..]);
                    ReadGeometry(resource, Pointer(geometries[(geometry * 8)..]), material, drawable.Lods[lod], bindPose);
                }
            }
        }
        if (!hasCollision && drawable.Lods.All(lod => lod.Count == 0))
            throw new InvalidDataException("The drawable has no indexed triangle geometry.");
        return drawable;
    }

    internal static ReadOnlySpan<byte> ReadPointerArray(Rsc7Resource resource, ReadOnlySpan<byte> array)
    {
        int count = U16(array[8..]);
        if (count > U16(array[10..]))
            throw new InvalidDataException("The PlayStation 4 resource array count exceeds its capacity.");
        return count == 0 ? [] : resource.Resolve(Pointer(array), count * 8);
    }

    static ReadOnlySpan<byte> ReadMaterialIndices(Rsc7Resource resource, ulong pointer, int count, string name, List<string> issues)
    {
        if (pointer == 0 || count == 0)
            return [];
        try
        {
            return resource.Resolve(pointer, count * 2);
        }
        catch (InvalidDataException error)
        {
            issues.Add($"{name}: {error.Message}");
            return [];
        }
    }

    static void ReadGeometry(Rsc7Resource resource, ulong pointer, int material, List<DrawableGeometry> output, OrbisBindPose? bindPose)
    {
        var geometry = resource.Resolve(pointer, 0x64);
        if (geometry[0x62] != 3)
            throw new InvalidDataException("The geometry is not a triangle list.");
        int primitiveCount = checked((int)U32(geometry[0x5C..]));

        // grmGeometryQB binds the declaration of its first GNM vertex buffer to all four buffer slots.
        var firstBuffer = resource.Resolve(Pointer(geometry[0x18..]), 0x38);
        var declaration = resource.Resolve(Pointer(firstBuffer[0x30..]), 0x10);
        var palette = (U32(declaration) & Blend) == Blend ? ReadPalette(resource, pointer) : [];
        for (int slot = 0; slot < 4; slot++)
        {
            ulong vertices = Pointer(geometry[(0x18 + slot * 8)..]);
            if (vertices == 0)
                continue;
            var vertexBuffer = resource.Resolve(vertices, 0x38);
            var indexBuffer = resource.Resolve(Pointer(geometry[(0x38 + slot * 8)..]), 0x18);
            output.Add(ReadBuffers(resource, vertexBuffer, indexBuffer, declaration, primitiveCount, material, palette, bindPose));
        }
    }

    static DrawableGeometry ReadBuffers(Rsc7Resource resource, ReadOnlySpan<byte> vertexBuffer, ReadOnlySpan<byte> indexBuffer,
        ReadOnlySpan<byte> declaration, int primitiveCount, int material, ushort[] palette, OrbisBindPose? bindPose)
    {
        int stride = U16(vertexBuffer[8..]);
        int vertexCount = checked((int)U32(vertexBuffer[0x18..]));
        int storedIndices = checked((int)U32(indexBuffer[8..]));
        int indexCount = primitiveCount == 0 ? storedIndices : checked(primitiveCount * 3);
        if (vertexCount is < 3 or > 65536 || stride == 0 || indexCount < 3 || indexCount % 3 != 0 || indexCount > storedIndices)
            throw new InvalidDataException("The geometry has invalid triangle buffer sizes.");

        var indexData = resource.Resolve(Pointer(indexBuffer[0x10..]), checked(indexCount * 2));
        ushort[] indices = new ushort[indexCount];
        for (int i = 0; i < indices.Length; i++)
        {
            indices[i] = U16(indexData[(i * 2)..]);
            if (indices[i] >= vertexCount)
                throw new InvalidDataException("The geometry contains an index outside its vertex buffer.");
        }

        var vertices = resource.Resolve(Pointer(vertexBuffer[0x20..]), checked(vertexCount * stride));
        uint flags = U32(declaration);
        if ((flags & Position) == 0 || (flags & Blend) is not (0 or Blend))
            throw new InvalidDataException("The geometry lacks positions or has an incomplete skin declaration.");
        bool float4 = declaration[6] == 1;
        ulong types = BinaryPrimitives.ReadUInt64LittleEndian(declaration[8..]);
        var geometry = float4
            ? ReadFloat4Vertices(vertices, indices, vertexCount, stride, flags, types, material)
            : ReadLegacyVertices(vertices, indices, vertexCount, stride, flags, types, material);
        if ((flags & Blend) != 0)
        {
            if (!geometry.HasPackedBoneWeights)
                throw new InvalidDataException("The geometry uses unsupported packed weights or joint indices.");
            geometry.BonePalette = palette;
            if (palette.Length != 0 && bindPose?.Matrices is { Length: > 0 } matrices)
                geometry = ApplyBindPose(geometry, matrices, vertices, stride, float4 ? Float4WeightOffset(flags) : -1);
        }
        if (geometry.Positions().Any(position => !Finite(position)))
            throw new InvalidDataException("The geometry contains non-finite vertex positions.");
        return geometry;
    }

    static DrawableGeometry ReadLegacyVertices(ReadOnlySpan<byte> vertices, ushort[] indices, int count, int stride,
        uint flags, ulong types, int material)
    {
        if ((flags & ~0xFFFFu) != 0 || (types & 15) is not (3 or 6 or 7) ||
            ((flags & Normal) != 0 && (types >> 12 & 15) is not (3 or 6 or 7 or 8 or 10)) ||
            ((flags & Uv) != 0 && (types >> 24 & 15) is not (1 or 5)))
            throw new InvalidDataException("The geometry uses an unsupported legacy vertex declaration.");
        var geometry = new DrawableGeometry
        {
            ShaderIndex = material, VertexCount = count, Stride = stride, ComponentFlags = flags,
            ComponentTypes = types, Vertices = vertices.ToArray(), Indices = indices,
        };
        if (!geometry.LayoutMatchesStride())
            throw new InvalidDataException("The vertex declaration does not agree with the stride.");
        return geometry;
    }

    static DrawableGeometry ReadFloat4Vertices(ReadOnlySpan<byte> vertices, ushort[] indices, int count, int stride,
        uint flags, ulong types, int material)
    {
        const uint wideElements = Position | Normal | Directions | AllUv;
        bool weighted = (flags & Blend) == Blend;
        int weightOffset = Float4WeightOffset(flags);
        if ((flags & ~(wideElements | Color | Blend)) != 0 ||
            stride != weightOffset + (weighted ? 20 : 0) + BitOperations.PopCount(flags & Color) * 4 ||
            weighted && (types >> 8 & 15) is not (8 or 9))
            throw new InvalidDataException("The float4 vertex declaration does not agree with the stride.");

        bool normals = (flags & Normal) != 0;
        bool uv = (flags & AllUv) != 0;
        int uvOffset = BitOperations.PopCount(flags & (Position | Normal | Directions)) * 16;
        int normalOffset = weighted ? 20 : 12;
        int packedStride = normalOffset + (normals ? 12 : 0) + (uv ? 8 : 0);
        byte[] packed = new byte[count * packedStride];
        for (int i = 0; i < count; i++)
        {
            var input = vertices.Slice(i * stride, stride);
            var destination = packed.AsSpan(i * packedStride, packedStride);
            input[..12].CopyTo(destination);
            if (weighted)
                PackFloat4Weights(input[weightOffset..], destination[12..20]);
            if (normals)
                input.Slice(16, 12).CopyTo(destination[normalOffset..]);
            if (uv)
                input.Slice(uvOffset, 8).CopyTo(destination[^8..]);
        }
        return new DrawableGeometry
        {
            ShaderIndex = material, VertexCount = count, Stride = packedStride,
            ComponentFlags = Position | (weighted ? Blend : 0) | (normals ? Normal : 0) | (uv ? Uv : 0),
            ComponentTypes = 6UL | (weighted ? 0x890UL : 0) | (normals ? 6UL << 12 : 0) | (uv ? 5UL << 24 : 0),
            Vertices = packed, Indices = indices,
        };
    }

    static int Float4WeightOffset(uint flags) => BitOperations.PopCount(flags & (Position | Normal | Directions | AllUv)) * 16;

    static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    static Vector3 Vector(ReadOnlySpan<byte> bytes) => new(BinaryPrimitives.ReadSingleLittleEndian(bytes),
        BinaryPrimitives.ReadSingleLittleEndian(bytes[4..]), BinaryPrimitives.ReadSingleLittleEndian(bytes[8..]));
    static ushort U16(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16LittleEndian(bytes);
    static uint U32(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32LittleEndian(bytes);

    internal static ulong Pointer(ReadOnlySpan<byte> bytes)
    {
        ulong value = BinaryPrimitives.ReadUInt64LittleEndian(bytes);
        return value is uint.MaxValue or ulong.MaxValue ? 0 : value;
    }
}
