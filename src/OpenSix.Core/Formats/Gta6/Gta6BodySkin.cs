using System.Numerics;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A ped body's bare skin as points and the bones they hang on. The skin follows the body-shape bones (<c>BM_</c>, which
/// give a ped its build and move as it breathes) and the muscle and roll helpers (<c>MH_</c>, <c>RB_</c>), not the plain
/// skeleton GTA V garments know, so a garment on the plain bones stays where it is while the skin comes through it.
/// </summary>
public sealed class Gta6BodySkin
{
    public IReadOnlyList<Vector3> Points { get; }
    /// <summary>Each point's bones, by id (the joaat of the bone's name), and their weights.</summary>
    public IReadOnlyList<(uint Bone, float Weight)[]> Influences { get; }

    /// <summary>Which way the skin faces at each point; null when that isn't known.</summary>
    public IReadOnlyList<Vector3>? Normals { get; }

    public Gta6BodySkin(IReadOnlyList<Vector3> points, IReadOnlyList<(uint Bone, float Weight)[]> influences, IReadOnlyList<Vector3>? normals = null)
    {
        if (normals != null && normals.Count != points.Count)
            throw new ArgumentException("Every point needs its normal.", nameof(normals));
        Normals = normals;
        if (points.Count != influences.Count)
            throw new ArgumentException("Every point needs its bones.", nameof(influences));
        Points = points;
        Influences = influences;
    }

    /// <summary>The skin of the given body parts (<see cref="Gta6PedAssembly.BodySkinParts"/>), at their most detailed level.</summary>
    public static Gta6BodySkin Of(IEnumerable<Gta6Drawable> parts)
    {
        var points = new List<Vector3>();
        var influences = new List<(uint, float)[]>();
        var normals = new List<Vector3>();
        foreach (var part in parts)
            foreach (var geometry in part.Model.Lods.FirstOrDefault(lod => lod.Count > 0) ?? [])
            {
                int weightOffset = geometry.OffsetOf(1), indexOffset = geometry.OffsetOf(2);
                if (weightOffset < 0 || indexOffset < 0 || !part.SkinBoneIds.TryGetValue(geometry, out var ids) || geometry.Normals() is not { } facing)
                    continue;
                var positions = geometry.Positions();
                for (int v = 0; v < geometry.VertexCount; v++)
                {
                    var vertex = geometry.Vertices.AsSpan(v * geometry.Stride);
                    var list = new List<(uint, float)>(4);
                    for (int k = 0; k < 4; k++)
                    {
                        int weight = vertex[weightOffset + k], slot = vertex[indexOffset + k];
                        if (weight > 0 && slot < ids.Length)
                            list.Add((ids[slot], weight / 255f));
                    }
                    if (list.Count == 0)
                        continue;
                    points.Add(positions[v]);
                    normals.Add(facing[v]);
                    influences.Add([.. list]);
                }
            }
        return new Gta6BodySkin(points, influences, normals);
    }
}
