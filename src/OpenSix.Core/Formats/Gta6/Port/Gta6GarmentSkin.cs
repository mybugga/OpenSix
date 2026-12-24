using System.Numerics;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// Takes the wearer's bare skin out of a GTA V garment. GTA V's peds have no body under their clothes, so a T-shirt brings
/// its arms and shorts their legs, in the skin of whoever it was made for; GTA VI draws the wearer's own. The skin is found
/// as the pieces of the mesh (joined by position) that are skin-coloured in the colour map and hang on the limbs only.
/// </summary>
static class Gta6GarmentSkin
{
    static readonly string[] Trunk = ["SKEL_ROOT", "SKEL_Pelvis", "SKEL_Spine", "SKEL_L_Clavicle", "SKEL_R_Clavicle"];

    /// <summary>The geometry without its skin (null when nothing is left), and how many triangles went.</summary>
    public static (DrawableGeometry? Kept, int Dropped) Cut(DrawableGeometry geometry, Skeleton skeleton, byte[] bgra, int width, int height)
    {
        var positions = geometry.Positions();
        if (geometry.TexCoords(0) is not { } uvs)
            return (geometry, 0);
        int count = positions.Length;
        var parent = new int[count];
        var places = new Dictionary<(int, int, int), int>();
        for (int v = 0; v < count; v++)
        {
            var key = ((int)MathF.Round(positions[v].X * 5000), (int)MathF.Round(positions[v].Y * 5000), (int)MathF.Round(positions[v].Z * 5000));
            parent[v] = places.TryGetValue(key, out int same) ? same : places[key] = v;
        }
        int Root(int v)
        {
            while (parent[v] != v)
                v = parent[v] = parent[parent[v]];
            return v;
        }
        var indices = geometry.Indices;
        for (int t = 0; t + 2 < indices.Length; t += 3)
        {
            parent[Root(indices[t + 1])] = Root(indices[t]);
            parent[Root(indices[t + 2])] = Root(indices[t]);
        }
        var pieces = new Dictionary<int, (Vector3 Colour, float Area, float Skin)>();
        for (int t = 0; t + 2 < indices.Length; t += 3)
        {
            var (a, b, c) = (indices[t], indices[t + 1], indices[t + 2]);
            float area = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]).Length() / 2;
            var uv = (uvs[a] + uvs[b] + uvs[c]) / 3;
            int x = Math.Clamp((int)((uv.X - MathF.Floor(uv.X)) * width), 0, width - 1), y = Math.Clamp((int)((uv.Y - MathF.Floor(uv.Y)) * height), 0, height - 1);
            int at = (y * width + x) * 4;
            var colour = new Vector3(bgra[at + 2], bgra[at + 1], bgra[at]) / 255;
            int root = Root(a);
            var (sum, total, skin) = pieces.GetValueOrDefault(root);
            pieces[root] = (sum + colour * area, total + area, skin + (IsSkin(colour) ? area : 0));
        }
        var trunk = skeleton.Bones.Select(bone => Trunk.Any(name => bone.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase))).ToArray();
        var hung = new Dictionary<int, (float Trunk, float All)>();
        int weightAt = geometry.OffsetOf(1), indexAt = geometry.OffsetOf(2);
        if (weightAt < 0 || indexAt < 0)
            return (geometry, 0);
        var palette = geometry.BonePalette.Span;
        for (int v = 0; v < count; v++)
            for (int k = 0; k < 4; k++)
            {
                int weight = geometry.Vertices[v * geometry.Stride + weightAt + k], slot = geometry.Vertices[v * geometry.Stride + indexAt + k];
                int bone = palette.IsEmpty ? slot : slot < palette.Length ? palette[slot] : -1;
                if (weight == 0 || (uint)bone >= (uint)trunk.Length)
                    continue;
                var (onTrunk, all) = hung.GetValueOrDefault(Root(v));
                hung[Root(v)] = (onTrunk + (trunk[bone] ? weight : 0), all + weight);
            }
        var skins = pieces.Where(p => p.Value.Area > 0 && p.Value.Skin > 0.7f * p.Value.Area && IsSkin(p.Value.Colour / p.Value.Area)
            && hung.GetValueOrDefault(p.Key) is var (onTrunk, all) && all > 0 && onTrunk < 0.1f * all).Select(p => p.Key).ToHashSet();
        if (skins.Count == 0)
            return (geometry, 0);
        var kept = new List<ushort>(indices.Length);
        for (int t = 0; t + 2 < indices.Length; t += 3)
            if (!skins.Contains(Root(indices[t])))
                kept.AddRange([indices[t], indices[t + 1], indices[t + 2]]);
        int dropped = (indices.Length - kept.Count) / 3;
        return (kept.Count == 0 ? null : With(geometry, [.. kept]), dropped);
    }

    // Skin of any tone: red over green over blue, orange in hue, neither grey nor a pure colour.
    static bool IsSkin(Vector3 colour)
    {
        float high = colour.X, low = Math.Min(colour.Y, colour.Z);
        if (high < 0.08f || colour.X < colour.Y || colour.Y < colour.Z * 0.85f)
            return false;
        float saturation = (high - low) / high, hue = 60 * (colour.Y - colour.Z) / Math.Max(1e-4f, high - low);
        return saturation is > 0.18f and < 0.78f && hue is > -8 and < 42;
    }

    // The geometry with only some of its triangles, and only the vertices they use.
    static DrawableGeometry With(DrawableGeometry geometry, ushort[] indices)
    {
        var moved = new Dictionary<ushort, ushort>();
        var vertices = new List<byte>(geometry.Vertices.Length);
        for (int i = 0; i < indices.Length; i++)
        {
            if (!moved.TryGetValue(indices[i], out ushort at))
            {
                moved.Add(indices[i], at = (ushort)moved.Count);
                vertices.AddRange(geometry.Vertices.AsSpan(indices[i] * geometry.Stride, geometry.Stride));
            }
            indices[i] = at;
        }
        return new DrawableGeometry
        {
            ShaderIndex = geometry.ShaderIndex, VertexCount = moved.Count, Stride = geometry.Stride, ComponentFlags = geometry.ComponentFlags,
            ComponentTypes = geometry.ComponentTypes, Vertices = [.. vertices], Indices = indices, BonePalette = geometry.BonePalette,
            RigidBoneIndex = geometry.RigidBoneIndex,
        };
    }
}
