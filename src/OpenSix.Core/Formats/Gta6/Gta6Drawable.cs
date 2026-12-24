using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A GTA VI shader: the hash of its name (e.g. <c>STANDARD</c>) and the textures it samples, as the joaat hashes of the
/// texture parameter's name (e.g. <c>DiffuseTex</c>) and of the texture's name. Drawables keep no texture names.
/// </summary>
public sealed record Gta6Shader(uint NameHash, IReadOnlyDictionary<uint, uint> Textures)
{
    public static readonly uint DiffuseTexture = GtaHash.Joaat("DiffuseTex");
    public static readonly uint SpecularTexture = GtaHash.Joaat("SpecularTex");

    /// <summary>
    /// The 64-bit hash of each texture's name (texture parameter hash to hash), which finds it in the texture database
    /// (<see cref="Gta6TextureDatabase"/>).
    /// </summary>
    public IReadOnlyDictionary<uint, ulong> TextureHashes { get; init; } = new Dictionary<uint, ulong>();
}

/// <summary>
/// A mesh cluster of a GTA VI model whose vertices are streamed from a vertex stream resource (<c>.zvert</c>): the
/// cluster's triangles index buffer <see cref="BufferIndex"/> of the stream whose archive path hashes to
/// <see cref="StreamHash"/>. The cluster belongs to geometry <see cref="Geometry"/> of a model of LOD <see cref="Lod"/>,
/// and is drawn with that geometry's shader; the clusters whose vertices are the geometry's own make up its own index
/// buffer, so only the streamed ones are kept. <see cref="Group"/> and <see cref="Piece"/> are the cluster's two
/// identifiers (meaning not established).
/// </summary>
public sealed record Gta6StreamedCluster(int Lod, int Geometry, int ShaderIndex, ushort Group, ushort Piece, ulong StreamHash, int BufferIndex,
    ushort[] Indices);

/// <summary>
/// A GTA VI (Xbox Series) drawable: the model of a <c>.zdr</c>, the main drawable of a <c>.zft</c> fragment, or an entry of a
/// <c>.zdd</c> dictionary. <see cref="Model"/> holds it as the model viewer draws it (positions, normals and texture
/// coordinates decoded from the game's packed streams and meshlets); <see cref="Skeleton"/> keeps the bones' ids, which clip
/// dictionaries use.
/// </summary>
public sealed class Gta6Drawable
{
    public string Name { get; }
    /// <summary>The entry's name hash in a <c>.zdd</c> dictionary; zero for other resources.</summary>
    public uint DictionaryHash { get; }
    public Drawable Model { get; }
    public Gta6Skeleton? Skeleton { get; }
    public IReadOnlyList<Gta6Shader> Shaders { get; }
    /// <summary>
    /// The textures the drawable does not embed, by the name its shaders give them in <see cref="Model"/>, with the hash
    /// that finds them in the texture database.
    /// </summary>
    public IReadOnlyDictionary<string, ulong> DatabaseTextures { get; }
    /// <summary>
    /// Each geometry's bounding box, per LOD as in <see cref="Model"/>. Skinned ped parts are modelled away from the
    /// drawable's own bounds (a metre lower), so these are the boxes their vertices lie in.
    /// </summary>
    public IReadOnlyList<(Vector3 Minimum, Vector3 Maximum)>[] GeometryBounds { get; }
    /// <summary>
    /// For each geometry skinned to bones named by id (ped parts, which are skinned to the ped's body skeleton rather than
    /// a skeleton of their own), the id of the bone each <see cref="DrawableGeometry.BonePalette"/> entry stands for. The
    /// palette itself holds the drawable's own bone indices where it has the bone, and 0xFFFF elsewhere.
    /// </summary>
    public IReadOnlyDictionary<DrawableGeometry, uint[]> SkinBoneIds { get; }
    /// <summary>
    /// The third texture coordinates (set 2) of each ped part geometry that has them, per vertex. Body parts (the arms and
    /// torso of the hands kit, the legs of the feet kit) map the body masks of the garments worn over them with these (see
    /// <see cref="Gta6BodyMasks"/>). Empty for other drawables.
    /// </summary>
    public IReadOnlyDictionary<DrawableGeometry, Vector2[]> MaskTexCoords { get; private init; } =
        new Dictionary<DrawableGeometry, Vector2[]>(ReferenceEqualityComparer.Instance);
    /// <summary>
    /// The numbered piece of the mesh each vertex of a ped part's geometry is in, where it is split into pieces: a kit can
    /// hide them on what is worn beneath its own garment (<see cref="Gta6ClothingKits.HiddenBy"/>).
    /// </summary>
    public IReadOnlyDictionary<DrawableGeometry, byte[]> Pieces { get; private init; } =
        new Dictionary<DrawableGeometry, byte[]>(ReferenceEqualityComparer.Instance);
    /// <summary>Where the texture dictionary the drawable's shader group embeds is in the resource; -1 when it has none.</summary>
    public long EmbeddedTexturesAt { get; private init; } = -1;
    /// <summary>The collision bound a <c>.zdr</c> or <c>.zdd</c> drawable embeds (a composite, as in a <c>.zbn</c>); most have none.</summary>
    public CollisionBound? Bound { get; private init; }
    /// <summary>
    /// The mesh clusters whose vertices are in vertex stream resources (<c>.zvert</c>) beside the drawable. Until they
    /// are attached (<see cref="AttachVertexStreams"/>), <see cref="Model"/> lacks those parts of its mesh.
    /// </summary>
    public IReadOnlyList<Gta6StreamedCluster> StreamedClusters { get; }
    readonly List<(Vector3, Vector3)>[] geometryBounds;

