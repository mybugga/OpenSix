using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>Texture names a shader uses, keyed by sampler name hash (e.g. DiffuseSampler).</summary>
public sealed class DrawableShader
{
    public static readonly uint DiffuseSampler = GtaHash.Joaat("DiffuseSampler");

    public uint NameHash { get; init; }
    public uint PresetHash { get; init; }
    /// <summary>The pass a GTA V Legacy shader is drawn in: 0 opaque, 1 alpha, 2 decal, 3 cutout (0 for other games' shaders).</summary>
    public byte DrawBucket { get; init; }
    public Dictionary<uint, string> Textures { get; } = [];

    /// <summary>The diffuse texture name, falling back to the first texture parameter.</summary>
    public string? DiffuseTexture => Textures.TryGetValue(DiffuseSampler, out var name) ? name : Textures.Values.FirstOrDefault();
}

public sealed class DrawableGeometry
{
    // Vertex component slots: 0 position, 1 blend weights, 2 blend indices, 3 normal, 4-5 colours,
    // 6-13 texture coordinate sets 0-7, 14 tangent, 15 binormal. Each has a 4-bit type code.
    static readonly int[] TypeSizes = [0, 4, 4, 8, 4, 8, 12, 16, 4, 4, 4, 4, 4, 4, 4, 4];

    public required int ShaderIndex { get; init; }
    public required int VertexCount { get; init; }
    public required int Stride { get; init; }
    public required uint ComponentFlags { get; init; }
    public required ulong ComponentTypes { get; init; }
    public required byte[] Vertices { get; init; }
    public required ushort[] Indices { get; init; }
    /// <summary>The model's rigid bone binding, when it uses a single bone.</summary>
    public int? RigidBoneIndex { get; internal set; }
    public ReadOnlyMemory<ushort> BonePalette { get; internal set; }

    public bool HasPackedBoneWeights => (ComponentFlags & 6) == 6 &&
        TypeOf(1) is 8 or 9 && TypeOf(2) is 8 or 9;
    public bool HasBoneVisibility => HasPackedBoneWeights || PreviewBoneMask != null;

    internal delegate bool BoneVisibilityMask(Span<Vector3> positions, ReadOnlySpan<bool> visibility, Span<Vector3> normals);
    internal BoneVisibilityMask? PreviewBoneMask { get; set; }

    int TypeOf(int slot) => (int)((ComponentTypes >> (slot * 4)) & 0xF);

    /// <summary>Byte offset of a component inside a vertex, or -1 if the vertex doesn't have it.</summary>
    public int OffsetOf(int slot)
    {
        if ((ComponentFlags & (1u << slot)) == 0)
            return -1;
        int offset = 0;
        for (int i = 0; i < slot; i++)
            if ((ComponentFlags & (1u << i)) != 0)
                offset += TypeSizes[TypeOf(i)];
        return offset;
    }

    public bool LayoutMatchesStride()
    {
        int size = 0;
        for (int i = 0; i < 16; i++)
            if ((ComponentFlags & (1u << i)) != 0)
                size += TypeSizes[TypeOf(i)];
        return size == Stride;
    }

    public Vector3[] Positions() => ReadVectors(0) ?? throw new InvalidDataException("Geometry has no positions.");

    /// <summary>Zeroes hidden bone contributions to vertices in the bind pose. Returns whether any vertex is visible.</summary>
    public bool ApplyBoneVisibility(Span<Vector3> positions, ReadOnlySpan<bool> visibility) =>
        ApplyBoneVisibility(positions, visibility, Span<Vector3>.Empty);

    public bool ApplyBoneVisibility(Span<Vector3> positions, ReadOnlySpan<bool> visibility, Span<Vector3> normals)
    {
        if (!HasBoneVisibility || visibility.IsEmpty)
            return true;
        if (positions.Length != VertexCount)
            throw new ArgumentException("The positions must belong to this geometry.", nameof(positions));
        if (PreviewBoneMask is { } mask)
        {
            if (!normals.IsEmpty && (normals.Length != VertexCount || OffsetOf(3) < 0))
                throw new ArgumentException("The normals must belong to this geometry.", nameof(normals));
            return mask(positions, visibility, normals);
        }

        var palette = BonePalette.Span;
        int weights = OffsetOf(1), bones = OffsetOf(2);
        bool anyVisible = false;
        for (int vertex = 0; vertex < positions.Length; vertex++)
        {
            int offset = vertex * Stride;
            int total = 0, visible = 0;
            for (int i = 0; i < 4; i++)
            {
                int weight = Vertices[offset + weights + i];
                int slot = Vertices[offset + bones + i];
                int bone = palette.IsEmpty ? slot : slot < palette.Length ? palette[slot] : -1;
                total += weight;
                if ((uint)bone >= (uint)visibility.Length || visibility[bone])
                    visible += weight;
            }
            if (total > 0 && visible < total)
                positions[vertex] *= (float)visible / total;
            anyVisible |= visible > 0 || total == 0;
        }
        return anyVisible;
    }

