using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>Reads the Legacy drawable data representable by the openFormats writer, including skeletons and skinning.</summary>
internal static class LegacyDrawableReader
{
    const int Version = 165;
    const ulong Root = 0x50000000;
    const int DrawableSize = 0xD0;
    const int ModelSize = 0x30;
    const int GeometrySize = 0x98;
    const byte SupportedVertexBufferFlags = 0x05;

    public static StaticDrawable Read(byte[] bytes, string fallbackName)
    {
        var resource = LoadResource(bytes);
        RejectProtectedGeometry(resource, Root);
        return ReadDrawable(resource, Root, fallbackName);
    }

    public static IReadOnlyList<StaticDrawableEntry> ReadDictionary(byte[] bytes)
    {
        var resource = LoadResource(bytes);
        var root = resource.Resolve(Root, 0x40);
        int count = ReadUInt16(root, 0x38);
        if (ReadUInt16(root, 0x28) != count)
            throw new InvalidDataException("The drawable dictionary has inconsistent entry arrays.");

        var hashes = ResolveArray(resource, ReadPointer(root, 0x20), (uint)count, 4);
        var objects = ResolveArray(resource, ReadPointer(root, 0x30), (uint)count, 8);
        for (int entry = 0; entry < count; entry++)
            RejectProtectedGeometry(resource, ReadPointer(objects, entry * 8));

        var seenHashes = new HashSet<uint>();
        var entries = new StaticDrawableEntry[count];
        for (int entry = 0; entry < count; entry++)
        {
            uint hash = ReadUInt32(hashes, entry * 4);
            if (!seenHashes.Add(hash))
                throw new InvalidDataException($"The drawable dictionary repeats entry 0x{hash:X8}.");
            var drawable = ReadDrawable(resource, ReadPointer(objects, entry * 8), $"0x{hash:X8}");
            entries[entry] = new StaticDrawableEntry(hash, drawable);
        }
        return entries;
    }

    static Rsc7Resource LoadResource(byte[] bytes)
    {
        var resource = Rsc7Resource.Load(bytes);
        if (resource.Version != Version)
            throw new InvalidDataException($"Drawable export requires a Legacy GTA V version {Version} resource.");
        return resource;
    }

    // OpenIV recognizes the marker independently of the shader or the vertex format.
    static void RejectProtectedGeometry(Rsc7Resource resource, ulong drawablePointer)
    {
        var drawable = resource.Resolve(drawablePointer, DrawableSize);
        for (int lod = 0; lod < 4; lod++)
        {
            var models = ReadLodModels(resource, ReadPointer(drawable, 0x50 + lod * 8));
            for (int modelOffset = 0; modelOffset < models.Length; modelOffset += 8)
            {
                var model = resource.Resolve(ReadPointer(models, modelOffset), ModelSize);
                var geometries = ResolveArray(resource, ReadPointer(model, 0x08), ReadUInt16(model, 0x10), 8);
                for (int geoOffset = 0; geoOffset < geometries.Length; geoOffset += 8)
                {
                    ulong pointer = ReadPointer(geometries, geoOffset);
                    if (!IsAssigned(pointer))
                        continue;
                    var geometry = resource.Resolve(pointer, GeometrySize);
                    if (ReadUInt32(geometry, 0x5C) != 0)
                        continue;
                    for (int slot = 0; slot < 4; slot++)
                    {
                        ulong vertexBuffer = ReadPointer(geometry, 0x18 + slot * 8);
                        ulong indexBuffer = ReadPointer(geometry, 0x38 + slot * 8);
                        if (!IsAssigned(vertexBuffer) || !IsAssigned(indexBuffer))
                            continue;
                        var vertices = resource.Resolve(vertexBuffer, 0x38);
                        var indices = resource.Resolve(indexBuffer, 0x18);
                        ulong declaration = ReadPointer(vertices, 0x30);
                        if (IsAssigned(declaration) && ReadUInt32(vertices, 0x18) != 0 && ReadUInt32(indices, 0x08) != 0)
                        {
                            resource.Resolve(declaration, 0x10);
                            throw new InvalidDataException("Protected model, geometry is locked.");
                        }
                    }
                }
            }
        }
    }