    Gta6Drawable(string name, uint dictionaryHash, Drawable model, Gta6Skeleton? skeleton, IReadOnlyList<Gta6Shader> shaders,
        List<(Vector3, Vector3)>[] geometryBounds, IReadOnlyDictionary<DrawableGeometry, uint[]> skinBoneIds,
        IReadOnlyList<Gta6StreamedCluster> streamedClusters, IReadOnlyList<StandIn> standIns)
    {
        Name = name;
        DictionaryHash = dictionaryHash;
        Model = model;
        Skeleton = skeleton;
        Shaders = shaders;
        GeometryBounds = geometryBounds;
        var external = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
        foreach (var (shader, viewed) in shaders.Zip(model.Shaders))
            foreach (var (parameter, hash) in shader.TextureHashes)
                if (viewed.Textures.TryGetValue(parameter == Gta6Shader.DiffuseTexture ? DrawableShader.DiffuseSampler : parameter, out var textureName) &&
                    model.EmbeddedTextures?.Textures.Any(texture => string.Equals(texture.Name, textureName, StringComparison.OrdinalIgnoreCase)) != true)
                    external.TryAdd(textureName, hash);
        DatabaseTextures = external;
        SkinBoneIds = skinBoneIds;
        StreamedClusters = streamedClusters;
        this.geometryBounds = geometryBounds;
        this.standIns = standIns;
    }

    // rmcDrawable: +08 page map (resource root only), +10 shader group, +18 skeleton, +20 bounding sphere, +30 bounds
    // minimum, +40 bounds maximum, +50 to +68 the model arrays of the four LODs (high to very low), +70 LOD distances,
    // +A8 name ("<name>.#dr", or ".#ft" for a fragment's), +C8 the embedded bound (not in a fragment's drawable, where
    // +C8 holds other values).
    internal static Gta6Drawable Read(Gta6Resource resource, long offset, uint dictionaryHash, List<string> issues,
        bool embeddedBound = false)
    {
        var root = resource.Slice(offset, 0xB0);
        long nameAt = resource.Pointer(root[0xA8..], optional: true);
        string name = nameAt < 0 ? "" : resource.ReadString(nameAt);
        foreach (string suffix in (string[])[".#dr", ".#ft"])
            if (name.EndsWith(suffix, StringComparison.Ordinal))
                name = name[..^suffix.Length];
        if (name.Length == 0)
            name = dictionaryHash != 0 ? $"0x{dictionaryHash:X8}" : "drawable";

        long skeletonAt = resource.Pointer(root[0x18..], optional: true);
        var skeleton = skeletonAt < 0 ? null : Gta6Skeleton.Read(resource, skeletonAt);
        long groupAt = resource.Pointer(root[0x10..], optional: true);
        var (textures, shaders) = ReadShaderGroup(resource, groupAt, name, issues);
        long embeddedAt = groupAt < 0 ? -1 : resource.Pointer(resource.Slice(groupAt, 0x20)[0x08..], optional: true);

        const int lodCount = 4;
        var skinBoneIds = new Dictionary<DrawableGeometry, uint[]>(ReferenceEqualityComparer.Instance);
        var maskTexCoords = new Dictionary<DrawableGeometry, Vector2[]>(ReferenceEqualityComparer.Instance);
        var pieces = new Dictionary<DrawableGeometry, byte[]>(ReferenceEqualityComparer.Instance);
        var lods = new List<DrawableGeometry>[lodCount];
        var bounds = new List<(Vector3, Vector3)>[lodCount];
        var clusters = new List<Gta6StreamedCluster>();
        var standIns = new List<StandIn>();
        for (int lod = 0; lod < lodCount; lod++)
        {
            lods[lod] = [];
            bounds[lod] = [];
            long models = resource.Pointer(root[(0x50 + lod * 8)..], optional: true);
            if (models < 0)
                continue;
            foreach (long modelOffset in resource.PointerArray(models))
            {
                var read = ReadModel(resource, modelOffset, skeleton, lods[lod], bounds[lod], skinBoneIds, maskTexCoords, pieces, $"{name} LOD {lod}", issues);
                ReadStreamedClusters(resource, modelOffset, lod, read, clusters, standIns, $"{name} LOD {lod}", issues);
            }
        }
        var (boundsMin, boundsMax) = ViewBounds(Gta6Resource.ReadVector3(root[0x30..]), Gta6Resource.ReadVector3(root[0x40..]), bounds);
        var model = new Drawable
        {
            Name = name,
            BoundsMin = boundsMin,
            BoundsMax = boundsMax,
            Skeleton = skeleton?.ToSkeleton(),
            EmbeddedTextures = textures,
            DictionaryHash = dictionaryHash,
        };
        model.Shaders.AddRange(shaders.Select(shader => ToDrawableShader(shader, textures)));
        for (int lod = 0; lod < lodCount; lod++)
            model.Lods[lod].AddRange(lods[lod]);
        return new Gta6Drawable(name, dictionaryHash, model, skeleton, shaders, bounds, skinBoneIds, clusters, standIns)
            { Bound = embeddedBound ? ReadBound(resource, offset, name, issues) : null, MaskTexCoords = maskTexCoords, Pieces = pieces,
              EmbeddedTexturesAt = textures is { Textures.Count: > 0 } ? embeddedAt : -1 };
    }