    public Vector3[]? Normals() => ReadVectors(3);

    public Vector2[]? TexCoords(int set = 0)
    {
        int offset = OffsetOf(6 + set);
        if (offset < 0)
            return null;
        int type = TypeOf(6 + set);
        var result = new Vector2[VertexCount];
        for (int v = 0; v < VertexCount; v++)
        {
            var s = Vertices.AsSpan(v * Stride + offset);
            result[v] = type switch
            {
                1 => new Vector2((float)BinaryPrimitives.ReadHalfLittleEndian(s), (float)BinaryPrimitives.ReadHalfLittleEndian(s[2..])),
                _ => new Vector2(BinaryPrimitives.ReadSingleLittleEndian(s), BinaryPrimitives.ReadSingleLittleEndian(s[4..])),
            };
        }
        return result;
    }

    Vector3[]? ReadVectors(int slot)
    {
        int offset = OffsetOf(slot);
        if (offset < 0)
            return null;
        int type = TypeOf(slot);
        var result = new Vector3[VertexCount];
        for (int v = 0; v < VertexCount; v++)
        {
            var s = Vertices.AsSpan(v * Stride + offset);
            result[v] = type switch
            {
                3 => new Vector3((float)BinaryPrimitives.ReadHalfLittleEndian(s), (float)BinaryPrimitives.ReadHalfLittleEndian(s[2..]), (float)BinaryPrimitives.ReadHalfLittleEndian(s[4..])),
                10 or 8 => new Vector3((sbyte)s[0] / 127f, (sbyte)s[1] / 127f, (sbyte)s[2] / 127f),
                _ => new Vector3(BinaryPrimitives.ReadSingleLittleEndian(s), BinaryPrimitives.ReadSingleLittleEndian(s[4..]), BinaryPrimitives.ReadSingleLittleEndian(s[8..])),
            };
        }
        return result;
    }
}

public sealed record Bone(string Name, ushort Tag, int Parent, Matrix4x4 Local)
{
    public Matrix4x4 Global { get; internal set; }
}

/// <summary>A drawable's bone hierarchy in its bind pose.</summary>
public sealed class Skeleton
{
    public List<Bone> Bones { get; } = [];

    public Bone? FindByTag(ushort tag) => Bones.FirstOrDefault(b => b.Tag == tag);

    public Bone? FindByName(string name) => Bones.FirstOrDefault(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));

    internal static Skeleton Read(Rsc7Resource r, ulong pointer)
    {
        var s = r.Resolve(pointer, 0x60);
        ulong bones = BinaryPrimitives.ReadUInt64LittleEndian(s[0x20..]);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(s[0x5E..]);
        var skeleton = new Skeleton();
        for (int i = 0; i < count; i++)
        {
            var b = r.Resolve(bones + (ulong)(i * 0x50), 0x50);
            var rotation = new Quaternion(BinaryPrimitives.ReadSingleLittleEndian(b), BinaryPrimitives.ReadSingleLittleEndian(b[4..]),
                BinaryPrimitives.ReadSingleLittleEndian(b[8..]), BinaryPrimitives.ReadSingleLittleEndian(b[12..]));
            var translation = new Vector3(BinaryPrimitives.ReadSingleLittleEndian(b[0x10..]), BinaryPrimitives.ReadSingleLittleEndian(b[0x14..]), BinaryPrimitives.ReadSingleLittleEndian(b[0x18..]));
            var scale = new Vector3(BinaryPrimitives.ReadSingleLittleEndian(b[0x20..]), BinaryPrimitives.ReadSingleLittleEndian(b[0x24..]), BinaryPrimitives.ReadSingleLittleEndian(b[0x28..]));
            ulong name = BinaryPrimitives.ReadUInt64LittleEndian(b[0x38..]);
            skeleton.Bones.Add(new Bone(
                name != 0 ? r.ReadString(name) : "",
                BinaryPrimitives.ReadUInt16LittleEndian(b[0x44..]),
                BinaryPrimitives.ReadInt16LittleEndian(b[0x32..]),
                Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation)));
        }
        // Parents always come before their children, so one pass resolves the hierarchy.
        foreach (var bone in skeleton.Bones)
            bone.Global = bone.Parent >= 0 && bone.Parent < skeleton.Bones.Count ? bone.Local * skeleton.Bones[bone.Parent].Global : bone.Local;
        return skeleton;
    }
}

