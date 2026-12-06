using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.MaxPayne3;

/// <summary>Reads the mesh levels of a Max Payne 3 PC drawable, drawable dictionary, or intact fragment.</summary>
public static partial class MaxPayneDrawable
{
    public const uint ResourceType = 0x90;
    public const uint FragmentResourceType = 0x95;
    const uint Root = 0x50000000;

    public static IReadOnlyList<Drawable> LoadAll(byte[] file, string fileName) => LoadAll(file, fileName, resolveName: null);

    public static IReadOnlyList<Drawable> LoadAll(byte[] file, string fileName, Func<uint, string?>? resolveName)
    {
        string extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (extension is not (".wdr" or ".wdd" or ".wft"))
            throw new ArgumentException("Expected a Max Payne 3 WDR, WDD or WFT file name.", nameof(fileName));
        uint type = extension == ".wft" ? FragmentResourceType : ResourceType;
        if (file.Length < 12 || Word(file, 0) != Rsc5Resource.Magic || Word(file, 4) != type)
            throw new InvalidDataException($"Max Payne 3 PC {extension[1..].ToUpperInvariant()} files use RSC5 resource type {type}.");
        var (system, graphics) = Rsc5Resource.ReadSegments(file);

        var reader = new Reader(system, graphics);
        string name = Path.GetFileNameWithoutExtension(fileName);
        IReadOnlyList<Drawable> models = extension switch
        {
            ".wdd" => reader.ReadDictionary(resolveName: resolveName),
            ".wft" => [reader.ReadFragmentDrawable(name)],
            _ => [reader.ReadDrawable(Root, name)],
        };
        if (!models.Any(model => HasGeometry(model) || model.Parts.Concat(model.DamagedParts).Any(part => HasGeometry(part.Drawable))))
            throw new InvalidDataException("The drawable has no displayable geometry.");
        return models;
    }

    static bool HasGeometry(Drawable drawable) => drawable.Lods.Any(lod => lod.Count != 0);

    /// <summary>Reads the displayable textures in a Max Payne 3 PC WTD resource.</summary>
    public static TextureDictionary LoadTextures(byte[] file) => LoadTextures(file, out _);

    /// <summary>Reads a PC WTD and reports unsupported or unreadable dictionary entries.</summary>
    public static TextureDictionary LoadTextures(byte[] file, out IReadOnlyList<string> issues)
    {
        var (system, graphics) = Rsc5Resource.ReadSegments(file);
        if (Word(file, 4) != MaxPayneTextureDictionaryWriter.ResourceType)
            throw new InvalidDataException($"Max Payne 3 PC textures use RSC5 resource type {MaxPayneTextureDictionaryWriter.ResourceType}.");
        var errors = new List<string>();
        var dictionary = new Reader(system, graphics).ReadTextures(Root, errors);
        issues = errors;
        return dictionary;
    }

    sealed partial class Reader(ReadOnlyMemory<byte> system, ReadOnlyMemory<byte> graphics)
    {
        // Byte widths from the 32-bit PC D3D9 vertex declaration table.
        static readonly int[] FieldWidths = [2, 4, 6, 8, 4, 8, 12, 16, 4, 4, 4, 0, 0, 0, 4, 8];

        public IReadOnlyList<Drawable> ReadDictionary(uint address = Root, Func<uint, string?>? resolveName = null,
            List<string>? issues = null, bool useRigidPose = false)
        {
            var dictionary = Resolve(address, 0x20);
            int count = Half(dictionary, 0x1C);
            if (Half(dictionary, 0x14) != count)
                throw new InvalidDataException("The Max Payne 3 drawable dictionary arrays are inconsistent.");
            var hashes = ResolveArray(Word(dictionary, 0x10), count, 4);
            var pointers = ResolveArray(Word(dictionary, 0x18), count, 4);
            var entries = new List<Drawable>(count);
            for (int i = 0; i < count; i++)
            {
                uint pointer = Word(pointers, i * 4);
                if (!Assigned(pointer))
                    continue;
                uint hash = Word(hashes, i * 4);
                string name = resolveName?.Invoke(hash) ?? $"0x{hash:X8}";
                try
                {
                    var drawable = ReadDrawable(pointer, name, useRigidPose);
                    if (issues != null && !HasGeometry(drawable))
                        issues.Add($"{name}: The drawable has no displayable geometry.");
                    else
                        entries.Add(drawable);
                }
                catch (Exception error) when (issues != null && error is InvalidDataException or OverflowException)
                {
                    issues.Add($"{name}: {error.Message}");
                }
            }
            return entries;
        }

