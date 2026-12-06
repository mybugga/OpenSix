using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Creature fur (the <c>_fur_body_</c> and <c>_fur_head_</c> parts of <c>crm_*</c> creatures) is drawn with its own fur
/// shader, whose only texture is a 16×16 solid green placeholder shared by every creature: the fur names no colour of its
/// own. The game evidently colours each strand from the skin it grows on, so the fur's cards take the skin's texture and,
/// at every vertex, the texture coordinates of the nearest skin vertex of the part it covers (the body for body fur, the
/// head for head fur).
/// </summary>
public static class Gta6Fur
{
    /// <summary>The fur shader of creature fur parts.</summary>
    public const uint FurShader = 0xB5D47C70;

    /// <summary>
    /// Gives the fur parts among <paramref name="parts"/> (drawn as <paramref name="views"/>, one per part) the colours of
    /// the skin they grow on. Parts that are not fur, and fur with no textured skin part to take colours from, stay as they are.
    /// </summary>
    public static void ColourFromSkin(IReadOnlyList<Gta6Drawable> parts, IReadOnlyList<Drawable> views)
    {
        for (int i = 0; i < parts.Count && i < views.Count; i++)
        {
            var fur = views[i];
            if (fur.Shaders.Count == 0 || fur.Shaders.Any(shader => shader.NameHash != FurShader))
                continue;
            int skin = SkinFor(parts, views, parts[i].Name);
            if (skin < 0)
                continue;
            var skinShader = views[skin].Shaders.First(shader => shader.DiffuseTexture != null);
            var nearest = new NearestVertex(views[skin].Lods[0]);
            if (nearest.IsEmpty)
                continue;
            for (int s = 0; s < fur.Shaders.Count; s++)
            {
                var shader = new DrawableShader { NameHash = fur.Shaders[s].NameHash, PresetHash = fur.Shaders[s].PresetHash };
                shader.Textures[DrawableShader.DiffuseSampler] = skinShader.DiffuseTexture!;
                fur.Shaders[s] = shader;
            }
            foreach (var lod in fur.Lods)
                for (int g = 0; g < lod.Count; g++)
                    lod[g] = WithSkinTexCoords(lod[g], nearest);
        }
    }

    // The skin part a fur part covers: "<creature>_fur_head_..." grows on "<creature>_head_...", body fur on the body;
    // failing that, the first textured part that is not fur.
    static int SkinFor(IReadOnlyList<Gta6Drawable> parts, IReadOnlyList<Drawable> views, string furName)
    {
        bool Textured(int index) => views[index].Shaders.Count > 0 && views[index].Shaders.All(shader => shader.NameHash != FurShader) &&
            views[index].Shaders.Any(shader => shader.DiffuseTexture != null);
        int at = furName.IndexOf("_fur_", StringComparison.OrdinalIgnoreCase);
        if (at >= 0)
        {
            string region = furName[(at + 5)..].Split('_')[0];
            string wanted = $"{furName[..at]}_{region}_";
            for (int i = 0; i < parts.Count; i++)
                if (parts[i].Name.StartsWith(wanted, StringComparison.OrdinalIgnoreCase) && Textured(i))
                    return i;
        }
        for (int i = 0; i < parts.Count; i++)
            if (Textured(i) && !parts[i].Name.Contains("_eye", StringComparison.OrdinalIgnoreCase) &&
                !parts[i].Name.Contains("_teeth", StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }

    static DrawableGeometry WithSkinTexCoords(DrawableGeometry geometry, NearestVertex skin)
    {
        int offset = geometry.OffsetOf(6);
        if (offset < 0)
            return geometry;
        bool half = ((geometry.ComponentTypes >> 24) & 0xF) == 1;
        var positions = geometry.Positions();
        var vertices = geometry.Vertices.ToArray();
        for (int v = 0; v < geometry.VertexCount; v++)
        {
            var uv = skin.TexCoordNear(positions[v]);
            var at = vertices.AsSpan(v * geometry.Stride + offset);
            if (half)
            {
                BinaryPrimitives.WriteHalfLittleEndian(at, (Half)uv.X);
                BinaryPrimitives.WriteHalfLittleEndian(at[2..], (Half)uv.Y);
            }
            else
            {
                BinaryPrimitives.WriteSingleLittleEndian(at, uv.X);
                BinaryPrimitives.WriteSingleLittleEndian(at[4..], uv.Y);
            }
        }
        return new DrawableGeometry
        {
            ShaderIndex = geometry.ShaderIndex,
            VertexCount = geometry.VertexCount,
            Stride = geometry.Stride,
            ComponentFlags = geometry.ComponentFlags,
            ComponentTypes = geometry.ComponentTypes,
            Vertices = vertices,
            Indices = geometry.Indices,
            RigidBoneIndex = geometry.RigidBoneIndex,
            BonePalette = geometry.BonePalette,
        };
    }

    /// <summary>The texture coordinates of the skin vertex nearest to a point, found through a k-d tree of the skin's vertices.</summary>
    sealed class NearestVertex
    {
        readonly Vector3[] points;
        readonly Vector2[] texCoords;

        public NearestVertex(IEnumerable<DrawableGeometry> geometries)
        {
            var points = new List<Vector3>();
            var texCoords = new List<Vector2>();
            foreach (var geometry in geometries)
            {
                if (geometry.TexCoords() is not { } uv)
                    continue;
                points.AddRange(geometry.Positions());
                texCoords.AddRange(uv);
            }
            // Ordered in place as a balanced tree: each range's median splits it on the axis of its depth.
            var order = Enumerable.Range(0, points.Count).ToArray();
            Build(order, 0, order.Length, 0, points);
            this.points = [.. order.Select(i => points[i])];
            this.texCoords = [.. order.Select(i => texCoords[i])];
        }

        public bool IsEmpty => points.Length == 0;

        static float Axis(Vector3 point, int axis) => axis == 0 ? point.X : axis == 1 ? point.Y : point.Z;

        static void Build(int[] order, int start, int end, int depth, List<Vector3> points)
        {
            if (end - start < 2)
                return;
            int axis = depth % 3, middle = (start + end) / 2;
            Array.Sort(order, start, end - start, Comparer<int>.Create((a, b) => Axis(points[a], axis).CompareTo(Axis(points[b], axis))));
            Build(order, start, middle, depth + 1, points);
            Build(order, middle + 1, end, depth + 1, points);
        }

        public Vector2 TexCoordNear(Vector3 point)
        {
            int best = 0;
            float bestDistance = float.MaxValue;
            Search(0, points.Length, 0);
            return texCoords[best];

            void Search(int start, int end, int depth)
            {
                if (start >= end)
                    return;
                int axis = depth % 3, middle = (start + end) / 2;
                float distance = Vector3.DistanceSquared(points[middle], point);
                if (distance < bestDistance)
                    (best, bestDistance) = (middle, distance);
                float offset = Axis(point, axis) - Axis(points[middle], axis);
                var (near, far) = offset < 0 ? ((start, middle), (middle + 1, end)) : ((middle + 1, end), (start, middle));
                Search(near.Item1, near.Item2, depth + 1);
                if (offset * offset < bestDistance)
                    Search(far.Item1, far.Item2, depth + 1);
            }
        }
    }
}