/// <summary>A separately drawn part of a fragment (e.g. a wheel), placed in the fragment's model space.</summary>
public sealed record DrawablePart(Drawable Drawable, Matrix4x4 Transform, string BoneName)
{
    public int BoneIndex { get; init; } = -1;
    public int GroupIndex { get; init; } = -1;
    public int SourceIndex { get; init; } = -1;
}

public readonly record struct DrawableFragmentGroup(string Name, int ParentIndex);

public sealed record DrawableCollisionEntry(string Name, CollisionBound? Bound, string? Error = null);

/// <summary>A GTA V drawable (.ydr, an entry of .ydd, or the main drawable of .yft) - enough to display it.</summary>
public sealed class Drawable
{
    public string Name { get; init; } = "";
    public Vector3 BoundsMin { get; init; }
    public Vector3 BoundsMax { get; init; }
    public Skeleton? Skeleton { get; init; }

    /// <summary>The entry's name hash in a .ydd drawable dictionary; zero for other resources.</summary>
    public uint DictionaryHash { get; internal set; }

    /// <summary>Fragment children that carry their own geometry, already placed at their bones.</summary>
    public List<DrawablePart> Parts { get; } = [];
    public Drawable? DamagedDrawable { get; internal set; }
    public List<DrawablePart> DamagedParts { get; } = [];
    public IReadOnlyList<DrawableFragmentGroup> FragmentGroups { get; internal set; } = [];
    public IReadOnlyList<DrawableCollisionEntry> CollisionEntries { get; internal set; } = [];

    /// <summary>Geometries per level of detail: 0 high, 1 medium, 2 low, 3 very low.</summary>
    public List<DrawableGeometry>[] Lods { get; } = [[], [], [], []];
    /// <summary>How far each level of detail is drawn, in metres (a GTA V drawable's; zero when not read).</summary>
    public float[] LodDistances { get; init; } = new float[4];
    public List<DrawableShader> Shaders { get; } = [];
    public TextureDictionary? EmbeddedTextures { get; init; }

    /// <summary>Reads every drawable in a .ydr, .ydd or .yft resource.</summary>
    public static List<Drawable> LoadAll(byte[] rsc7File, string fileName)
    {
        var r = Rsc7Resource.Load(rsc7File);
        const ulong root = 0x50000000;
        string ext = Path.GetExtension(fileName).ToLowerInvariant();
        switch (ext)
        {
            case ".ydd":
                var list = new List<Drawable>();
                int count = BinaryPrimitives.ReadUInt16LittleEndian(r.Resolve(root + 0x38, 2));
                ulong pointers = ReadU64(r, root + 0x30);
                // The hash table parallels the drawable pointers; component peds name their entries "uppr_000_u" and so on.
                ulong hashes = ReadU64(r, root + 0x20);
                bool hasHashes = hashes != 0 && BinaryPrimitives.ReadUInt16LittleEndian(r.Resolve(root + 0x28, 2)) == count;
                for (int i = 0; i < count; i++)
                {
                    var drawable = Read(r, ReadU64(r, pointers + (ulong)(i * 8)));
                    if (hasHashes)
                        drawable.DictionaryHash = BinaryPrimitives.ReadUInt32LittleEndian(r.Resolve(hashes + (ulong)(i * 4), 4));
                    list.Add(drawable);
                }
                return list;
            case ".yft":
                return [ReadFragment(r, root)];
            default:
                return [Read(r, root)];
        }
    }

    /// <summary>How many lights a .ydr or .yft resource has.</summary>
    public static int LoadLightCount(byte[] rsc7File, string fileName)
    {
        ulong lights = Path.GetExtension(fileName).Equals(".yft", StringComparison.OrdinalIgnoreCase) ? 0x110u : 0xB0u;
        var list = Rsc7Resource.Load(rsc7File).Resolve(0x50000000 + lights, 0x10);
        return BinaryPrimitives.ReadUInt64LittleEndian(list) == 0 ? 0 : BinaryPrimitives.ReadUInt16LittleEndian(list[8..]);
    }

