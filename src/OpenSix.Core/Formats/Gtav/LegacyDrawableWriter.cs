using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>Writes Legacy PC RSC7 drawable resources for the StaticDrawable openFormats model.</summary>
internal static class LegacyDrawableWriter
{
    const int ResourceVersion = 165;
    const int DrawableSize = 0xD0;
    const int DictionarySize = 0x40;
    const int ShaderGroupHeaderSize = 0x40;
    const int ShaderSize = 0x30;
    const int ModelHeaderSize = 0x30;
    const int GeometrySlotSize = 0xA0;
    const byte IndicesPerFace = 3;

    // Legacy resource object identifiers observed in version-165 PC files.
    const ulong DrawableType = 0x140571168;
    const ulong DrawableDictionaryType = 0x140571578;
    const ulong ShaderGroupType = 0x1406117F0;
    const ulong ModelType = 0x14060EA98;
    const ulong GeometryType = 0x140616798;
    const ulong VertexBufferType = 0x14061B3F8;
    const ulong IndexBufferType = 0x14061B158;
    const ulong TextureReferenceType = 0x1406187F8;


    public static byte[] Write(StaticDrawable drawable, bool protectMesh)
    {
        var builder = new Rsc7Builder();
        var header = AddObject(builder, DrawableSize, DrawableType);
        AddDrawable(builder, header, drawable, protectMesh);
        return BuildResource(builder, header);
    }

    public static byte[] WriteDictionary(IReadOnlyList<StaticDrawableEntry> drawables, bool protectMesh)
    {
        if (drawables.Count > ushort.MaxValue)
            throw new InvalidDataException("The drawable dictionary has too many entries.");
        var ordered = drawables.OrderBy(entry => entry.Hash).ToArray();
        var builder = new Rsc7Builder();
        var header = AddObject(builder, DictionarySize, DrawableDictionaryType);
        WriteUInt32(header.Data, 0x18, 1);
        WriteCount(header.Data, 0x28, ordered.Length);
        WriteCount(header.Data, 0x38, ordered.Length);
        if (ordered.Length > 0)
        {
            var hashes = builder.Add(new byte[ordered.Length * 4]);
            var drawablesTable = builder.Add(new byte[ordered.Length * 8]);
            builder.Pointer(header, 0x20, hashes);
            builder.Pointer(header, 0x30, drawablesTable);
            for (int index = 0; index < ordered.Length; index++)
            {
                var entry = ordered[index];
                if (index > 0 && ordered[index - 1].Hash == entry.Hash)
                    throw new InvalidDataException($"The drawable dictionary contains the same hash twice: 0x{entry.Hash:X8}.");

                WriteUInt32(hashes.Data, index * 4, entry.Hash);
                var child = AddObject(builder, DrawableSize, DrawableType);
                builder.Pointer(drawablesTable, index * 8, child);
                AddDrawable(builder, child, entry.Drawable, protectMesh);
            }
        }
        return BuildResource(builder, header);
    }

    static void AddDrawable(Rsc7Builder builder, Rsc7Builder.Block header, StaticDrawable drawable, bool protectMesh)
    {
        if (string.IsNullOrWhiteSpace(drawable.Name) || drawable.Name.Contains('\0'))
            throw new InvalidDataException("The drawable needs a valid name.");
        if (drawable.Lods.Count != 4)
            throw new InvalidDataException("The drawable needs exactly four LOD entries.");
        if (!IsFinite(drawable.Center) || !float.IsFinite(drawable.Radius) || drawable.Radius < 0 ||
            !IsValidBounds(ToVector3(drawable.BoundsMin), ToVector3(drawable.BoundsMax)))
            throw new InvalidDataException("The drawable has invalid bounds.");

        var name = builder.Add(Encoding.UTF8.GetBytes(drawable.Name + "\0"), alignment: 1);
        builder.Pointer(header, 0xA8, name);
        WriteVector3(header.Data, 0x20, drawable.Center);
        WriteSingle(header.Data, 0x2C, drawable.Radius);
        WriteVector4(header.Data, 0x30, drawable.BoundsMin);
        WriteVector4(header.Data, 0x40, drawable.BoundsMax);

        var shaderGroup = AddShaderGroup(builder, drawable.Shaders);
        builder.Pointer(header, 0x10, shaderGroup);
        if (drawable.Skeleton != null)
            builder.Pointer(header, 0x18, drawable.Skeleton.Write(builder));
        if (drawable.Joints != null)
            builder.Pointer(header, 0x90, drawable.Joints.Write(builder));
        AddLods(builder, header, drawable, protectMesh);
        drawable.Lights?.Write(builder, header);
        if (drawable.Bound != null)
            builder.Pointer(header, 0xC8, CollisionOpenFormats.AddEmbeddedBound(builder, drawable.Bound));
    }

