using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>Settings for <see cref="Gta6PedPartConverter"/>.</summary>
public sealed class Gta6PedPartOptions
{
    /// <summary>Move the vertices from the GTA V skeleton's bind pose onto the GTA VI body (see <see cref="Gta6PedRetarget"/>).</summary>
    public bool Retarget { get; init; } = true;
    /// <summary>Which of the GTA V part's geometries to bring over; when null, see <see cref="KeepToTemplateRegion"/>.</summary>
    public Func<DrawableGeometry, bool>? IncludeGeometry { get; init; }
    /// <summary>
    /// Leave out GTA V geometries lying mostly (over 20 %) outside the region the replaced part covers, such as the bare
    /// arms of a GTA V upper body put in place of a T-shirt (GTA VI's hands part has the arms). All are kept when none
    /// lies inside.
    /// </summary>
    public bool KeepToTemplateRegion { get; init; } = true;
    /// <summary>
    /// Push vertices lying inside the replaced part's surface out to just over it (up to 5 cm), so a garment is nowhere
    /// tighter than the one it replaces and the body does not show through. Null (the default) does it for garments, which
    /// carry a garment skeleton of their own; body parts (heads, hands) keep their shape.
    /// </summary>
    public bool? FitOverTemplate { get; init; }
    /// <summary>
    /// The body's skin parts (the hands kit's arms and torso, the feet kit's legs: <see cref="Gta6PedAssembly.BodySkinParts"/>):
    /// when the part is fitted over the template, it is also pushed out of these, where it reaches past the part it
    /// replaces (jeans in place of shorts).
    /// </summary>
    public IReadOnlyList<DrawableGeometry>? BodySurfaces { get; init; }
    /// <summary>
    /// The part being replaced, when the template is another part (one whose shader suits the new part better, such as a
    /// legacy ped's, which samples a diffuse texture): its region and surface are used to fit the new part, and
    /// <see cref="Name"/> should give its name.
    /// </summary>
    public Gta6Drawable? Replaced { get; init; }
    /// <summary>
    /// The name the converted drawable takes (its dictionary key is the joaat hash of it), when it is not the template's:
    /// the name of the part replaced.
    /// </summary>
    public string? Name { get; init; }
    /// <summary>
    /// A colour texture (the GTA V part's diffuse) to embed in the drawable's shader group and give the template shader's
    /// <c>DiffuseTex</c>, in place of the texture the template names. Its mips are kept as they are.
    /// </summary>
    public Texture? Diffuse { get; init; }
    /// <summary>
    /// Page flags the converted part must have exactly (the replaced entry's, for an in-place replacement): its sections
    /// are padded to those sizes, and the graphics laid out in the memory chunks they give. A part that does not fit
    /// throws <see cref="Gta6PartDoesNotFitException"/>.
    /// </summary>
    public ulong? Sections { get; init; }
    /// <summary>
    /// For each of the template's levels of detail, the cell size (metres) the GTA V mesh is simplified with by merging
    /// vertices in one cell (and on the same side of a texture seam); 0 or missing keeps it as it is.
    /// </summary>
    public IReadOnlyList<float>? Simplify { get; init; }
    /// <summary>
    /// Keep each level's bone table as the template has it, weighting vertices to the nearest bone up the body's
    /// hierarchy that the table has where theirs is missing (levels whose table can't take a bone keep their own table).
    /// Less of the resource changes, so it compresses into a fitted slot more easily; a reduction, as the skinning is
    /// coarser where bones are merged.
    /// </summary>
    public bool KeepTemplateBones { get; init; }
    /// <summary>
    /// A transform the GTA V mesh is placed with (positions and normals) before it is fitted: a rigid model moved from its
    /// own grip onto the one it is held by in GTA VI (a weapon's).
    /// </summary>
    public Matrix4x4? Placement { get; init; }
    /// <summary>
    /// A transform the GTA V mesh takes before it is moved onto the body: a prop's (a hat, glasses, a watch), modelled in
    /// the space of the bone it hangs on, into the ped's.
    /// </summary>
    public Matrix4x4? SourcePlacement { get; init; }
    /// <summary>
    /// With <see cref="FitOverTemplate"/>: push the part out of the body only (<see cref="BodySurfaces"/>), not over the
    /// surface of the part it replaces, so it keeps its own cut.
    /// </summary>
    public bool FitOverSkinOnly { get; init; }
    /// <summary>With <see cref="SkinToFollow"/>: build the copy of the garment that is worn under other clothes, closer to the skin.</summary>
    public bool Under { get; init; }
    /// <summary>The part hangs on the shoulders by straps (a rig, a backpack): they are set down on them.</summary>
    public bool OnShoulders { get; init; }
    /// <summary>The part is a top: with <see cref="SkinToFollow"/>, a tight one is drawn in to the skin (<see cref="IsTight"/>).</summary>
    public bool Top { get; init; }
    /// <summary>The part is worn on the legs: with <see cref="SkinToFollow"/>, trousers (<see cref="HasLegs"/>) are drawn in round the hips, where tops hang over them.</summary>
    public bool Bottom { get; init; }
    /// <summary>How far off the body's skin the part is kept (metres); null for a garment's usual clearance.</summary>
    public float? SkinClearance { get; init; }
    /// <summary>
    /// Give the new part's vertices near the replaced part its skin weights (garment bones included), blended into their
    /// own further off, so the new garment bends as the old one did.
    /// </summary>
    public bool TransferWeights { get; init; } = true;
    /// <summary>
    /// Hang the part on the bones of the wearer's skin under it instead of its own (<see cref="FollowSkin"/>), so the skin
    /// does not come through it as the body's shape bones move; null to keep its own.
    /// </summary>
    public Gta6BodySkin? SkinToFollow { get; init; }
    /// <summary>Store tangent frames as the game's own clothes do (<see cref="Gta6GeometryWriter.Mesh.GameFrames"/>).</summary>
    public bool GameFrames { get; init; }

    /// <summary>Make vertices of the source alike in all but their tangents one (<see cref="Gta6PedPartConverter.FirstOfEach"/>); otherwise each stays.</summary>
    public bool JoinVertices { get; init; }
    /// <summary>The part is a pair of shoes: set them on the feet of <see cref="SkinToFollow"/> first (<see cref="SlideOntoFeet"/>).</summary>
    public bool Shoes { get; init; }
    /// <summary>
    /// Keeps the fitted mesh for the source's other conversions, which differ only in <see cref="Under"/> and in what is taken
    /// from the template (<see cref="Replaced"/>, <see cref="Name"/>, <see cref="Diffuse"/>): a garment's levels of detail. Null fits it each time.
    /// </summary>
    public Gta6PedPartConverter.Fitting? Fitting { get; init; }
    /// <summary>Told of the mesh after each step of the fitting (not of an <see cref="Under"/> copy's); it goes on being changed.</summary>
    internal Action<Port.Gta6PortStep, Gta6PedPartConverter.SourceMesh>? Reached { get; init; }
    /// <summary>
    /// Give every vertex the template's most common value for the vertex elements the source lacks (colours, extra texture
    /// coordinates), not its nearest vertex's: the nearest vertex carries the template's own marks (masks, decals) onto
    /// a part shaped differently (a dark patch on a forearm).
    /// </summary>
    public bool UniformTemplateElements { get; init; }
}

/// <summary>A converted part is larger than the sections or slot it has to fit.</summary>
public sealed class Gta6PartDoesNotFitException(string message) : InvalidOperationException(message);

/// <summary>A converted ped part: the new resource's data and page flags, and what went into it.</summary>
public sealed record Gta6PedPartConversion(byte[] Data, ulong ResourceFlags, uint Kind, int Vertices, int Triangles, IReadOnlyList<string> Notes);

/// <summary>
/// Turns a GTA V ped part (a <c>.ydd</c> component's drawable, skinned to a GTA V ped skeleton) into a GTA VI ped part
/// (<c>.zdd</c>), using a GTA VI part as the template: the template's drawable, shaders, garment skeleton and other data
/// stay, and the geometry of each of its levels of detail is replaced by the GTA V mesh, moved onto the GTA VI body and
/// skinned to its bones by id. Each level keeps as many geometries as the template's (other per-geometry data the
/// drawable holds keeps matching); the GTA V triangles are shared out over them. The part wears the template's textures.
/// Vertex elements whose meaning is not known (colours, extra texture coordinates) are taken from the template's nearest
/// vertex.
/// </summary>
public static partial class Gta6PedPartConverter
{
    const long ChunkSize = 0x10000;
    const float RegionMargin = 0.05f, RegionShare = 0.8f;
    // How far a garment stays off the skin: low-poly garments (GTA V parts are) span skin bumps between their corners.
    const float SkinClearance = 0.012f;
    // More at the shoulders, collarbones and upper chest, where the arms' bending pulls the skin through (in game).
    const float ShoulderClearance = 0.022f;
    static readonly string[] ShoulderBones = ["SKEL_L_Clavicle", "SKEL_R_Clavicle", "SKEL_L_UpperArm", "SKEL_R_UpperArm"];
    // Within this of the replaced garment a vertex takes its skin weights (so it bends as the garment did), its own beyond
    // the second distance, blended between.
    const float WeightTransferNear = 0.01f, WeightTransferFar = 0.04f;

