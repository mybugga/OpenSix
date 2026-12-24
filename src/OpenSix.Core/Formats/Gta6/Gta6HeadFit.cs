using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>A head mesh for <see cref="Gta6HeadFit"/>: positions, triangles (three indices each), texture coordinates, eye centres.</summary>
public sealed record Gta6HeadMesh(Vector3[] Positions, int[] Triangles, Vector2[] TexCoords, Vector3 LeftEye, Vector3 RightEye);

/// <summary>
/// Fits a GTA VI head to another head (a GTA V ped's), keeping its topology: the other head is aligned to it by three
/// landmarks (the eye centres and the tip of the nose: rotation, uniform scale, translation), each vertex of the target's
/// most detailed mesh that faces the same way as the other head's surface near it takes the offset to that surface, and the
/// offsets are spread over the mesh (vertices at one place moving together) by relaxation, held at zero around the eyes
/// (whose separate meshes stay where they are) and at the base of the neck (where the body meets it), faded out over the
/// ears. <see cref="Carry"/> takes the result to the head's other meshes and its facial identities.
/// </summary>
public sealed class Gta6HeadFit
{
    // Distances, relative to the target's eyes (the defaults come from GTA VI's male heads).
    const float KnownDistance = 0.025f, KnownFacing = 0.5f, EarHalfWidth = 0.068f, EarFadeStart = 0.06f, EarFadeEnd = 0.075f;
    const float EyeHold = 0.022f, EyeFadeEnd = 0.04f, NeckHold = 0.128f, NeckFadeEnd = 0.083f;
    const float SmallMove = 0.0005f;

    public Gta6HeadMesh Target { get; }
    public Gta6HeadMesh Source { get; }
    /// <summary>The source head's vertices aligned to the target.</summary>
    public Vector3[] AlignedSource { get; }
    /// <summary>Each target vertex's offset (zero where it stays).</summary>
    public Vector3[] Offsets { get; }
    /// <summary>The target's vertices moved.</summary>
    public Vector3[] Fitted { get; }
    public float Scale { get; }
    public IReadOnlyList<string> Notes { get; }

    readonly Gta6TriangleSurface targetSurface;
    readonly Gta6TriangleSurface sourceSurface;

