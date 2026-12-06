using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Hides the skin under a ped's clothes. The bare body parts (the hands kit's arms and torso, the feet kit's legs, drawables
/// named <c>…_nude_cull</c>) are whole, so on their own their skin shows through the cloth wherever the garment lies close.
/// A garment's kit state names <b>body masks</b>, <c>suntanmask</c> (its tan lines) and <c>haircullmask</c> (where it hides
/// body hair): small soft-edged textures laid out in the body parts' third texture coordinates, whose green channel is 0
/// where the garment covers the upper body (hands kit) and blue where it covers the legs (feet kit). How the game keeps skin
/// from showing through is not known; here a body part loses the triangles whose corners a worn garment's mask marks covered
/// and that lie under a garment in the bind pose, seen head-on and at 45 degrees (the masks' soft edges reach past some
/// hems). Shoes, whose kits for women give no masks, hide the skin they enclose.
/// </summary>
public sealed class Gta6BodyMasks
{
    /// <summary>The kit categories of the body parts masks hide: the arms and torso (hands kit) and the legs (feet kit).</summary>
    public const uint HandsCategory = 0x3817131D, FeetCategory = 0x44925BFD;
    /// <summary>The kit category of shoes, which hide the skin they enclose.</summary>
    public static readonly uint ShoesCategory = GtaHash.Joaat("shoes");

    // Mask values below this mark covered skin (the masks are soft-edged: 0 under the garment, 255 clear of it).
    const int Threshold = 128;
    // How far a garment may lie from skin it covers, along the skin's normal, in metres; skin a shoe encloses lies closer.
    const float CoverReach = 0.25f, EncloseReach = 0.03f;
    // How far skin may stick out through a garment and still count as under it.
    const float PokeReach = 0.02f;

    readonly List<(byte[] Bgra, int Width, int Height)> masks = [];
    readonly TriangleGrid garments = new(), enclosures = new();

    /// <summary>The number of masks read.</summary>
    public int MaskCount => masks.Count;

    /// <summary>
    /// The body masks of the given textures, read from the install's texture database. Masks the database lacks or that
    /// can't be decoded are reported in <paramref name="issues"/> and left out.
    /// </summary>
    public static Gta6BodyMasks Load(Gta6TextureDatabase database, IEnumerable<ulong> textures, List<string>? issues = null)
    {
        var result = new Gta6BodyMasks();
        foreach (ulong hash in textures.Where(hash => hash != 0).Distinct())
        {
            string name = $"0x{hash:X16}";
            try
            {
                if (database.TryRead(hash, name) is not { } texture)
                {
                    issues?.Add($"The body mask {name} was not found.");
                    continue;
                }
                result.masks.Add((BcDecoder.DecodeToBgra(texture), texture.Width, texture.Height));
            }
            catch (Exception error) when (error is InvalidDataException or NotSupportedException)
            {
                issues?.Add($"The body mask {name} could not be read: {error.Message}");
            }
        }
        return result;
    }