    static Rsc7Builder.Block AddShaderGroup(Rsc7Builder builder, IReadOnlyList<StaticDrawableShader> shaders)
    {
        if (shaders.Count is <= 0 or > ushort.MaxValue)
            throw new InvalidDataException("The drawable needs a valid Legacy shader list.");
        int firstShader = ShaderGroupHeaderSize + Align(shaders.Count * 8, 16);
        int size = firstShader + shaders.Count * ShaderSize;
        if (size / 16 > ushort.MaxValue)
            throw new InvalidDataException("The Legacy shader group is too large.");

        var group = AddObject(builder, size, ShaderGroupType);
        builder.Pointer(group, 0x10, group, ShaderGroupHeaderSize);
        WriteCount(group.Data, 0x18, shaders.Count);
        WriteUInt16(group.Data, 0x30, size / 16);
        var embedded = CollectEmbeddedTextures(shaders);
        var embeddedBlocks = new Dictionary<string, Rsc7Builder.Block>(StringComparer.OrdinalIgnoreCase);
        if (embedded.Count > 0)
        {
            var dictionary = TextureDictionary.AddLegacyDictionary(builder, embedded, embeddedBlocks);
            builder.Pointer(group, 8, dictionary);
        }
        var externalBlocks = new Dictionary<string, Rsc7Builder.Block>(StringComparer.Ordinal);
        for (int index = 0; index < shaders.Count; index++)
        {
            int shader = firstShader + index * ShaderSize;
            builder.Pointer(group, ShaderGroupHeaderSize + index * 8, group, shader);
            AddShader(builder, group, shader, shaders[index], embeddedBlocks, externalBlocks);
        }
        return group;
    }

    static IReadOnlyList<Texture> CollectEmbeddedTextures(IReadOnlyList<StaticDrawableShader> shaders)
    {
        var textures = new Dictionary<string, Texture>(StringComparer.OrdinalIgnoreCase);
        foreach (var shader in shaders)
        {
            var definition = shader.Definition;
            if (!StaticDrawableFormats.Shaders.Contains(definition) || shader.Values.Count != definition.Parameters.Count)
                throw new InvalidDataException($"The drawable contains an invalid shader '{definition.Preset}'.");

            foreach (var value in shader.Values)
            {
                if (value.Texture is not { } reference)
                    continue;
                if (string.IsNullOrWhiteSpace(reference.Name) || reference.Name.Contains('\0'))
                    throw new InvalidDataException("A shader sampler references a texture without a valid name.");
                if (reference.Embedded is not { } texture)
                    continue;
                if (!string.Equals(texture.Name, reference.Name, StringComparison.OrdinalIgnoreCase) ||
                    texture.RawBlock is { Length: not 0x90 } || !TextureDictionary.ReadLegacyMetadata(texture).Regular ||
                    texture.Width is <= 0 or > ushort.MaxValue || texture.Height is <= 0 or > ushort.MaxValue ||
                    texture.Levels <= 0 || texture.Levels > 1 + BitOperations.Log2((uint)Math.Max(texture.Width, texture.Height)) ||
                    !Texture.IsKnownFormat((uint)texture.Format))
                    throw new InvalidDataException($"'{reference.Name}' is not a valid Legacy texture.");

                long firstLevelSize = texture.IsBlockCompressed
                    ? ((texture.Width + 3L) / 4) * ((texture.Height + 3L) / 4) * texture.BlockSize
                    : (long)texture.Width * texture.Height * texture.BytesPerPixel;
                if (firstLevelSize > texture.Data.Length)
                    throw new InvalidDataException($"'{reference.Name}' has an invalid Legacy texture payload.");

                long length = 0;
                for (int level = 0; level < texture.Levels; level++)
                    length += Texture.GetLevelSize(texture.Format, texture.Width, texture.Height, level);
                if (length != texture.Data.Length)
                    throw new InvalidDataException($"'{reference.Name}' has an invalid Legacy texture payload.");

                if (textures.TryGetValue(reference.Name, out var existing))
                {
                    if (!MatchTexture(existing, texture))
                        throw new InvalidDataException($"The drawable contains conflicting embedded textures named '{reference.Name}'.");
                }
                else
                    textures.Add(reference.Name, texture);
            }
        }
        return textures.Values.ToArray();
    }

