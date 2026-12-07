using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A GTA VI strand hair setup: a secondary motion resource (<c>.zsm</c>, type 88) of the hair kind. Groom parts (hair,
/// beards, brows, lashes, body hair) are drawables holding one placeholder triangle; their hair is a few setups, each a
/// layer of <b>guide strands</b> (the same number of points each, in the ped's bind pose) rooted on a <b>growth mesh</b>
/// whose vertices are the strands' roots, every strand bound to up to eight bones. The game grows its hair from these,
/// interpolating strands between the guides of each growth triangle; <see cref="ToCards"/> does the same and turns each
/// strand into a card.
/// </summary>
public sealed class Gta6HairSetup
{
    public const uint ResourceKind = 88;
    const byte HairKind = 3;
    // Root: +1A kind, +30/+40 bounds of the roots, +70 the data buffer, +98 {u32 count; u32 capacity; u32* ids} the bones.
    // The buffer's data (graphics section) starts with u32 offsets of its sections: [4] the bones of each strand (8 x u8
    // indices into the bone list), [5] their weights (8 x u8), [16] the growth mesh (3 x u16 strand indices per triangle),
    // [17] the points (4 x f16 per point, strand after strand), [18] a u32 per growth triangle whose low byte is the number
    // of strands the game grows in it; word 22 = triangles << 16 | strands, word 23 = points per strand.
    const int BoneSection = 4, WeightSection = 5, TriangleSection = 16, PointSection = 17, DensitySection = 18, CountsWord = 22, PointsWord = 23;

    public Vector3 RootsMinimum { get; private init; }
    public Vector3 RootsMaximum { get; private init; }
    /// <summary>The ids of the bones the strands are bound to (joaat of the bone names: <c>BM_Head</c>, facial bones ...).</summary>
    public IReadOnlyList<uint> BoneIds { get; private init; } = [];
    public int StrandCount { get; private init; }
    public int PointsPerStrand { get; private init; }
    /// <summary>The strands' points, strand after strand, in the ped's bind pose; each strand starts at its root.</summary>
    public Vector3[] Points { get; private init; } = [];
    /// <summary>The growth mesh: three strand indices per triangle.</summary>
    public int[] GrowthTriangles { get; private init; } = [];
    /// <summary>Per strand, eight indices into <see cref="BoneIds"/> and (in <see cref="StrandWeights"/>) their weights out of 255.</summary>
    public byte[] StrandBones { get; private init; } = [];
    public byte[] StrandWeights { get; private init; } = [];
    /// <summary>
    /// Per growth triangle, how many strands the game grows between its three guides (zero for lashes, whose guides are
    /// all their strands).
    /// </summary>
    public byte[] TriangleDensity { get; private init; } = [];
    /// <summary>The number of strands the game draws: the guides and those it grows between them.</summary>
    public int RenderStrandCount => StrandCount + TriangleDensity.Sum(count => count);

    /// <summary>Whether a secondary motion resource's data holds hair (other setups are cloth, bone springs, colliders).</summary>
    public static bool IsHair(ReadOnlySpan<byte> data) => data.Length > 0x1A && data[0x1A] == HairKind;

    /// <summary>Reads a hair setup from a <c>.zsm</c> resource's inflated data and page flags; null for other setups.</summary>
    public static Gta6HairSetup? Read(byte[] data, ulong resourceFlags)
    {
        if (!IsHair(data))
            return null;
        var resource = new Gta6Resource(data, resourceFlags);
        var root = resource.Slice(0, 0xB8);
        var buffer = resource.Slice(resource.Pointer(root[0x70..]), 0x20);
        // The buffer's size in words (+08) can run a word past the end of the graphics section.
        ulong dataPointer = BinaryPrimitives.ReadUInt64LittleEndian(buffer[0x18..]);
        long size = Math.Min(Gta6Resource.U32(buffer[0x08..]) * 4L + 4, resource.ToSectionEnd(dataPointer).Length);
        if (size < 0x60)
            throw new InvalidDataException("The hair setup's strand data lies outside the resource.");
        long blockAt = resource.Offset(dataPointer);
        var header = resource.Slice(blockAt, 0x60);
        uint counts = Gta6Resource.U32(header[(CountsWord * 4)..]);
        int strands = (int)(counts & 0xFFFF), triangles = (int)(counts >> 16), points = (int)Gta6Resource.U32(header[(PointsWord * 4)..]);
        if (strands == 0 || points is < 2 or > 1024)
            throw new InvalidDataException("The hair setup has no strands.");
        ReadOnlySpan<byte> section(int index, long length)
        {
            long at = Gta6Resource.U32(resource.Slice(blockAt + index * 4, 4));
            if (at < 0x60 || at + length > size)
                throw new InvalidDataException("A hair setup section lies outside its data.");
            return resource.Slice(blockAt + at, length);
        }

        var pointData = section(PointSection, strands * points * 8L);
        var positions = new Vector3[strands * points];
        for (int i = 0; i < positions.Length; i++)
        {
            var value = pointData[(i * 8)..];
            positions[i] = new Vector3((float)BinaryPrimitives.ReadHalfLittleEndian(value), (float)BinaryPrimitives.ReadHalfLittleEndian(value[2..]),
                (float)BinaryPrimitives.ReadHalfLittleEndian(value[4..]));
            if (!float.IsFinite(positions[i].X) || !float.IsFinite(positions[i].Y) || !float.IsFinite(positions[i].Z))
                throw new InvalidDataException("The hair setup has non-finite strand points.");
        }
        var triangleData = section(TriangleSection, triangles * 6L);
        var growth = new int[triangles * 3];
        for (int i = 0; i < growth.Length; i++)
            if ((growth[i] = Gta6Resource.U16(triangleData[(i * 2)..])) >= strands)
                throw new InvalidDataException("A hair growth triangle refers to a strand that does not exist.");

        var density = new byte[triangles];
        if (Gta6Resource.U32(resource.Slice(blockAt + DensitySection * 4, 4)) is > 0 and not 0xFFFFFFFF)
        {
            var densityData = section(DensitySection, triangles * 4L);
            for (int i = 0; i < triangles; i++)
                density[i] = densityData[i * 4];
        }

        var boneArray = root[0x98..];
        int boneCount = (int)Gta6Resource.U32(boneArray);
        var ids = new uint[boneCount];
        if (boneCount > 0)
        {
            var table = resource.Slice(resource.Pointer(boneArray[8..]), boneCount * 4L);
            for (int i = 0; i < boneCount; i++)
                ids[i] = Gta6Resource.U32(table[(i * 4)..]);
        }
        byte[] bones = section(BoneSection, strands * 8L).ToArray(), weights = section(WeightSection, strands * 8L).ToArray();
        for (int strand = 0; strand < strands; strand++)
        {
            // A strand bound to bones the setup does not list, or with no weight, follows the first bone.
            int total = 0;
            for (int k = 0; k < 8; k++)
                total += bones[strand * 8 + k] < boneCount ? weights[strand * 8 + k] : 0;
            if (total == 0)
            {
                Array.Clear(bones, strand * 8, 8);
                Array.Clear(weights, strand * 8, 8);
                weights[strand * 8] = 255;
            }
        }
        return new Gta6HairSetup
        {
            RootsMinimum = Gta6Resource.ReadVector3(root[0x30..]),
            RootsMaximum = Gta6Resource.ReadVector3(root[0x40..]),
            BoneIds = ids,
            StrandCount = strands,
            PointsPerStrand = points,
            Points = positions,
            GrowthTriangles = growth,
            StrandBones = bones,
            StrandWeights = weights,
            TriangleDensity = density,
        };
    }

    /// <summary>The points of one strand.</summary>
    public ReadOnlySpan<Vector3> Strand(int strand) => Points.AsSpan(strand * PointsPerStrand, PointsPerStrand);

    /// <summary>The median length of the guide strands, in metres.</summary>
    public float MedianStrandLength()
    {
        var lengths = new float[StrandCount];
        for (int strand = 0; strand < StrandCount; strand++)
        {
            var points = Strand(strand);
            for (int i = 1; i < points.Length; i++)
                lengths[strand] += Vector3.Distance(points[i - 1], points[i]);
        }
        Array.Sort(lengths);
        return lengths.Length > 0 ? lengths[lengths.Length / 2] : 0;
    }

    /// <summary>
    /// A hair setup's data with every guide strand longer than <paramref name="length"/> cut to that length: its points
    /// spread evenly along the first <paramref name="length"/> metres of its path (so the strand keeps its root and the way
    /// it leaves the scalp, and the game grows the strands between guides as short). The data keeps its size and layout;
    /// null for setups that are not hair.
    /// </summary>
    public static byte[]? WithStrandLength(byte[] data, ulong resourceFlags, float length, out int shortened)
    {
        shortened = 0;
        if (!IsHair(data))
            return null;
        var setup = Read(data, resourceFlags)!;
        var resource = new Gta6Resource(data, resourceFlags);
        var root = resource.Slice(0, 0xB8);
        var buffer = resource.Slice(resource.Pointer(root[0x70..]), 0x20);
        long blockAt = resource.Offset(BinaryPrimitives.ReadUInt64LittleEndian(buffer[0x18..]));
        long pointsAt = blockAt + Gta6Resource.U32(resource.Slice(blockAt + PointSection * 4, 4));
        var result = (byte[])data.Clone();
        int n = setup.PointsPerStrand;
        var cumulative = new float[n];
        for (int strand = 0; strand < setup.StrandCount; strand++)
        {
            var points = setup.Strand(strand);
            for (int i = 1; i < n; i++)
                cumulative[i] = cumulative[i - 1] + Vector3.Distance(points[i - 1], points[i]);
            if (cumulative[n - 1] <= length)
                continue;
            shortened++;
            int segment = 1;
            for (int i = 1; i < n; i++)
            {
                float at = length * i / (n - 1);
                while (segment < n - 1 && cumulative[segment] < at)
                    segment++;
                float span = cumulative[segment] - cumulative[segment - 1];
                float t = span > 0 ? (at - cumulative[segment - 1]) / span : 0;
                var point = Vector3.Lerp(points[segment - 1], points[segment], Math.Clamp(t, 0, 1));
                var target = result.AsSpan((int)(pointsAt + ((long)strand * n + i) * 8));
                BinaryPrimitives.WriteHalfLittleEndian(target, (Half)point.X);
                BinaryPrimitives.WriteHalfLittleEndian(target[2..], (Half)point.Y);
                BinaryPrimitives.WriteHalfLittleEndian(target[4..], (Half)point.Z);
            }
        }
        return result;
    }

    // Cards of the guide strands are as wide as the growth mesh's edges at their root times CardWidth, so neighbours
    // overlap; the strands grown between them share that cover, each Overlap times the width its share would need. Cards
    // narrow to TipWidth of their width at the tip (the hair materials' thickness curves run from 1 to about 0.2); none
    // is wider than the layer's typical edge times MaximumWidth. Growth triangles with an edge longer than LongEdge
    // typical ones (some join the upper and lower lashes across the eye) grow nothing and are not filled.
    const float CardWidth = 1.25f, Overlap = 1.6f, TipWidth = 0.35f, MinimumWidth = 0.0003f, MaximumWidth = 2.5f, LongEdge = 3;
    // The filled growth mesh lies this share of the strands' length off the scalp, at most ScalpGap.
    const float ScalpLift = 0.3f, ScalpGap = 0.004f;
    // Layers of strands shorter than this (stubble: its strands are 5 mm) or growing on less than SmallGrowth square
    // metres (brows, lashes) show the skin between their strands: their cards cover less (SparseOverlap) and the growth
    // mesh is not filled.
    const float StubbleLength = 0.006f, SmallGrowth = 0.003f, SparseOverlap = 0.8f;
    // At most this many vertices per layer (the viewer skins them on the processor) and points per strand; the game's
    // strands are grown up to that budget.
    const int VertexBudget = 14000, MaximumPoints = 12;
    // Which of a colour preset's four slots a strand takes (see Gta6HairColours.Bake): most are main hair.
    static readonly float[] SlotShares = [0.7f, 0.1f, 0.1f, 0.1f];
    // A card covers this share of its slot's band of the strand texture, so it shows a few strands side by side.
    const float BandSpan = 0.5f, BandMargin = 0.04f;
    // Strands longer than TwistFrom turn their cards about themselves, fully (up to a quarter turn) from TwistFrom + TwistOver.
    // Their cards are up to LockWidth times as wide, and do not narrow to their tips.
    const float TwistFrom = 0.03f, TwistOver = 0.1f, LockWidth = 1.4f;

    /// <summary>A strand drawn: up to three guides mixed by their weights (a guide alone has weight 1).</summary>
    readonly record struct RenderStrand(int A, int B, int C, float WeightA, float WeightB, float WeightC)
    {
        public int Main => WeightA >= WeightB && WeightA >= WeightC ? A : WeightB >= WeightC ? B : C;
    }

    /// <summary>
    /// The hair as cards the viewer can draw. Each guide strand, and strands grown between the three guides of each
    /// growth triangle as the game grows them (as many as <see cref="TriangleDensity"/> says, fewer when the layer would
    /// pass the viewer's budget), is a ribbon along its points, lying on the scalp (across the strand, in the plane of the
    /// growth mesh at its root) and wide enough that the ribbons cover the scalp as the hair does; the growth mesh itself
    /// is filled just off the scalp, so short hair reads as a surface. Stubble, brows and lashes cover less and leave the
    /// growth mesh out, showing the skin between their strands; long hair turns its cards about the strands, as locks, so
    /// a ponytail shows them from every side. Texture coordinates address the strand
    /// texture of <see cref="Gta6HairColours.Bake"/>: v runs from root (0) to tip (1), u across a part of the band of the
    /// strand's colour slot; the growth mesh takes the main slot's root. Geometries hold at most 65,536 vertices; each comes
    /// with the id of the bone every palette slot stands for.
    /// </summary>
    public IReadOnlyList<(DrawableGeometry Geometry, uint[] BoneIds)> ToCards(int shaderIndex)
    {
        // Root normals and widths from the growth mesh. Its triangles are wound clockwise seen from outside, so the outward
        // normal is (c - a) x (b - a).
        var normals = new Vector3[StrandCount];
        var edges = new List<float>[StrandCount];
        for (int strand = 0; strand < StrandCount; strand++)
            edges[strand] = [];
        for (int t = 0; t + 2 < GrowthTriangles.Length; t += 3)
        {
            int a = GrowthTriangles[t], b = GrowthTriangles[t + 1], c = GrowthTriangles[t + 2];
            Vector3 pa = Root(a), pb = Root(b), pc = Root(c);
            var normal = Vector3.Cross(pc - pa, pb - pa);
            foreach (int strand in (int[])[a, b, c])
                normals[strand] += normal;
            foreach (var (from, to) in (ReadOnlySpan<(int, int)>)[(a, b), (b, c), (c, a)])
            {
                float length = Vector3.Distance(Root(from), Root(to));
                edges[from].Add(length);
                edges[to].Add(length);
            }
        }
        var centre = (RootsMinimum + RootsMaximum) / 2;
        float typical = Median(edges.SelectMany(list => list).ToList()) is var all and > 0 ? all : 0.005f;
        var ups = new Vector3[StrandCount];
        var widths = new float[StrandCount];
        for (int strand = 0; strand < StrandCount; strand++)
        {
            ups[strand] = normals[strand].LengthSquared() > 1e-20f ? Vector3.Normalize(normals[strand]) : Direction(Root(strand) - centre);
            widths[strand] = Math.Clamp((edges[strand].Count > 0 ? Median(edges[strand]) : typical) * CardWidth, MinimumWidth,
                Math.Max(MinimumWidth, typical * MaximumWidth));
        }

        int points = Math.Min(PointsPerStrand, MaximumPoints);
        var strands = Strands(typical, points);
        bool sparse = MedianLength() < StubbleLength || GrowthArea(typical) < SmallGrowth;
        // The cover of the layer's guides shared among all the strands drawn.
        float share = MathF.Sqrt(StrandCount / (float)strands.Count) * (sparse ? SparseOverlap : Overlap);

        int perGeometry = Math.Max(1, 65536 / (points * 2));
        var result = new List<(DrawableGeometry, uint[])>();
        Span<byte> strandWeights = stackalloc byte[4];
        Span<byte> strandSlots = stackalloc byte[4];
        var line = new Vector3[points];
        for (int first = 0; first < strands.Count; first += perGeometry)
        {
            int count = Math.Min(perGeometry, strands.Count - first);
            int vertices = count * points * 2;
            var positions = new Vector3[vertices];
            var vertexNormals = new Vector3[vertices];
            var texCoords = new Vector2[vertices];
            var weights = new byte[vertices * 4];
            var slots = new byte[vertices * 4];
            var palette = new List<ushort>();
            var indices = new ushort[count * (points - 1) * 6];
            int at = 0, index = 0;
            for (int s = first; s < first + count; s++)
            {
                var strand = strands[s];
                Resample(strand, line);
                var up = Direction(ups[strand.A] * strand.WeightA + ups[strand.B] * strand.WeightB + ups[strand.C] * strand.WeightC);
                float guideWidth = widths[strand.A] * strand.WeightA + widths[strand.B] * strand.WeightB + widths[strand.C] * strand.WeightC;
                float width = strands.Count == StrandCount ? guideWidth : Math.Max(MinimumWidth, guideWidth * share);
                if (!StrandSkin(strand.Main, palette, strandWeights, strandSlots))
                {
                    // Bound to nothing usable: the strand follows the first bone.
                    if (palette.Count == 0)
                        palette.Add(0);
                    strandWeights.Clear();
                    strandSlots.Clear();
                    strandWeights[0] = 255;
                    strandSlots[0] = (byte)Math.Max(palette.IndexOf(0), 0);
                }
                var (left, right) = Band(s);
                // Long hair hangs away from the scalp as a volume: its cards turn about the strand towards their tips,
                // each its own way, so the hair shows its cards from every side and not their edges.
                float length = 0;
                for (int k = 1; k < points; k++)
                    length += Vector3.Distance(line[k - 1], line[k]);
                float hanging = Math.Clamp((length - TwistFrom) / TwistOver, 0, 1);
                float twist = (Gta6HairColours.Hash((uint)s * 0x9E3779B9u + 3) / (float)uint.MaxValue - 0.5f) * MathF.PI * hanging;
                // Their cards stand for locks, which spread rather than narrow.
                float tipWidth = TipWidth + (1 - TipWidth) * hanging, lockWidth = width * (1 + (LockWidth - 1) * hanging);
                var side = Vector3.Zero;
                int start = at;
                for (int k = 0; k < points; k++)
                {
                    var tangent = Direction(line[Math.Min(k + 1, points - 1)] - line[Math.Max(k - 1, 0)]);
                    var across = Vector3.Cross(tangent, up);
                    if (across.LengthSquared() > 1e-12f)
                        side = Vector3.Normalize(across);
                    else if (side == Vector3.Zero)
                        side = Direction(Vector3.Cross(tangent, Vector3.UnitX));
                    float along = k / (float)(points - 1);
                    if (twist != 0)
                        side = Direction(Vector3.Transform(side, Quaternion.CreateFromAxisAngle(tangent, twist * along)));
                    var normal = Direction(Vector3.Cross(side, tangent));
                    if (Vector3.Dot(normal, up) < 0)
                        normal = -normal;
                    float half = lockWidth * (1 - (1 - tipWidth) * along) / 2;
                    // Lit as the scalp they lie on near the root, so the cards read as one head of hair, and as
                    // themselves towards the tips of long hair.
                    var lit = Direction(Vector3.Lerp(up, normal, along * along));
                    for (int edge = 0; edge < 2; edge++, at++)
                    {
                        positions[at] = line[k] + side * (edge == 0 ? -half : half);
                        vertexNormals[at] = lit;
                        texCoords[at] = new Vector2(edge == 0 ? left : right, along);
                        strandWeights.CopyTo(weights.AsSpan(at * 4));
                        strandSlots.CopyTo(slots.AsSpan(at * 4));
                    }
                }
                for (int k = 0; k + 1 < points; k++)
                {
                    int v = start + k * 2;
                    foreach (int corner in (ReadOnlySpan<int>)[v, v + 2, v + 1, v + 1, v + 2, v + 3])
                        indices[index++] = (ushort)corner;
                }
            }
            result.Add(Packed(shaderIndex, positions, weights, slots, palette, vertexNormals, texCoords, indices));
        }
        if (!sparse && Scalp(shaderIndex, ups, typical) is { } scalp)
            result.Add(scalp);
        return result;
    }

    // The area of the growth mesh's triangles that grow hair.
    float GrowthArea(float typical)
    {
        float area = 0;
        for (int t = 0; t + 2 < GrowthTriangles.Length; t += 3)
        {
            Vector3 a = Root(GrowthTriangles[t]), b = Root(GrowthTriangles[t + 1]), c = Root(GrowthTriangles[t + 2]);
            if (MathF.Max(Vector3.Distance(a, b), MathF.Max(Vector3.Distance(b, c), Vector3.Distance(c, a))) <= typical * LongEdge)
                area += Vector3.Cross(b - a, c - a).Length() / 2;
        }
        return area;
    }

    // The median length of the guide strands.
    float MedianLength()
    {
        var lengths = new List<float>(StrandCount);
        for (int strand = 0; strand < StrandCount; strand++)
        {
            var points = Strand(strand);
            float length = 0;
            for (int k = 1; k < points.Length; k++)
                length += Vector3.Distance(points[k - 1], points[k]);
            lengths.Add(length);
        }
        return Median(lengths);
    }

    /// <summary>
    /// The strands to draw: the guides, then strands grown at scattered points of the growth triangles (each the guides'
    /// points mixed by its barycentric weights), as many per triangle as the game grows scaled to the vertex budget.
    /// </summary>
    List<RenderStrand> Strands(float typical, int points)
    {
        var result = new List<RenderStrand>(StrandCount);
        for (int strand = 0; strand < StrandCount; strand++)
            result.Add(new RenderStrand(strand, strand, strand, 1, 0, 0));
        int budget = Math.Max(0, VertexBudget / (points * 2) - StrandCount);
        int wanted = 0;
        var grown = new int[GrowthTriangles.Length / 3];
        for (int t = 0; t < grown.Length && t < TriangleDensity.Length; t++)
        {
            int a = GrowthTriangles[t * 3], b = GrowthTriangles[t * 3 + 1], c = GrowthTriangles[t * 3 + 2];
            float longest = MathF.Max(Vector3.Distance(Root(a), Root(b)), MathF.Max(Vector3.Distance(Root(b), Root(c)), Vector3.Distance(Root(c), Root(a))));
            if (a != b && b != c && c != a && longest <= typical * LongEdge)
                wanted += grown[t] = TriangleDensity[t];
        }
        if (wanted == 0 || budget == 0)
            return result;
        float scale = Math.Min(1, budget / (float)wanted);
        float carried = 0;
        for (int t = 0; t < grown.Length; t++)
        {
            carried += grown[t] * scale;
            int count = (int)carried;
            carried -= count;
            for (int i = 0; i < count; i++)
            {
                // A point spread evenly over the triangle.
                uint seed = Gta6HairColours.Hash((uint)(t * 977 + i * 131 + 7));
                float r1 = (seed & 0xFFFF) / 65535f, r2 = (seed >> 16) / 65535f, root = MathF.Sqrt(r1);
                result.Add(new RenderStrand(GrowthTriangles[t * 3], GrowthTriangles[t * 3 + 1], GrowthTriangles[t * 3 + 2],
                    1 - root, root * (1 - r2), root * r2));
            }
        }
        return result;
    }

    // A strand's points, resampled to as many as the line has.
    void Resample(RenderStrand strand, Vector3[] line)
    {
        for (int k = 0; k < line.Length; k++)
        {
            float position = line.Length == 1 ? 0 : k * (PointsPerStrand - 1) / (float)(line.Length - 1);
            int low = Math.Min((int)position, PointsPerStrand - 1), high = Math.Min(low + 1, PointsPerStrand - 1);
            float t = position - low;
            Vector3 Point(int guide) => Vector3.Lerp(Points[guide * PointsPerStrand + low], Points[guide * PointsPerStrand + high], t);
            line[k] = Point(strand.A) * strand.WeightA + (strand.WeightB != 0 ? Point(strand.B) * strand.WeightB : Vector3.Zero) +
                (strand.WeightC != 0 ? Point(strand.C) * strand.WeightC : Vector3.Zero);
        }
    }

    // The span of the strand texture a strand's card covers: part of its colour slot's band.
    static (float Left, float Right) Band(int strand)
    {
        uint seed = Gta6HairColours.Hash((uint)strand * 2654435761u + 1);
        float pick = (seed & 0xFFFF) / 65536f;
        int slot = 0;
        float total = SlotShares[0];
        while (slot < SlotShares.Length - 1 && pick >= total)
            total += SlotShares[++slot];
        float band = 1f / Gta6HairColours.Slots, span = band * BandSpan, room = band - span - 2 * band * BandMargin;
        float left = slot * band + band * BandMargin + room * ((seed >> 16) / 65535f);
        return (left, left + span);
    }

    // The growth mesh, lifted off the scalp along the roots' normals and wound to face out.
    (DrawableGeometry, uint[])? Scalp(int shaderIndex, Vector3[] ups, float typical)
    {
        var triangles = new List<ushort>();
        for (int t = 0; t + 2 < GrowthTriangles.Length; t += 3)
        {
            int a = GrowthTriangles[t], b = GrowthTriangles[t + 1], c = GrowthTriangles[t + 2];
            float longest = MathF.Max(Vector3.Distance(Root(a), Root(b)), MathF.Max(Vector3.Distance(Root(b), Root(c)), Vector3.Distance(Root(c), Root(a))));
            if (longest <= typical * LongEdge && a != b && b != c && c != a)
                triangles.AddRange([(ushort)a, (ushort)c, (ushort)b]);
        }
        if (triangles.Count == 0)
            return null;
        var positions = new Vector3[StrandCount];
        var texCoords = new Vector2[StrandCount];
        var weights = new byte[StrandCount * 4];
        var slots = new byte[StrandCount * 4];
        var palette = new List<ushort>();
        Span<byte> strandWeights = stackalloc byte[4];
        Span<byte> strandSlots = stackalloc byte[4];
        float rootU = 0.5f / Gta6HairColours.Slots;
        for (int strand = 0; strand < StrandCount; strand++)
        {
            var points = Strand(strand);
            float length = 0;
            for (int k = 1; k < points.Length; k++)
                length += Vector3.Distance(points[k - 1], points[k]);
            positions[strand] = points[0] + ups[strand] * MathF.Min(length * ScalpLift, ScalpGap);
            texCoords[strand] = new Vector2(rootU, 0);
            if (!StrandSkin(strand, palette, strandWeights, strandSlots))
            {
                if (palette.Count == 0)
                    palette.Add(0);
                strandWeights.Clear();
                strandSlots.Clear();
                strandWeights[0] = 255;
            }
            strandWeights.CopyTo(weights.AsSpan(strand * 4));
            strandSlots.CopyTo(slots.AsSpan(strand * 4));
        }
        return Packed(shaderIndex, positions, weights, slots, palette, ups, texCoords, [.. triangles]);
    }

    (DrawableGeometry, uint[]) Packed(int shaderIndex, Vector3[] positions, byte[] weights, byte[] slots, List<ushort> palette,
        Vector3[] normals, Vector2[] texCoords, ushort[] indices)
    {
        var ids = palette.Select(bone => bone < BoneIds.Count ? BoneIds[bone] : 0u).ToArray();
        return (Gta6DrawableGeometry.Pack(shaderIndex, positions, (weights, slots, [.. palette.Select((_, slot) => (ushort)slot)]),
            normals, texCoords, indices), ids);
    }

    Vector3 Root(int strand) => Points[strand * PointsPerStrand];

    // A strand's four heaviest bones, as palette slots (the palette lists bone-list indices) and weights summing to 255.
    bool StrandSkin(int strand, List<ushort> palette, Span<byte> weights, Span<byte> slots)
    {
        Span<int> order = stackalloc int[8];
        for (int k = 0; k < 8; k++)
            order[k] = k;
        int at = strand * 8, boneCount = Math.Max(BoneIds.Count, 1);
        var strandBones = StrandBones.AsSpan(at, 8);
        int Weight(int k) => StrandBones[at + k] < boneCount ? StrandWeights[at + k] : 0;
        for (int a = 1; a < 8; a++)
            for (int b = a; b > 0 && Weight(order[b]) > Weight(order[b - 1]); b--)
                (order[b], order[b - 1]) = (order[b - 1], order[b]);
        int total = 0;
        for (int k = 0; k < 4; k++)
            total += Weight(order[k]);
        if (total == 0)
            return false;
        int remaining = 255;
        weights.Clear();
        slots.Clear();
        for (int k = 0; k < 4 && Weight(order[k]) > 0; k++)
        {
            ushort bone = strandBones[order[k]];
            int slot = palette.IndexOf(bone);
            if (slot < 0)
            {
                if (palette.Count == 256)
                    return false;
                slot = palette.Count;
                palette.Add(bone);
            }
            int share = k == 3 ? remaining : Math.Min(remaining, (int)MathF.Round(Weight(order[k]) * 255f / total));
            weights[k] = (byte)share;
            slots[k] = (byte)slot;
            remaining -= share;
        }
        weights[0] += (byte)remaining;
        return true;
    }

    static float Median(List<float> values)
    {
        if (values.Count == 0)
            return 0;
        values.Sort();
        return values[values.Count / 2];
    }

    static Vector3 Direction(Vector3 value) => value.LengthSquared() > 1e-20f ? Vector3.Normalize(value) : Vector3.UnitZ;
}