    static ulong ReadU64(Rsc7Resource r, ulong pointer) => BinaryPrimitives.ReadUInt64LittleEndian(r.Resolve(pointer, 8));

    static readonly string[] WheelBones = ["wheel_lf", "wheel_rf", "wheel_lm1", "wheel_rm1", "wheel_lm2", "wheel_rm2", "wheel_lr", "wheel_rr"];

    /// <summary>
    /// A fragment's main drawable plus its physics children that have geometry, placed at their bones.
    /// Vehicles store one wheel model; like the game, it is reused on every wheel bone (turned round on the right).
    /// </summary>
    static Drawable ReadFragment(Rsc7Resource r, ulong root)
    {
        var main = Read(r, ReadU64(r, root + 0x30));
        var variants = r.Resolve(root + 0x38, 0x18);
        ulong alternateTable = BinaryPrimitives.ReadUInt64LittleEndian(variants);
        uint alternateCount = BinaryPrimitives.ReadUInt32LittleEndian(variants[0x10..]);
        uint damageIndex = BinaryPrimitives.ReadUInt32LittleEndian(variants[0x14..]);
        if (alternateTable != 0 && damageIndex < alternateCount)
        {
            ulong damaged = ReadU64(r, alternateTable + damageIndex * 8ul);
            if (damaged != 0)
                main.DamagedDrawable = Read(r, damaged);
        }
        ulong lodGroup = ReadU64(r, root + 0xF0);
        if (lodGroup == 0 || main.Skeleton is not { } skeleton)
            return main;
        ulong lod1 = ReadU64(r, lodGroup + 0x10);
        if (lod1 == 0)
            return main;
        var physics = r.Resolve(lod1, 0x11E);
        main.FragmentGroups = ReadFragmentGroups(r, physics);
        ulong children = BinaryPrimitives.ReadUInt64LittleEndian(physics[0xD0..]);
        int childCount = physics[0x11D];
        var wheelBones = new List<(int Bone, int Group, int Child)>();
        Drawable? wheel = null;
        for (int i = 0; i < childCount; i++)
        {
            ulong child = ReadU64(r, children + (ulong)(i * 8));
            if (child == 0)
                continue;
            var record = r.Resolve(child, 0xB0);
            int group = BinaryPrimitives.ReadUInt16LittleEndian(record[0x10..]);
            ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(record[0x12..]);
            ulong drawablePointer = BinaryPrimitives.ReadUInt64LittleEndian(record[0xA0..]);
            ulong damagedPointer = BinaryPrimitives.ReadUInt64LittleEndian(record[0xA8..]);
            int boneIndex = skeleton.Bones.FindIndex(bone => bone.Tag == tag);
            if (boneIndex < 0)
                continue;
            var bone = skeleton.Bones[boneIndex];
            if (damagedPointer != 0)
            {
                var damaged = Read(r, damagedPointer);
                if (damaged.Lods.Any(geometries => geometries.Count > 0))
                    main.DamagedParts.Add(new DrawablePart(damaged, bone.Global, bone.Name)
                        { BoneIndex = boneIndex, GroupIndex = group, SourceIndex = i });
            }
            if (drawablePointer == 0)
                continue;
            if (WheelBones.Contains(bone.Name, StringComparer.OrdinalIgnoreCase))
                wheelBones.Add((boneIndex, group, i));
            var part = Read(r, drawablePointer);
            if (part.Lods.All(l => l.Count == 0))
                continue;
            if (bone.Name.StartsWith("wheel_", StringComparison.OrdinalIgnoreCase))
                wheel ??= part;
            else
                main.Parts.Add(new DrawablePart(part, bone.Global, bone.Name)
                    { BoneIndex = boneIndex, GroupIndex = group, SourceIndex = i });
        }
        if (wheel != null)
        {
            foreach (var (boneIndex, group, child) in wheelBones)
            {
                var bone = skeleton.Bones[boneIndex];
                bool right = bone.Name.Contains("_r", StringComparison.OrdinalIgnoreCase);
                var placement = right ? Matrix4x4.CreateRotationZ(MathF.PI) * bone.Global : bone.Global;
                main.Parts.Add(new DrawablePart(wheel, placement, bone.Name)
                    { BoneIndex = boneIndex, GroupIndex = group, SourceIndex = child });
            }
        }
        return main;
    }