    static StaticDrawable ReadDrawable(Rsc7Resource resource, ulong pointer, string fallbackName)
    {
        var drawable = resource.Resolve(pointer, DrawableSize);
        // gtaDrawableExportWorker.ExportGTA (0x192115C) writes the light array and the bound to sidecars.
        ulong lightsPointer = ReadPointer(drawable, 0xB0), boundPointer = ReadPointer(drawable, 0xC8);
        int lightCount = ReadUInt16(drawable, 0xB8);
        if (ReadPointer(drawable, 0xC0) != 0 || (!IsAssigned(lightsPointer) && lightCount != 0) ||
            ReadUInt16(drawable, 0xBA) < lightCount)
            throw new InvalidDataException("The drawable has an unsupported light array.");
        var lights = IsAssigned(lightsPointer) ? DrawableLights.Read(resource, lightsPointer, lightCount) : null;
        string? bound = IsAssigned(boundPointer) ? CollisionOpenFormats.DescribeEmbeddedBound(resource, boundPointer) : null;
        ulong skeletonPointer = ReadPointer(drawable, 0x18), jointsPointer = ReadPointer(drawable, 0x90);
        var skeleton = IsAssigned(skeletonPointer) ? DrawableSkeleton.Read(resource, skeletonPointer) : null;
        var joints = IsAssigned(jointsPointer) ? DrawableJoints.Read(resource, jointsPointer) : null;

        var shaders = ReadShaders(resource, ReadPointer(drawable, 0x10));
        var lods = new StaticDrawableLod[4];
        for (int lod = 0; lod < lods.Length; lod++)
        {
            var pointers = ReadLodModels(resource, ReadPointer(drawable, 0x50 + lod * 8));
            var models = new StaticDrawableModel[pointers.Length / 8];
            for (int model = 0; model < models.Length; model++)
                models[model] = ReadModel(resource, ReadPointer(pointers, model * 8), shaders);
            lods[lod] = new StaticDrawableLod(ReadFinite(drawable, 0x70 + lod * 4), models);
        }

        ulong namePointer = ReadPointer(drawable, 0xA8);
        string name = namePointer == 0 ? fallbackName : resource.ReadString(namePointer);
        if (name.Length == 0)
            name = fallbackName;
        var min = ReadLodBound(drawable, 0x30);
        var max = ReadLodBound(drawable, 0x40);
        float radius = ReadFinite(drawable, 0x2C);
        if (radius < 0 || min.X > max.X || min.Y > max.Y || min.Z > max.Z)
            throw new InvalidDataException("The drawable has invalid bounds.");
        return new StaticDrawable(name, ReadVector3(drawable, 0x20), radius, min, max, shaders, lods)
        {
            Skeleton = skeleton,
            Joints = joints,
            Lights = lights,
            Bound = bound,
        };
    }

    static StaticDrawableShader[] ReadShaders(Rsc7Resource resource, ulong groupPointer)
    {
        if (groupPointer == 0)
            throw new InvalidDataException("Static openFormats export requires a supported shader group, such as cpv_only.sps.");
        var group = resource.Resolve(groupPointer, 0x20);
        int count = ReadUInt16(group, 0x18);
        if (count == 0)
            throw new InvalidDataException("Static openFormats export requires at least one shader.");

        var embedded = ReadEmbeddedTextures(resource, ReadPointer(group, 0x08));
        var used = new HashSet<ulong>();
        var pointers = ResolveArray(resource, ReadPointer(group, 0x10), (uint)count, 8);
        var shaders = new StaticDrawableShader[count];
        for (int entry = 0; entry < count; entry++)
            shaders[entry] = ReadShader(resource, ReadPointer(pointers, entry * 8), embedded, used);
        if (used.Count != embedded.Count)
            throw new InvalidDataException("The drawable has embedded textures without sampler references. OpenFormats has no entry for those textures.");
        return shaders;
    }