    // A geometry whose cluster set has only streamed clusters: its own index buffer is then a coarse stand-in for them,
    // drawn until they stream in, and is left out once they are attached.
    sealed record StandIn(int Lod, DrawableGeometry Geometry, IReadOnlyList<Gta6StreamedCluster> Clusters);

    readonly IReadOnlyList<StandIn> standIns;

    // Models of big static props (levels/americas/props/vehicles_static) carry a cluster table after the usual 0x38 bytes:
    // +40 an atArray of u64 stream hashes (the archive path hashes of .zvert resources; 0 for an unused slot), then one
    // 0x40-byte set per geometry from +50: {atArray of 0x20-byte index buffer descriptors; atArray of {u16 group; u16
    // piece; u16 stream (0xFFFF: the geometry's own vertex buffer); u16 buffer}; atArray of float4 (set 0 only; not
    // decoded)}. The clusters on the geometry's own buffer add up to its own index buffer, so only the streamed ones are
    // read. Other models have other data after +38; one is taken for a cluster table only when the whole table is sound.
    static void ReadStreamedClusters(Gta6Resource resource, long offset, int lod, DrawableGeometry?[] read, List<Gta6StreamedCluster> output,
        List<StandIn> standIns, string label, List<string> issues)
    {
        var model = resource.Slice(offset, 0x38);
        int geometries = read.Length;
        long end = offset + 0x50 + 0x40L * geometries - 0x10;
        if (geometries == 0 || end > resource.SystemSize || BitConverter.ToUInt64(resource.Slice(offset + 0x38, 8)) != 0 ||
            ClusterArray(resource, offset + 0x40, 8) is not (long hashesAt, int streamCount) || streamCount == 0)
            return;
        var sets = new (long Descriptors, long Maps, int Count)[geometries];
        for (int geometry = 0; geometry < geometries; geometry++)
        {
            long set = offset + 0x50 + 0x40L * geometry;
            if (ClusterArray(resource, set, 0x20) is not (long descriptors, int count) || ClusterArray(resource, set + 0x10, 8) is not (long maps, int mapCount) ||
                mapCount != count)
                return;
            for (int i = 0; i < count; i++)
            {
                var map = resource.Slice(maps + i * 8L, 8);
                int stream = Gta6Resource.U16(map[4..]);
                if ((stream >= streamCount && stream != 0xFFFF) || Gta6Resource.U16(map[6..]) > 0xFF)
                    return;
            }
            sets[geometry] = (descriptors, maps, count);
        }

        var hashes = resource.Slice(hashesAt, streamCount * 8L);
        long shaderIndices = resource.Pointer(model[0x20..], optional: true);
        for (int geometry = 0; geometry < geometries; geometry++)
        {
            int shader = shaderIndices < 0 ? 0 : Gta6Resource.U16(resource.Slice(shaderIndices + geometry * 2L, 2));
            var (descriptors, maps, count) = sets[geometry];
            var streamed = new List<Gta6StreamedCluster>();
            bool own = false;
            for (int i = 0; i < count; i++)
            {
                var map = resource.Slice(maps + i * 8L, 8);
                int stream = Gta6Resource.U16(map[4..]);
                if (stream == 0xFFFF)
                {
                    own = true;
                    continue;
                }
                try
                {
                    // The stream's vertex count is not known here; the indices are checked when the stream is attached.
                    var indices = Gta6DrawableGeometry.ReadTriangles(resource, descriptors + i * 0x20L, 65536);
                    streamed.Add(new Gta6StreamedCluster(lod, geometry, shader, Gta6Resource.U16(map), Gta6Resource.U16(map[2..]),
                        BitConverter.ToUInt64(hashes[(stream * 8)..]), Gta6Resource.U16(map[6..]), indices));
                }
                catch (InvalidDataException error)
                {
                    issues.Add($"{label}, geometry {geometry + 1}, streamed cluster {i + 1}: {error.Message}");
                }
            }
            output.AddRange(streamed);
            if (!own && streamed.Count > 0 && read[geometry] is { } standIn)
                standIns.Add(new StandIn(lod, standIn, streamed));
        }
    }