        public Drawable ReadDrawable(uint pointer, string name, bool useRigidPose = false, bool useOwnShaders = true,
            bool readVehicleSkeleton = false)
        {
            // OpenIV serializes object data after the Delphi VMT pointer.
            var data = Resolve(pointer, 0x50);
            uint shaderGroup = Word(data, 8);
            var shaders = useOwnShaders && Assigned(shaderGroup) ? Resolve(shaderGroup, 0x10) : [];
            uint textureDictionary = shaders.IsEmpty ? 0 : Word(shaders, 4);
            uint skeletonPointer = Word(data, 0x0C);
            var pose = useRigidPose ? ReadBonePose(skeletonPointer) : [];
            var result = new Drawable
            {
                Name = name,
                BoundsMin = Vector(data[0x20..]),
                BoundsMax = Vector(data[0x30..]),
                EmbeddedTextures = Assigned(textureDictionary) ? ReadTextures(textureDictionary) : null,
                Skeleton = readVehicleSkeleton ? ReadVehicleSkeleton(skeletonPointer, pose) : null,
            };
            ReadShaders(shaders, result.Shaders);
            Matrix4x4[]? skinPose = null;
            Func<Matrix4x4[]>? getSkinPose = Assigned(skeletonPointer) ? GetSkinPose : null;
            for (int lod = 0; lod < result.Lods.Length; lod++)
            {
                uint models = Word(data, 0x40 + lod * 4);
                if (Assigned(models))
                    ReadModels(models, result.Lods[lod], pose, getSkinPose, retainVehicleSkin: result.Skeleton != null);
            }
            return result;

            Matrix4x4[] GetSkinPose() => skinPose ??= ReadSkinPose(skeletonPointer, pose);
        }

        void ReadShaders(ReadOnlySpan<byte> group, List<DrawableShader> output)
        {
            if (group.IsEmpty)
                return;
            var shaders = ResolveArray(Word(group, 8), Half(group, 0x0C), 4);
            for (int i = 0; i < shaders.Length; i += 4)
            {
                uint shaderPointer = Word(shaders, i);
                if (!Assigned(shaderPointer))
                {
                    output.Add(new DrawableShader());
                    continue;
                }
                var shader = Resolve(shaderPointer, 0x1C);
                var material = new DrawableShader { NameHash = Word(shader, 4), PresetHash = Word(shader, 0x10) };
                ReadSamplers(shader, material);
                output.Add(material);
            }
        }

        void ReadSamplers(ReadOnlySpan<byte> shader, DrawableShader material)
        {
            int count = shader[0x1B];
            if (count == 0)
                return;
            int hashOffset = Half(shader, 0x0C);
            if (count > shader[8] || hashOffset < count * 12)
                throw new InvalidDataException("The Max Payne 3 shader parameter table is inconsistent.");
            var parameters = Resolve(Word(shader, 0), hashOffset + count * 4);
            for (int index = 0; index < count; index++)
            {
                uint texture = Word(parameters, index * 12 + 8);
                if (!Assigned(texture))
                    continue;
                string name = ReadTextureName(texture);
                if (name.Length != 0)
                    material.Textures.TryAdd(Word(parameters, hashOffset + index * 4), name);
            }
        }