    static DrawableFragmentGroup[] ReadFragmentGroups(Rsc7Resource resource, ReadOnlySpan<byte> physics)
    {
        int count = physics[0x11A];
        ulong table = BinaryPrimitives.ReadUInt64LittleEndian(physics[0xC8..]);
        if (count == 0 || table == 0)
            return [];
        var groups = new DrawableFragmentGroup[count];
        for (int i = 0; i < groups.Length; i++)
        {
            ulong pointer = ReadU64(resource, table + (ulong)(i * 8));
            if (pointer == 0)
            {
                groups[i] = new DrawableFragmentGroup("", -1);
                continue;
            }
            var record = resource.Resolve(pointer, 0xA8);
            var rawName = record.Slice(0x80, 40);
            int end = rawName.IndexOf((byte)0);
            var name = Encoding.UTF8.GetString(end < 0 ? rawName : rawName[..end]);
            int parent = record[0x4D] == byte.MaxValue ? -1 : record[0x4D];
            groups[i] = new DrawableFragmentGroup(name, parent);
        }
        return groups;
    }

    static Vector3 ReadVector3(ReadOnlySpan<byte> s) =>
        new(BinaryPrimitives.ReadSingleLittleEndian(s), BinaryPrimitives.ReadSingleLittleEndian(s[4..]), BinaryPrimitives.ReadSingleLittleEndian(s[8..]));

    /// <summary>
    /// GTA V Enhanced ("Gen9") drawables keep the same drawable/model/geometry layout but use new shader and vertex
    /// buffer structures. A Gen9 shader starts with its name hash where a Legacy shader starts with a pointer.
    /// </summary>
    static bool IsGen9(Rsc7Resource r, ulong shaderGroup)
    {
        if (shaderGroup == 0)
            return false;
        var sg = r.Resolve(shaderGroup, 0x20);
        ulong list = BinaryPrimitives.ReadUInt64LittleEndian(sg[0x10..]);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(sg[0x18..]);
        if (count == 0 || list == 0)
            return false;
        ulong first = BinaryPrimitives.ReadUInt64LittleEndian(r.Resolve(ReadU64(r, list), 8));
        return first != 0 && (first >> 28) is not (5 or 6);
    }

    public static Drawable Read(Rsc7Resource r, ulong pointer) => Read(r, pointer, name: null);

    internal static Drawable Read(Rsc7Resource r, ulong pointer, string? name)
    {
        var d = r.Resolve(pointer, 0xB0);
        ulong shaderGroup = BinaryPrimitives.ReadUInt64LittleEndian(d[0x10..]);
        bool gen9 = IsGen9(r, shaderGroup);
        ulong skeleton = BinaryPrimitives.ReadUInt64LittleEndian(d[0x18..]);
        ulong namePointer = BinaryPrimitives.ReadUInt64LittleEndian(d[0xA8..]);

        TextureDictionary? embedded = null;
        var shaders = new List<DrawableShader>();
        if (shaderGroup != 0)
        {
            var sg = r.Resolve(shaderGroup, 0x20);
            ulong txd = BinaryPrimitives.ReadUInt64LittleEndian(sg[0x08..]);
            if (txd != 0)
                embedded = TextureDictionary.Read(r, txd);
            ulong list = BinaryPrimitives.ReadUInt64LittleEndian(sg[0x10..]);
            int count = BinaryPrimitives.ReadUInt16LittleEndian(sg[0x18..]);
            for (int i = 0; i < count; i++)
            {
                ulong shader = ReadU64(r, list + (ulong)(i * 8));
                shaders.Add(gen9 ? ReadGen9Shader(r, shader) : ReadShader(r, shader));
            }
        }

        var drawable = new Drawable
        {
            Name = name ?? ((namePointer >> 28) == 5 ? r.ReadString(namePointer) : ""),
            BoundsMin = ReadVector3(d[0x30..]),
            BoundsMax = ReadVector3(d[0x40..]),
            LodDistances = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(d.Slice(0x70, 16)).ToArray(),
            EmbeddedTextures = embedded,
            Skeleton = skeleton != 0 ? Skeleton.Read(r, skeleton) : null,
        };
        drawable.Shaders.AddRange(shaders);

        for (int lod = 0; lod < 4; lod++)
        {
            ulong lodList = BinaryPrimitives.ReadUInt64LittleEndian(d[(0x50 + lod * 8)..]);
            if (lodList == 0)
                continue;
            ulong models = ReadU64(r, lodList);
            int modelCount = BinaryPrimitives.ReadUInt16LittleEndian(r.Resolve(lodList + 8, 2));
            for (int m = 0; m < modelCount; m++)
                ReadModel(r, ReadU64(r, models + (ulong)(m * 8)), drawable.Lods[lod], gen9);
        }
        return drawable;
    }