    // An atArray {T* items; u16 count; u16 capacity} with count = capacity, in the system section; (0, 0) when empty.
    static (long Offset, int Count)? ClusterArray(Gta6Resource resource, long offset, int itemSize)
    {
        var array = resource.Slice(offset, 0x10);
        ulong pointer = BitConverter.ToUInt64(array);
        int count = Gta6Resource.U16(array[8..]);
        if (pointer == 0)
            return count == 0 ? (0, 0) : null;
        if (pointer >> 28 != 5 || count != Gta6Resource.U16(array[10..]) || (long)(pointer & 0x0FFFFFFF) + (long)count * itemSize > resource.SystemSize)
            return null;
        return ((long)(pointer & 0x0FFFFFFF), count);
    }

    /// <summary>
    /// Adds the streamed clusters (<see cref="StreamedClusters"/>) to <see cref="Model"/>, each as a geometry drawn from
    /// the vertex stream <paramref name="find"/> gives for its hash, and drops the coarse stand-ins they replace. Returns
    /// the number of clusters added; clusters whose stream is missing or does not fit are left out.
    /// </summary>
    public int AttachVertexStreams(Func<ulong, Gta6VertexStreams?> find, List<string>? issues = null)
    {
        var added = new HashSet<Gta6StreamedCluster>(ReferenceEqualityComparer.Instance);
        foreach (var cluster in StreamedClusters)
        {
            if (find(cluster.StreamHash) is not { } streams || cluster.BufferIndex >= streams.Buffers.Count)
                continue;
            var buffer = streams.Buffers[cluster.BufferIndex];
            if (cluster.Indices.Any(index => index >= buffer.VertexCount))
            {
                issues?.Add($"{Name} LOD {cluster.Lod}: a streamed cluster refers to vertices outside its vertex buffer.");
                continue;
            }
            Model.Lods[cluster.Lod].Add(buffer.ToGeometry(cluster.Indices, cluster.ShaderIndex));
            geometryBounds[cluster.Lod].Add((buffer.Minimum, buffer.Maximum));
            added.Add(cluster);
        }
        foreach (var standIn in standIns)
        {
            int at = Model.Lods[standIn.Lod].IndexOf(standIn.Geometry);
            if (at >= 0 && standIn.Clusters.All(added.Contains))
            {
                Model.Lods[standIn.Lod].RemoveAt(at);
                geometryBounds[standIn.Lod].RemoveAt(at);
            }
        }
        return added.Count;
    }

    /// <summary>
    /// A drawable of only the clusters drawn from one vertex stream resource, with this drawable's shaders, so that the
    /// stream can be shown on its own; null when no cluster uses it.
    /// </summary>
    public Gta6Drawable? StreamOnly(ulong streamHash, Gta6VertexStreams streams, string name)
    {
        var bounds = new List<(Vector3, Vector3)>[Model.Lods.Length];
        var lods = new List<DrawableGeometry>[Model.Lods.Length];
        for (int lod = 0; lod < lods.Length; lod++)
            (lods[lod], bounds[lod]) = ([], []);
        foreach (var cluster in StreamedClusters)
        {
            if (cluster.StreamHash != streamHash || cluster.BufferIndex >= streams.Buffers.Count)
                continue;
            var buffer = streams.Buffers[cluster.BufferIndex];
            if (cluster.Indices.Any(index => index >= buffer.VertexCount))
                continue;
            lods[cluster.Lod].Add(buffer.ToGeometry(cluster.Indices, cluster.ShaderIndex));
            bounds[cluster.Lod].Add((buffer.Minimum, buffer.Maximum));
        }
        var boxes = bounds.SelectMany(lod => lod).ToList();
        if (boxes.Count == 0)
            return null;
        var model = new Drawable
        {
            Name = name,
            BoundsMin = boxes.Aggregate(new Vector3(float.MaxValue), (sum, box) => Vector3.Min(sum, box.Item1)),
            BoundsMax = boxes.Aggregate(new Vector3(float.MinValue), (sum, box) => Vector3.Max(sum, box.Item2)),
            Skeleton = Model.Skeleton,
            EmbeddedTextures = Model.EmbeddedTextures,
            DictionaryHash = DictionaryHash,
        };
        model.Shaders.AddRange(Model.Shaders);
        for (int lod = 0; lod < lods.Length; lod++)
            model.Lods[lod].AddRange(lods[lod]);
        return new Gta6Drawable(name, DictionaryHash, model, Skeleton, Shaders, bounds,
            new Dictionary<DrawableGeometry, uint[]>(ReferenceEqualityComparer.Instance), [], []) { Bound = Bound };
    }