        public TextureDictionary ReadTextures(uint pointer, List<string>? issues = null, Dictionary<uint, Texture>? byPointer = null)
        {
            var dictionary = Resolve(pointer, 0x20);
            int count = Half(dictionary, 0x1C);
            var pointers = ResolveArray(Word(dictionary, 0x18), count, 4);
            ReadOnlySpan<byte> hashes = [];
            if (issues != null)
            {
                if (Assigned(Word(dictionary, 8)))
                    issues.Add("This WTD refers to a parent texture dictionary.");
                if (Half(dictionary, 0x14) != count || Half(dictionary, 0x16) < count || Half(dictionary, 0x1E) < count)
                    issues.Add("The WTD texture and hash tables have inconsistent counts.");
                else
                {
                    try
                    {
                        hashes = ResolveArray(Word(dictionary, 0x10), count, 4);
                    }
                    catch (InvalidDataException error)
                    {
                        issues.Add($"The WTD name hash table could not be read. {error.Message}");
                    }
                }
            }
            var result = new TextureDictionary();
            for (int index = 0; index < pointers.Length; index += 4)
            {
                try
                {
                    uint texture = Word(pointers, index);
                    var entry = ReadTexture(texture, index / 4);
                    if (!hashes.IsEmpty && Word(hashes, index) != GtaHash.JoaatUtf16(entry.Name))
                        issues?.Add($"Texture {index / 4 + 1} ({entry.Name}) has a stored hash that differs from its name.");
                    if (byPointer != null && !byPointer.TryAdd(texture, entry))
                        issues?.Add($"Texture {index / 4 + 1} ({entry.Name}) repeats a dictionary pointer.");
                    result.Textures.Add(entry);
                }
                catch (Exception error) when (error is InvalidDataException or OverflowException)
                {
                    issues?.Add($"Texture {index / 4 + 1}: {error.Message}");
                }
            }
            return result;
        }

        Texture ReadTexture(uint pointer, int index)
        {
            var data = Resolve(pointer, MaxPayneTextureDictionaryWriter.TextureRecordSize);
            uint pixelFormat = Word(data, 0x28);
            var format = (TextureFormat)pixelFormat;
            int width = Half(data, 0x20), height = Half(data, 0x22);
            int levels = data[0x2D];
            string name = ReadTextureName(pointer);
            if (name.Length == 0)
                name = $"Texture {index + 1}";
            bool cube = data[0x2C] == 1;
            bool volume = data[0x2C] == 3;
            int depth = Half(data, 0x24);
            int surfaces = cube ? Half(data, 0x0E) + 1 : 1;
            if (cube && (surfaces != 6 || width != height || depth != 1))
                throw new InvalidDataException($"{name} must be a square cubemap with six faces.");
            if (!Texture.IsKnownFormat(pixelFormat))
                throw new InvalidDataException($"{name} uses unsupported pixel format 0x{pixelFormat:X8}.");
            if (width is 0 or > 16384 || height is 0 or > 16384 ||
                levels < 1 || levels > BitOperations.Log2((uint)Math.Max(width, height)) + 1)
                throw new InvalidDataException($"{name} has invalid dimensions or mip levels.");
            if (volume && (Math.Min(Math.Min(width, height), depth) >> (levels - 1)) == 0)
                throw new InvalidDataException($"{name} has a volume mip with an empty dimension.");

            // The stored pitch is bytes per pixel row, including for block-compressed formats.
            int blockHeight = format is TextureFormat.DXT1 or TextureFormat.DXT3 or TextureFormat.DXT5 or
                TextureFormat.ATI1 or TextureFormat.ATI2 or TextureFormat.BC7 ? 4 : 1;
            int storedStride = Half(data, 0x26);
            Span<(int PackedPitch, int StoredPitch, int Rows, int Slices)> mips = stackalloc (int, int, int, int)[levels];
            int packedSize = 0, storedSize = 0;
            for (int level = 0; level < levels; level++)
            {
                int rows = (Math.Max(1, height >> level) + blockHeight - 1) / blockHeight;
                int pitch = Texture.ComputeStride(format, Math.Max(1, width >> level)) * blockHeight;
                int storedPitch = Math.Max(pitch, (storedStride >> level) * blockHeight);
                int slices = volume ? depth >> level : 1;
                if (volume && storedPitch * rows != (storedStride >> level) * (height >> level))
                    throw new InvalidDataException($"{name} has a volume mip that does not match the native pitch.");
                mips[level] = (pitch, storedPitch, rows, slices);
                packedSize = checked(packedSize + pitch * rows * slices);
                storedSize = checked(storedSize + storedPitch * rows * slices);
            }
            var source = Resolve(Word(data, 0x50), checked(storedSize * surfaces));
            var image = new byte[checked(packedSize * surfaces)];
            var destination = image.AsSpan();
            // PC cubemaps store one complete mip chain per face in D3D face order.
            for (int surface = 0; surface < surfaces; surface++)
            {
                foreach (var (pitch, storedPitch, rows, slices) in mips)
                {
                    for (int row = 0; row < rows * slices; row++)
                    {
                        source[..pitch].CopyTo(destination);
                        source = source[storedPitch..];
                        destination = destination[pitch..];
                    }
                }
            }
            return new Texture
            {
                Name = name, Width = width, Height = height, Levels = levels,
                Stride = Texture.ComputeStride(format, width), Format = format, Data = image, RawBlock = data.ToArray(),
                SurfaceCount = surfaces, IsCubeMap = cube, VolumeDepth = volume ? depth : 0,
            };
        }