    static bool MatchTexture(Texture first, Texture second) => ReferenceEquals(first, second) ||
        (first.Width == second.Width && first.Height == second.Height && first.Levels == second.Levels &&
         first.Format == second.Format && TextureDictionary.ReadLegacyMetadata(first) == TextureDictionary.ReadLegacyMetadata(second) &&
         first.Data.AsSpan().SequenceEqual(second.Data));

    static void AddShader(Rsc7Builder builder, Rsc7Builder.Block group, int at, StaticDrawableShader shader,
        Dictionary<string, Rsc7Builder.Block> embedded, Dictionary<string, Rsc7Builder.Block> external)
    {
        var definition = shader.Definition;
        int count = definition.Parameters.Count;
        int samplerCount = definition.Parameters.Count(parameter => parameter.IsSampler);
        int vectorAt = count * 16;
        int hashesAt = vectorAt + (count - samplerCount) * 16;
        int length = hashesAt + Align(count * 4, 16) + 32;
        var parameters = builder.Add(new byte[length]);
        for (int index = 0; index < count; index++)
        {
            var parameter = definition.Parameters[index];
            var value = shader.Values[index];
            int entry = index * 16;
            parameters.Data[entry + 1] = parameter.Register;
            WriteUInt32(parameters.Data, hashesAt + index * 4, parameter.Hash);
            if (parameter.IsSampler)
            {
                if (value.Texture is not { } reference)
                    continue;
                var texture = reference.Embedded != null
                    ? embedded[reference.Name] : GetExternalTexture(builder, external, reference.Name);
                builder.Pointer(parameters, entry + 8, texture);
            }
            else
            {
                if (value.Texture != null || !IsFinite(value.Vector) ||
                    (parameter.Components < 2 && value.Vector.Y != 0) ||
                    (parameter.Components < 3 && value.Vector.Z != 0) ||
                    (parameter.Components < 4 && value.Vector.W != 0))
                    throw new InvalidDataException($"The shader has an invalid '{parameter.Name}' value.");

                // One float4 register is stored even when the text parameter describes fewer components.
                parameters.Data[entry] = 1;
                builder.Pointer(parameters, entry + 8, parameters, vectorAt);
                WriteVector4(parameters.Data, vectorAt, value.Vector);
                vectorAt += 16;
            }
        }
        builder.Pointer(group, at, parameters);
        WriteUInt32(group.Data, at + 0x08, definition.ShaderHash);
        group.Data[at + 0x10] = (byte)count;
        group.Data[at + 0x11] = definition.RenderBucket;
        group.Data[at + 0x13] = 0x80;
        WriteUInt16(group.Data, at + 0x14, hashesAt);
        WriteUInt16(group.Data, at + 0x16, length);
        WriteUInt32(group.Data, at + 0x18, definition.PresetHash);
        WriteUInt32(group.Data, at + 0x20, definition.DrawBucketMask);
        group.Data[at + 0x27] = (byte)samplerCount;
    }

    static Rsc7Builder.Block GetExternalTexture(Rsc7Builder builder, Dictionary<string, Rsc7Builder.Block> external, string name)
    {
        if (external.TryGetValue(name, out var texture))
            return texture;

        texture = AddObject(builder, 0x50, TextureReferenceType);
        var text = builder.Add(Encoding.UTF8.GetBytes(name + "\0"), alignment: 1);
        builder.Pointer(texture, 0x28, text);
        WriteUInt16(texture.Data, 0x30, 1);
        texture.Data[0x32] = 2;
        external.Add(name, texture);
        return texture;
    }