    static Dictionary<ulong, Texture> ReadEmbeddedTextures(Rsc7Resource resource, ulong pointer)
    {
        var result = new Dictionary<ulong, Texture>();
        if (pointer == 0)
            return result;

        var header = resource.Resolve(pointer, 0x40);
        int count = ReadUInt16(header, 0x38);
        if (ReadUInt16(header, 0x28) != count)
            throw new InvalidDataException("The embedded texture dictionary has inconsistent arrays.");
        var pointers = ResolveArray(resource, ReadPointer(header, 0x30), (uint)count, 8);
        var hashes = ResolveArray(resource, ReadPointer(header, 0x20), (uint)count, 4);
        var dictionary = TextureDictionary.Read(resource, pointer);
        if (dictionary.IsGen9)
            throw new InvalidDataException("Legacy drawable export does not support Enhanced embedded textures.");
        var usedHashes = new HashSet<uint>();
        for (int index = 0; index < count; index++)
        {
            var texture = dictionary.Textures[index];
            uint hash = GtaHash.Joaat(texture.Name);
            if (hash != ReadUInt32(hashes, index * 4) || !usedHashes.Add(hash) ||
                !result.TryAdd(ReadPointer(pointers, index * 8), texture))
                throw new InvalidDataException($"The embedded texture '{texture.Name}' has an ambiguous or mismatched dictionary key.");
        }
        return result;
    }

    static StaticDrawableShader ReadShader(Rsc7Resource resource, ulong pointer, Dictionary<ulong, Texture> embedded,
        HashSet<ulong> used)
    {
        var header = resource.Resolve(pointer, 0x30);
        uint preset = ReadUInt32(header, 0x18);
        uint shader = ReadUInt32(header, 0x08);
        var definition = StaticDrawableFormats.Shaders.FirstOrDefault(item => item.PresetHash == preset && item.ShaderHash == shader);
        if (definition == null)
            throw new InvalidDataException($"Shader preset 0x{preset:X8} (shader 0x{shader:X8}) is unsupported by static openFormats export.");

        int count = header[0x10];
        if (header[0x11] != definition.RenderBucket)
            throw new InvalidDataException($"The shader '{definition.Preset}' has an unsupported render bucket.");

        int hashOffset = ReadUInt16(header, 0x14);
        uint storageSize = ReadUInt16(header, 0x16);
        if (hashOffset < count * 16 || storageSize < hashOffset + count * 4)
            throw new InvalidDataException($"The shader '{definition.Preset}' has an invalid parameter table.");
        var parameters = ResolveArray(resource, ReadPointer(header, 0), storageSize, 1);
        var values = new StaticDrawableShaderValue[definition.Parameters.Count];
        var seen = new bool[definition.Parameters.Count];
        int samplers = 0;
        for (int entry = 0; entry < count; entry++)
        {
            uint hash = ReadUInt32(parameters, hashOffset + entry * 4);
            int offset = entry * 16;
            if (parameters[offset] == 0)
                samplers++;
            // Like OpenIV's exporter, parameters the preset
            // does not describe have no openFormats field and are left out.
            int slot = FindParameter(definition, hash);
            if (slot < 0)
                continue;
            if (seen[slot])
                throw new InvalidDataException($"The shader '{definition.Preset}' repeats parameter 0x{hash:X8}.");
            var parameter = definition.Parameters[slot];
            if (parameters[offset] != (parameter.IsSampler ? 0 : 1) || parameters[offset + 1] != parameter.Register)
                throw new InvalidDataException($"Shader parameter '{parameter.Name}' in '{definition.Preset}' has an unsupported layout.");

            ulong value = ReadPointer(parameters, offset + 8);
            values[slot] = parameter.IsSampler
                ? new StaticDrawableShaderValue(Vector4.Zero, ReadTextureReference(resource, value, embedded, used))
                : new StaticDrawableShaderValue(ReadShaderVector(resource, value, parameter));
            seen[slot] = true;
        }
        if (header[0x27] != samplers)
            throw new InvalidDataException($"The shader '{definition.Preset}' has an inconsistent texture count.");
        for (int slot = 0; slot < values.Length; slot++)
        {
            if (seen[slot])
                continue;
            var parameter = definition.Parameters[slot];
            if (!parameter.IsOptional)
                throw new InvalidDataException($"The shader '{definition.Preset}' lacks its required parameter '{parameter.Name}'.");
            values[slot] = parameter.IsSampler
                ? new StaticDrawableShaderValue(default, parameter.DefaultTexture is null or "*NULL*" ? null : new(parameter.DefaultTexture))
                : new StaticDrawableShaderValue(parameter.DefaultValue!.Value);
        }
        return new StaticDrawableShader(definition, values);
    }