        string ReadTextureName(uint texture)
        {
            uint pointer = Word(Resolve(texture, 0x1C), 0x18);
            if (!Assigned(pointer))
                return "";
            var data = Resolve(pointer, length: null);
            int end = data[..Math.Min(4096, data.Length)].IndexOf((byte)0);
            if (end < 0)
                throw new InvalidDataException("A Max Payne 3 texture name has no terminator.");
            string name = Encoding.Latin1.GetString(data[..end]);
            return Path.GetFileNameWithoutExtension(name[(name.LastIndexOfAny(['/', '\\']) + 1)..]);
        }

        void ReadModels(uint pointer, List<DrawableGeometry> output, ReadOnlySpan<Matrix4x4> pose,
            Func<Matrix4x4[]>? getSkinPose, bool retainVehicleSkin)
        {
            var collection = Resolve(pointer, 8);
            var models = ResolveArray(Word(collection, 0), Half(collection, 4), 4);
            for (int i = 0; i < models.Length; i += 4)
            {
                uint modelPointer = Word(models, i);
                if (!Assigned(modelPointer))
                    continue;
                var model = Resolve(modelPointer, 0x1C);
                int binding = Half(model, 0x17);
                bool skinned = model[0x15] != 0;
                Matrix4x4? transform = !skinned && binding < pose.Length ? pose[binding] : null;
                int count = Half(model, 8);
                var pointers = ResolveArray(Word(model, 4), count, 4);
                uint mapPointer = Word(model, 0x10);
                var shaders = Assigned(mapPointer) ? ResolveArray(mapPointer, Math.Min(count, Half(model, 0x1A)), 2) : [];
                for (int index = 0; index < count; index++)
                {
                    uint geometry = Word(pointers, index * 4);
                    if (Assigned(geometry))
                        ReadGeometry(geometry, index * 2 < shaders.Length ? Half(shaders, index * 2) : 0, output,
                            transform, skinned ? getSkinPose : null, transform.HasValue ? binding : null, retainVehicleSkin);
                }
            }
        }

        void ReadGeometry(uint pointer, int shader, List<DrawableGeometry> output, Matrix4x4? transform,
            Func<Matrix4x4[]>? getSkinPose, int? rigidBoneIndex, bool retainVehicleSkin)
        {
            var mesh = Resolve(pointer, 0x40);
            if (Half(mesh, 0x36) is not (0 or 3))
                throw new InvalidDataException("The Max Payne 3 drawable uses a non-triangle primitive.");
            SkinPalette? skinPalette = null;
            for (int slot = 0; slot < 4; slot++)
            {
                uint vertexPointer = Word(mesh, 0x0C + slot * 4);
                uint indexPointer = Word(mesh, 0x1C + slot * 4);
                if (!Assigned(vertexPointer) || !Assigned(indexPointer))
                    continue;
                var vertices = Resolve(vertexPointer, 0x1C);
                var indices = Resolve(indexPointer, 0x0C);
                uint vertexCount = Word(vertices, 0x0C), indexCount = Word(indices, 4);
                if (vertexCount == 0 || indexCount == 0)
                    continue;
                uint declarationPointer = Word(vertices, 0x18);
                if (Word(mesh, 0x30) == 0 && Assigned(declarationPointer))
                    throw new InvalidDataException("This Max Payne 3 model has protected geometry.");
                int stride = Half(vertices, 4);
                if (stride == 0 || vertexCount > ushort.MaxValue + 1u || indexCount % 3 != 0 || indexCount > int.MaxValue / 2)
                    throw new InvalidDataException("A Max Payne 3 mesh has an invalid vertex stride or index count.");
                var declaration = Resolve(declarationPointer, 0x10);
                var data = ResolveMemory(Word(vertices, 0x10), checked((int)vertexCount * stride));
                var indexData = ResolveArray(Word(indices, 8), (int)indexCount, 2);
                var triangles = new ushort[(int)indexCount];
                for (int i = 0; i < triangles.Length; i++)
                {
                    triangles[i] = Half(indexData, i * 2);
                    if (triangles[i] >= vertexCount)
                        throw new InvalidDataException("A Max Payne 3 triangle references a missing vertex.");
                }
                var palette = getSkinPose != null && UsesPackedSkinning(declaration)
                    ? skinPalette ??= ReadSkinPalette(mesh, getSkinPose(), retainVehicleSkin)
                    : null;
                var geometry = ReadVertices(data, (int)vertexCount, stride, declaration, shader, triangles, transform, palette);
                geometry.RigidBoneIndex = rigidBoneIndex;
                output.Add(geometry);
            }
        }