    static void AddLods(Rsc7Builder builder, Rsc7Builder.Block header, StaticDrawable drawable, bool protectMesh)
    {
        int size = 0;
        foreach (var lod in drawable.Lods)
        {
            if (!float.IsFinite(lod.Distance) || lod.Models.Count > ushort.MaxValue)
                throw new InvalidDataException("The drawable has an invalid LOD.");
            if (lod.Models.Count == 0)
                continue;
            size = checked(size + LodHeaderSize(lod.Models.Count));
            foreach (var model in lod.Models)
            {
                int count = model.Geometries.Count;
                if (count is <= 0 or > ushort.MaxValue || model.Bounds.Count != (count > 1 ? count + 1 : count))
                    throw new InvalidDataException("The drawable model has an invalid geometry or bounds array.");
                size = ModelLayout.At(size, model).End;
            }
        }
        if (size / 16 > ushort.MaxValue)
            throw new InvalidDataException("The Legacy drawable model block is too large.");

        // The resource points both to the packed model block and to the headers of its individual levels.
        var models = size > 0 ? builder.Add(new byte[size]) : null;
        if (models != null)
        {
            WriteUInt16(header.Data, 0x9A, size / 16);
            builder.Pointer(header, 0xA0, models);
        }
        int position = 0;
        for (int level = 0; level < drawable.Lods.Count; level++)
        {
            var lod = drawable.Lods[level];
            WriteSingle(header.Data, 0x70 + level * 4, lod.Distance);
            if (lod.Models.Count == 0 || models == null)
                continue;

            builder.Pointer(header, 0x50 + level * 8, models, position);
            int table = position + 0x10;
            builder.Pointer(models, position, models, table);
            WriteCount(models.Data, position + 8, lod.Models.Count);
            position += LodHeaderSize(lod.Models.Count);
            uint mask = 0;
            for (int index = 0; index < lod.Models.Count; index++)
            {
                var model = lod.Models[index];
                builder.Pointer(models, table + index * 8, models, position);
                var layout = ModelLayout.At(position, model);
                mask |= AddModel(builder, models, position, layout, model, drawable.Shaders, protectMesh);
                position = layout.End;
            }
            WriteUInt32(header.Data, 0x80 + level * 4, mask);
        }
    }

    static int LodHeaderSize(int modelCount) => 0x10 + Align(modelCount * 8, 16);

    readonly record struct ModelLayout(int ShaderMappings, int GeometryPointers, int Bounds, int Geometries, int End)
    {
        public static ModelLayout At(int start, StaticDrawableModel model)
        {
            int mappings = checked(start + ModelHeaderSize);
            // One geometry shares a 16-byte lane with its shader mapping. Larger tables start on a new lane.
            int pointerAlignment = model.Geometries.Count == 1 ? 8 : 16;
            int pointers = Align(checked(mappings + model.Geometries.Count * 2), pointerAlignment);
            int bounds = Align(checked(pointers + model.Geometries.Count * 8), 16);
            int geometries = checked(bounds + model.Bounds.Count * 0x20);
            int end = checked(geometries + model.Geometries.Count * GeometrySlotSize);
            return new ModelLayout(mappings, pointers, bounds, geometries, end);
        }
    }