    /// <summary>
    /// The drawable with other geometry in place of its own, as its only level of detail, each geometry skinned to the
    /// bones whose ids are given per palette slot. Its shaders stay. Groom parts (hair, brows, beards) are placeholders
    /// whose strands live in secondary motion setups (<see cref="Gta6HairSetup"/>), and are shown with their strands.
    /// </summary>
    internal Gta6Drawable WithGeometry(IReadOnlyList<(DrawableGeometry Geometry, uint[] BoneIds)> geometries)
    {
        var low = new Vector3(float.MaxValue);
        var high = new Vector3(float.MinValue);
        foreach (var (geometry, _) in geometries)
            foreach (var position in geometry.Positions())
            {
                low = Vector3.Min(low, position);
                high = Vector3.Max(high, position);
            }
        if (geometries.Count == 0)
            (low, high) = (Model.BoundsMin, Model.BoundsMax);
        var model = new Drawable
        {
            Name = Model.Name,
            BoundsMin = low,
            BoundsMax = high,
            EmbeddedTextures = Model.EmbeddedTextures,
            DictionaryHash = Model.DictionaryHash,
        };
        model.Shaders.AddRange(Model.Shaders);
        model.Lods[0].AddRange(geometries.Select(entry => entry.Geometry));
        var bounds = new List<(Vector3, Vector3)>[GeometryBounds.Length];
        for (int lod = 0; lod < bounds.Length; lod++)
            bounds[lod] = lod == 0 ? [.. geometries.Select(_ => (low, high))] : [];
        var ids = new Dictionary<DrawableGeometry, uint[]>(ReferenceEqualityComparer.Instance);
        foreach (var (geometry, boneIds) in geometries)
            ids[geometry] = boneIds;
        return new Gta6Drawable(Name, DictionaryHash, model, null, Shaders, bounds, ids, [], []);
    }

    static CollisionBound? ReadBound(Gta6Resource resource, long offset, string name, List<string> issues)
    {
        ulong pointer = BitConverter.ToUInt64(resource.Slice(offset + 0xC8, 8));
        if (pointer == 0)
            return null;
        try
        {
            return CollisionBound.ReadGta6(resource, pointer);
        }
        catch (InvalidDataException error)
        {
            issues.Add($"{name} collision: {error.Message}");
            return null;
        }
    }

    /// <summary>
    /// The box the drawable is shown in. A part attached to a bone (a vehicle's bumper, a door) keeps its vertices about
    /// the bone while its own box is where it sits on the whole model, so when its geometry lies outside that box, the
    /// geometry's boxes (from the most detailed level with any) are used instead.
    /// </summary>
    static (Vector3 Min, Vector3 Max) ViewBounds(Vector3 min, Vector3 max, List<(Vector3 Min, Vector3 Max)>[] lods)
    {
        const float tolerance = 0.01f;
        foreach (var boxes in lods)
        {
            var finite = boxes.Where(box => float.IsFinite(box.Min.X) && float.IsFinite(box.Max.X)).ToList();
            if (finite.Count == 0)
                continue;
            var low = finite.Aggregate(new Vector3(float.MaxValue), (sum, box) => Vector3.Min(sum, box.Min));
            var high = finite.Aggregate(new Vector3(float.MinValue), (sum, box) => Vector3.Max(sum, box.Max));
            bool inside = Vector3.Min(low, min - new Vector3(tolerance)) == min - new Vector3(tolerance)
                && Vector3.Max(high, max + new Vector3(tolerance)) == max + new Vector3(tolerance);
            return inside ? (min, max) : (low, high);
        }
        return (min, max);
    }