    public Gta6HeadFit(Gta6HeadMesh target, Gta6HeadMesh source, float strength = 1, float weight = 0.4f, int iterations = 1500)
    {
        Target = target;
        Source = source;
        var notes = new List<string>();
        var v = target.Positions;
        var targetMarks = new[] { target.LeftEye, target.RightEye, NoseTip(v, (target.LeftEye + target.RightEye) / 2) };
        var sourceMarks = new[] { source.LeftEye, source.RightEye, NoseTip(source.Positions, (source.LeftEye + source.RightEye) / 2) };
        var (scale, rotation, translation) = Similarity(sourceMarks, targetMarks);
        Scale = scale;
        Vector3 Align(Vector3 p) => scale * Vector3.Transform(p, rotation) + translation;
        AlignedSource = [.. source.Positions.Select(Align)];
        float residual = sourceMarks.Zip(targetMarks).Max(pair => Vector3.Distance(Align(pair.First), pair.Second));
        notes.Add($"Aligned by the eyes and nose: scale {scale:F3}, landmarks within {residual * 1000:F1} mm.");

        sourceSurface = new Gta6TriangleSurface(AlignedSource, source.Triangles);
        targetSurface = new Gta6TriangleSurface(v, target.Triangles);
        var normals = VertexNormals(v, target.Triangles);
        var eyes = (target.LeftEye + target.RightEye) / 2;
        float sourceBottom = AlignedSource.Min(p => p.Z);

        // Where the target's vertices meet the source's surface.
        var goal = new Vector3[v.Length];
        var known = new bool[v.Length];
        int knownCount = 0;
        for (int i = 0; i < v.Length; i++)
        {
            bool ear = MathF.Abs(v[i].X - eyes.X) > EarHalfWidth;
            if (ear || v[i].Z <= sourceBottom + 0.01f || !sourceSurface.Closest(v[i], KnownDistance, out var q, out int t, out _))
                continue;
            if (Vector3.Dot(normals[i], sourceSurface.Normal(t)) <= KnownFacing)
                continue;
            goal[i] = q - v[i];
            known[i] = true;
            knownCount++;
        }
        float EyeDistance(Vector3 p) => MathF.Min(Vector3.Distance(p, target.LeftEye), Vector3.Distance(p, target.RightEye));
        var held = new bool[v.Length];
        for (int i = 0; i < v.Length; i++)
            held[i] = EyeDistance(v[i]) < EyeHold || v[i].Z < eyes.Z - NeckHold;

        // Vertices at one place (texture seams) are welded: they share neighbours and move together.
        var weld = new int[v.Length];
        var places = new Dictionary<(long, long, long), int>();
        for (int i = 0; i < v.Length; i++)
        {
            var key = ((long)MathF.Round(v[i].X / 1e-5f), (long)MathF.Round(v[i].Y / 1e-5f), (long)MathF.Round(v[i].Z / 1e-5f));
            if (!places.TryGetValue(key, out int group))
                places[key] = group = places.Count;
            weld[i] = group;
        }
        var groupNeighbours = new HashSet<int>[places.Count];
        for (int g = 0; g < groupNeighbours.Length; g++)
            groupNeighbours[g] = [];
        for (int t = 0; t < target.Triangles.Length; t += 3)
        {
            int a = target.Triangles[t], b = target.Triangles[t + 1], c = target.Triangles[t + 2];
            foreach (var (from, to) in new[] { (a, b), (a, c), (b, a), (b, c), (c, a), (c, b) })
                groupNeighbours[weld[from]].Add(to);
        }
        var neighbours = new int[v.Length][];
        for (int i = 0; i < v.Length; i++)
            neighbours[i] = [.. groupNeighbours[weld[i]]];

        // Relaxation: each vertex the average of its neighbours, pulled towards its own offset where known.
        var offsets = new Vector3[v.Length];
        Array.Copy(goal, offsets, v.Length);
        var next = new Vector3[v.Length];
        for (int iteration = 0; iteration < iterations; iteration++)
        {
            for (int i = 0; i < v.Length; i++)
            {
                if (held[i])
                {
                    next[i] = Vector3.Zero;
                    continue;
                }
                var sum = Vector3.Zero;
                foreach (int n in neighbours[i])
                    sum += offsets[n];
                var average = neighbours[i].Length > 0 ? sum / neighbours[i].Length : Vector3.Zero;
                float w = known[i] ? weight : 0;
                next[i] = (w * goal[i] + average) / (w + 1);
            }
            (offsets, next) = (next, offsets);
        }
        // Welded vertices move together.
        var groupSum = new Vector3[places.Count];
        var groupCount = new int[places.Count];
        for (int i = 0; i < v.Length; i++)
        {
            groupSum[weld[i]] += offsets[i];
            groupCount[weld[i]]++;
        }
        int moved = 0;
        for (int i = 0; i < v.Length; i++)
        {
            var offset = groupSum[weld[i]] / groupCount[weld[i]];
            float mask = SmoothStep(EyeHold, EyeFadeEnd, EyeDistance(v[i])) * SmoothStep(eyes.Z - NeckHold, eyes.Z - NeckFadeEnd, v[i].Z)
                * (1 - SmoothStep(EarFadeStart, EarFadeEnd, MathF.Abs(v[i].X - eyes.X)));
            offset *= mask * strength;
            // Vertices that barely move keep their bytes, so the mesh still compresses into its slot.
            if (offset.Length() < SmallMove)
                offset = Vector3.Zero;
            else
                moved++;
            offsets[i] = offset;
        }
        Offsets = offsets;
        Fitted = [.. v.Select((p, i) => p + offsets[i])];
        notes.Add($"{knownCount:N0} of {v.Length:N0} vertices met the source's surface; {moved:N0} moved (at most {offsets.Max(o => o.Length()) * 1000:F1} mm).");
        Notes = notes;
    }