    static int FindParameter(StaticDrawableShaderDefinition definition, uint hash)
    {
        for (int index = 0; index < definition.Parameters.Count; index++)
            if (definition.Parameters[index].Hash == hash)
                return index;
        return -1;
    }

    static Vector4 ReadShaderVector(Rsc7Resource resource, ulong pointer, StaticDrawableShaderParameter parameter)
    {
        var data = resource.Resolve(pointer, 16);
        var value = ReadVector4(data, 0);
        if (parameter.Components is < 1 or > 4 ||
            (parameter.Components < 2 && value.Y != 0) ||
            (parameter.Components < 3 && value.Z != 0) ||
            (parameter.Components < 4 && value.W != 0))
            throw new InvalidDataException($"Shader parameter '{parameter.Name}' contains values outside its declared components.");
        return value;
    }

    static StaticDrawableTextureReference? ReadTextureReference(Rsc7Resource resource, ulong pointer,
        Dictionary<ulong, Texture> embedded, HashSet<ulong> used)
    {
        if (!IsAssigned(pointer))
            return null;
        if (embedded.TryGetValue(pointer, out var texture))
        {
            if (texture.RawBlock is not { Length: 0x90 } block ||
                ReadUInt16(block, 0x54) != 1 || !TextureDictionary.ReadLegacyMetadata(texture).Regular)
                throw new InvalidDataException($"The embedded texture '{texture.Name}' is not a supported regular 2D texture.");
            used.Add(pointer);
            return new StaticDrawableTextureReference(texture.Name, texture);
        }

        var reference = resource.Resolve(pointer, 0x50);
        ulong namePointer = ReadPointer(reference, 0x28);
        // An external grcTextureReference has no pixel payload. Same-named entries in the embedded
        // dictionary stay distinct unless the sampler points at their actual texture objects.
        if (ReadUInt16(reference, 0x30) != 1 || reference[0x32] != 2 || !IsAssigned(namePointer))
            throw new InvalidDataException("A shader sampler refers to an unsupported texture object outside its embedded dictionary.");
        string name = resource.ReadString(namePointer);
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidDataException("A shader sampler's external texture reference is missing a name.");
        return new StaticDrawableTextureReference(name);
    }