        static DrawableGeometry ReadVertices(ReadOnlyMemory<byte> vertices, int count, int stride, ReadOnlySpan<byte> declaration,
            int shader, ushort[] triangles, Matrix4x4? transform, SkinPalette? skinPalette)
        {
            var data = vertices.Span;
            ReadOnlySpan<Matrix4x4> matrices = skinPalette?.Matrices;
            uint fields = Word(declaration, 0);
            ulong types = BinaryPrimitives.ReadUInt64LittleEndian(declaration[8..]);
            Span<int> offsets = stackalloc int[18];
            offsets.Fill(-1);
            bool wide = declaration[6] == 1;
            int declaredStride = wide ? ReadWideOffsets(fields, offsets) : ReadPackedOffsets(fields, types, offsets);
            if (offsets[0] < 0 || declaredStride > stride)
                throw new InvalidDataException("The Max Payne 3 vertex declaration does not fit its buffer.");
            int uv = -1;
            for (int field = 6; field < 14; field++)
            {
                if (offsets[field] < 0)
                    continue;
                uv = field;
                break;
            }
            bool normal = offsets[3] >= 0;
            int size = 12 + (normal ? 12 : 0) + (uv >= 0 ? 8 : 0);
            var normalized = new byte[count * size];
            for (int i = 0; i < count; i++)
            {
                var vertex = data.Slice(i * stride, stride);
                var target = normalized.AsSpan(i * size, size);
                var vertexTransform = matrices.IsEmpty ? transform :
                    BlendSkinTransform(vertex[offsets[1]..], vertex[offsets[2]..], matrices);
                var position = ReadVector(vertex[offsets[0]..], wide ? 7 : FieldType(types, 0));
                WriteVector(target, vertexTransform is { } matrix ? Vector3.Transform(position, matrix) : position);
                if (normal)
                {
                    var direction = ReadVector(vertex[offsets[3]..], wide ? 7 : FieldType(types, 3));
                    if (vertexTransform is { } rotation)
                        direction = Vector3.TransformNormal(direction, rotation);
                    if (!matrices.IsEmpty && direction.LengthSquared() > 0)
                        direction = Vector3.Normalize(direction);
                    WriteVector(target[12..], direction);
                }
                if (uv >= 0)
                {
                    var texCoord = ReadUv(vertex[offsets[uv]..], wide ? 7 : FieldType(types, uv));
                    WriteFloat(target[^8..], texCoord.X);
                    WriteFloat(target[^4..], texCoord.Y);
                }
            }
            var result = new DrawableGeometry
            {
                ShaderIndex = shader, VertexCount = count, Stride = size,
                ComponentFlags = 1u | (normal ? 8u : 0u) | (uv >= 0 ? 64u : 0u),
                ComponentTypes = 6ul | (normal ? 6ul << 12 : 0ul) | (uv >= 0 ? 5ul << 24 : 0ul),
                Vertices = normalized, Indices = triangles,
            };
            if (!matrices.IsEmpty && skinPalette?.VehicleBones is { } bones)
            {
                var layout = new VehicleSkinLayout(stride, offsets[0], FieldType(types, 0), offsets[3], FieldType(types, 3),
                    offsets[1], offsets[2]);
                var palette = skinPalette.Matrices;
                result.PreviewBoneMask = (positions, visibility, normals) =>
                    ApplyVehicleSkinVisibility(vertices, layout, palette, bones, positions, visibility, normals);
            }
            return result;
        }