    // Enhanced shaders name their textures "<x>Tex" where Legacy shaders use "<x>Sampler"; the Legacy names are added
    // too, so viewers find the diffuse texture either way.
    static readonly Dictionary<uint, uint> Gen9TextureParameters = new()
    {
        [GtaHash.Joaat("DiffuseTex")] = DrawableShader.DiffuseSampler,
        [GtaHash.Joaat("BumpTex")] = GtaHash.Joaat("BumpSampler"),
        [GtaHash.Joaat("SpecularTex")] = GtaHash.Joaat("SpecSampler"),
    };

    /// <summary>
    /// An Enhanced shader: name hash at +0x00, texture pointers at +0x10 and a parameter
    /// table at +0x20. The table has an 8-byte header (+1 texture count, +3 sampler count, +4 entry count) and then
    /// (name hash, value) pairs; the value's low two bits give the kind (0 texture, 2 sampler, 3 constant) and the rest
    /// the index, for a texture into the pointer array.
    /// </summary>
    static DrawableShader ReadGen9Shader(Rsc7Resource r, ulong pointer)
    {
        var s = r.Resolve(pointer, 0x28);
        var shader = new DrawableShader { NameHash = BinaryPrimitives.ReadUInt32LittleEndian(s) };
        ulong textures = BinaryPrimitives.ReadUInt64LittleEndian(s[0x10..]);
        ulong table = BinaryPrimitives.ReadUInt64LittleEndian(s[0x20..]);
        if (textures == 0 || table == 0)
            return shader;
        int entries = r.Resolve(table + 4, 1)[0];
        for (int e = 0; e < entries; e++)
        {
            var entry = r.Resolve(table + 8 + (ulong)(e * 8), 8);
            uint hash = BinaryPrimitives.ReadUInt32LittleEndian(entry);
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
            if ((value & 3) != 0)
                continue;
            ulong texture = ReadU64(r, textures + (value >> 2) * 8);
            ulong name = texture == 0 ? 0 : ReadU64(r, texture + 0x28);
            if (name == 0)
                continue;
            string textureName = r.ReadString(name);
            shader.Textures[hash] = textureName;
            if (Gen9TextureParameters.TryGetValue(hash, out var legacy))
                shader.Textures[legacy] = textureName;
        }
        return shader;
    }

    static DrawableShader ReadShader(Rsc7Resource r, ulong pointer)
    {
        var s = r.Resolve(pointer, 0x30);
        ulong parameters = BinaryPrimitives.ReadUInt64LittleEndian(s);
        int count = s[0x10];
        int size = BinaryPrimitives.ReadUInt16LittleEndian(s[0x14..]);
        var shader = new DrawableShader
        {
            NameHash = BinaryPrimitives.ReadUInt32LittleEndian(s[0x08..]),
            PresetHash = BinaryPrimitives.ReadUInt32LittleEndian(s[0x18..]),
            DrawBucket = s[0x11],
        };
        if (count == 0 || parameters == 0)
            return shader;
        // Parameter entries (16 bytes each) and their inline data come first; the name hashes follow.
        var hashes = r.Resolve(parameters + (ulong)size, count * 4);
        for (int i = 0; i < count; i++)
        {
            var entry = r.Resolve(parameters + (ulong)(i * 16), 16);
            ulong data = BinaryPrimitives.ReadUInt64LittleEndian(entry[8..]);
            if (entry[0] != 0 || data == 0)
                continue;
            ulong name = ReadU64(r, data + 0x28);
            if (name != 0)
                shader.Textures[BinaryPrimitives.ReadUInt32LittleEndian(hashes[(i * 4)..])] = r.ReadString(name);
        }
        return shader;
    }