    static StaticDrawableModel ReadModel(Rsc7Resource resource, ulong pointer, StaticDrawableShader[] shaders)
    {
        var model = resource.Resolve(pointer, ModelSize);
        int count = ReadUInt16(model, 0x10);
        byte boneCount = model[0x28];
        bool skinned = model[0x29] == 1;
        if (model[0x29] > 1 || model[0x2D] != model[0x29] || model[0x2A] != 0 || (!skinned && boneCount != 0))
            throw new InvalidDataException("The drawable mesh has an unsupported skinning header.");
        if (ReadUInt16(model, 0x2E) != count)
            throw new InvalidDataException("The drawable mesh has inconsistent geometry arrays.");

        var pointers = ResolveArray(resource, ReadPointer(model, 0x08), (uint)count, 8);
        var shaderMapping = ResolveArray(resource, ReadPointer(model, 0x20), (uint)count, 2);
        int boundsCount = count > 1 ? count + 1 : count;
        var boundsData = ResolveArray(resource, ReadPointer(model, 0x18), (uint)boundsCount, 0x20);
        var bounds = new StaticDrawableBounds[boundsCount];
        for (int box = 0; box < bounds.Length; box++)
        {
            int offset = box * 0x20;
            var min = ReadVector3(boundsData, offset);
            var max = ReadVector3(boundsData, offset + 0x10);
            if (min.X > max.X || min.Y > max.Y || min.Z > max.Z)
                throw new InvalidDataException("The drawable mesh has an invalid geometry bounding box.");
            bounds[box] = new StaticDrawableBounds(min, max);
        }
        var geometries = new StaticDrawableGeometry[count];
        for (int geometry = 0; geometry < count; geometry++)
        {
            int shader = ReadUInt16(shaderMapping, geometry * 2);
            if (shader >= shaders.Length)
                throw new InvalidDataException("Drawable geometry refers to a shader outside the shader table.");
            geometries[geometry] = ReadGeometry(resource, ReadPointer(pointers, geometry * 8), shader, shaders[shader].Definition, skinned);
        }
        return new StaticDrawableModel(model[0x2B], model[0x2C], bounds, geometries) { Skinned = skinned, BoneCount = boneCount };
    }

    static StaticDrawableGeometry ReadGeometry(Rsc7Resource resource, ulong pointer, int shader,
        StaticDrawableShaderDefinition definition, bool skinned)
    {
        var geometry = resource.Resolve(pointer, GeometrySize);
        for (int slot = 1; slot < 4; slot++)
            if (IsAssigned(ReadPointer(geometry, 0x18 + slot * 8)) || IsAssigned(ReadPointer(geometry, 0x38 + slot * 8)))
                throw new InvalidDataException("Export of geometry with multiple vertex or index buffers is unsupported.");

        var vb = resource.Resolve(ReadPointer(geometry, 0x18), 0x38);
        var ib = resource.Resolve(ReadPointer(geometry, 0x38), 0x18);
        var declaration = resource.Resolve(ReadPointer(vb, 0x30), 0x10);
        byte flags = vb[0x0B];
        if ((flags & ~SupportedVertexBufferFlags) != 0)
            throw new InvalidDataException("The geometry has unsupported vertex buffer flags.");
        uint mask = ReadUInt32(declaration, 0);
        var layout = StaticDrawableFormats.FindLayout(mask);
        if (layout == null || ReadUInt16(vb, 8) != layout.Stride || geometry[0x70] != layout.Stride ||
            ReadUInt16(declaration, 4) != layout.Stride || declaration[7] != layout.ElementCount ||
            BinaryPrimitives.ReadUInt64LittleEndian(declaration[8..]) != StaticDrawableVertexLayout.ComponentTypes)
            throw new InvalidDataException($"The vertex declaration 0x{mask:X} is unsupported by openFormats export.");
        if (!definition.Layouts.Contains(layout))
            throw new InvalidDataException($"The shader '{definition.Preset}' does not admit vertex declaration '{layout.Name}'.");
        if (layout.Skinned != skinned)
            throw new InvalidDataException($"Vertex declaration '{layout.Name}' does not match the model's skinning.");

        ushort[] boneIds = [];
        int boneIdCount = ReadUInt16(geometry, 0x72);
        if (!skinned && (ReadPointer(geometry, 0x68) != 0 || boneIdCount != 0))
            throw new InvalidDataException("An unskinned geometry carries a bone mapping.");
        if (skinned)
        {
            if (!IsAssigned(ReadPointer(geometry, 0x68)) || boneIdCount == 0)
                throw new InvalidDataException("Skinning data is present in vertex buffer, but bone mapping does not exist.");
            var mapping = ResolveArray(resource, ReadPointer(geometry, 0x68), (uint)boneIdCount, 2);
            boneIds = new ushort[boneIdCount];
            for (int index = 0; index < boneIds.Length; index++)
                boneIds[index] = ReadUInt16(mapping, index * 2);
        }

        uint vertexCount = ReadUInt32(vb, 0x18);
        uint indexCount = ReadUInt32(ib, 0x08);
        uint faceCount = ReadUInt32(geometry, 0x5C);
        if (vertexCount == 0 || vertexCount > ushort.MaxValue || vertexCount != ReadUInt16(geometry, 0x60) ||
            geometry[0x62] != 3 || indexCount < 3 || indexCount % 3 != 0 ||
            indexCount != ReadUInt32(geometry, 0x58) || faceCount != indexCount / 3)
            throw new InvalidDataException("The drawable geometry is not a consistent indexed triangle list.");

        var vertexData = ResolveArray(resource, ReadPointer(vb, 0x10), vertexCount, layout.Stride);
        var indexData = ResolveArray(resource, ReadPointer(ib, 0x10), indexCount, 2);
        var vertices = new StaticDrawableVertex[vertexCount];
        for (int vertex = 0; vertex < vertices.Length; vertex++)
        {
            vertices[vertex] = StaticDrawableVertexData.Read(vertexData.Slice(vertex * layout.Stride, layout.Stride), layout);
            uint blend = vertices[vertex].BlendIndices;
            // A third index of 255 marks raw indices that openFormats writes without the mapping.
            if (skinned && (byte)(blend >> 16) != byte.MaxValue &&
                Math.Max(Math.Max((byte)blend, (byte)(blend >> 8)), Math.Max((byte)(blend >> 16), (byte)(blend >> 24))) >= boneIds.Length)
                throw new InvalidDataException("A vertex blend index is outside the geometry's bone mapping.");
        }
        var indices = new ushort[indexCount];
        for (int index = 0; index < indices.Length; index++)
        {
            indices[index] = ReadUInt16(indexData, index * 2);
            if (indices[index] >= vertices.Length)
                throw new InvalidDataException("Drawable triangle index is outside its vertex buffer.");
        }
        return new StaticDrawableGeometry(shader, vertices, indices) { VertexBufferFlags = flags, Layout = layout, BoneIds = boneIds };
    }