    /// <summary>A vertex of the GTA V part on the GTA VI body.</summary>
    internal sealed class SourceMesh
    {
        public List<Vector3> Positions { get; } = [];
        public List<Vector3> Normals { get; } = [];
        public List<Vector2> TexCoords { get; } = [];
        public List<(int Bone, float Weight)[]> Influences { get; } = [];
        public List<int> Triangles { get; } = [];
        public Vector4[] Tangents { get; set; } = [];

        public SourceMesh Copy()
        {
            var copy = new SourceMesh { Tangents = Tangents };
            copy.Positions.AddRange(Positions);
            copy.Normals.AddRange(Normals);
            copy.TexCoords.AddRange(TexCoords);
            copy.Influences.AddRange(Influences);
            copy.Triangles.AddRange(Triangles);
            return copy;
        }
    }

    /// <param name="templateData">The template part resource's data (system section, then graphics section).</param>
    /// <param name="templateFlags">The template's page flags.</param>
    /// <param name="templateKind">Its resource type: 4 (<c>.zdd</c>) or 2 (<c>.zdr</c>).</param>
    /// <param name="source">The GTA V part (e.g. the drawable of <c>uppr_000_u.ydd</c>).</param>
    /// <param name="sourceSkeleton">The GTA V skeleton the part is skinned to (the ydd's own, or its ped's <c>.yft</c>'s).</param>
    /// <param name="body">The GTA VI body skeleton the part is worn on.</param>
    public static Gta6PedPartConversion Convert(byte[] templateData, ulong templateFlags, uint templateKind, Drawable source,
        Skeleton sourceSkeleton, Gta6Skeleton body, Gta6PedPartOptions? options = null)
    {
        options ??= new Gta6PedPartOptions();
        var resource = new Gta6Resource(templateData, templateFlags);
        long drawable = templateKind switch
        {
            Gta6DrawableFile.DictionaryKind => resource.PointerArray(0x30) is [var only] ? only
                : throw new InvalidDataException("The template drawable dictionary must hold one drawable."),
            Gta6DrawableFile.DrawableKind => 0,
            _ => throw new InvalidDataException($"GTA VI resource type {templateKind} can't be a ped part template."),
        };
        var template = Gta6DrawableFile.Load(templateData, templateFlags, templateKind);
        if (template.Issues.Count > 0)
            throw new InvalidDataException($"The template does not read cleanly: {template.Issues[0]}");
        var templateDrawable = template.Drawables[0];
        if (resource.SystemSize > ChunkSize)
            throw new NotSupportedException("Templates whose system section is over 64 KB are not supported.");

        var replaced = options.Replaced ?? templateDrawable;
        // Bones beyond the body's (the replaced garment's own, such as GM_ garment bones) by index past the body's.
        var extraBones = new List<uint>();
        int BoneIndex(uint id)
        {
            int index = body.IndexOf(id);
            if (index >= 0)
                return index;
            index = extraBones.IndexOf(id);
            if (index < 0)
            {
                index = extraBones.Count;
                extraBones.Add(id);
            }
            return body.Bones.Count + index;
        }
        uint IdOf(int bone) => bone < body.Bones.Count ? body.Bones[bone].Id : extraBones[bone - body.Bones.Count];
        // A bone's bind position by id: the body's, else the replaced garment's skeleton's.
        var bodyGlobals = body.ToSkeleton();
        var garmentGlobals = replaced.Skeleton?.ToSkeleton();
        Vector3? PositionOf(uint id)
        {
            if (body.IndexOf(id) is >= 0 and var b)
                return bodyGlobals.Bones[b].Global.Translation;
            if (replaced.Skeleton?.IndexOf(id) is >= 0 and var g)
                return garmentGlobals!.Bones[g].Global.Translation;
            return null;
        }
        // An extra bone's parent in the replaced garment's skeleton (a body bone or another extra one).
        int? ParentOfExtra(int bone)
        {
            if (replaced.Skeleton is not { } own || own.IndexOf(IdOf(bone)) is not (>= 0 and var at) || own.Bones[at].Parent < 0)
                return null;
            return BoneIndex(own.Bones[own.Bones[at].Parent].Id);
        }

        var surface = options.FitOverTemplate ?? replaced.Skeleton is { Bones.Count: > 0 } ? replaced.Model.Lods.FirstOrDefault(lod => lod.Count > 0) : null;
        Fitted OntoBody() => Fit(source, sourceSkeleton, body, options, replaced, surface, BoneIndex);
        var fitted = options.Fitting is { } fitting && !FitsByTemplate(options, surface) ? fitting.Of(source, options.Under, surface != null, OntoBody, onBody => Settle(onBody, options, body))
            : Settle(OntoBody(), options, body);
        var meshes = fitted.Meshes;
        var notes = fitted.Notes.ToList();

        var patch = templateData.AsSpan(0, (int)resource.SystemSize).ToArray();
        var appended = new List<(byte[] Bytes, Action<long> Placed)>();
        var graphics = new List<(byte[] Bytes, Action<long> Placed)>();
        int vertices = 0, triangles = 0;
        var newLow = new Vector3(float.MaxValue);
        var newHigh = new Vector3(float.MinValue);

        // Declarations referenced by more than one vertex buffer get a copy of their own.
        var declarationUses = new Dictionary<long, int>();
        var lodModels = new long[4][];
        for (int lod = 0; lod < 4; lod++)
        {
            long models = resource.PointerAt(drawable + 0x50 + lod * 8);
            lodModels[lod] = models < 0 ? [] : resource.PointerArray(models);
            foreach (long model in lodModels[lod])
                foreach (long geometry in resource.PointerArray(model + 0x08))
                {
                    long declaration = resource.PointerAt(resource.PointerAt(geometry + 0x08) + 0x40);
                    declarationUses[declaration] = declarationUses.GetValueOrDefault(declaration) + 1;
                }
        }

        for (int lod = 0; lod < 4; lod++)
        {
            if (lodModels[lod].Length == 0)
                continue;
            if (lodModels[lod].Length > 1)
                throw new NotSupportedException("Templates with more than one model in a level of detail are not supported.");
            long model = lodModels[lod][0];
            var mesh = meshes[lod] ?? meshes.Take(lod).LastOrDefault(found => found != null) ?? meshes.First(found => found != null)!;
            if (options.Simplify is { } cells && lod < cells.Count && cells[lod] > 0)
            {
                int before = mesh.Positions.Count, trianglesBefore = mesh.Triangles.Count / 3;
                mesh = Cluster(mesh, cells[lod]);
                notes.Add($"LOD {lod} simplified ({cells[lod] * 100:0.#} cm cells): {before:N0} vertices and {trianglesBefore:N0} triangles " +
                    $"to {mesh.Positions.Count:N0} and {mesh.Triangles.Count / 3:N0}.");
            }
            var geometryOffsets = resource.PointerArray(model + 0x08);
            int count = geometryOffsets.Length;
            int sourceTriangles = mesh.Triangles.Count / 3;
            if (count == 0 || sourceTriangles < count)
                throw new InvalidDataException($"LOD {lod} of the template has {count} geometries; the GTA V part has {sourceTriangles} triangles.");

            // The template's own vertices of this level, for the elements taken from the nearest one.
            var templateGeometries = templateDrawable.Model.Lods[lod];
            if (templateGeometries.Count != count)
                throw new InvalidDataException($"LOD {lod} of the template does not read completely.");
            var templateLayouts = new Gta6GeometryWriter.Layout[count];
            for (int i = 0; i < count; i++)
                templateLayouts[i] = Gta6GeometryWriter.Layout.Read(resource, resource.PointerAt(geometryOffsets[i] + 0x08), resource.PointerAt(geometryOffsets[i] + 0x40));

            // Share the triangles out in order, as many geometries as the template's.
            var chunks = new List<(ushort[] Indices, int[] Vertices)>();
            for (int i = 0; i < count; i++)
            {
                int first = (int)((long)sourceTriangles * i / count), last = (int)((long)sourceTriangles * (i + 1) / count);
                var map = new Dictionary<int, int>();
                var used = new List<int>();
                var indices = new ushort[(last - first) * 3];
                for (int t = first * 3; t < last * 3; t++)
                {
                    int vertex = mesh.Triangles[t];
                    if (!map.TryGetValue(vertex, out int local))
                    {
                        map.Add(vertex, local = used.Count);
                        used.Add(vertex);
                    }
                    if (local > ushort.MaxValue)
                        throw new PartTooLargeException($"More than {ushort.MaxValue + 1:N0} vertices in one piece, the most a part of GTA VI can have.");
                    indices[t - first * 3] = (ushort)local;
                }
                chunks.Add((indices, used.ToArray()));
            }

            // The model's bone table: the sorted ids of every body bone the level's vertices are weighted to.
            var weightsByVertex = new Dictionary<int, (int Bone, byte Weight)[]>();
            foreach (var (_, used) in chunks)
                foreach (int vertex in used)
                    weightsByVertex.TryAdd(vertex, Quantize(mesh.Influences[vertex]));
            long oldTable = resource.PointerAt(model + 0x28);
            int oldCount = resource.U16(model + 0x14);
            uint[] templateIds = oldTable >= 0 ? [.. Enumerable.Range(0, oldCount).Select(i => resource.U32(oldTable + i * 4))] : [];
            if (options.KeepTemplateBones && templateIds.Length > 0 && KeptBones(body, templateIds, weightsByVertex, IdOf, ParentOfExtra, PositionOf, BoneIndex) is { } merged)
            {
                weightsByVertex = merged.Weights;
                notes.Add($"LOD {lod} keeps the template's bone table ({templateIds.Length} bones; {merged.Moved} weighted to a parent instead).");
            }
            else
                templateIds = [];
            var ids = templateIds.Length > 0 ? templateIds : weightsByVertex.Values.SelectMany(weights => weights).Where(entry => entry.Weight > 0)
                .Select(entry => IdOf(entry.Bone)).Distinct().Order().ToArray();
            // A table as long as the part's own skeleton would be read as indices into that skeleton: add an unused bone.
            if (templateIds.Length == 0 && ids.Length == (templateDrawable.Skeleton?.Bones.Count ?? -1))
                ids = [.. ids.Append(body.Bones.Select(bone => bone.Id).First(id => !ids.Contains(id))).Order()];
            if (ids.Length > 0x3FF)
                throw new InvalidOperationException("The part is weighted to more bones than a GTA VI model addresses.");
            var tablePosition = ids.Select((id, position) => (id, position)).ToDictionary(entry => entry.id, entry => (ushort)entry.position);

            var low = new Vector3(float.MaxValue);
            var high = new Vector3(float.MinValue);
            foreach (var (_, used) in chunks)
                foreach (int vertex in used)
                {
                    low = Vector3.Min(low, mesh.Positions[vertex]);
                    high = Vector3.Max(high, mesh.Positions[vertex]);
                }
            if (lod == 0 || newLow.X == float.MaxValue)
                (newLow, newHigh) = (Vector3.Min(newLow, low), Vector3.Max(newHigh, high));

            var boxes = new List<(Vector3, Vector3)>();
            for (int i = 0; i < count; i++)
            {
                var (indices, used) = chunks[i];
                var layout = templateLayouts[i];
                var bones = new ushort[used.Length * 8];
                var weights = new byte[used.Length * 8];
                for (int v = 0; v < used.Length; v++)
                {
                    var influences = weightsByVertex[used[v]];
                    for (int k = 0; k < influences.Length; k++)
                    {
                        bones[v * 8 + k] = influences[k].Weight > 0 ? tablePosition[IdOf(influences[k].Bone)] : (ushort)0;
                        weights[v * 8 + k] = influences[k].Weight;
                    }
                }
                var positions = used.Select(vertex => mesh.Positions[vertex]).ToArray();
                var raw = TransferFromTemplate(resource, layout, positions, geometryOffsets, templateLayouts, templateGeometries, options.UniformTemplateElements);
                if (templateDrawable.Skeleton?.Bones.Count != body.Bones.Count)   // not a model on its own skeleton (a weapon)
                    ClearWeightGradients(raw, layout);
                var encoded = Gta6GeometryWriter.Encode(layout, new Gta6GeometryWriter.Mesh
                {
                    Positions = positions,
                    Normals = [.. used.Select(vertex => mesh.Normals[vertex])],
                    Tangents = [.. used.Select(vertex => mesh.Tangents[vertex])],
                    TexCoords = [.. used.Select(vertex => mesh.TexCoords[vertex])],
                    Bones = bones,
                    Weights = weights,
                    Raw = raw,
                    Indices = indices,
                    GameFrames = options.GameFrames,
                }, low, high);
                vertices += used.Length;
                triangles += encoded.Triangles;
                boxes.Add((encoded.Minimum, encoded.Maximum));
                PatchGeometry(resource, patch, appended, graphics, declarationUses, geometryOffsets[i], encoded, ids.Length);
            }

            // grmModel: +14 u16 bone count, +18 bounds (the union first when there are several geometries; w repeats x),
            // +28 the bone ids, +30 flags (low 9 bits the bone count).
            BinaryPrimitives.WriteUInt16LittleEndian(patch.AsSpan((int)model + 0x14), (ushort)ids.Length);
            uint flags = BinaryPrimitives.ReadUInt32LittleEndian(patch.AsSpan((int)model + 0x30));
            BinaryPrimitives.WriteUInt32LittleEndian(patch.AsSpan((int)model + 0x30), (flags & ~0x1FFu) | (uint)Math.Min(ids.Length, 0x1FF));
            long boundsAt = resource.PointerAt(model + 0x18);
            if (boundsAt >= 0)
            {
                var list = count > 1 ? [(low, high), .. boxes] : boxes;
                for (int i = 0; i < list.Count; i++)
                {
                    WriteBox(patch.AsSpan((int)boundsAt + i * 0x20), list[i].Item1);
                    WriteBox(patch.AsSpan((int)boundsAt + i * 0x20 + 0x10), list[i].Item2);
                }
            }
            var table = new byte[Math.Max(4, ids.Length * 4)];
            for (int i = 0; i < ids.Length; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(i * 4), ids[i]);
            long modelAt = model;
            // The new table goes over the template's own when that is long enough (so the system section need not grow,
            // which a part fitted to its slot can't), the rest of the old one cleared; otherwise after the sections' end.
            int tableUses = lodModels.SelectMany(models => models).Count(other => resource.PointerAt(other + 0x28) == oldTable);
            if (templateIds.Length > 0)
            {
                // The template's table, kept as it is.
            }
            else if (oldTable >= 0 && oldCount * 4 >= table.Length && tableUses == 1)
            {
                patch.AsSpan((int)oldTable, oldCount * 4).Clear();
                table.CopyTo(patch, oldTable);
            }
            else
                appended.Add((table, at => BinaryPrimitives.WriteUInt64LittleEndian(patch.AsSpan((int)modelAt + 0x28), 0x5000_0000UL | (ulong)at)));
        }

        // The drawable's bounds sit as far from its geometry as the template's do (ped parts' are a metre higher).
        var lod0 = templateDrawable.GeometryBounds[0];
        if (lod0.Count > 0)
        {
            var oldLow = lod0.Aggregate(new Vector3(float.MaxValue), (sum, box) => Vector3.Min(sum, box.Minimum));
            var oldHigh = lod0.Aggregate(new Vector3(float.MinValue), (sum, box) => Vector3.Max(sum, box.Maximum));
            var low = newLow + (Gta6Resource.ReadVector3(resource.Slice(drawable + 0x30, 12)) - oldLow);
            var high = newHigh + (Gta6Resource.ReadVector3(resource.Slice(drawable + 0x40, 12)) - oldHigh);
            var at = patch.AsSpan((int)drawable);
            WriteVector(at[0x20..], (low + high) / 2);
            BinaryPrimitives.WriteSingleLittleEndian(at[0x2C..], Vector3.Distance(low, high) / 2);
            WriteVector(at[0x30..], low);
            WriteVector(at[0x40..], high);
        }

        bool keepGraphics = HasEmbeddedTextures(resource, drawable);
        var pixels = new List<(byte[] Bytes, Action<long> Placed)>();
        if (options.Diffuse is { } diffuse)
        {
            if (keepGraphics)
                throw new NotSupportedException("The template already embeds textures; a texture can't be added to it.");
            EmbedDiffuse(resource, patch, drawable, diffuse, appended, pixels, notes);
        }
        if (options.Name is { Length: > 0 } name)
            Rename(resource, patch, templateKind, drawable, name, appended);

        // The graphics section holds vertex, index and texture pixel data. Without embedded textures it is all the old
        // geometry's, so it is left behind; otherwise the new data goes after it. Textures start on 4 KB boundaries (their
        // tiles' size), first.
        if (keepGraphics)
            notes.Add("The template embeds textures; its graphics section is kept.");
        long graphicsTarget = options.Sections is ulong wanted ? (long)((wanted >> 32) & 0xFFFFFFF0) : -1;
        var graphicsData = new List<byte>(keepGraphics ? templateData.AsSpan((int)resource.SystemSize).ToArray() : []);
        if (graphicsTarget >= 0)
        {
            if (keepGraphics)
                throw new NotSupportedException("A template that embeds textures can't be fitted to other sections.");
            PackGraphics(graphicsData, pixels, graphics, graphicsTarget);
        }
        else
        {
            foreach (var (bytes, placed) in pixels)
            {
                Pad(graphicsData, 0x1000);
                placed(graphicsData.Count);
                graphicsData.AddRange(bytes);
            }
            foreach (var (bytes, placed) in graphics.OrderByDescending(item => item.Bytes.Length))
            {
                Pad(graphicsData, 16);
                placed(graphicsData.Count);
                graphicsData.AddRange(bytes);
            }
            Pad(graphicsData, 16);
            // Resources are loaded in chunks: one of a multiple of 64 KB, then the rest; nothing may cross between them. One
            // chunk of a multiple of 64 KB (as the game's own heads have) always holds.
            if (graphicsData.Count > ChunkSize)
                Pad(graphicsData, (int)ChunkSize);
        }

        var systemData = new List<byte>(patch);
        foreach (var (bytes, placed) in appended)
        {
            Pad(systemData, 16);
            placed(systemData.Count);
            systemData.AddRange(bytes);
        }
        Pad(systemData, 16);
        if (systemData.Count > ChunkSize)
            throw new NotSupportedException("The converted part's system section would be over 64 KB.");
        if (options.Sections is ulong sections)
        {
            long systemTarget = (long)(sections & 0xFFFFFFF0);
            var systemChunks = Archives.Rpf9.Rpf9Archive.ResourceChunks(systemTarget);
            if (systemData.Count > (systemChunks.Count > 0 ? systemChunks[0] : 0))
                throw new Gta6PartDoesNotFitException($"The system section needs {systemData.Count:N0} bytes; the slot's has {systemTarget:N0}.");
            while (systemData.Count < systemTarget)
                systemData.Add(0);
        }
        // The placements wrote into the patched copy; take the final bytes.
        var systemBytes = systemData.ToArray();
        patch.CopyTo(systemBytes, 0);

        // The page map (root +08): the number of memory chunks of each section.
        long pageMap = resource.PointerAt(0x08);
        if (pageMap >= 0)
        {
            systemBytes[pageMap + 8] = (byte)Archives.Rpf9.Rpf9Archive.ResourceChunks(systemBytes.Length).Count;
            systemBytes[pageMap + 9] = (byte)Archives.Rpf9.Rpf9Archive.ResourceChunks(graphicsData.Count).Count;
        }
        ulong resourceFlags = options.Sections
            ?? ((ulong)(uint)graphicsData.Count | (templateFlags >> 32 & 0xF)) << 32 | (ulong)(uint)systemBytes.Length | (templateFlags & 0xF);
        var data = new byte[systemBytes.Length + graphicsData.Count];
        systemBytes.CopyTo(data, 0);
        graphicsData.CopyTo(data, systemBytes.Length);
        notes.Insert(0, $"{vertices:N0} vertices and {triangles:N0} triangles over {lodModels.Count(models => models.Length > 0)} levels of detail.");
        return new Gta6PedPartConversion(data, resourceFlags, templateKind, vertices, triangles, notes);
    }