    // grmModel: +08 geometries, +14 u16 the number of bones blend indices address, +18 bounds (one box, or the union and
    // then one per geometry), +20 the shader of each geometry (u16), +28 the bones: when the count is the drawable's own
    // skeleton's (vehicles, props), blend indices are its bone indices and this is a bit mask of the bones used; otherwise
    // (ped parts, which carry no skeleton or only garment bones) it is the sorted ids of the bones blend indices address,
    // which belong to the ped's body skeleton.
    static DrawableGeometry?[] ReadModel(Gta6Resource resource, long offset, Gta6Skeleton? skeleton, List<DrawableGeometry> output,
        List<(Vector3, Vector3)> bounds, Dictionary<DrawableGeometry, uint[]> skinBoneIds, Dictionary<DrawableGeometry, Vector2[]> maskTexCoords, Dictionary<DrawableGeometry, byte[]> pieces,
        string label, List<string> issues)
    {
        var model = resource.Slice(offset, 0x38);
        var geometries = resource.PointerArray(offset + 0x08);
        int boneCount = Gta6Resource.U16(model[0x14..]);
        uint[]? boneIds = null;
        long boneTable = resource.Pointer(model[0x28..], optional: true);
        if (boneCount > 0 && boneTable >= 0 && boneCount != (skeleton?.Bones.Count ?? 0))
        {
            var table = resource.Slice(boneTable, boneCount * 4L);
            boneIds = new uint[boneCount];
            for (int i = 0; i < boneCount; i++)
                boneIds[i] = Gta6Resource.U32(table[(i * 4)..]);
        }
        long shaderIndices = resource.Pointer(model[0x20..], optional: true);
        ReadOnlySpan<byte> shaders = shaderIndices < 0 ? [] : resource.Slice(shaderIndices, geometries.Length * 2);
        int firstBox = geometries.Length > 1 ? 1 : 0;
        long boxesAt = resource.Pointer(model[0x18..], optional: true);
        ReadOnlySpan<byte> boxes = boxesAt < 0 ? [] : resource.Slice(boxesAt, (geometries.Length + firstBox) * 0x20L);
        var read = new DrawableGeometry?[geometries.Length];
        for (int i = 0; i < geometries.Length; i++)
        {
            try
            {
                var geometry = Gta6DrawableGeometry.Read(resource, geometries[i], shaders.IsEmpty ? 0 : Gta6Resource.U16(shaders[(i * 2)..]));
                if (boneIds != null && geometry.BonePalette.Length > 0)
                {
                    // The palette holds positions in the model's bone table; keep their ids, and point the palette at the
                    // drawable's own bones where it has them (out of range otherwise, so those vertices stay in place).
                    var palette = geometry.BonePalette.ToArray();
                    var ids = new uint[palette.Length];
                    for (int slot = 0; slot < palette.Length; slot++)
                    {
                        if (palette[slot] >= boneIds.Length)
                            throw new InvalidDataException("A blend index lies outside the model's bone table.");
                        ids[slot] = boneIds[palette[slot]];
                        palette[slot] = skeleton?.IndexOf(ids[slot]) is int own and >= 0 ? (ushort)own : ushort.MaxValue;
                    }
                    geometry.BonePalette = palette;
                    skinBoneIds[geometry] = ids;
                    // Ped parts' third texture coordinates: body parts map garments' body masks with them.
                    if (Gta6DrawableGeometry.ReadTexCoordSet(resource, geometries[i], 2) is { } maskUvs)
                        maskTexCoords[geometry] = maskUvs;
                    if (Gta6DrawableGeometry.ReadPieces(resource, geometries[i]) is { } numbers)
                        pieces[geometry] = numbers;
                }
                output.Add(geometry);
                read[i] = geometry;
                var box = boxes.IsEmpty ? boxes : boxes[((i + firstBox) * 0x20)..];
                bounds.Add(box.IsEmpty ? (new Vector3(float.NegativeInfinity), new Vector3(float.PositiveInfinity))
                    : (Gta6Resource.ReadVector3(box), Gta6Resource.ReadVector3(box[0x10..])));
            }
            catch (Exception error) when (error is InvalidDataException or OverflowException)
            {
                issues.Add($"{label}, geometry {i + 1}: {error.Message}");
            }
        }
        return read;
    }