        static int ReadPackedOffsets(uint fields, ulong types, Span<int> offsets)
        {
            if ((fields & ~0x3FFFFu) != 0)
                throw new InvalidDataException("The Max Payne 3 vertex declaration has unknown fields.");
            int offset = 0;
            for (int field = 0; field < offsets.Length; field++)
            {
                if ((fields & (1u << field)) == 0)
                    continue;
                int width = FieldWidths[FieldType(types, field & 15)];
                if (width == 0)
                    throw new InvalidDataException("The Max Payne 3 vertex declaration has an unknown field type.");
                offsets[field] = offset;
                offset += width;
            }
            return offset;
        }

        static int ReadWideOffsets(uint fields, Span<int> offsets)
        {
            if ((fields & ~0x3FFFFu) != 0)
                throw new InvalidDataException("The Max Payne 3 vertex declaration has unknown fields.");
            ReadOnlySpan<int> order = [0, 3, 16, 17, 14, 15, 6, 7, 8, 9, 10, 11, 12, 13, 1, 2, 4, 5];
            int offset = 0;
            foreach (int field in order)
            {
                if ((fields & (1u << field)) == 0)
                    continue;
                offsets[field] = offset;
                offset += field is 2 or 4 or 5 ? 4 : 16;
            }
            return offset;
        }

        static Vector3 ReadVector(ReadOnlySpan<byte> bytes, int type) => type switch
        {
            2 or 3 => new Vector3(ReadHalfFloat(bytes), ReadHalfFloat(bytes[2..]), ReadHalfFloat(bytes[4..])),
            6 or 7 => Vector(bytes),
            10 => new Vector3(SignedTen(Word(bytes, 0)), SignedTen(Word(bytes, 0) >> 10), SignedTen(Word(bytes, 0) >> 20)),
            _ => throw new InvalidDataException($"Unsupported Max Payne 3 position or normal type {type}."),
        };

        static Vector2 ReadUv(ReadOnlySpan<byte> bytes, int type) => type switch
        {
            1 or 2 or 3 => new Vector2(ReadHalfFloat(bytes), ReadHalfFloat(bytes[2..])),
            5 or 6 or 7 => new Vector2(Float(bytes, 0), Float(bytes, 4)),
            14 or 15 => new Vector2(BinaryPrimitives.ReadInt16LittleEndian(bytes), BinaryPrimitives.ReadInt16LittleEndian(bytes[2..])),
            _ => throw new InvalidDataException($"Unsupported Max Payne 3 texture coordinate type {type}."),
        };

        ReadOnlySpan<byte> ResolveArray(uint pointer, int count, int width) => count == 0 ? [] : Resolve(pointer, checked(count * width));

        ReadOnlySpan<byte> Resolve(uint pointer, int? length) => ResolveMemory(pointer, length).Span;

        ReadOnlyMemory<byte> ResolveMemory(uint pointer, int? length)
        {
            var segment = (pointer >> 28) switch
            {
                5 => system,
                6 => graphics,
                _ => throw new InvalidDataException("A Max Payne 3 drawable pointer has an unknown segment."),
            };
            int offset = (int)(pointer & 0x0FFFFFFF);
            if (offset > segment.Length || length > segment.Length - offset)
                throw new InvalidDataException("A Max Payne 3 drawable pointer exceeds its segment.");
            return length.HasValue ? segment.Slice(offset, length.Value) : segment[offset..];
        }
    }

    static bool Assigned(uint pointer) => pointer is not (0 or uint.MaxValue);
    static uint Word(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    static ushort Half(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
    static float Float(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadSingleLittleEndian(data[offset..]);
    static float ReadHalfFloat(ReadOnlySpan<byte> data) => (float)BinaryPrimitives.ReadHalfLittleEndian(data);
    static float SignedTen(uint value) => Math.Max(-1, ((int)(value << 22) >> 22) / 511f);
    static int FieldType(ulong types, int field) => (int)(types >> (field * 4) & 0xF);
    static Vector3 Vector(ReadOnlySpan<byte> data) => new(Float(data, 0), Float(data, 4), Float(data, 8));

    static void WriteVector(Span<byte> bytes, Vector3 value)
    {
        WriteFloat(bytes, value.X);
        WriteFloat(bytes[4..], value.Y);
        WriteFloat(bytes[8..], value.Z);
    }

    static void WriteFloat(Span<byte> bytes, float value)
    {
        if (!float.IsFinite(value))
            throw new InvalidDataException("A Max Payne 3 mesh contains a non-finite coordinate.");
        BinaryPrimitives.WriteSingleLittleEndian(bytes, value);
    }
}