    static void ReadModel(Rsc7Resource r, ulong pointer, List<DrawableGeometry> output, bool gen9)
    {
        var m = r.Resolve(pointer, 0x30);
        ulong geometries = BinaryPrimitives.ReadUInt64LittleEndian(m[0x08..]);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(m[0x10..]);
        ulong shaderMapping = BinaryPrimitives.ReadUInt64LittleEndian(m[0x20..]);
        for (int g = 0; g < count; g++)
        {
            var geo = r.Resolve(ReadU64(r, geometries + (ulong)(g * 8)), 0x98);
            ulong vb = BinaryPrimitives.ReadUInt64LittleEndian(geo[0x18..]);
            ulong ib = BinaryPrimitives.ReadUInt64LittleEndian(geo[0x38..]);
            int shaderIndex = shaderMapping == 0 ? 0 : BinaryPrimitives.ReadUInt16LittleEndian(r.Resolve(shaderMapping + (ulong)(g * 2), 2));
            var geometry = gen9 || IsGen9VertexBuffer(r, vb) ? ReadGen9Geometry(r, vb, ib, shaderIndex) : ReadGeometry(r, vb, ib, shaderIndex);
            geometry.RigidBoneIndex = m[0x29] == 0 ? m[0x2B] : null;
            int paletteCount = BinaryPrimitives.ReadUInt16LittleEndian(geo[0x72..]);
            ulong palettePointer = BinaryPrimitives.ReadUInt64LittleEndian(geo[0x68..]);
            if (geometry.HasPackedBoneWeights && paletteCount > 0 && palettePointer != 0)
            {
                var rows = r.Resolve(palettePointer, paletteCount * 2);
                var palette = new ushort[paletteCount];
                for (int i = 0; i < palette.Length; i++)
                    palette[i] = BinaryPrimitives.ReadUInt16LittleEndian(rows[(i * 2)..]);
                geometry.BonePalette = palette;
            }
            output.Add(geometry);
        }
    }

    /// <summary>
    /// A Legacy vertex buffer has its data pointer at +0x10, an Enhanced one other fields. Needed for drawables without
    /// shaders of their own (fragment children), where the shader test can't tell. Some modding tools leave +0x10 empty
    /// and give the data only in the second pointer, at +0x20, which the game also reads.
    /// </summary>
    static bool IsGen9VertexBuffer(Rsc7Resource r, ulong vb) => LegacyVertexData(r, vb) == 0;

    /// <summary>A Legacy vertex buffer's data: the pointer at +0x10, or the one at +0x20 when that is empty; 0 for neither.</summary>
    static ulong LegacyVertexData(Rsc7Resource r, ulong vb)
    {
        ulong first = ReadU64(r, vb + 0x10);
        if ((first >> 28) is 5 or 6)
            return first;
        ulong second = ReadU64(r, vb + 0x20);
        return first == 0 && (second >> 28) is 5 or 6 ? second : 0;
    }