    // Shader group: +08 embedded texture dictionary (often present but empty), +10 shaders. Shader (0x40): +00 joaat of
    // the shader's name, +04 u32, +08 parameter values, +10 texture pointers, +20 parameter layout {u8 1; u8 textures;
    // ...} and then {u32 parameter hash; u32 location} per parameter, the textures first. A texture (0x50, the
    // dictionary's texture block without pixel data) names its texture at +30.
    static (TextureDictionary? Textures, IReadOnlyList<Gta6Shader> Shaders) ReadShaderGroup(Gta6Resource resource, long offset, string name,
        List<string> issues)
    {
        if (offset < 0)
            return (null, []);
        var group = resource.Slice(offset, 0x20);
        TextureDictionary? textures = null;
        long dictionary = resource.Pointer(group[0x08..], optional: true);
        if (dictionary >= 0 && Gta6Resource.U16(resource.Slice(dictionary + 0x38, 2)) > 0)
        {
            var embedded = Gta6TextureDictionary.LoadEmbedded(resource.Data, resource.Flags, dictionary);
            issues.AddRange(embedded.Issues.Select(issue => $"{name} embedded textures: {issue}"));
            textures = embedded.Dictionary;
        }
        var shaders = new List<Gta6Shader>();
        foreach (long shaderOffset in resource.PointerArray(offset + 0x10))
        {
            var shader = resource.Slice(shaderOffset, 0x40);
            var parameters = new Dictionary<uint, uint>();
            var databaseHashes = new Dictionary<uint, ulong>();
            long layout = resource.Pointer(shader[0x20..], optional: true);
            long pointers = resource.Pointer(shader[0x10..], optional: true);
            int count = layout < 0 || pointers < 0 ? 0 : resource.Slice(layout, 2)[1];
            for (int i = 0; i < count; i++)
            {
                long texture = resource.Pointer(resource.Slice(pointers + i * 8, 8), optional: true);
                long nameRecord = texture < 0 ? -1 : resource.Pointer(resource.Slice(texture + 0x30, 8), optional: true);
                if (nameRecord < 0)
                    continue;
                uint parameter = Gta6Resource.U32(resource.Slice(layout + 8 + i * 8, 4));
                parameters[parameter] = ReadNameHash(resource, nameRecord);
                if (ReadDatabaseHash(resource, nameRecord) is ulong databaseHash)
                    databaseHashes[parameter] = databaseHash;
            }
            shaders.Add(new Gta6Shader(Gta6Resource.U32(shader), parameters) { TextureHashes = databaseHashes });
        }
        return (textures, shaders);
    }

    // A texture name record: 8 zero bytes and then the name, or a pointer tagged with +5 to {u32 6; u32 0; u32 joaat(name)}.
    static uint ReadNameHash(Gta6Resource resource, long offset)
    {
        ulong record = BitConverter.ToUInt64(resource.Slice(offset, 8));
        return record == 0
            ? GtaHash.Joaat(resource.ReadString(offset + 8))
            : Gta6Resource.U32(resource.Slice(resource.Offset(record & ~7UL) + 8, 4));
    }

    // The texture database's hash of a texture's name: kept after the joaat in a {u32 6; u32 0; u32 joaat; u32 0; tagged self
    // pointer; u64 hash} record, or the hash of the name itself (MurmurHash3, as RPF9 paths).
    static ulong? ReadDatabaseHash(Gta6Resource resource, long offset)
    {
        ulong record = BitConverter.ToUInt64(resource.Slice(offset, 8));
        if (record == 0)
            return Gta6TextureDatabase.NameHash(resource.ReadString(offset + 8));
        long at = resource.Offset(record & ~7UL);
        if (at < 0 || at + 0x20 > resource.Data.Length || Gta6Resource.U32(resource.Slice(at, 4)) != 6)
            return null;
        return BitConverter.ToUInt64(resource.Slice(at + 0x18, 8));
    }

    // The viewer finds a shader's textures by name: an embedded texture's own name when the drawable has it, otherwise the
    // hash written the way hash-named textures are named. GTA VI's DiffuseTex stands in for GTA V's DiffuseSampler.
    static DrawableShader ToDrawableShader(Gta6Shader shader, TextureDictionary? embedded)
    {
        var result = new DrawableShader { NameHash = shader.NameHash };
        foreach (var (parameter, texture) in shader.Textures)
        {
            string name = embedded?.Textures.FirstOrDefault(candidate => Gta6TextureDictionary.NameHash(candidate.Name) == texture)?.Name
                ?? Gta6TextureDictionary.HashName(texture);
            result.Textures[parameter == Gta6Shader.DiffuseTexture ? DrawableShader.DiffuseSampler : parameter] = name;
        }
        return result;
    }
}

/// <summary>Every drawable of a GTA VI <c>.zdr</c> (type 2), <c>.zft</c> (type 3) or <c>.zdd</c> (type 4) resource.</summary>
public sealed class Gta6DrawableFile
{
    public const uint DrawableKind = 2, FragmentKind = 3, DictionaryKind = 4;

    public uint Kind { get; }
    public IReadOnlyList<Gta6Drawable> Drawables { get; }
    public IReadOnlyList<string> Issues { get; }

