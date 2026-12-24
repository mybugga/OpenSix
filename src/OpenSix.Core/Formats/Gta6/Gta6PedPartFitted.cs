using System.Numerics;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6;

// The mesh of a part on its way to the wearer: moved onto the body and out of the skin, then settled on it.
public static partial class Gta6PedPartConverter
{
    /// <summary>A part's mesh by level of detail as far as it is fitted, and what was done to it.</summary>
    internal sealed record Fitted(SourceMesh?[] Meshes, List<string> Notes)
    {
        public Fitted Copy() => new([.. Meshes.Select(mesh => mesh?.Copy())], [.. Notes]);
    }

    /// <summary>One source's fitted mesh, kept from one conversion to the next (<see cref="Gta6PedPartOptions.Fitting"/>).</summary>
    public sealed class Fitting(Drawable source)
    {
        readonly Dictionary<bool, Fitted> onBody = [];
        readonly Dictionary<(bool OverSkin, bool Under), Fitted> settled = [];

        public Drawable Source => source;
        /// <summary>How often the source was fitted.</summary>
        internal int Fits { get; private set; }

        internal Fitted Of(Drawable asked, bool under, bool overSkin, Func<Fitted> fit, Func<Fitted, Fitted> settle)
        {
            if (!ReferenceEquals(asked, source))
                throw new ArgumentException("A fitting is kept for one source.", nameof(asked));
            // A settled mesh is only read. Settling changes the one it is given: a copy, as the under copy starts from the same.
            if (settled.TryGetValue((overSkin, under), out var known))
                return known;
            if (!onBody.TryGetValue(overSkin, out var placed))
            {
                onBody[overSkin] = placed = fit();
                Fits++;
            }
            return settled[(overSkin, under)] = settle(placed.Copy());
        }
    }

    // Whether how a mesh is fitted goes by the template or the part it replaces, and not by the source and the wearer alone.
    static bool FitsByTemplate(Gta6PedPartOptions options, List<DrawableGeometry>? surface) =>
        options.IncludeGeometry == null && options.KeepToTemplateRegion || surface != null && (!options.FitOverSkinOnly || options.TransferWeights);

    // Reads the source and moves it onto the body and out of its skin.
    static Fitted Fit(Drawable source, Skeleton sourceSkeleton, Gta6Skeleton body, Gta6PedPartOptions options, Gta6Drawable replaced,
        List<DrawableGeometry>? surface, Func<uint, int> boneIndex)
    {
        var notes = new List<string>();
        var retarget = new Gta6PedRetarget(sourceSkeleton, body, options.Retarget);
        // The region the replaced part covers (its most detailed level's boxes), a few centimetres wider.
        var region = replaced.GeometryBounds.FirstOrDefault(boxes => boxes.Count > 0) is { } templateBoxes
            ? (templateBoxes.Aggregate(new Vector3(float.MaxValue), (sum, box) => Vector3.Min(sum, box.Minimum)) - new Vector3(RegionMargin),
               templateBoxes.Aggregate(new Vector3(float.MinValue), (sum, box) => Vector3.Max(sum, box.Maximum)) + new Vector3(RegionMargin))
            : ((Vector3, Vector3)?)null;
        var meshes = new SourceMesh?[4];
        for (int lod = 0; lod < 4; lod++)
        {
            var geometries = source.Lods[lod].Where(geometry => options.IncludeGeometry?.Invoke(geometry) ?? true).ToList();
            if (options.IncludeGeometry == null && options.KeepToTemplateRegion && region is var (low, high) && geometries.Count > 1)
            {
                // A GTA V part may hold what other GTA VI parts cover (an upper body's bare arms belong to the GTA VI
                // hands part): geometries lying mostly outside the replaced part's region are left out, unless all are.
                var inside = geometries.Select(geometry => ReadSource([geometry], retarget, sourceSkeleton.Bones.Count, [], options.SourcePlacement).Positions)
                    .Select(positions => positions.Count(position => Vector3.Clamp(position, low, high) == position) / (float)Math.Max(1, positions.Count)).ToList();
                var kept = geometries.Where((_, i) => inside[i] >= RegionShare).ToList();
                if (kept.Count > 0 && kept.Count < geometries.Count)
                {
                    for (int i = 0; i < geometries.Count; i++)
                        if (inside[i] < RegionShare)
                            notes.Add($"LOD {lod}: geometry {i + 1} ({geometries[i].VertexCount:N0} vertices, {inside[i]:P0} inside the replaced part's region) left out.");
                    geometries = kept;
                }
            }
            if (geometries.Count > 0)
                meshes[lod] = Place(ReadSource(geometries, retarget, sourceSkeleton.Bones.Count, notes, options.SourcePlacement), options.Placement);
        }
        if (meshes.All(mesh => mesh == null))
            throw new InvalidDataException("The GTA V part has no geometry to convert.");
        if (options is { Shoes: true, SkinToFollow: { } feet })
            foreach (var mesh in meshes.OfType<SourceMesh>().Distinct())
                notes.Add($"Shoes moved {SlideOntoFeet(mesh.Positions, feet.Points) * 100:F1} cm along the feet.");
        options.Reached?.Invoke(Port.Gta6PortStep.Placed, meshes.OfType<SourceMesh>().First());
        var shoulders = ShoulderPoints(body);
        float hips = options is { Top: true, FitOverSkinOnly: true } ? HeightOf(body, "SKEL_Spine0", float.MinValue) : float.MinValue;
        float ClearanceAt(Vector3 position, Vector3 skinNormal) =>
            Math.Max(options.SkinClearance ?? SkinClearanceAt(position, shoulders), OverTrousers(position, skinNormal, hips));
        if (surface != null)
            foreach (var mesh in meshes.OfType<SourceMesh>().Distinct())
            {
                if (!options.FitOverSkinOnly && FitOver(mesh, surface, (_, _) => 0.004f) is > 0 and var pushed)
                    notes.Add($"{pushed:N0} vertices pushed out to the replaced part's surface.");
                if (options is { OnShoulders: true, BodySurfaces: { } trunk } &&
                    SettleOnShoulders(mesh.Positions, mesh.Triangles, [.. trunk.SelectMany(geometry => geometry.Positions())], HeightOf(body, "SKEL_Spine0", 0)) is > 0 and var down)
                    notes.Add($"Straps lowered {down * 100:F1} cm onto the shoulders, the rest less the nearer the hips.");
                if (options is { OnShoulders: true, BodySurfaces: { } around } &&
                    DrawIn(mesh.Positions, mesh.Triangles, [.. around.SelectMany(geometry => geometry.Positions())]) is var (front, back) && (front > 0 || back > 0))
                    notes.Add($"Drawn in {front * 100:F1} cm at the front and {back * 100:F1} cm at the back, onto the body.");
                // Then out of the body's skin, where the new garment reaches past the old one (long legs for shorts), with
                // more room at the shoulders.
                if (options.SkinToFollow is { Normals: not null } centred && options.FitOverSkinOnly && Centre(mesh.Positions, mesh.Normals, mesh.Influences, centred, body, ClearanceAt) is > 0.001f and var shift)
                    notes.Add($"Moved up to {shift * 100:F1} cm forward or back, where one side was too tight and the other had room.");
                if (options.BodySurfaces is { Count: > 0 } skin && FitOver(mesh, [.. skin], ClearanceAt, options.FitOverSkinOnly) is > 0 and var pushedOut)
                    notes.Add($"{pushedOut:N0} vertices pushed out of the body's skin.");
                if (options.TransferWeights && TransferWeights(mesh, replaced, surface, boneIndex) is > 0 and var transferred)
                    notes.Add($"{transferred:N0} vertices weighted (wholly or partly) like the replaced part's nearest vertex.");
            }
        if (surface != null)
            options.Reached?.Invoke(Port.Gta6PortStep.Fitted, meshes.OfType<SourceMesh>().First());
        return new Fitted(meshes, notes);
    }