    /// <summary>
    /// Adds a worn garment, in the bind pose (its most detailed level): skin is hidden only under garments. A garment that
    /// <paramref name="encloses"/> the body (shoes) also hides the skin right under it, mask or not.
    /// </summary>
    public void AddGarment(Gta6Drawable garment, bool encloses)
    {
        foreach (var geometry in garment.Model.Lods[0])
        {
            var positions = geometry.Positions();
            var indices = geometry.Indices;
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                garments.Add(positions[indices[i]], positions[indices[i + 1]], positions[indices[i + 2]]);
                if (encloses)
                    enclosures.Add(positions[indices[i]], positions[indices[i + 1]], positions[indices[i + 2]]);
            }
        }
    }

    /// <summary>The BGRA channel a body part's masks are read from: green for the hands kit, blue for the feet kit; -1 for other parts.</summary>
    public static int Channel(uint category) => category switch
    {
        HandsCategory => 1,
        FeetCategory => 0,
        _ => -1,
    };

    /// <summary>Whether a mask marks the skin of a body part (read from <paramref name="channel"/>) at texture coordinates <paramref name="uv"/> covered.</summary>
    public bool Covers(int channel, Vector2 uv)
    {
        foreach (var (bgra, width, height) in masks)
        {
            int x = Math.Clamp((int)(uv.X * width), 0, width - 1), y = Math.Clamp((int)(uv.Y * height), 0, height - 1);
            if (bgra[(y * width + x) * 4 + channel] < Threshold)
                return true;
        }
        return false;
    }

    /// <summary>
    /// A body part geometry's triangles without those the garments hide: those whose three corners are each marked covered
    /// by a mask (read through the geometry's mask texture coordinates, <see cref="Gta6Drawable.MaskTexCoords"/>, from
    /// <paramref name="channel"/>, see <see cref="Channel"/>) and lie under a garment, or are enclosed by a shoe.
    /// </summary>
    public ushort[] Cull(DrawableGeometry geometry, Vector2[]? texCoords, int channel)
    {
        if (channel < 0 || (masks.Count == 0 || texCoords?.Length != geometry.VertexCount) && enclosures.IsEmpty)
            return geometry.Indices;
        var positions = geometry.Positions();
        if (geometry.Normals() is not { } normals)
            return geometry.Indices;
        bool masked = masks.Count > 0 && texCoords?.Length == geometry.VertexCount;
        var hidden = new bool[geometry.VertexCount];
        for (int vertex = 0; vertex < hidden.Length; vertex++)
        {
            if (normals[vertex].LengthSquared() < 1e-12f)
                continue;
            var normal = Vector3.Normalize(normals[vertex]);
            hidden[vertex] = masked && Covers(channel, texCoords![vertex]) && Under(garments, positions[vertex], normal, CoverReach) ||
                Under(enclosures, positions[vertex], normal, EncloseReach);
        }
        // A triangle goes when all its corners are hidden, so the skin left ends at the garment's edge.
        var indices = geometry.Indices;
        var kept = new List<ushort>(indices.Length);
        for (int i = 0; i + 2 < indices.Length; i += 3)
            if (!(hidden[indices[i]] && hidden[indices[i + 1]] && hidden[indices[i + 2]]))
                kept.AddRange([indices[i], indices[i + 1], indices[i + 2]]);
        return [.. kept];
    }

    // Whether skin lies under garments, or already pokes through one (a garment lies just beneath it).
    static bool Under(TriangleGrid grid, Vector3 point, Vector3 normal, float reach) =>
        Shielded(grid, point, normal, reach, reach * 1.5f) || grid.Hits(point, -normal, PokeReach);

    // Whether garments meet the ray along the skin's normal, and the rays tilted 45 degrees each way, so skin seen at an
    // angle through a hem, collar or sleeve stays.
    static bool Shielded(TriangleGrid grid, Vector3 point, Vector3 normal, float reach, float tiltedReach)
    {
        if (grid.IsEmpty || !grid.Hits(point, normal, reach))
            return false;
        var across = Vector3.Normalize(Vector3.Cross(normal, MathF.Abs(normal.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX));
        var along = Vector3.Cross(normal, across);
        foreach (var tilt in (ReadOnlySpan<Vector3>)[across, -across, along, -along])
            if (!grid.Hits(point, Vector3.Normalize(normal + tilt), tiltedReach))
                return false;
        return true;
    }

    /// <summary>Triangles in a uniform grid, for finding the first along a short ray.</summary>
    sealed class TriangleGrid
    {
        const float Cell = 0.04f;
        readonly List<(Vector3 A, Vector3 B, Vector3 C)> triangles = [];
        readonly Dictionary<(int, int, int), List<int>> cells = [];

        public bool IsEmpty => triangles.Count == 0;

        static (int X, int Y, int Z) Key(Vector3 point) =>
            ((int)MathF.Floor(point.X / Cell), (int)MathF.Floor(point.Y / Cell), (int)MathF.Floor(point.Z / Cell));

        public void Add(Vector3 a, Vector3 b, Vector3 c)
        {
            int index = triangles.Count;
            triangles.Add((a, b, c));
            var low = Key(Vector3.Min(a, Vector3.Min(b, c)));
            var high = Key(Vector3.Max(a, Vector3.Max(b, c)));
            for (int x = low.X; x <= high.X; x++)
                for (int y = low.Y; y <= high.Y; y++)
                    for (int z = low.Z; z <= high.Z; z++)
                    {
                        if (!cells.TryGetValue((x, y, z), out var list))
                            cells[(x, y, z)] = list = [];
                        list.Add(index);
                    }
        }

        /// <summary>Whether the ray from <paramref name="origin"/> along the unit <paramref name="direction"/> meets a triangle within <paramref name="reach"/>.</summary>
        public bool Hits(Vector3 origin, Vector3 direction, float reach)
        {
            if (triangles.Count == 0)
                return false;
            // Walk the ray a cell at a time, testing the triangles of the cells around each step.
            const float stride = Cell * 0.25f;
            int steps = (int)MathF.Ceiling(reach / stride);
            var tested = new HashSet<int>();
            var visited = new HashSet<(int, int, int)>();
            for (int step = 0; step <= steps; step++)
            {
                var key = Key(origin + direction * MathF.Min(reach, step * stride));
                if (!visited.Add(key) || !cells.TryGetValue(key, out var list))
                    continue;
                foreach (int index in list)
                    if (tested.Add(index) && Distance(origin, direction, triangles[index]) is float distance && distance >= 0 && distance <= reach)
                        return true;
            }
            return false;
        }

        // Möller–Trumbore: the distance along the ray to the triangle, or null when it misses.
        static float? Distance(Vector3 origin, Vector3 direction, (Vector3 A, Vector3 B, Vector3 C) triangle)
        {
            var edge1 = triangle.B - triangle.A;
            var edge2 = triangle.C - triangle.A;
            var p = Vector3.Cross(direction, edge2);
            float determinant = Vector3.Dot(edge1, p);
            if (MathF.Abs(determinant) < 1e-12f)
                return null;
            float inverse = 1 / determinant;
            var s = origin - triangle.A;
            float u = Vector3.Dot(s, p) * inverse;
            if (u < 0 || u > 1)
                return null;
            var q = Vector3.Cross(s, edge1);
            float v = Vector3.Dot(direction, q) * inverse;
            if (v < 0 || u + v > 1)
                return null;
            return Vector3.Dot(edge2, q) * inverse;
        }
    }
}