    /// <summary>The drawables as the model viewer draws them.</summary>
    public IReadOnlyList<Drawable> Models => [.. Drawables.Select(drawable => drawable.Model)];

    /// <summary>The embedded collision bound of each model that has one.</summary>
    public IReadOnlyDictionary<Drawable, CollisionBound> CollisionBounds =>
        Drawables.Where(drawable => drawable.Bound != null).ToDictionary(drawable => drawable.Model, drawable => drawable.Bound!);

    /// <summary>
    /// The archive path hashes of the vertex stream resources (<c>.zvert</c>) the drawables' streamed clusters are drawn
    /// from; empty for nearly every drawable.
    /// </summary>
    public IReadOnlyCollection<ulong> StreamHashes => [.. Drawables.SelectMany(drawable => drawable.StreamedClusters).Select(cluster => cluster.StreamHash).Distinct()];

    readonly List<string> issues;

    Gta6DrawableFile(uint kind, IReadOnlyList<Gta6Drawable> drawables, List<string> issues)
    {
        Kind = kind;
        Drawables = drawables;
        Issues = this.issues = issues;
    }

    /// <summary>
    /// Completes the drawables' meshes with their streamed clusters (see <see cref="Gta6Drawable.AttachVertexStreams"/>),
    /// reading each vertex stream resource <paramref name="find"/> gives for a hash. Returns the number of clusters added.
    /// </summary>
    public int AttachVertexStreams(Func<ulong, Gta6VertexStreams?> find) => Drawables.Sum(drawable => drawable.AttachVertexStreams(find, issues));

    /// <summary>
    /// The clusters the drawables draw from one vertex stream resource (<c>.zvert</c>), as drawables of their own (see
    /// <see cref="Gta6Drawable.StreamOnly"/>); null when none of them uses the stream.
    /// </summary>
    public Gta6DrawableFile? StreamOnly(ulong streamHash, Gta6VertexStreams streams, string name)
    {
        var drawables = Drawables.Select(drawable => drawable.StreamOnly(streamHash, streams, name)).OfType<Gta6Drawable>().ToList();
        return drawables.Count == 0 ? null : new Gta6DrawableFile(Kind, drawables, []);
    }

    public static bool IsDrawableKind(uint kind) => kind is DrawableKind or FragmentKind or DictionaryKind;

    /// <param name="data">The resource's inflated data: its system section, then its graphics section.</param>
    /// <param name="resourceFlags">The resource record's page flags.</param>
    /// <param name="kind">The resource type: 2 drawable, 3 fragment, 4 drawable dictionary.</param>
    public static Gta6DrawableFile Load(byte[] data, ulong resourceFlags, uint kind)
    {
        var resource = new Gta6Resource(data, resourceFlags);
        var issues = new List<string>();
        var drawables = new List<Gta6Drawable>();
        switch (kind)
        {
            case DrawableKind:
                drawables.Add(Gta6Drawable.Read(resource, 0, 0, issues, embeddedBound: true));
                break;
            case FragmentKind:
                // fragType: +18 the main drawable. Its other drawables (cloth, glass) are not read yet.
                drawables.Add(Gta6Drawable.Read(resource, resource.Pointer(resource.Slice(0x18, 8)), 0, issues));
                break;
            case DictionaryKind:
                // pgDictionary: +20 the entries' name hashes, +30 the drawables.
                var entries = resource.PointerArray(0x30);
                if (Gta6Resource.U16(resource.Slice(0x28, 2)) != entries.Length)
                    throw new InvalidDataException("The drawable dictionary's hash and drawable counts differ.");
                ReadOnlySpan<byte> hashes = entries.Length == 0 ? [] : resource.Slice(resource.Pointer(resource.Slice(0x20, 8)), entries.Length * 4);
                for (int i = 0; i < entries.Length; i++)
                {
                    uint hash = Gta6Resource.U32(hashes[(i * 4)..]);
                    try
                    {
                        drawables.Add(Gta6Drawable.Read(resource, entries[i], hash, issues, embeddedBound: true));
                    }
                    catch (Exception error) when (error is InvalidDataException or OverflowException)
                    {
                        issues.Add($"0x{hash:X8}: {error.Message}");
                    }
                }
                break;
            default:
                throw new InvalidDataException($"GTA VI resource type {kind} is not a drawable.");
        }
        return new Gta6DrawableFile(kind, drawables, issues);
    }

    /// <summary>Bone id (joaat of the bone's name, as clip dictionaries store it) to name, over every drawable's skeleton.</summary>
    public IReadOnlyDictionary<uint, string> BoneNames() => Gta6Skeleton.BuildBoneNames(Drawables.Select(drawable => drawable.Skeleton));
}