    // Draws the mesh in to the skin where it is worn close, puts its lining back in and hangs it on the bones of the skin under it.
    static Fitted Settle(Fitted fitted, Gta6PedPartOptions options, Gta6Skeleton body)
    {
        var (meshes, notes) = fitted;
        if (options.SkinToFollow is { } skinToFollow)
        {
            bool trousers = options.Bottom && HasLegs(meshes.OfType<SourceMesh>().Distinct().Select(mesh => ((IReadOnlyList<Vector3>)mesh.Positions, (IReadOnlyList<int>)mesh.Triangles)), skinToFollow);
            if (options.Bottom && !trousers)
                notes.Add("Not drawn in round the hips: a skirt, or too short or too wide to tell.");
            foreach (var mesh in meshes.OfType<SourceMesh>().Distinct())
            {
                if (options.Top && IsTight(mesh.Positions, skinToFollow))
                    notes.Add($"A tight top: {DrawToSkin(mesh.Positions, mesh.Normals, mesh.Influences, skinToFollow, body, Closeness.Tight):N0} vertices drawn in to the skin.");
                if (trousers)
                    notes.Add($"{DrawToSkin(mesh.Positions, mesh.Normals, mesh.Influences, skinToFollow, body, Closeness.Trousers):N0} vertices drawn in round the hips.");
                if (options.Under)
                    notes.Add($"{DrawToSkin(mesh.Positions, mesh.Normals, mesh.Influences, skinToFollow, body):N0} vertices drawn in to the skin.");
                if (options is { FitOverSkinOnly: true, Shoes: false } && skinToFollow.Normals != null && TuckLining(mesh.Positions, mesh.Triangles, skinToFollow) is > 0 and var tucked)
                    notes.Add($"{tucked:N0} places of the lining, out through the cloth, put back in.");
                var followed = FollowSkin(mesh.Positions, mesh.Influences, skinToFollow, body);
                int kept = followed.Where((list, v) => ReferenceEquals(list, mesh.Influences[v])).Count();
                notes.Add($"{followed.Length - kept:N0} vertices hung on the bones of the skin under them ({kept:N0} kept their own).");
                mesh.Influences.Clear();
                mesh.Influences.AddRange(followed);
            }
            if (!options.Under)
                options.Reached?.Invoke(Port.Gta6PortStep.Settled, meshes.OfType<SourceMesh>().First());
        }
        if (options.JoinVertices)
            foreach (var mesh in meshes.OfType<SourceMesh>().Distinct())
                Join(mesh);
        return fitted;
    }
}
