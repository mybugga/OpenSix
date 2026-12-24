using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>What of the body, or of what is worn on it, a garment has under it.</summary>
public static partial class Gta6PedPartConverter
{
    // Cloth is looked for from CoverWithin under a place to CoverBeyond over it; nearer than CoverSkin is on the skin.
    internal const float CoverWithin = 0.02f, CoverBeyond = 0.08f, CoverSkin = 0.0005f;

    /// <summary>Where cloth lies along the normal of a place on the body.</summary>
    internal enum Cover : byte { None, Over, Under }

    /// <summary>For each place, whether a garment's cloth is over it, or only under it: there the place comes out through the cloth.</summary>
    internal static Cover[] CoverOf(IReadOnlyList<(IReadOnlyList<Vector3> Positions, IReadOnlyList<int> Indices)> cloth, IReadOnlyList<(Vector3 Position, Vector3 Normal)> places)
    {
        var triangles = new CoverTriangles([.. cloth.SelectMany(mesh => Enumerable.Range(0, mesh.Indices.Count / 3).Select(t => (mesh.Positions[mesh.Indices[t * 3]],
            mesh.Positions[mesh.Indices[t * 3 + 1]], mesh.Positions[mesh.Indices[t * 3 + 2]])))]);
        var result = new Cover[places.Count];
        Parallel.For(0, places.Count, i => result[i] = triangles.At(places[i].Position, places[i].Normal));
        return result;
    }

    // Cloth to look up along lines. Most triangles are passed over several at a time, by a rough test that only passes over what
    // Along finds nothing in: a triangle whose corner is further from the looked-at stretch than its edges are long, and that
    // doesn't lie nearly along the line. (Along may take one that does for a hit from further off, by rounding: those it is always asked about.)
    sealed class CoverTriangles
    {
        // By rounding Along may be off by 0.05 mm for each metre between place and triangle, from this slant on; further off than Far nothing is passed over.
        const float Slack = 0.003f, Slant = 0.02f, Far = 10;

        readonly (Vector3 A, Vector3 B, Vector3 C)[] triangles;
        readonly float[] x, y, z, reach, normalX, normalY, normalZ, slant;

        public CoverTriangles((Vector3 A, Vector3 B, Vector3 C)[] cloth)
        {
            // Filled up with the last one: seen twice it changes nothing.
            int width = Vector<float>.Count, count = (cloth.Length + width - 1) / width * width;
            triangles = [.. cloth, .. Enumerable.Repeat(cloth.LastOrDefault(), count - cloth.Length)];
            (x, y, z, reach) = (new float[count], new float[count], new float[count], new float[count]);
            (normalX, normalY, normalZ, slant) = (new float[count], new float[count], new float[count], new float[count]);
            for (int t = 0; t < count; t++)
            {
                var (a, b, c) = triangles[t];
                var normal = Vector3.Cross(b - a, c - a);
                float longest = Math.Max((b - a).Length(), (c - a).Length());
                (x[t], y[t], z[t], reach[t]) = (a.X, a.Y, a.Z, longest * 1.001f);
                (normalX[t], normalY[t], normalZ[t], slant[t]) = (normal.X, normal.Y, normal.Z, longest * longest * Slant);
            }
        }

        public Cover At(Vector3 position, Vector3 way)
        {
            // The middle of the stretch looked at, and how far it goes from there.
            var middle = position + way * ((CoverBeyond - CoverWithin) / 2);
            float length = way.Length();
            Vector<float> middleX = new(middle.X), middleY = new(middle.Y), middleZ = new(middle.Z), wayX = new(way.X), wayY = new(way.Y), wayZ = new(way.Z);
            Vector<float> half = new((CoverBeyond + CoverWithin) / 2 * length + Slack), lengths = new(length), far = new(Far * Far);
            var result = Cover.None;
            for (int from = 0; from < triangles.Length; from += Vector<float>.Count)
            {
                Vector<float> dx = new Vector<float>(x, from) - middleX, dy = new Vector<float>(y, from) - middleY, dz = new Vector<float>(z, from) - middleZ;
                var distance = dx * dx + dy * dy + dz * dz;
                var within = new Vector<float>(reach, from) + half;
                var slanted = Vector.Abs(new Vector<float>(normalX, from) * wayX + new Vector<float>(normalY, from) * wayY + new Vector<float>(normalZ, from) * wayZ);
                // What is not a number compares as false, and so is looked at.
                var passed = Vector.GreaterThan(distance, within * within) & Vector.LessThan(distance, far) &
                    Vector.GreaterThanOrEqual(slanted, new Vector<float>(slant, from) * lengths);
                if (Vector.EqualsAll(passed, Vector<int>.AllBitsSet))
                    continue;
                for (int k = 0; k < Vector<float>.Count; k++)
                    if (passed[k] == 0 && triangles[from + k] is var (a, b, c) && Along(position, way, a, b, c) is > -CoverWithin and < CoverBeyond and var found)
                    {
                        if (found > -CoverSkin)
                            return Cover.Over;
                        result = Cover.Under;
                    }
            }
            return result;
        }
    }

    /// <summary>The share of places on the body or on what is worn on it that have cloth over them: from 2 cm within to 8 cm out along their normals.</summary>
    internal static float Covered(IReadOnlyList<(IReadOnlyList<Vector3> Positions, IReadOnlyList<int> Indices)> cloth, IReadOnlyList<(Vector3 Position, Vector3 Normal)> places) =>
        places.Count == 0 ? 0 : CoverOf(cloth, places).Count(cover => cover != Cover.None) / (float)places.Count;

    /// <summary>One of the points in every cube of <paramref name="step"/> metres they lie in, so that each stands for about as much skin.</summary>
    internal static int[] Spread(IReadOnlyList<Vector3> points, float step = 0.015f) =>
        [.. Enumerable.Range(0, points.Count).DistinctBy(i => ((int)MathF.Floor(points[i].X / step), (int)MathF.Floor(points[i].Y / step), (int)MathF.Floor(points[i].Z / step)))];
}