    static ReadOnlySpan<byte> ReadLodModels(Rsc7Resource resource, ulong pointer)
    {
        if (pointer == 0)
            return [];
        var list = resource.Resolve(pointer, 0x10);
        return ResolveArray(resource, ReadPointer(list, 0), ReadUInt16(list, 8), 8);
    }

    static ReadOnlySpan<byte> ResolveArray(Rsc7Resource resource, ulong pointer, uint count, int stride)
    {
        if (count == 0)
            return [];
        var remaining = resource.ResolveToEnd(pointer);
        if (count > remaining.Length / stride)
            throw new InvalidDataException($"Drawable array at 0x{pointer:X} extends past its segment.");
        return remaining[..((int)count * stride)];
    }

    static bool IsAssigned(ulong pointer) => pointer != 0 && pointer != ulong.MaxValue;
    static ulong ReadPointer(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt64LittleEndian(bytes[offset..]);
    static uint ReadUInt32(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
    static ushort ReadUInt16(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(bytes[offset..]);
    static float ReadFloat(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadSingleLittleEndian(bytes[offset..]);

    static float ReadFinite(ReadOnlySpan<byte> bytes, int offset)
    {
        float value = ReadFloat(bytes, offset);
        if (!float.IsFinite(value))
            throw new InvalidDataException("The drawable contains a non-finite scalar or vector coordinate.");
        return value;
    }

    static Vector3 ReadVector3(ReadOnlySpan<byte> bytes, int offset) =>
        new(ReadFinite(bytes, offset), ReadFinite(bytes, offset + 4), ReadFinite(bytes, offset + 8));

    static Vector4 ReadVector4(ReadOnlySpan<byte> bytes, int offset) =>
        new(ReadVector3(bytes, offset), ReadFinite(bytes, offset + 12));

    static Vector4 ReadLodBound(ReadOnlySpan<byte> bytes, int offset)
    {
        float w = ReadFloat(bytes, offset + 12);
        if (float.IsInfinity(w))
            throw new InvalidDataException("The drawable bounds contain an infinite W component.");
        return new Vector4(ReadVector3(bytes, offset), w);
    }
}
