using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.GtaIv;

/// <summary>The renderable portion of a GTA IV or EFLC PC fragment resource.</summary>
public static partial class WftFragment
{
    public const uint ResourceType = 0x70;

    public static IReadOnlyList<string> SharedVehicleTextureNames { get; } = Array.AsReadOnly<string>(
        ["vehshare.wtd", "vehshare_truck.wtd"]);

    public static Drawable Load(byte[] file, string fileName) =>
        OpenFragment(file).ReadFragment(Path.GetFileNameWithoutExtension(fileName));

    public static Drawable Load(byte[] file, string fileName, out WftCollisionData collisions)
    {
        var reader = OpenFragment(file);
        var drawable = reader.ReadFragment(Path.GetFileNameWithoutExtension(fileName));
        collisions = reader.ReadCollisions(drawable.Skeleton);
        return drawable;
    }

    static Reader OpenFragment(byte[] file)
    {
        if (file.Length >= 8 && Word(file, 0) == Rsc5Resource.Magic && Word(file, 4) != ResourceType)
            throw new InvalidDataException($"GTA IV PC fragments use RSC5 resource type {ResourceType}.");
        var (system, graphics) = Rsc5Resource.ReadSegments(file);
        return new Reader(system, graphics);
    }

    sealed partial class Reader(ReadOnlyMemory<byte> system, ReadOnlyMemory<byte> graphics)
    {
        // The PC vertex declaration encodes four bits per semantic in the same order as the model viewer.
        static readonly int[] VertexFieldSizes = [4, 4, 4, 8, 4, 8, 12, 16, 4, 4, 4];
        static readonly int[] DisplayFields = [0, 1, 2, 3, 6];
        readonly Dictionary<uint, (TextureDictionary? Textures, IReadOnlyList<DrawableShader> Shaders)> materials = [];

        public Drawable ReadFragment(string fileName)
        {
            // RSC5 records omit the four-byte Delphi VMT used in the OpenIV classes.
            var root = Resolve(0x50000000, 0x20C);
            uint primaryPointer = Word(root, 0xB4);
            uint childPointer = Word(root, 0xD4);
            int childCount = root[0x1F3];
            string name = ReadName(Word(root, 0xB0), fileName);
            if (name.StartsWith("pack:/", StringComparison.OrdinalIgnoreCase))
                name = name[6..];
            var drawable = primaryPointer == 0 ? new Drawable { Name = name } : ReadDrawable(primaryPointer, name);
            var childGroups = new int[childCount];
            Array.Fill(childGroups, -1);
            drawable.FragmentGroups = ReadGroups(Word(root, 0xD0), root[0x1F2], childGroups);
            if (childCount != 0)
            {
                var children = Resolve(childPointer, childCount * 4);
                for (int i = 0; i < childCount; i++)
                {
                    uint pointer = Word(children, i * 4);
                    if (pointer == 0)
                        continue;
                    var child = Resolve(pointer, 0x98);
                    uint normal = Word(child, 0x90);
                    uint damaged = Word(child, 0x94);
                    if (normal == 0 && damaged == 0)
                        continue;
                    int boneIndex = Half(child, 0x0E);
                    var bone = drawable.Skeleton is { } skeleton && boneIndex < skeleton.Bones.Count ? skeleton.Bones[boneIndex] : null;
                    string partName = bone?.Name ?? $"Part {i + 1}";
                    Matrix4x4 transform = bone?.Global ?? Matrix4x4.Identity;
                    if (normal != 0)
                        AddPart(drawable.Parts, normal, partName, transform, boneIndex, i, childGroups[i]);
                    if (damaged != 0)
                        AddPart(drawable.DamagedParts, damaged, partName, transform, boneIndex, i, childGroups[i]);
                }
            }
            if (drawable.DamagedParts.Count != 0)
            {
                var replaced = drawable.DamagedParts.Select(part => part.SourceIndex).ToHashSet();
                foreach (var part in drawable.Parts.Where(part => !replaced.Contains(part.SourceIndex)))
                    drawable.DamagedParts.Add(part with { });
            }
            if (!HasMeshes(drawable) && drawable.Parts.Count == 0 && drawable.DamagedParts.Count == 0)
                throw new InvalidDataException("This WFT does not contain displayable geometry.");
            return drawable;
        }