    static uint AddModel(Rsc7Builder builder, Rsc7Builder.Block models, int start, ModelLayout layout,
        StaticDrawableModel model, IReadOnlyList<StaticDrawableShader> shaders, bool protectMesh)
    {
        var bytes = models.Data;
        WriteUInt64(bytes, start, ModelType);
        builder.Pointer(models, start + 8, models, layout.GeometryPointers);
        WriteCount(bytes, start + 0x10, model.Geometries.Count);
        builder.Pointer(models, start + 0x18, models, layout.Bounds);
        builder.Pointer(models, start + 0x20, models, layout.ShaderMappings);
        // grmModelImportWorker.Import (0x1951A04) sets the bone count, skinned flag and bone mapping flag together.
        if (model.Skinned)
        {
            bytes[start + 0x28] = model.BoneCount;
            bytes[start + 0x29] = 1;
            bytes[start + 0x2D] = 1;
        }
        else if (model.BoneCount != 0)
            throw new InvalidDataException("An unskinned model cannot have a bone count.");
        bytes[start + 0x2B] = model.Flags;
        byte mask = (byte)(model.DrawMask | 0x80);
        bytes[start + 0x2C] = mask;
        WriteUInt16(bytes, start + 0x2E, model.Geometries.Count);
        for (int index = 0; index < model.Bounds.Count; index++)
        {
            var bounds = model.Bounds[index];
            if (!IsValidBounds(bounds.Min, bounds.Max))
                throw new InvalidDataException("The drawable geometry has invalid bounds.");
            int at = layout.Bounds + index * 0x20;
            WriteVector3(bytes, at, bounds.Min);
            WriteVector3(bytes, at + 0x10, bounds.Max);
        }
        uint buckets = 0;
        for (int index = 0; index < model.Geometries.Count; index++)
        {
            var geometry = model.Geometries[index];
            if (geometry.ShaderIndex < 0 || geometry.ShaderIndex >= shaders.Count)
                throw new InvalidDataException("The drawable geometry references a missing shader.");
            var definition = shaders[geometry.ShaderIndex].Definition;
            if (!definition.Layouts.Contains(geometry.Layout) || geometry.Layout.Skinned != model.Skinned)
                throw new InvalidDataException("The drawable geometry's vertex declaration does not match its shader or skinning.");
            buckets |= definition.DrawBucketMask & 0xFFu;
            int at = layout.Geometries + index * GeometrySlotSize;
            WriteUInt16(bytes, layout.ShaderMappings + index * 2, geometry.ShaderIndex);
            builder.Pointer(models, layout.GeometryPointers + index * 8, models, at);
            AddGeometry(builder, models, at, geometry, protectMesh);
        }
        return ((uint)mask << 8) | buckets;
    }

    static void AddGeometry(Rsc7Builder builder, Rsc7Builder.Block models, int at, StaticDrawableGeometry geometry, bool protectMesh)
    {
        if (geometry.Vertices.Length is <= 0 or > ushort.MaxValue ||
            geometry.Indices.Length == 0 || geometry.Indices.Length % IndicesPerFace != 0 ||
            (geometry.VertexBufferFlags & ~0x05) != 0)
            throw new InvalidDataException("The drawable geometry has an invalid vertex or index buffer.");

        var declaration = builder.Add(new byte[0x10]);
        var layout = geometry.Layout;
        WriteUInt32(declaration.Data, 0, layout.Mask);
        WriteUInt16(declaration.Data, 4, layout.Stride);
        declaration.Data[7] = layout.ElementCount;
        WriteUInt64(declaration.Data, 8, StaticDrawableVertexLayout.ComponentTypes);

        if (layout.Skinned != geometry.BoneIds.Length > 0 || geometry.BoneIds.Length > byte.MaxValue)
            throw new InvalidDataException("A skinned geometry needs a bone mapping of 1 to 255 bones.");
        var vertices = builder.Add(new byte[geometry.Vertices.Length * layout.Stride]);
        for (int index = 0; index < geometry.Vertices.Length; index++)
            StaticDrawableVertexData.Write(vertices.Data.AsSpan(index * layout.Stride, layout.Stride), layout, geometry.Vertices[index]);
        var indices = builder.Add(new byte[checked(geometry.Indices.Length * 2)]);
        for (int index = 0; index < geometry.Indices.Length; index++)
        {
            ushort value = geometry.Indices[index];
            if (value >= geometry.Vertices.Length)
                throw new InvalidDataException("The drawable geometry references a missing vertex.");
            WriteUInt16(indices.Data, index * 2, value);
        }

        var vertexBuffer = AddObject(builder, 0x80, VertexBufferType);
        WriteUInt16(vertexBuffer.Data, 0x08, layout.Stride);
        vertexBuffer.Data[0x0B] = geometry.VertexBufferFlags;
        builder.Pointer(vertexBuffer, 0x10, vertices);
        WriteUInt32(vertexBuffer.Data, 0x18, (uint)geometry.Vertices.Length);
        builder.Pointer(vertexBuffer, 0x20, vertices);
        builder.Pointer(vertexBuffer, 0x30, declaration);

        var indexBuffer = AddObject(builder, 0x60, IndexBufferType);
        WriteUInt32(indexBuffer.Data, 0x08, (uint)geometry.Indices.Length);
        builder.Pointer(indexBuffer, 0x10, indices);

        WriteUInt64(models.Data, at, GeometryType);
        builder.Pointer(models, at + 0x18, vertexBuffer);
        builder.Pointer(models, at + 0x38, indexBuffer);
        WriteUInt32(models.Data, at + 0x58, (uint)geometry.Indices.Length);
        // Protected imports retain the actual index and vertex buffers. Only the stored face count changes.
        WriteUInt32(models.Data, at + 0x5C, protectMesh ? 0u : (uint)(geometry.Indices.Length / IndicesPerFace));
        WriteUInt16(models.Data, at + 0x60, geometry.Vertices.Length);
        models.Data[at + 0x62] = IndicesPerFace;
        models.Data[at + 0x70] = layout.Stride;
        builder.Pointer(models, at + 0x78, vertices);
        if (geometry.BoneIds.Length > 0)
        {
            var mapping = builder.Add(new byte[Align(geometry.BoneIds.Length * 2, 16)]);
            for (int index = 0; index < geometry.BoneIds.Length; index++)
                WriteUInt16(mapping.Data, index * 2, geometry.BoneIds[index]);
            builder.Pointer(models, at + 0x68, mapping);
            WriteUInt16(models.Data, at + 0x72, geometry.BoneIds.Length);
        }
    }