    // A geometry (0x50): +08 vertex buffer {+08 size / 4; +18 data; +40 declaration}, +2C u16 bone count, +40 index buffer
    // descriptor {+00 index buffer {+08 size / 4; +18 data}; +08 u16 meshlets; +0A u16 triangles; +0C references << 8}.
    const int VertexBufferCopy = 0x50;

    internal static void PatchGeometry(Gta6Resource resource, byte[] patch, List<(byte[], Action<long>)> appended, List<(byte[], Action<long>)> graphics,
        Dictionary<long, int> declarationUses, long geometry, Gta6GeometryWriter.Encoded encoded, int boneCount)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(patch.AsSpan((int)geometry + 0x2C), (ushort)boneCount);
        long vertexBuffer = resource.PointerAt(geometry + 0x08);
        // The geometry keeps a copy of its vertex buffer's header at +50 (size +58, data +68, declaration +90: the same 0x48
        // bytes in every geometry of the game's vehicles), which some of the game's passes read. Left as the template's, it
        // pointed them at the template's old vertex data with the new indices: parts of a ported vehicle flickered, vanished
        // and came back as the camera moved (sierra25, 2026-12-13). It follows the header.
        long[] headers = resource.Slice(geometry + VertexBufferCopy, 0x48).SequenceEqual(resource.Slice(vertexBuffer, 0x48))
            ? [vertexBuffer, geometry + VertexBufferCopy] : [vertexBuffer];
        foreach (long header in headers)
            BinaryPrimitives.WriteUInt32LittleEndian(patch.AsSpan((int)header + 0x08), (uint)(encoded.Vertices.Length / 4));
        graphics.Add((encoded.Vertices, at =>
        {
            foreach (long header in headers)
                BinaryPrimitives.WriteUInt64LittleEndian(patch.AsSpan((int)header + 0x18), 0x6000_0000UL | (ulong)at);
        }));
        long declaration = resource.PointerAt(vertexBuffer + 0x40);
        if (declarationUses[declaration] == 1)
            encoded.Declaration.CopyTo(patch, declaration);
        else
            appended.Add((encoded.Declaration, at =>
            {
                foreach (long header in headers)
                    BinaryPrimitives.WriteUInt64LittleEndian(patch.AsSpan((int)header + 0x40), 0x5000_0000UL | (ulong)at);
            }));