        void AddPart(List<DrawablePart> output, uint pointer, string name, Matrix4x4 transform,
            int boneIndex, int sourceIndex, int groupIndex)
        {
            var part = ReadDrawable(pointer, name);
            if (HasMeshes(part))
                output.Add(new DrawablePart(part, transform, name) { BoneIndex = boneIndex, SourceIndex = sourceIndex, GroupIndex = groupIndex });
        }

        static bool HasMeshes(Drawable drawable) => drawable.Lods.Any(lod => lod.Count > 0);

        DrawableFragmentGroup[] ReadGroups(uint pointer, int count, Span<int> childGroups)
        {
            if (count == 0)
                return [];
            var pointers = Resolve(pointer, count * 4);
            var result = new DrawableFragmentGroup[count];
            for (int i = 0; i < count; i++)
            {
                var group = Resolve(Word(pointers, i * 4), 0x148);
                result[i] = new DrawableFragmentGroup(ReadNullTerminated(group.Slice(0x11C, 44)), group[0x10D]);
                int firstChild = group[0x10E], end = Math.Min(firstChild + group[0x10F], childGroups.Length);
                for (int child = firstChild; child < end; child++)
                    childGroups[child] = i;
            }
            return result;
        }

        Drawable ReadDrawable(uint pointer, string name)
        {
            var data = Resolve(pointer, 0x50);
            uint shaderGroup = Word(data, 8);
            var (embedded, shaders) = ReadMaterials(shaderGroup);
            uint skeleton = Word(data, 0x0C);
            var result = new Drawable
            {
                Name = name,
                BoundsMin = Vector(data, 0x20),
                BoundsMax = Vector(data, 0x30),
                EmbeddedTextures = embedded,
                Skeleton = skeleton == 0 ? null : ReadSkeleton(skeleton),
            };
            result.Shaders.AddRange(shaders);
            for (int lod = 0; lod < result.Lods.Length; lod++)
            {
                uint models = Word(data, 0x40 + lod * 4);
                if (models != 0)
                    ReadLod(models, result.Lods[lod]);
            }
            return result;
        }

        (TextureDictionary? Textures, IReadOnlyList<DrawableShader> Shaders) ReadMaterials(uint pointer)
        {
            if (pointer == 0)
                return (null, []);
            if (materials.TryGetValue(pointer, out var cached))
                return cached;
            var data = Resolve(pointer, 0x10);
            uint textures = Word(data, 4);
            var embedded = textures == 0 ? null : WtdTextureDictionary.ReadDictionary(system.Span, graphics.Span, textures).Dictionary;
            var shaders = new List<DrawableShader>();
            ReadShaders(shaders, Word(data, 8), Half(data, 0x0C));
            materials.Add(pointer, (embedded, shaders));
            return (embedded, shaders);
        }

        Skeleton ReadSkeleton(uint pointer)
        {
            var header = Resolve(pointer, 0x28);
            int count = Half(header, 0x14);
            var skeleton = new Skeleton();
            if (count == 0)
                return skeleton;
            uint bonesPointer = Word(header, 0);
            var data = Resolve(bonesPointer, count * IvBoneSize);
            uint parentsPointer = Word(header, 4);
            var parents = parentsPointer == 0 ? ReadOnlySpan<byte>.Empty : Resolve(parentsPointer, count * 4);
            for (int i = 0; i < count; i++)
            {
                var bone = data.Slice(i * IvBoneSize, IvBoneSize);
                int parent = ReadParent(bonesPointer, bone, parents, i);
                var q = new Quaternion(Float(bone, 0x40), Float(bone, 0x44), Float(bone, 0x48), Float(bone, 0x4C));
                float length = q.LengthSquared();
                var rotation = length > 0 && float.IsFinite(length) ? Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(q)) : Matrix4x4.Identity;
                var local = rotation * Matrix4x4.CreateTranslation(Vector(bone, 0x20));
                var global = parent < 0 ? local : local * skeleton.Bones[parent].Global;
                skeleton.Bones.Add(new Bone(ReadName(Word(bone, 0), $"Bone {i + 1}"), Half(bone, 0x16), parent, local) { Global = global });
            }
            return skeleton;
        }