    static byte[] BuildResource(Rsc7Builder builder, Rsc7Builder.Block root)
    {
        var pages = builder.Add(new byte[0x18]);
        builder.Pointer(root, 8, pages);
        for (int attempt = 0; attempt < 8; attempt++)
        {
            var layout = builder.Arrange();
            if (layout.SystemPages > byte.MaxValue || layout.GraphicsPages > byte.MaxValue)
                throw new InvalidDataException("The Legacy drawable has too many resource pages.");
            int length = 0x10 + 8 * (layout.SystemPages + layout.GraphicsPages);
            if (pages.Data.Length == length)
            {
                pages.Data[8] = (byte)layout.SystemPages;
                pages.Data[9] = (byte)layout.GraphicsPages;
                return builder.Build(ResourceVersion, layout);
            }
            pages.Data = new byte[length];
        }
        throw new InvalidDataException("Could not settle the drawable resource page layout.");
    }

    static Rsc7Builder.Block AddObject(Rsc7Builder builder, int size, ulong type)
    {
        var block = builder.Add(new byte[size]);
        WriteUInt64(block.Data, 0, type);
        return block;
    }

    static int Align(int size, int alignment) => checked((size + alignment - 1) & -alignment);

    static Vector3 ToVector3(Vector4 value) => new(value.X, value.Y, value.Z);

    static bool IsFinite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    static bool IsFinite(Vector4 value) => IsFinite(ToVector3(value)) && float.IsFinite(value.W);

    static bool IsValidBounds(Vector3 min, Vector3 max) => IsFinite(min) && IsFinite(max) &&
        min.X <= max.X && min.Y <= max.Y && min.Z <= max.Z;

    static void WriteVector3(byte[] bytes, int at, Vector3 value)
    {
        WriteSingle(bytes, at, value.X);
        WriteSingle(bytes, at + 4, value.Y);
        WriteSingle(bytes, at + 8, value.Z);
    }

    static void WriteVector4(byte[] bytes, int at, Vector4 value)
    {
        WriteVector3(bytes, at, ToVector3(value));
        WriteSingle(bytes, at + 12, value.W);
    }

    static void WriteCount(byte[] bytes, int at, int value)
    {
        WriteUInt16(bytes, at, value);
        WriteUInt16(bytes, at + 2, value);
    }

    static void WriteUInt16(byte[] bytes, int at, int value) =>
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), checked((ushort)value));

    static void WriteUInt32(byte[] bytes, int at, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at), value);

    static void WriteUInt64(byte[] bytes, int at, ulong value) =>
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(at), value);

    static void WriteSingle(byte[] bytes, int at, float value) =>
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(at), value);
}