    /// <summary>
    /// The offset at each of the given points (another mesh of the head, or the base head a facial identity is built
    /// on): the fitted offset of the nearest point of the target's detailed mesh, interpolated on its triangle; zero for
    /// points farther than <paramref name="maxDistance"/> or offsets under half a millimetre.
    /// </summary>
    public Vector3[] Carry(IReadOnlyList<Vector3> points, float maxDistance = 0.05f)
    {
        var result = new Vector3[points.Count];
        for (int i = 0; i < points.Count; i++)
        {
            if (!targetSurface.Closest(points[i], maxDistance, out var q, out int t, out _))
                continue;
            var w = targetSurface.Barycentric(t, q);
            var (a, b, c) = targetSurface.Corners(t);
            var offset = w.X * Offsets[a] + w.Y * Offsets[b] + w.Z * Offsets[c];
            result[i] = offset.Length() < SmallMove ? Vector3.Zero : offset;
        }
        return result;
    }

    /// <summary>The closest point of the aligned source head within a distance: where, its triangle, how far.</summary>
    public bool ClosestOnSource(Vector3 p, float maxDistance, out Vector3 closest, out int triangle, out float distance) =>
        sourceSurface.Closest(p, maxDistance, out closest, out triangle, out distance);

    /// <summary>The source's texture coordinates at a point of one of its triangles.</summary>
    public Vector2 SourceTexCoord(int triangle, Vector3 point)
    {
        var w = sourceSurface.Barycentric(triangle, point);
        var (a, b, c) = sourceSurface.Corners(triangle);
        return w.X * Source.TexCoords[a] + w.Y * Source.TexCoords[b] + w.Z * Source.TexCoords[c];
    }

    public Vector3 SourceNormal(int triangle) => sourceSurface.Normal(triangle);

    /// <summary>
    /// The front of each eye of a target head: the centre of the eye's points (the eyes mesh, split by side) moved forward
    /// to its most forward point, where the eye meets the eyelids.
    /// </summary>
    public static (Vector3 Left, Vector3 Right) EyeFronts(IReadOnlyList<Vector3> eyePoints)
    {
        Vector3 Front(IEnumerable<Vector3> side)
        {
            var points = side.ToList();
            if (points.Count == 0)
                return Vector3.Zero;
            var centre = points.Aggregate(Vector3.Zero, (sum, p) => sum + p) / points.Count;
            return centre with { Y = points.Min(p => p.Y) };
        }
        return (Front(eyePoints.Where(p => p.X < 0)), Front(eyePoints.Where(p => p.X > 0)));
    }