        long descriptor = resource.PointerAt(geometry + 0x40);
        long indexBuffer = resource.PointerAt(descriptor);
        BinaryPrimitives.WriteUInt32LittleEndian(patch.AsSpan((int)indexBuffer + 0x08), (uint)(encoded.Indices.Length / 4));
        graphics.Add((encoded.Indices, at => BinaryPrimitives.WriteUInt64LittleEndian(patch.AsSpan((int)indexBuffer + 0x18), 0x6000_0000UL | (ulong)at)));
        BinaryPrimitives.WriteUInt16LittleEndian(patch.AsSpan((int)descriptor + 0x08), (ushort)encoded.Meshlets);
        BinaryPrimitives.WriteUInt16LittleEndian(patch.AsSpan((int)descriptor + 0x0A), (ushort)encoded.Triangles);
        uint word = BinaryPrimitives.ReadUInt32LittleEndian(patch.AsSpan((int)descriptor + 0x0C));
        BinaryPrimitives.WriteUInt32LittleEndian(patch.AsSpan((int)descriptor + 0x0C),
            ReferenceWord(word, encoded.References, HasWeights(resource.Slice(declaration, Gta6GeometryWriter.DeclarationSize)), HasWeights(encoded.Declaration)));
    }

    const uint UnweightedFlags = 0x8000_0080;

    static bool HasWeights(ReadOnlySpan<byte> declaration) => declaration[Gta6GeometryWriter.DeclarationStrides + Gta6GeometryWriter.WeightSlot] > 0;

    /// <summary>
    /// An index buffer descriptor's word at +0C: the vertex references in bits 8-30 and the template's flags. Bit 7 says the
    /// vertices have no blend weights (one bone each, or none): set with bit 31 on all 434 such geometries of 21 vehicle
    /// bodies of the game, clear on their 48 weighted ones. A geometry written in another layout than the template's takes
    /// the bit of its new one (the ported f22a and as350 had one-bone geometries still marked as weighted, 2026-12-22).
    /// </summary>
    internal static uint ReferenceWord(uint word, int references, bool wasWeighted, bool weighted)
    {
        uint flags = word & 0x8000_00FF;
        if (weighted != wasWeighted)
            flags = weighted ? flags & ~0x80u : flags | UnweightedFlags;
        return flags | (uint)references << 8;
    }

    const uint DiffuseParameter = 0xC8E8C282; // joaat("DiffuseTex")

    // Embeds a texture in the shader group (+08: a dictionary {+18 u32 1; +20 atArray of u32 joaat keys; +30 atArray of
    // texture blocks}, as the game's own drawables that embed textures have it) and points every DiffuseTex the shaders
    // take at it. Shaders name textures through 0x50-byte references whose +30 points at a record: a tagged pointer to
    // {u32 6; u32 0; u32 joaat(name); u32 0} placed 0x10 before it, then the 64-bit (database) hash of the name. The
    // embedded texture block names itself the same way; the game finds it by those hashes, as for its own.
    static void EmbedDiffuse(Gta6Resource resource, byte[] patch, long drawable, Texture diffuse, List<(byte[] Bytes, Action<long> Placed)> appended,
        List<(byte[] Bytes, Action<long> Placed)> pixels, List<string> notes)
    {
        long group = resource.PointerAt(drawable + 0x10);
        if (group < 0)
            throw new InvalidDataException("The template has no shader group to embed a texture in.");
        string name = diffuse.Name.ToLowerInvariant();
        uint joaat = Hashing.GtaHash.Joaat(name);
        ulong hash = Gta6TextureDatabase.NameHash(name);
        int pointed = 0;
        foreach (long shader in resource.PointerArray(group + 0x10))
        {
            long layout = resource.PointerAt(shader + 0x20), pointers = resource.PointerAt(shader + 0x10);
            int count = layout < 0 || pointers < 0 ? 0 : resource.U8(layout + 1);
            for (int i = 0; i < count; i++)
            {
                if (resource.U32(layout + 8 + i * 8) != DiffuseParameter || resource.PointerAt(pointers + i * 8) is not (>= 0 and var reference))
                    continue;
                long record = resource.PointerAt(reference + 0x30);
                if (record < 0 || resource.U64(record) == 0)
                    continue;
                long header = resource.Offset(resource.U64(record) & ~7UL);
                BinaryPrimitives.WriteUInt32LittleEndian(patch.AsSpan((int)header + 8), joaat);
                BinaryPrimitives.WriteUInt64LittleEndian(patch.AsSpan((int)record + 8), hash);
                pointed++;
            }
        }
        if (pointed == 0)
            throw new NotSupportedException("The template's shaders take no diffuse texture to point at the embedded one.");

        var written = Gta6TextureWriter.Write(diffuse, Gta6TextureWriter.Dxgi(diffuse, srgb: true));
        var nameRecord = new byte[0x20];
        BinaryPrimitives.WriteUInt32LittleEndian(nameRecord, 6);
        BinaryPrimitives.WriteUInt32LittleEndian(nameRecord.AsSpan(8), joaat);
        BinaryPrimitives.WriteUInt64LittleEndian(nameRecord.AsSpan(0x18), hash);
        var block = written.Block;
        var pointerArray = new byte[8];
        var keys = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(keys, joaat);
        var dictionary = new byte[0x40];
        long recordAt = 0, blockAt = 0, pointersAt = 0, keysAt = 0;
        static ulong System(long at) => 0x5000_0000UL | (ulong)at;
        pixels.Add((written.Pixels, at => BinaryPrimitives.WriteUInt64LittleEndian(block.AsSpan(0x18), 0x6000_0000UL | (ulong)at)));
        appended.Add((nameRecord, at =>
        {
            recordAt = at;
            BinaryPrimitives.WriteUInt64LittleEndian(nameRecord.AsSpan(0x10), System(at) | 5);
        }));
        appended.Add((block, at =>
        {
            blockAt = at;
            BinaryPrimitives.WriteUInt64LittleEndian(block.AsSpan(0x28), System(at + 0x50));
            BinaryPrimitives.WriteUInt64LittleEndian(block.AsSpan(0x30), System(recordAt + 0x10));
        }));
        appended.Add((pointerArray, at =>
        {
            pointersAt = at;
            BinaryPrimitives.WriteUInt64LittleEndian(pointerArray, System(blockAt));
        }));
        appended.Add((keys, at => keysAt = at));
        appended.Add((dictionary, at =>
        {
            var span = dictionary.AsSpan();
            BinaryPrimitives.WriteUInt32LittleEndian(span[0x18..], 1);
            BinaryPrimitives.WriteUInt64LittleEndian(span[0x20..], System(keysAt));
            BinaryPrimitives.WriteUInt32LittleEndian(span[0x28..], 0x0001_0001);
            BinaryPrimitives.WriteUInt64LittleEndian(span[0x30..], System(pointersAt));
            BinaryPrimitives.WriteUInt32LittleEndian(span[0x38..], 0x0001_0001);
            BinaryPrimitives.WriteUInt64LittleEndian(patch.AsSpan((int)group + 0x08), System(at));
        }));
        notes.Add($"{diffuse.Name} ({diffuse.Width}x{diffuse.Height}, {diffuse.Format}, {diffuse.Levels} mips) embedded as the diffuse texture of {pointed} shader slot(s).");
    }

    // Gives the drawable another name: the dictionary's key (the joaat hash of the name) and the drawable's name string
    // (+A8, "<name>.#dr").
    static void Rename(Gta6Resource resource, byte[] patch, uint kind, long drawable, string name, List<(byte[] Bytes, Action<long> Placed)> appended)
    {
        if (kind == Gta6DrawableFile.DictionaryKind)
            BinaryPrimitives.WriteUInt32LittleEndian(patch.AsSpan((int)resource.PointerAt(0x20)), Hashing.GtaHash.Joaat(name));
        var text = System.Text.Encoding.ASCII.GetBytes(name + ".#dr\0");
        appended.Add((text, at => BinaryPrimitives.WriteUInt64LittleEndian(patch.AsSpan((int)drawable + 0xA8), 0x5000_0000UL | (ulong)at)));
    }

    // The shader group (+10) embeds a texture dictionary at +08 when that dictionary has textures (+38 count).
    internal static bool HasEmbeddedTextures(Gta6Resource resource, long drawable)
    {
        long group = resource.PointerAt(drawable + 0x10);
        long dictionary = group < 0 ? -1 : resource.PointerAt(group + 0x08);
        return dictionary >= 0 && resource.U16(dictionary + 0x38) > 0;
    }

    /// <summary>The vertex slot of a ped part's skin weight gradients.</summary>
    internal const int WeightGradientSlot = 33;

    // How the skin weights change over the surface, with which the game turns the normals of a bent limb: a half float scale,
    // then for each bone after the first its weight's direction along the tangent and the bitangent (unorm bytes, 80 is
    // none; the game's clothes have as many as bones less one). A vertex of the template says nothing of the new weights:
    // its values on every vertex made a shirt's sleeves dark whichever way the sun stood (2026-12-22). With a scale of zero, as
    // the game's own rigid vertices have, the normals only turn with the bones. (A vehicle keeps its damage patches in this
    // slot, so this is for ped parts alone.)
    internal static void ClearWeightGradients(Dictionary<int, byte[]> raw, Gta6GeometryWriter.Layout layout)
    {
        if (!raw.TryGetValue(WeightGradientSlot, out var gradients) || layout.Find(WeightGradientSlot) is not { Stride: > 2 } element)
            return;
        gradients.AsSpan().Fill(0x80);
        for (int at = 0; at < gradients.Length; at += element.Stride)
            gradients.AsSpan(at, 2).Clear();
    }

    // Each new vertex takes the elements the writer does not compute from the template's nearest vertex whose geometry has
    // the element in the same format.
    internal static Dictionary<int, byte[]> TransferFromTemplate(Gta6Resource resource, Gta6GeometryWriter.Layout layout, Vector3[] positions,
        long[] geometryOffsets, Gta6GeometryWriter.Layout[] templateLayouts, List<DrawableGeometry> templateGeometries, bool uniform = false)
    {
        var raw = new Dictionary<int, byte[]>();
        var wanted = layout.Elements.Where(element => !Gta6GeometryWriter.IsComputed(element)).ToList();
        if (wanted.Count == 0)
            return raw;
        // Template geometries with every wanted element in the same format.
        var candidates = Enumerable.Range(0, templateLayouts.Length)
            .Where(i => wanted.All(element => templateLayouts[i].Find(element.Slot) == element)).ToList();
        if (candidates.Count == 0)
            throw new InvalidDataException("No template geometry has this geometry's vertex elements.");
        var points = new List<(Vector3 Position, int Geometry, int Vertex)>();
        foreach (int i in candidates)
        {
            var templatePositions = templateGeometries[i].Positions();
            for (int v = 0; v < templatePositions.Length; v++)
                points.Add((templatePositions[v], i, v));
        }
        // Each vertex's nearest template vertex (not needed when every vertex takes the common value).
        var nearest = uniform ? [] : positions.Select(new NearestGrid(points.Select(point => point.Position).ToArray()).Nearest).ToArray();

        var streams = new Dictionary<int, (ReadOnlyMemory<byte> Data, Dictionary<int, int> Offsets)>();
        foreach (int i in candidates)
        {
            long vertexBuffer = resource.PointerAt(geometryOffsets[i] + 0x08);
            var (elements, _) = Gta6DrawableGeometry.ReadDeclaration(resource, vertexBuffer);
            var buffer = resource.Slice(vertexBuffer, 0x48);
            var data = resource.Slice(resource.Pointer(buffer[0x18..]), Gta6Resource.U32(buffer[0x08..]) * 4L).ToArray();
            streams[i] = (data, elements.ToDictionary(element => element.Slot, element => element.Offset));
        }
        foreach (var element in wanted)
        {
            var bytes = new byte[element.Stride * positions.Length];
            if (uniform)
            {
                // The value most of the template's vertices have.
                var counts = new Dictionary<string, (int Count, byte[] Value)>();
                foreach (var (_, geometry, vertex) in points)
                {
                    var (data, offsets) = streams[geometry];
                    var value = data.Span.Slice(offsets[element.Slot] + vertex * element.Stride, element.Stride).ToArray();
                    string key = System.Convert.ToHexString(value);
                    counts[key] = (counts.GetValueOrDefault(key).Count + 1, value);
                }
                var common = counts.Values.MaxBy(entry => entry.Count).Value;
                for (int v = 0; v < positions.Length; v++)
                    common.CopyTo(bytes, v * element.Stride);
                raw[element.Slot] = bytes;
                continue;
            }
            for (int v = 0; v < positions.Length; v++)
            {
                var (_, geometry, vertex) = points[nearest[v]];
                var (data, offsets) = streams[geometry];
                data.Span.Slice(offsets[element.Slot] + vertex * element.Stride, element.Stride).CopyTo(bytes.AsSpan(v * element.Stride));
            }
            raw[element.Slot] = bytes;
        }
        return raw;
    }

    // The mesh moved by `placement` (positions and normals), when there is one.
    /// <summary>The box GTA V geometries take up once moved onto the GTA VI body.</summary>
    internal static (Vector3 Low, Vector3 High) MappedBounds(List<DrawableGeometry> geometries, Skeleton skeleton, Gta6Skeleton body, Matrix4x4? placement)
    {
        var positions = ReadSource(geometries, new Gta6PedRetarget(skeleton, body), skeleton.Bones.Count, [], placement).Positions;
        return (positions.Aggregate(new Vector3(float.MaxValue), Vector3.Min), positions.Aggregate(new Vector3(float.MinValue), Vector3.Max));
    }

    static SourceMesh Place(SourceMesh mesh, Matrix4x4? placement)
    {
        if (placement is not { } transform)
            return mesh;
        for (int i = 0; i < mesh.Positions.Count; i++)
        {
            mesh.Positions[i] = Vector3.Transform(mesh.Positions[i], transform);
            mesh.Normals[i] = Vector3.Normalize(Vector3.TransformNormal(mesh.Normals[i], transform));
        }
        return mesh;
    }

    /// <summary>A piece has more vertices than its triangles can number.</summary>
    internal sealed class PartTooLargeException(string message) : NotSupportedException(message);

    // Makes vertices alike in all but their tangents one. After the fitting: how that eases a push into the cloth around
    // it goes by which triangles share vertices, so joining them earlier would change the garment's shape.
    static void Join(SourceMesh mesh)
    {
        var first = FirstOfEach(mesh.Positions, mesh.Normals, mesh.TexCoords, mesh.Influences, mesh.Tangents);
        int[] kept = [.. Enumerable.Range(0, first.Length).Where(v => first[v] == v)];
        if (kept.Length == first.Length)
            return;
        var sums = new Vector3[first.Length];
        for (int v = 0; v < first.Length; v++)
            sums[first[v]] += new Vector3(mesh.Tangents[v].X, mesh.Tangents[v].Y, mesh.Tangents[v].Z);
        var numbers = new int[first.Length];
        for (int i = 0; i < kept.Length; i++)
            numbers[kept[i]] = i;
        // (Those that cancel out keep the first one's.)
        mesh.Tangents = [.. kept.Select(v => sums[v].LengthSquared() > 1e-6f ? new Vector4(Vector3.Normalize(sums[v]), mesh.Tangents[v].W) : mesh.Tangents[v])];
        Keep(mesh.Positions);
        Keep(mesh.Normals);
        Keep(mesh.TexCoords);
        Keep(mesh.Influences);
        for (int i = 0; i < mesh.Triangles.Count; i++)
            mesh.Triangles[i] = numbers[first[mesh.Triangles[i]]];

        void Keep<T>(List<T> list)
        {
            T[] left = [.. kept.Select(v => list[v])];
            list.Clear();
            list.AddRange(left);
        }
    }

    /// <summary>
    /// For each vertex the first one like it. Some GTA V parts give every triangle its own three, which differ in their
    /// tangents only: those are one vertex, except where the texture turns over into its mirror image.
    /// </summary>
    internal static int[] FirstOfEach(IReadOnlyList<Vector3> positions, IReadOnlyList<Vector3> normals, IReadOnlyList<Vector2> texCoords,
        IReadOnlyList<(int Bone, float Weight)[]> influences, IReadOnlyList<Vector4> tangents)
    {
        var alike = new Dictionary<(Vector3, Vector3, Vector2, bool), List<int>>();
        var first = new int[positions.Count];
        for (int v = 0; v < first.Length; v++)
        {
            var key = (positions[v], normals[v], texCoords[v], tangents[v].W < 0);
            if (!alike.TryGetValue(key, out var others))
                alike.Add(key, others = []);
            int same = others.FindIndex(other => influences[other].AsSpan().SequenceEqual(influences[v]));
            first[v] = same < 0 ? v : others[same];
            if (same < 0)
                others.Add(v);
        }
        return first;
    }

    // Reads the GTA V geometries into one mesh on the GTA VI body: positions and normals moved by the retarget, the
    // first texture coordinates, skin weights by GTA V bone index, and tangents from the texture coordinates.
    static SourceMesh ReadSource(List<DrawableGeometry> geometries, Gta6PedRetarget retarget, int boneCount, List<string> notes,
        Matrix4x4? placement = null)
    {
        var mesh = new SourceMesh();
        Span<(int, float)> influences = stackalloc (int, float)[4];
        foreach (var geometry in geometries)
        {
            var positions = geometry.Positions();
            var normals = geometry.Normals();
            if (placement is { } place)
            {
                positions = [.. positions.Select(position => Vector3.Transform(position, place))];
                normals = normals?.Select(normal => Vector3.Normalize(Vector3.TransformNormal(normal, place))).ToArray();
            }
            var texCoords = geometry.TexCoords(0);
            int weightAt = geometry.OffsetOf(1), indexAt = geometry.OffsetOf(2);
            var palette = geometry.BonePalette.Span;
            // Vertices stored more than once (some GTA V parts give every triangle its own three) are welded.
            var first = new Dictionary<string, int>();
            var remap = new int[geometry.VertexCount];
            for (int v = 0; v < geometry.VertexCount; v++)
            {
                string key = System.Convert.ToBase64String(geometry.Vertices, v * geometry.Stride, geometry.Stride);
                if (first.TryGetValue(key, out int same))
                {
                    remap[v] = remap[same];
                    continue;
                }
                first.Add(key, v);
                remap[v] = mesh.Positions.Count;
                int count = 0;
                if (weightAt >= 0 && indexAt >= 0)
                {
                    for (int k = 0; k < 4; k++)
                    {
                        int weight = geometry.Vertices[v * geometry.Stride + weightAt + k];
                        int slot = geometry.Vertices[v * geometry.Stride + indexAt + k];
                        int bone = palette.IsEmpty ? slot : slot < palette.Length ? palette[slot] : -1;
                        if (weight > 0 && bone >= 0 && bone < boneCount)
                            influences[count++] = (bone, weight / 255f);
                    }
                }
                if (count == 0)
                    influences[count++] = (geometry.RigidBoneIndex is int rigid && rigid < boneCount ? rigid : 0, 1);
                var vertexInfluences = influences[..count].ToArray();
                var position = retarget.MapPosition(positions[v], vertexInfluences);
                mesh.Positions.Add(position);
                mesh.Normals.Add(normals != null ? retarget.MapNormal(normals[v], vertexInfluences) : Vector3.UnitZ);
                mesh.TexCoords.Add(texCoords?[v] ?? Vector2.Zero);
                var weights = new Dictionary<int, float>();
                retarget.MapWeights(position, vertexInfluences, weights);
                mesh.Influences.Add([.. weights.Select(entry => (entry.Key, entry.Value))]);
            }
            foreach (ushort index in geometry.Indices)
            {
                if (index >= geometry.VertexCount)
                    throw new InvalidDataException("A GTA V triangle refers to a vertex outside its geometry.");
                mesh.Triangles.Add(remap[index]);
            }
        }
        // Drop triangles with a repeated corner.
        var kept = new List<int>(mesh.Triangles.Count);
        for (int t = 0; t < mesh.Triangles.Count; t += 3)
            if (mesh.Triangles[t] != mesh.Triangles[t + 1] && mesh.Triangles[t + 1] != mesh.Triangles[t + 2] && mesh.Triangles[t] != mesh.Triangles[t + 2])
                kept.AddRange(mesh.Triangles.Skip(t).Take(3));
        if (kept.Count < mesh.Triangles.Count)
            notes.Add($"{(mesh.Triangles.Count - kept.Count) / 3:N0} degenerate triangles left out.");
        mesh.Triangles.Clear();
        mesh.Triangles.AddRange(kept);
        mesh.Tangents = Tangents(mesh);
        return mesh;
    }

    // Pushes vertices lying behind the template's surface (its nearest vertex, along that vertex's normal) out to just in
    // front of it, at most 5 cm, then eases the pushes into the neighbouring vertices so the surface stays smooth (a
    // vertex keeps the larger of its own push and its neighbours' average). Returns how many vertices had to move.
    static int FitOver(SourceMesh mesh, List<DrawableGeometry> surface, Func<Vector3, Vector3, float> marginAt, bool layered = false)
    {
        const float reach = 0.05f;
        var points = new List<Vector3>();
        var normals = new List<Vector3>();
        foreach (var geometry in surface)
            if (geometry.Normals() is { } geometryNormals)
            {
                points.AddRange(geometry.Positions());
                normals.AddRange(geometryNormals);
            }
        if (points.Count == 0)
            return 0;
        var grid = new NearestGrid([.. points]);
        var (placeOf, vertices) = PlacesOf(mesh.Positions);
        var places = vertices.Select(list => mesh.Positions[list[0]]).ToList();
        int count = places.Count, pushed = 0;
        var required = new Vector3[count];
        // Where any of a place's vertices faces: a lining faces the body everywhere.
        var facing = new List<Vector3>[count];
        for (int v = 0; layered && v < placeOf.Length; v++)
            (facing[placeOf[v]] ??= []).Add(mesh.Normals[v]);
        var lining = new bool[count];
        for (int v = 0; v < count; v++)
        {
            int nearest = grid.Nearest(places[v]);
            var offset = places[v] - points[nearest];
            float depth = Vector3.Dot(offset, normals[nearest]);
            float margin = marginAt(places[v], normals[nearest]);
            // A lining may sink into the body, where nothing shows of it; pushed out by itself it would come through the cloth.
            lining[v] = layered && facing[v].All(normal => Vector3.Dot(normal, normals[nearest]) < 0.1f);
            if (lining[v] || offset.Length() > reach || depth >= margin)
                continue;
            required[v] = normals[nearest] * Math.Min(margin - depth, reach);
            pushed++;
        }
        if (pushed == 0)
            return 0;
        var neighbours = new List<int>[count];
        for (int t = 0; t < mesh.Triangles.Count; t += 3)
            for (int k = 0; k < 3; k++)
            {
                int a = placeOf[mesh.Triangles[t + k]], b = placeOf[mesh.Triangles[t + (k + 1) % 3]];
                (neighbours[a] ??= []).Add(b);
                (neighbours[b] ??= []).Add(a);
            }
        if (layered)
        {
            var moves = MoveAsOne(places, lining, facing, neighbours, points, normals, grid, marginAt, reach);
            for (int v = 0; v < placeOf.Length; v++)
                mesh.Positions[v] += moves[placeOf[v]];
            return pushed;
        }
        var offsets = (Vector3[])required.Clone();
        for (int pass = 0; pass < 3; pass++)
        {
            var next = new Vector3[count];
            for (int v = 0; v < count; v++)
            {
                var sum = offsets[v];
                foreach (int n in neighbours[v] ?? [])
                    sum += offsets[n];
                var average = sum / (1 + (neighbours[v]?.Count ?? 0));
                next[v] = average.LengthSquared() > required[v].LengthSquared() ? average : required[v];
            }
            offsets = next;
        }
        for (int v = 0; v < placeOf.Length; v++)
            mesh.Positions[v] += offsets[placeOf[v]];
        return pushed;
    }

    // The body's shoulder joints (clavicles and upper arms) in its bind pose.
    static Vector3[] ShoulderPoints(Gta6Skeleton body)
    {
        var skeleton = body.ToSkeleton();
        return [.. ShoulderBones.Select(name => body.Bones.FirstOrDefault(bone => bone.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            .OfType<Gta6Bone>().Select(bone => skeleton.Bones[bone.Index].Global.Translation)];
    }

    // The skin clearance at a point: the shoulder clearance within 10 cm of a shoulder joint, easing to the usual by 18 cm.
    static float SkinClearanceAt(Vector3 position, Vector3[] shoulders)
    {
        if (shoulders.Length == 0)
            return SkinClearance;
        float distance = shoulders.Min(point => Vector3.Distance(point, position));
        float t = Math.Clamp((distance - 0.10f) / 0.08f, 0, 1);
        return ShoulderClearance + (SkinClearance - ShoulderClearance) * t * t * (3 - 2 * t);
    }

    // Each vertex near the replaced garment takes the skin weights of the garment's nearest vertex (garment bones
    // included, by the body bone or extra bone index boneIndex gives their ids), wholly within WeightTransferNear and
    // blended with its own out to WeightTransferFar, so the new garment bends as the old one did. Returns how many
    // vertices took any of them.
    static int TransferWeights(SourceMesh mesh, Gta6Drawable replaced, List<DrawableGeometry> surface, Func<uint, int> boneIndex)
    {
        var points = new List<Vector3>();
        var influences = new List<(int Bone, float Weight)[]>();
        foreach (var geometry in surface)
        {
            int weightOffset = geometry.OffsetOf(1), indexOffset = geometry.OffsetOf(2);
            if (weightOffset < 0 || indexOffset < 0 || !replaced.SkinBoneIds.TryGetValue(geometry, out var ids))
                continue;
            var positions = geometry.Positions();
            for (int v = 0; v < geometry.VertexCount; v++)
            {
                var vertex = geometry.Vertices.AsSpan(v * geometry.Stride);
                var list = new List<(int, float)>(4);
                for (int k = 0; k < 4; k++)
                {
                    int weight = vertex[weightOffset + k], slot = vertex[indexOffset + k];
                    if (weight > 0 && slot < ids.Length && ids[slot] != 0)
                        list.Add((boneIndex(ids[slot]), weight / 255f));
                }
                if (list.Count == 0)
                    continue;
                points.Add(positions[v]);
                influences.Add([.. list]);
            }
        }
        if (points.Count == 0)
            return 0;
        var grid = new NearestGrid([.. points]);
        int transferred = 0;
        for (int v = 0; v < mesh.Positions.Count; v++)
        {
            int nearest = grid.Nearest(mesh.Positions[v]);
            float distance = Vector3.Distance(mesh.Positions[v], points[nearest]);
            float t = Math.Clamp((distance - WeightTransferNear) / (WeightTransferFar - WeightTransferNear), 0, 1);
            float share = 1 - t * t * (3 - 2 * t);
            if (share <= 0)
                continue;
            var merged = new Dictionary<int, float>();
            foreach (var (bone, weight) in mesh.Influences[v])
                merged[bone] = merged.GetValueOrDefault(bone) + weight * (1 - share);
            foreach (var (bone, weight) in influences[nearest])
                merged[bone] = merged.GetValueOrDefault(bone) + weight * share;
            mesh.Influences[v] = [.. merged.Where(entry => entry.Value > 0).Select(entry => (entry.Key, entry.Value))];
            transferred++;
        }
        return transferred;
    }

    // Per-vertex tangents from the first texture coordinates (summed over the vertex's triangles, made perpendicular to the
    // normal), with the handedness of the texture's v direction.
    static Vector4[] Tangents(SourceMesh mesh)
    {
        int count = mesh.Positions.Count;
        var tangents = new Vector3[count];
        var bitangents = new Vector3[count];
        for (int t = 0; t < mesh.Triangles.Count; t += 3)
        {
            int a = mesh.Triangles[t], b = mesh.Triangles[t + 1], c = mesh.Triangles[t + 2];
            var e1 = mesh.Positions[b] - mesh.Positions[a];
            var e2 = mesh.Positions[c] - mesh.Positions[a];
            var d1 = mesh.TexCoords[b] - mesh.TexCoords[a];
            var d2 = mesh.TexCoords[c] - mesh.TexCoords[a];
            float determinant = d1.X * d2.Y - d2.X * d1.Y;
            if (MathF.Abs(determinant) < 1e-12f)
                continue;
            float r = 1 / determinant;
            var tangent = (e1 * d2.Y - e2 * d1.Y) * r;
            var bitangent = (e2 * d1.X - e1 * d2.X) * r;
            foreach (int vertex in (ReadOnlySpan<int>)[a, b, c])
            {
                tangents[vertex] += tangent;
                bitangents[vertex] += bitangent;
            }
        }
        var result = new Vector4[count];
        for (int v = 0; v < count; v++)
        {
            var normal = mesh.Normals[v];
            var tangent = tangents[v] - normal * Vector3.Dot(normal, tangents[v]);
            if (tangent.LengthSquared() < 1e-12f)
                tangent = Vector3.Cross(normal, MathF.Abs(normal.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX);
            tangent = Vector3.Normalize(tangent);
            float handedness = Vector3.Dot(Vector3.Cross(normal, tangent), bitangents[v]) < 0 ? -1 : 1;
            result[v] = new Vector4(tangent, handedness);
        }
        return result;
    }

    // The weights with each bone the table lacks moved to its nearest ancestor that the table has (or, with none, the
    // table's bone fewest steps away); null when the table has no bone of the body. Moved counts the bones moved.
    static (Dictionary<int, (int Bone, byte Weight)[]> Weights, int Moved)? KeptBones(Gta6Skeleton body, uint[] table,
        Dictionary<int, (int Bone, byte Weight)[]> weightsByVertex, Func<int, uint> idOf, Func<int, int?> parentOfExtra,
        Func<uint, Vector3?> positionOf, Func<uint, int> boneIndexOf)
    {
        var inTable = table.ToHashSet();
        var bodySkeleton = body.ToSkeleton();
        var bodyPositions = bodySkeleton.Bones.Select(bone => bone.Global.Translation).ToArray();
        var target = new Dictionary<int, int>();
        foreach (var (bone, weight) in weightsByVertex.Values.SelectMany(weights => weights))
        {
            if (weight == 0 || target.ContainsKey(bone))
                continue;
            int kept = bone;
            // A bone beyond the body's (the garment's own) stays when the table has it, else goes up the garment's
            // skeleton (and on into the body's).
            while (kept >= body.Bones.Count && !inTable.Contains(idOf(kept)))
                kept = parentOfExtra(kept) ?? -1;
            if (kept >= body.Bones.Count)
            {
                target[bone] = kept;
                continue;
            }
            if (kept < 0)
            {
                // A garment bone neither the body nor the garment's skeleton knows: its share goes to the vertex's others.
                target[bone] = -1;
                continue;
            }
            while (kept >= 0 && !inTable.Contains(body.Bones[kept].Id))
                kept = body.Bones[kept].Parent;
            if (kept < 0)
            {
                // A table of garment bones only: the one nearest the body bone in the bind pose.
                if ((NearestInTable(body, inTable, bone) ?? NearestByPosition(bodyPositions[bone], table, positionOf, boneIndexOf)) is not { } nearest)
                    return null;
                kept = nearest;
            }
            target[bone] = kept;
        }
        int fallback = target.Values.Where(bone => bone >= 0).GroupBy(bone => bone).OrderByDescending(group => group.Count()).Select(group => group.Key)
            .DefaultIfEmpty(-1).First();
        var moved = new Dictionary<int, (int Bone, byte Weight)[]>();
        foreach (var (vertex, influences) in weightsByVertex)
        {
            var kept = influences.Select(influence => influence.Weight > 0 && target[influence.Bone] >= 0 ? (target[influence.Bone], influence.Weight) : (0, (byte)0)).ToArray();
            int total = kept.Sum(influence => influence.Item2);
            if (total == 0)
            {
                if (fallback < 0)
                    return null;
                kept[0] = (fallback, 255);
            }
            else if (total != 255)
            {
                // Weights sum to 255 again, the rounding remainder on the heaviest.
                for (int k = 0; k < kept.Length; k++)
                    kept[k].Item2 = (byte)(kept[k].Item2 * 255 / total);
                int heaviest = Array.IndexOf(kept, kept.MaxBy(influence => influence.Item2));
                kept[heaviest].Item2 += (byte)(255 - kept.Sum(influence => influence.Item2));
            }
            moved[vertex] = kept;
        }
        return (moved, target.Count(pair => pair.Key != pair.Value));
    }

    // The bone of the table (as a bone index) whose bind position is nearest the given point; null when none has a known one.
    static int? NearestByPosition(Vector3 point, uint[] table, Func<uint, Vector3?> positionOf, Func<uint, int> boneIndexOf)
    {
        uint? best = null;
        float bestDistance = float.MaxValue;
        foreach (uint id in table)
            if (positionOf(id) is { } position && Vector3.DistanceSquared(position, point) < bestDistance)
                (best, bestDistance) = (id, Vector3.DistanceSquared(position, point));
        return best is { } found ? boneIndexOf(found) : null;
    }

    // The bone of the table fewest steps away through the hierarchy (up or down), for a bone with no ancestor in it.
    static int? NearestInTable(Gta6Skeleton body, HashSet<uint> inTable, int bone)
    {
        var seen = new HashSet<int> { bone };
        var queue = new Queue<int>([bone]);
        while (queue.TryDequeue(out int at))
        {
            if (inTable.Contains(body.Bones[at].Id))
                return at;
            var neighbours = body.Bones.Where(other => other.Parent == at).Select(other => other.Index);
            if (body.Bones[at].Parent >= 0)
                neighbours = neighbours.Append(body.Bones[at].Parent);
            foreach (int next in neighbours)
                if (seen.Add(next))
                    queue.Enqueue(next);
        }
        return null;
    }

    // The eight heaviest influences, as weights summing to 255.
    static (int Bone, byte Weight)[] Quantize((int Bone, float Weight)[] influences)
    {
        var sorted = influences.Where(entry => entry.Weight > 0).OrderByDescending(entry => entry.Weight).Take(8).ToArray();
        var result = new (int Bone, byte Weight)[8];
        float total = sorted.Sum(entry => entry.Weight);
        if (total <= 0)
            return result;
        int remaining = 255;
        for (int k = 0; k < sorted.Length; k++)
        {
            int share = k == sorted.Length - 1 ? remaining : Math.Min(remaining, (int)MathF.Round(sorted[k].Weight / total * 255));
            result[k] = (sorted[k].Bone, (byte)share);
            remaining -= share;
        }
        // Rounding may leave a share to the heaviest, or empty a light one.
        result[0].Weight += (byte)remaining;
        for (int k = 1; k < 8; k++)
            if (result[k].Weight == 0)
                result[k] = default;
        return result;
    }

    internal static void Pad(List<byte> data, int alignment)
    {
        while (data.Count % alignment != 0)
            data.Add(0);
    }

    internal static void WriteVector(Span<byte> destination, Vector3 value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(destination, value.X);
        BinaryPrimitives.WriteSingleLittleEndian(destination[4..], value.Y);
        BinaryPrimitives.WriteSingleLittleEndian(destination[8..], value.Z);
    }

    // A bounds corner as the game stores it: x, y, z, and x again.
    internal static void WriteBox(Span<byte> destination, Vector3 value)
    {
        WriteVector(destination, value);
        BinaryPrimitives.WriteSingleLittleEndian(destination[12..], value.X);
    }

    /// <summary>Nearest-point lookup over a fixed set of points, with a uniform grid.</summary>
    internal sealed class NearestGrid
    {
        readonly Vector3[] points;
        readonly Dictionary<(int, int, int), List<int>> cells = [];
        readonly float size;

        public NearestGrid(Vector3[] points)
        {
            this.points = points;
            var low = points.Aggregate(new Vector3(float.MaxValue), Vector3.Min);
            var high = points.Aggregate(new Vector3(float.MinValue), Vector3.Max);
            var extent = high - low;
            // Cells for about 8 points each, the points taken as filling a volume, a surface or a line, whichever gives the
            // largest cells: by volume alone a flat set (a lamp's glass, a panel) got 5 mm cells, and a vertex a metre from
            // it searched 200 rings of them (the Sierra's port took 24 minutes on its damage values, 2026-12-15).
            float[] sides = [extent.X, extent.Y, extent.Z];
            Array.Sort(sides);
            int count = Math.Max(1, points.Length);
            size = Math.Max(0.005f, Math.Max(MathF.Cbrt(Math.Max(sides[0] * sides[1] * sides[2], 1e-9f) / count * 8),
                Math.Max(MathF.Sqrt(sides[1] * sides[2] / count * 4), sides[2] / count * 2)));
            for (int i = 0; i < points.Length; i++)
            {
                var key = Cell(points[i]);
                if (!cells.TryGetValue(key, out var list))
                    cells[key] = list = [];
                list.Add(i);
            }
        }

        (int, int, int) Cell(Vector3 point) => ((int)MathF.Floor(point.X / size), (int)MathF.Floor(point.Y / size), (int)MathF.Floor(point.Z / size));

        public int Nearest(Vector3 point)
        {
            var (cx, cy, cz) = Cell(point);
            int best = -1;
            float bestDistance = float.MaxValue;
            long visited = 0;
            for (int ring = 0; ring < 4096; ring++)
            {
                // A point far from the set: once the rings have cost more cells than the set has points, every point.
                visited += ring == 0 ? 1 : 24L * ring * ring + 2;
                if (visited > points.Length + 64)
                {
                    for (int i = 0; i < points.Length; i++)
                    {
                        float distance = Vector3.DistanceSquared(points[i], point);
                        if (distance < bestDistance)
                            (best, bestDistance) = (i, distance);
                    }
                    break;
                }
                // Only the ring's shell: inside its x/y edges, just its top and bottom cells.
                for (int x = cx - ring; x <= cx + ring; x++)
                    for (int y = cy - ring; y <= cy + ring; y++)
                    {
                        bool edge = Math.Abs(x - cx) == ring || Math.Abs(y - cy) == ring;
                        for (int z = cz - ring; z <= cz + ring; z += edge || ring == 0 ? 1 : 2 * ring)
                        {
                            if (!cells.TryGetValue((x, y, z), out var list))
                                continue;
                            foreach (int i in list)
                            {
                                float distance = Vector3.DistanceSquared(points[i], point);
                                if (distance < bestDistance)
                                    (best, bestDistance) = (i, distance);
                            }
                        }
                    }
                // Anything in a further ring is at least ring * size away.
                if (best >= 0 && MathF.Sqrt(bestDistance) <= ring * size)
                    break;
            }
            return best >= 0 ? best : 0;
        }

        /// <summary>Fills <paramref name="found"/> with the points at most <paramref name="reach"/> away.</summary>
        public void Within(Vector3 point, float reach, List<int> found)
        {
            found.Clear();
            var (lowX, lowY, lowZ) = Cell(point - new Vector3(reach));
            var (highX, highY, highZ) = Cell(point + new Vector3(reach));
            float limit = reach * reach;
            // A wide reach over small cells: every point.
            if ((highX - lowX + 1L) * (highY - lowY + 1L) * (highZ - lowZ + 1L) > points.Length)
            {
                for (int i = 0; i < points.Length; i++)
                    if (Vector3.DistanceSquared(points[i], point) <= limit)
                        found.Add(i);
                return;
            }
            for (int x = lowX; x <= highX; x++)
                for (int y = lowY; y <= highY; y++)
                    for (int z = lowZ; z <= highZ; z++)
                        if (cells.TryGetValue((x, y, z), out var list))
                            found.AddRange(list.Where(i => Vector3.DistanceSquared(points[i], point) <= limit));
        }
    }
}