        const int IvBoneSize = 0xE0;

        static int ReadParent(uint bonesPointer, ReadOnlySpan<byte> bone, ReadOnlySpan<byte> parents, int index)
        {
            uint parentPointer = Word(bone, 0x10);
            uint offset = parentPointer - bonesPointer;
            if (parentPointer >= bonesPointer && offset % IvBoneSize == 0 && offset / IvBoneSize < index)
                return (int)(offset / IvBoneSize);
            int parent = parents.IsEmpty ? -1 : unchecked((int)Word(parents, index * 4));
            return parent >= 0 && parent < index ? parent : -1;
        }

        void ReadShaders(List<DrawableShader> shaders, uint pointer, int count)
        {
            if (count == 0)
                return;
            var pointers = Resolve(pointer, count * 4);
            for (int index = 0; index < count; index++)
            {
                uint shaderPointer = Word(pointers, index * 4);
                if (shaderPointer == 0)
                {
                    shaders.Add(new DrawableShader());
                    continue;
                }
                var data = Resolve(shaderPointer, 0x4C);
                uint nameHash = Word(data, 0x28);
                var shader = new DrawableShader
                {
                    NameHash = nameHash != 0 ? nameHash : HashName(Word(data, 0x44)),
                    PresetHash = HashName(Word(data, 0x48)),
                };
                int parameterCount = Count(Word(data, 0x1C), 4096, "shader parameters");
                if (parameterCount != 0)
                {
                    var parameters = Resolve(Word(data, 0x14), parameterCount * 4);
                    var parameterTypes = Resolve(Word(data, 0x24), parameterCount);
                    var parameterNames = Resolve(Word(data, 0x34), parameterCount * 4);
                    for (int i = 0; i < parameterCount; i++)
                    {
                        uint parameter = Word(parameters, i * 4);
                        if ((parameterTypes[i] & 0x7F) != 0 || parameter == 0)
                            continue;
                        string name = ReadName(Word(Resolve(parameter, 0x18), 0x14), "");
                        int separator = name.LastIndexOfAny(['/', '\\']);
                        if (separator >= 0)
                            name = name[(separator + 1)..];
                        if (name.EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
                            name = name[..^4];
                        if (name.Length != 0)
                            shader.Textures.TryAdd(Word(parameterNames, i * 4), name);
                    }
                }
                shaders.Add(shader);
            }
        }

        uint HashName(uint pointer) => pointer == 0 ? 0 : GtaHash.Joaat(ReadName(pointer, ""));

        void ReadLod(uint pointer, List<DrawableGeometry> meshes)
        {
            var collection = Resolve(pointer, 8);
            int count = Half(collection, 4);
            if (count == 0)
                return;
            var models = Resolve(Word(collection, 0), count * 4);
            for (int i = 0; i < count; i++)
            {
                uint modelPointer = Word(models, i * 4);
                if (modelPointer == 0)
                    continue;
                var model = Resolve(modelPointer, 0x1C);
                int geometryCount = Half(model, 8);
                if (geometryCount == 0)
                    continue;
                var geometry = Resolve(Word(model, 4), geometryCount * 4);
                int shaderCount = Math.Min(geometryCount, Half(model, 0x1A));
                uint shaderMap = Word(model, 0x10);
                var shaders = shaderCount == 0 || shaderMap == 0 ? ReadOnlySpan<byte>.Empty : Resolve(shaderMap, shaderCount * 2);
                for (int j = 0; j < geometryCount; j++)
                {
                    int shader = j < shaders.Length / 2 ? Half(shaders, j * 2) : 0;
                    ReadGeometry(Word(geometry, j * 4), shader, meshes);
                }
            }
        }

        void ReadGeometry(uint pointer, int shader, List<DrawableGeometry> output)
        {
            var mesh = Resolve(pointer, 0x40);
            if (Half(mesh, 0x36) is not (0 or 3))
                throw new InvalidDataException("This WFT uses geometry other than triangle lists.");
            int boneCount = Half(mesh, 0x3E);
            var palette = boneCount == 0 ? [] : ReadShorts(Word(mesh, 0x38), boneCount);
            for (int stream = 0; stream < 4; stream++)
            {
                uint vertices = Word(mesh, 0x0C + stream * 4);
                uint indices = Word(mesh, 0x1C + stream * 4);
                if (vertices != 0 && indices != 0)
                {
                    var geometry = ReadMesh(vertices, indices, shader, palette);
                    if (geometry != null)
                        output.Add(geometry);
                }
            }
        }

        DrawableGeometry? ReadMesh(uint vertexPointer, uint indexPointer, int shader, ushort[] palette)
        {
            var vertex = Resolve(vertexPointer, 0x1C);
            var index = Resolve(indexPointer, 0x0C);
            int vertexCount = Half(vertex, 4);
            int indexCount = Count(Word(index, 4), 16_777_216, "indices");
            if (vertexCount == 0 || indexCount == 0)
                return null;
            int stride = Count(Word(vertex, 0x0C), 256, "bytes per vertex");
            if (stride == 0 || indexCount % 3 != 0)
                throw new InvalidDataException("A WFT geometry has an invalid vertex stride or triangle index count.");
            var declaration = Resolve(Word(vertex, 0x10), 16);
            uint fields = Word(declaration, 0) & 0xFFFF;
            ulong types = BinaryPrimitives.ReadUInt64LittleEndian(declaration[8..]);
            var indices = ReadShorts(Word(index, 8), indexCount);
            if (indices.Any(value => value >= vertexCount))
                throw new InvalidDataException("A WFT triangle index lies beyond its vertex buffer.");
            var source = ReadVertexData(vertex, vertexCount * stride);
            var normalized = NormalizeVertices(source, vertexCount, stride, fields, types);
            return new DrawableGeometry
            {
                ShaderIndex = shader,
                VertexCount = vertexCount,
                Stride = normalized.Stride,
                ComponentFlags = normalized.Flags,
                ComponentTypes = normalized.Types,
                Vertices = normalized.Data,
                Indices = indices,
                BonePalette = palette,
            };
        }

        ReadOnlySpan<byte> ReadVertexData(ReadOnlySpan<byte> vertex, int size)
        {
            uint pointer = Word(vertex, 8);
            return Resolve(pointer == 0 ? Word(vertex, 0x18) : pointer, size);
        }

        static (byte[] Data, int Stride, uint Flags, ulong Types) NormalizeVertices(ReadOnlySpan<byte> source,
            int count, int stride, uint fields, ulong types)
        {
            Span<int> offsets = stackalloc int[16];
            offsets.Fill(-1);
            int end = 0;
            for (int slot = 0; slot < offsets.Length; slot++)
            {
                if ((fields & (1u << slot)) == 0)
                    continue;
                int type = FieldType(types, slot);
                if (type >= VertexFieldSizes.Length)
                    throw new InvalidDataException($"Unsupported WFT vertex field type {type}.");
                offsets[slot] = end;
                end += VertexFieldSizes[type];
            }
            if (end > stride || offsets[0] < 0)
                throw new InvalidDataException("A WFT vertex declaration does not match its buffer.");

            bool weights = offsets[1] >= 0 && offsets[2] >= 0 && FieldType(types, 1) is 8 or 9 && FieldType(types, 2) is 8 or 9;
            bool normals = offsets[3] >= 0;
            bool uv = offsets[6] >= 0;
            uint outputFields = 1u | (weights ? 6u : 0u) | (normals ? 8u : 0u) | (uv ? 64u : 0u);
            ulong outputTypes = 6ul | (weights ? 0x880ul : 0ul) | (normals ? 6ul << 12 : 0ul) | (uv ? 5ul << 24 : 0ul);
            int outputStride = 12 + (weights ? 8 : 0) + (normals ? 12 : 0) + (uv ? 8 : 0);
            var data = new byte[count * outputStride];
            for (int i = 0; i < count; i++)
            {
                var vertex = source.Slice(i * stride, stride);
                var target = data.AsSpan(i * outputStride, outputStride);
                foreach (int slot in DisplayFields)
                {
                    if ((outputFields & (1u << slot)) == 0)
                        continue;
                    var component = vertex[offsets[slot]..];
                    if (slot is 1 or 2)
                    {
                        component[..4].CopyTo(target);
                        target = target[4..];
                        continue;
                    }
                    var value = ReadComponent(component, FieldType(types, slot), slot);
                    WriteFloat(target, value.X);
                    WriteFloat(target[4..], value.Y);
                    if (slot != 6)
                        WriteFloat(target[8..], value.Z);
                    target = target[(slot == 6 ? 8 : 12)..];
                }
            }
            return (data, outputStride, outputFields, outputTypes);
        }

        static int FieldType(ulong types, int slot) => (int)(types >> (slot * 4) & 15);

        static Vector3 ReadComponent(ReadOnlySpan<byte> data, int type, int slot) => type switch
        {
            6 or 7 => Vector(data, 0),
            5 when slot == 6 => new Vector3(Float(data, 0), Float(data, 4), 0),
            1 when slot == 6 => new Vector3(HalfFloat(data), HalfFloat(data[2..]), 0),
            3 => new Vector3(HalfFloat(data), HalfFloat(data[2..]), HalfFloat(data[4..])),
            10 when slot == 3 => ReadPackedNormal(Word(data, 0)),
            _ => throw new InvalidDataException($"Unsupported WFT vertex field type {type} in slot {slot}."),
        };

        static Vector3 ReadPackedNormal(uint packed) => new(SignedTen(packed), SignedTen(packed >> 10), SignedTen(packed >> 20));
        static float SignedTen(uint value) => Math.Max(-1, ((int)(value << 22) >> 22) / 511f);
        static float HalfFloat(ReadOnlySpan<byte> bytes) => (float)BinaryPrimitives.ReadHalfLittleEndian(bytes);
        static void WriteFloat(Span<byte> target, float value)
        {
            if (!float.IsFinite(value))
                throw new InvalidDataException("A WFT vertex contains a non-finite coordinate.");
            BinaryPrimitives.WriteSingleLittleEndian(target, value);
        }

        ushort[] ReadShorts(uint pointer, int count)
        {
            var data = Resolve(pointer, count * 2);
            var result = new ushort[count];
            for (int i = 0; i < count; i++)
                result[i] = Half(data, i * 2);
            return result;
        }

        string ReadName(uint pointer, string fallback)
        {
            if (pointer == 0)
                return fallback;
            string name = ReadNullTerminated(Resolve(pointer));
            return name.Length == 0 ? fallback : name;
        }

        static string ReadNullTerminated(ReadOnlySpan<byte> data)
        {
            var bytes = data[..Math.Min(data.Length, 4096)];
            int terminator = bytes.IndexOf((byte)0);
            if (terminator < 0)
                throw new InvalidDataException("A WFT name is missing its terminator.");
            return Encoding.Latin1.GetString(bytes[..terminator]);
        }

        ReadOnlySpan<byte> Resolve(uint pointer, int? length = null)
        {
            var segment = (pointer & 0xF0000000) switch
            {
                0x50000000 => system.Span,
                0x60000000 => graphics.Span,
                _ => throw new InvalidDataException($"WFT pointer 0x{pointer:X8} has an invalid segment."),
            };
            int offset = (int)(pointer & 0x0FFFFFFF);
            if (offset >= segment.Length || length > segment.Length - offset)
                throw new InvalidDataException($"WFT pointer 0x{pointer:X8} lies outside its segment.");
            return length is { } count ? segment.Slice(offset, count) : segment[offset..];
        }

        static int Count(uint value, uint maximum, string field) => value <= maximum ? (int)value :
            throw new InvalidDataException($"Invalid number of {field} in the WFT.");

        Texture ReadEmbeddedTexture(uint pointer) => WtdTextureDictionary.ReadTextureAt(system.Span, graphics.Span, pointer);
    }

    static uint Word(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    static ushort Half(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
    static float Float(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadSingleLittleEndian(data[offset..]);
    static Vector3 Vector(ReadOnlySpan<byte> data, int offset) => new(Float(data, offset), Float(data, offset + 4), Float(data, offset + 8));
}