    static DrawableGeometry ReadGeometry(Rsc7Resource r, ulong vb, ulong ib, int shaderIndex)
    {
        var vbBlock = r.Resolve(vb, 0x40);
        int stride = BinaryPrimitives.ReadUInt16LittleEndian(vbBlock[0x08..]);
        ulong vertexData = LegacyVertexData(r, vb);
        int vertexCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(vbBlock[0x18..]);
        var decl = r.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(vbBlock[0x30..]), 0x10);
        var ibBlock = r.Resolve(ib, 0x18);
        int indexCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(ibBlock[0x08..]);
        var indexBytes = r.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(ibBlock[0x10..]), indexCount * 2);
        var indices = new ushort[indexCount];
        for (int i = 0; i < indexCount; i++)
            indices[i] = BinaryPrimitives.ReadUInt16LittleEndian(indexBytes[(i * 2)..]);

        return new DrawableGeometry
        {
            ShaderIndex = shaderIndex,
            VertexCount = vertexCount,
            Stride = stride,
            ComponentFlags = BinaryPrimitives.ReadUInt32LittleEndian(decl),
            ComponentTypes = BinaryPrimitives.ReadUInt64LittleEndian(decl[8..]),
            Vertices = r.Resolve(vertexData, vertexCount * stride).ToArray(),
            Indices = indices,
        };
    }

    // Enhanced vertex buffers have no Legacy declaration. A table of 52 start offsets (one per semantic slot, an absent
    // component having the start of the next) gives the components in Enhanced order: 0 position, 4 normal, 8 tangent,
    // 12 binormal, 16 blend weights, 20 blend indices, 24-25 colours, 28-35 texture coordinates 0-7. The component
    // formats are the Legacy ones, so the vertices are rearranged into Legacy order with a matching declaration.
    static readonly int[] Gen9SlotToLegacy = BuildGen9SlotMap();

    static int[] BuildGen9SlotMap()
    {
        var map = Enumerable.Repeat(-1, 52).ToArray();
        (map[0], map[4], map[8], map[12], map[16], map[20], map[24], map[25]) = (0, 3, 14, 15, 1, 2, 4, 5);
        for (int i = 0; i < 8; i++)
            map[28 + i] = 6 + i;
        return map;
    }

    /// <summary>The Legacy type code of an Enhanced component, from its Legacy slot and its size.</summary>
    static int Gen9ComponentType(int legacySlot, int size) => (legacySlot, size) switch
    {
        (_, 12) => 6, // float3
        (_, 16) => 7, // float4
        (>= 6 and <= 13, 8) => 5, // texture coordinates: float2
        (>= 6 and <= 13, 4) => 1, // texture coordinates: half2
        (_, 8) => 3, // half4
        (3, 4) => 10, // packed normal
        (_, 4) => 9, // four bytes: colours, blend weights and indices
        _ => throw new InvalidDataException($"Unsupported GTA V Enhanced vertex component of {size} bytes."),
    };

    /// <summary>
    /// An Enhanced geometry. Vertex buffer: +0x08 vertex count, +0x0C stride,
    /// +0x18 data, +0x38 the start-offset table. Index buffer: +0x08 index count, +0x0C index size, +0x18 data.
    /// </summary>
    static DrawableGeometry ReadGen9Geometry(Rsc7Resource r, ulong vb, ulong ib, int shaderIndex)
    {
        var vbBlock = r.Resolve(vb, 0x40);
        int vertexCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(vbBlock[0x08..]);
        int stride = (int)BinaryPrimitives.ReadUInt32LittleEndian(vbBlock[0x0C..]);
        ulong vertexData = BinaryPrimitives.ReadUInt64LittleEndian(vbBlock[0x18..]);
        var table = r.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(vbBlock[0x38..]), 52 * 4);
        var components = new List<(int Slot, int Type, int Source, int Size)>();
        for (int i = 0; i < 52; i++)
        {
            int start = (int)BinaryPrimitives.ReadUInt32LittleEndian(table[(i * 4)..]);
            int end = i < 51 ? (int)BinaryPrimitives.ReadUInt32LittleEndian(table[((i + 1) * 4)..]) : stride;
            if (end <= start)
                continue;
            int slot = Gen9SlotToLegacy[i];
            if (slot < 0)
                throw new InvalidDataException($"Unknown GTA V Enhanced vertex component in slot {i}.");
            components.Add((slot, Gen9ComponentType(slot, end - start), start, end - start));
        }
        components.Sort((a, b) => a.Slot.CompareTo(b.Slot));

        int legacyStride = components.Sum(c => c.Size);
        var source = r.Resolve(vertexData, vertexCount * stride);
        var vertices = new byte[vertexCount * legacyStride];
        uint flags = 0;
        ulong types = 0;
        int offset = 0;
        foreach (var c in components)
        {
            flags |= 1u << c.Slot;
            types |= (ulong)c.Type << (c.Slot * 4);
            for (int v = 0; v < vertexCount; v++)
                source.Slice(v * stride + c.Source, c.Size).CopyTo(vertices.AsSpan(v * legacyStride + offset));
            offset += c.Size;
        }

        var ibBlock = r.Resolve(ib, 0x20);
        int indexCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(ibBlock[0x08..]);
        int indexSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(ibBlock[0x0C..]);
        if (indexSize is not (2 or 4))
            throw new InvalidDataException($"Unsupported GTA V Enhanced index size {indexSize}.");
        var indexBytes = r.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(ibBlock[0x18..]), indexCount * indexSize);
        var indices = new ushort[indexCount];
        for (int i = 0; i < indexCount; i++)
        {
            uint index = indexSize == 4 ? BinaryPrimitives.ReadUInt32LittleEndian(indexBytes[(i * 4)..]) : BinaryPrimitives.ReadUInt16LittleEndian(indexBytes[(i * 2)..]);
            if (index > ushort.MaxValue)
                throw new InvalidDataException("A GTA V Enhanced geometry uses more than 65,536 vertices.");
            indices[i] = (ushort)index;
        }

        return new DrawableGeometry
        {
            ShaderIndex = shaderIndex,
            VertexCount = vertexCount,
            Stride = legacyStride,
            ComponentFlags = flags,
            ComponentTypes = types,
            Vertices = vertices,
            Indices = indices,
        };
    }
}