    /// <summary>
    /// Finds the eyes of a head that has no eye bones or meshes (GTA V heads whose eyes are painted on): the target's eye
    /// fronts placed on the source by their nose tips and the height from nose to crown, then each moved to the middle of
    /// the darkest front-facing patch of the source's texture within 15 mm (the pupils and lids). Where the source has no
    /// texture, the placed points are kept.
    /// </summary>
    public static (Vector3 Left, Vector3 Right) LocateEyes(Vector3[] positions, int[] triangles, Vector2[] texCoords, byte[]? texture, int width, int height,
        Vector3 targetLeft, Vector3 targetRight, Vector3[] targetPositions)
    {
        var targetEyes = (targetLeft + targetRight) / 2;
        var targetNose = NoseTip(targetPositions, targetEyes);
        float targetTop = Crown(targetPositions, targetEyes.X);
        // The source's eyes are unknown: its nose is the most forward point of its middle in its upper half.
        float middle = positions.Average(p => p.X);
        float sourceTop = Crown(positions, middle);
        var guess = new Vector3(middle, 0, sourceTop - (targetTop - targetEyes.Z));
        var sourceNose = NoseTip(positions, guess);
        float scale = (sourceTop - sourceNose.Z) / MathF.Max(1e-4f, targetTop - targetNose.Z);
        Vector3 Place(Vector3 target) => sourceNose + (target - targetNose) * scale;
        bool negative = texCoords.Length > 0 && texCoords.Average(t => t.Y) < 0;
        Vector3 Refine(Vector3 placed)
        {
            if (texture == null)
                return placed;
            var candidates = new List<(Vector3 Centre, float Luma)>();
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                Vector3 a = positions[triangles[t]], b = positions[triangles[t + 1]], c = positions[triangles[t + 2]];
                var centre = (a + b + c) / 3;
                if (Vector3.Distance(centre, placed) > 0.015f)
                    continue;
                var normal = Vector3.Cross(b - a, c - a);
                if (normal.LengthSquared() < 1e-24f || Vector3.Normalize(normal).Y > -0.2f)
                    continue;
                var uv = (texCoords[triangles[t]] + texCoords[triangles[t + 1]] + texCoords[triangles[t + 2]]) / 3;
                if (negative)
                    uv.Y += 1;
                int x = Math.Clamp((int)(uv.X * width), 0, width - 1), y = Math.Clamp((int)(uv.Y * height), 0, height - 1);
                int at = (y * width + x) * 4;
                candidates.Add((centre, (texture[at] + texture[at + 1] + texture[at + 2]) / 3f));
            }
            if (candidates.Count < 4)
                return placed;
            var darkest = candidates.OrderBy(candidate => candidate.Luma).Take(Math.Max(3, candidates.Count / 4)).ToList();
            return darkest.Aggregate(Vector3.Zero, (sum, candidate) => sum + candidate.Centre) / darkest.Count;
        }
        return (Refine(Place(targetLeft)), Refine(Place(targetRight)));
    }

    /// <summary>
    /// How far a head's face and its crown lie from another's: the tip of the nose, the most forward point of the middle 10 to
    /// 19 cm below the crown (14 to 16 on GTA V's heads), and the height of the crown. Null when either has no such points.
    /// </summary>
    internal static (Vector3 Face, float Crown)? Apart(IReadOnlyList<Vector3> head, IReadOnlyList<Vector3> other)
    {
        return Marks(head) is var (nose, crown) && Marks(other) is var (otherNose, otherCrown)
            ? ((otherNose - nose) with { X = 0 }, otherCrown - crown) : null;
    }

    /// <summary>The tip of the nose and the height of the crown, as <see cref="Apart"/> takes them.</summary>
    internal static (Vector3 Nose, float Crown)? Marks(IReadOnlyList<Vector3> head)
    {
        float top = Crown(head, 0);
        var face = head.Where(p => MathF.Abs(p.X) < 0.012f && p.Z > top - 0.19f && p.Z < top - 0.1f).ToList();
        return face.Count == 0 ? null : (face.MinBy(p => p.Y), top);
    }

    // The highest point near the head's middle.
    static float Crown(IEnumerable<Vector3> positions, float middle)
    {
        float top = float.MinValue;
        foreach (var p in positions)
            if (MathF.Abs(p.X - middle) < 0.02f && p.Z > top)
                top = p.Z;
        return top;
    }

    // The most forward point near the face's middle (heads face -Y), below the eyes.
    static Vector3 NoseTip(Vector3[] positions, Vector3 eyes)
    {
        var best = eyes;
        float bestY = float.MaxValue;
        foreach (var p in positions)
            if (MathF.Abs(p.X - eyes.X) < 0.01f && p.Z < eyes.Z && p.Z > eyes.Z - 0.08f && p.Y < bestY)
                (best, bestY) = (p, p.Y);
        return best;
    }

    static Vector3[] VertexNormals(Vector3[] v, int[] triangles)
    {
        var normals = new Vector3[v.Length];
        for (int t = 0; t < triangles.Length; t += 3)
        {
            int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
            var n = Vector3.Cross(v[b] - v[a], v[c] - v[a]);
            normals[a] += n;
            normals[b] += n;
            normals[c] += n;
        }
        for (int i = 0; i < v.Length; i++)
            normals[i] = normals[i].LengthSquared() > 1e-24f ? Vector3.Normalize(normals[i]) : Vector3.UnitZ;
        return normals;
    }

    internal static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>
    /// The similarity (scale, rotation, translation) that best maps the source points onto the target points (Horn's
    /// quaternion method), as target ≈ scale · rotate(source) + translation.
    /// </summary>
    public static (float Scale, Quaternion Rotation, Vector3 Translation) Similarity(IReadOnlyList<Vector3> source, IReadOnlyList<Vector3> target)
    {
        var sourceMean = source.Aggregate(Vector3.Zero, (sum, p) => sum + p) / source.Count;
        var targetMean = target.Aggregate(Vector3.Zero, (sum, p) => sum + p) / target.Count;
        double sxx = 0, sxy = 0, sxz = 0, syx = 0, syy = 0, syz = 0, szx = 0, szy = 0, szz = 0, sourceSpread = 0;
        for (int i = 0; i < source.Count; i++)
        {
            var a = source[i] - sourceMean;
            var b = target[i] - targetMean;
            sxx += a.X * b.X; sxy += a.X * b.Y; sxz += a.X * b.Z;
            syx += a.Y * b.X; syy += a.Y * b.Y; syz += a.Y * b.Z;
            szx += a.Z * b.X; szy += a.Z * b.Y; szz += a.Z * b.Z;
            sourceSpread += a.LengthSquared();
        }
        double[,] n =
        {
            { sxx + syy + szz, syz - szy, szx - sxz, sxy - syx },
            { syz - szy, sxx - syy - szz, sxy + syx, szx + sxz },
            { szx - sxz, sxy + syx, -sxx + syy - szz, syz + szy },
            { sxy - syx, szx + sxz, syz + szy, -sxx - syy + szz },
        };
        var q = LargestEigenvector(n);
        var rotation = Quaternion.Normalize(new Quaternion((float)q[1], (float)q[2], (float)q[3], (float)q[0]));
        double dot = 0;
        for (int i = 0; i < source.Count; i++)
            dot += Vector3.Dot(target[i] - targetMean, Vector3.Transform(source[i] - sourceMean, rotation));
        float scale = sourceSpread > 0 ? (float)(dot / sourceSpread) : 1;
        return (scale, rotation, targetMean - scale * Vector3.Transform(sourceMean, rotation));
    }

    // Jacobi eigenvalue iteration on a symmetric 4x4 matrix: the eigenvector of the largest eigenvalue.
    static double[] LargestEigenvector(double[,] matrix)
    {
        var a = (double[,])matrix.Clone();
        var vectors = new double[4, 4];
        for (int i = 0; i < 4; i++)
            vectors[i, i] = 1;
        for (int sweep = 0; sweep < 64; sweep++)
        {
            double off = 0;
            for (int p = 0; p < 4; p++)
                for (int r = p + 1; r < 4; r++)
                    off += a[p, r] * a[p, r];
            if (off < 1e-24)
                break;
            for (int p = 0; p < 4; p++)
                for (int r = p + 1; r < 4; r++)
                {
                    if (Math.Abs(a[p, r]) < 1e-30)
                        continue;
                    double theta = (a[r, r] - a[p, p]) / (2 * a[p, r]);
                    double t = Math.Sign(theta == 0 ? 1 : theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                    double c = 1 / Math.Sqrt(t * t + 1), s = t * c;
                    for (int k = 0; k < 4; k++)
                    {
                        double akp = a[k, p], akr = a[k, r];
                        a[k, p] = c * akp - s * akr;
                        a[k, r] = s * akp + c * akr;
                    }
                    for (int k = 0; k < 4; k++)
                    {
                        double apk = a[p, k], ark = a[r, k];
                        a[p, k] = c * apk - s * ark;
                        a[r, k] = s * apk + c * ark;
                    }
                    for (int k = 0; k < 4; k++)
                    {
                        double vkp = vectors[k, p], vkr = vectors[k, r];
                        vectors[k, p] = c * vkp - s * vkr;
                        vectors[k, r] = s * vkp + c * vkr;
                    }
                }
        }
        int largest = 0;
        for (int i = 1; i < 4; i++)
            if (a[i, i] > a[largest, largest])
                largest = i;
        return [vectors[0, largest], vectors[1, largest], vectors[2, largest], vectors[3, largest]];
    }

    /// <summary>
    /// Repaints the target's face texture with the source head's: each texel the target's detailed mesh covers is found on
    /// the fitted head, the nearest point of the aligned source head looked up and the source texture sampled there (where
    /// the source is near and faces the same way). Elsewhere (inside the mouth, the neck below the source head, the ears)
    /// the target's texel stays, tinted to the source's skin; the teeth and mouth atlas at the bottom of GTA VI's head
    /// texture keeps its colours.
    /// </summary>
    public byte[] Repaint(byte[] targetTexture, int width, int height, byte[] sourceTexture, int sourceWidth, int sourceHeight, out string note)
    {
        var uv = Target.TexCoords;
        var f = Target.Triangles;
        var eyes = (Target.LeftEye + Target.RightEye) / 2;
        // GTA V's texture coordinates run from -1 (top) to 0 in v; GTA VI's from 0 down.
        bool sourceNegative = Source.TexCoords.Average(t => t.Y) < 0;
        var covered = new (int Triangle, Vector3 Weights)[width * height];
        Array.Fill(covered, (-1, default));
        for (int t = 0; t < f.Length; t += 3)
        {
            Vector2 pa = uv[f[t]] * new Vector2(width, height), pb = uv[f[t + 1]] * new Vector2(width, height), pc = uv[f[t + 2]] * new Vector2(width, height);
            int x0 = Math.Clamp((int)MathF.Floor(MathF.Min(pa.X, MathF.Min(pb.X, pc.X))), 0, width - 1);
            int x1 = Math.Clamp((int)MathF.Ceiling(MathF.Max(pa.X, MathF.Max(pb.X, pc.X))), 0, width - 1);
            int y0 = Math.Clamp((int)MathF.Floor(MathF.Min(pa.Y, MathF.Min(pb.Y, pc.Y))), 0, height - 1);
            int y1 = Math.Clamp((int)MathF.Ceiling(MathF.Max(pa.Y, MathF.Max(pb.Y, pc.Y))), 0, height - 1);
            Vector2 v0 = pb - pa, v1 = pc - pa;
            float denominator = v0.X * v1.Y - v1.X * v0.Y;
            if (MathF.Abs(denominator) < 1e-12f)
                continue;
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    var v2 = new Vector2(x + 0.5f, y + 0.5f) - pa;
                    float l1 = (v2.X * v1.Y - v1.X * v2.Y) / denominator, l2 = (v0.X * v2.Y - v2.X * v0.Y) / denominator, l0 = 1 - l1 - l2;
                    if (l0 >= -1e-4f && l1 >= -1e-4f && l2 >= -1e-4f)
                        covered[y * width + x] = (t / 3, new Vector3(l0, l1, l2));
                }
        }

        var sourceColour = new Vector3[width * height];
        var weights = new float[width * height];
        for (int i = 0; i < covered.Length; i++)
        {
            var (t, w) = covered[i];
            if (t < 0)
                continue;
            int a = f[3 * t], b = f[3 * t + 1], c = f[3 * t + 2];
            var point = w.X * Fitted[a] + w.Y * Fitted[b] + w.Z * Fitted[c];
            if (!sourceSurface.Closest(point, 0.016f, out var q, out int st, out float distance))
                continue;
            var normal = Vector3.Cross(Fitted[b] - Fitted[a], Fitted[c] - Fitted[a]);
            normal = normal.LengthSquared() > 1e-24f ? Vector3.Normalize(normal) : Vector3.UnitZ;
            float facing = Vector3.Dot(normal, sourceSurface.Normal(st));
            float weight = (1 - SmoothStep(0.008f, 0.016f, distance)) * SmoothStep(0.2f, 0.5f, facing);
            // The source's ears are a separate island of its texture that maps badly: the target's ears stay.
            var r = point - eyes;
            float ear = SmoothStep(0.072f, 0.08f, MathF.Abs(r.X)) * SmoothStep(-0.083f, -0.063f, r.Z) * (1 - SmoothStep(0.047f, 0.067f, r.Z))
                * SmoothStep(0.0437f, 0.0637f, r.Y) * (1 - SmoothStep(0.1537f, 0.1737f, r.Y));
            weight *= 1 - ear;
            if (weight <= 0)
                continue;
            var tc = SourceTexCoord(st, q);
            if (sourceNegative)
                tc.Y += 1;
            sourceColour[i] = Sample(sourceTexture, sourceWidth, sourceHeight, tc);
            weights[i] = weight;
        }

        // The target's skin tinted to the source's: per channel, the ratio of the source's colour to the target's where the
        // source is used fully and both are skin (dark texels, hair and brows, left out).
        Vector3 sourceSum = Vector3.Zero, targetSum = Vector3.Zero;
        int skinCount = 0;
        for (int i = 0; i < weights.Length; i++)
        {
            if (weights[i] <= 0.95f)
                continue;
            var own = Texel(targetTexture, i);
            if ((sourceColour[i].X + sourceColour[i].Y + sourceColour[i].Z) / 3 > 45 && (own.X + own.Y + own.Z) / 3 > 90)
            {
                sourceSum += sourceColour[i];
                targetSum += own;
                skinCount++;
            }
        }
        var ratio = skinCount > 0 ? sourceSum / Vector3.Max(targetSum, new Vector3(1)) : Vector3.One;
        var skinMean = skinCount > 0 ? targetSum / skinCount : new Vector3(128);
        note = $"Face repainted: {weights.Count(w => w > 0.95f):N0} texels from the source, {weights.Count(w => w is > 0.05f and <= 0.95f):N0} blended; " +
            $"skin tint (R, G, B) {ratio.X:F2}, {ratio.Y:F2}, {ratio.Z:F2}.";
        var output = new byte[targetTexture.Length];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                var own = Texel(targetTexture, i);
                // The teeth and mouth atlas (bottom left and right of the texture) keeps its colours, except texels that look
                // like the skin there (the neck).
                bool atlas = y >= (int)(height * 0.77f) && (x < (int)(width * 0.33f) || x >= (int)(width * 0.68f))
                    && Vector3.Distance(own, skinMean) >= 28;
                var colour = atlas ? own : Vector3.Clamp(own * ratio, Vector3.Zero, new Vector3(255));
                if (!atlas && weights[i] > 0)
                    colour = weights[i] * sourceColour[i] + (1 - weights[i]) * colour;
                output[4 * i] = (byte)Math.Clamp(MathF.Round(colour.Z), 0, 255);
                output[4 * i + 1] = (byte)Math.Clamp(MathF.Round(colour.Y), 0, 255);
                output[4 * i + 2] = (byte)Math.Clamp(MathF.Round(colour.X), 0, 255);
                output[4 * i + 3] = targetTexture[4 * i + 3];
            }
        return output;
    }

    // RGB of a BGRA texel.
    static Vector3 Texel(byte[] bgra, int i) => new(bgra[4 * i + 2], bgra[4 * i + 1], bgra[4 * i]);

    // Bilinear RGB sample of a BGRA image at texture coordinates in [0, 1] (v down).
    static Vector3 Sample(byte[] bgra, int width, int height, Vector2 uv)
    {
        float x = Math.Clamp(uv.X * width - 0.5f, 0, width - 1), y = Math.Clamp(uv.Y * height - 0.5f, 0, height - 1);
        int x0 = (int)x, y0 = (int)y, x1 = Math.Min(x0 + 1, width - 1), y1 = Math.Min(y0 + 1, height - 1);
        float fx = x - x0, fy = y - y0;
        return Texel(bgra, y0 * width + x0) * (1 - fx) * (1 - fy) + Texel(bgra, y0 * width + x1) * fx * (1 - fy)
            + Texel(bgra, y1 * width + x0) * (1 - fx) * fy + Texel(bgra, y1 * width + x1) * fx * fy;
    }
}
