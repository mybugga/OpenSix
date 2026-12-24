using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// Builds a GTA VI object's collision from a GTA V one: a composite bound (type 6) of boxes (type 3), cylinders (type 9), capsules
/// (type 1) and spheres (type 0), as the game's own small props have it, and of BVH bounds (type 5) for everything else. An object that
/// moves needs parts with a volume to rest on, as triangles have none: its triangles become convex hulls (type 4), one for each
/// connected piece, as in the game's own moving props. A BVH bound's polygons are GTA V's:
/// 16 bytes, triangles, spheres, capsules, boxes and cylinders, the type at +3 and the vertices as indices, so every GTA V
/// bound goes over exactly. Layout notes are in <see cref="Gta6VehicleCollision"/>; a BVH bound also has its tree at +130 (as
/// the composite's at +A0, a leaf naming its first polygon and up to four of them, which lie in the tree's order).
/// </summary>
static class Gta6ObjectCollision
{
    const byte SphereType = 0, CapsuleType = 1, BoxType = 3, HullType = 4, BvhType = 5, CompositeType = 6, CylinderType = 9;
    const float Margin = 0.005f, VertexMargin = 0.0025f;
    const int LeafPolygons = 4, MostVertices = 32000, MostPolygons = 32000;
    // Up to so many children the game's composites have no tree; a fixed object with more solid parts than MostSolids has them in a BVH bound.
    const int TreelessChildren = 5, MostSolids = 64;
    const float LeastHalf = 0.001f, MostSolidMargin = 0.04f, LeastHullMargin = MostSolidMargin / 256;
    // A mesh's points this near are one. A piece smaller than this part of the largest gets a hull only if it sticks out of the others
    // this far (a wheel, a foot). A hull's box is this much larger than it.
    const float Weld = 0.001f, LeastHull = 0.01f, LeastJut = 0.01f, HullPadding = 0.001f;
    const int MostHulls = 32;
    const int CompositeSize = 0xB0, SolidSize = 0x80, HullSize = 0x150, BvhSize = 0x150, OctantsSize = 0x60, UsesSize = 0x30, TreeSize = 0x70, NodeSize = 16, PolygonSize = 16;
    const float Units = 32767;
    // What the bound is (weapons, vehicles, peds, cover...) and what it stops: the stock props' solid pieces have these.
    const uint SolidType = 0x3E, SolidStops = 0x07F3_3E40, SolidExtra = 0x20;
    // A composite's +9C by its children: only BVH bounds, or others too.
    const uint TrianglesOnly = 5, WithSolids = 7;
    // A bound's +11: with vertices (a BVH bound), and with their shrunk copy and octants too (a hull).
    const byte BvhKind = 0x41, HullKind = 0x43;

    // (The numbers are those of a BVH bound's polygons, which have no hulls.)
    enum Shape : byte { Triangle = 0, Sphere = 1, Capsule = 2, Box = 3, Cylinder = 4, Hull = 5 }

    /// <summary>A polygon by its corners (a triangle's 3, a box's 4, a capsule's or cylinder's 2 ends, a sphere's centre, all of a hull's).</summary>
    sealed record Solid(Shape Shape, Vector3[] Points, float Radius, ushort Material, Gta6ConvexHull? Hull = null)
    {
        public Vector3 Low { get; } = Corners(Shape, Points).Aggregate(Vector3.Min) - Reach(Shape, Points, Radius);
        public Vector3 High { get; } = Corners(Shape, Points).Aggregate(Vector3.Max) + Reach(Shape, Points, Radius);

        // How far the shape goes beyond its points: a cylinder's flat ends only across its axis.
        static Vector3 Reach(Shape shape, Vector3[] points, float radius)
        {
            if (shape != Shape.Cylinder || points[0] == points[1])
                return new Vector3(radius);
            var along = Vector3.Normalize(points[1] - points[0]);
            return radius * Vector3.SquareRoot(Vector3.Max(Vector3.Zero, Vector3.One - along * along));
        }

        // A box names four of its corners, no two on one edge; the other four mirror them through its centre.
        static IEnumerable<Vector3> Corners(Shape shape, Vector3[] points) => shape == Shape.Box
            ? points.Concat(points.Select(point => (points[0] + points[1] + points[2] + points[3]) / 2 - point)) : points;
    }

    /// <summary>A composite's child: a hull or BVH bound where it is, any other about its own middle.</summary>
    sealed record Child(Gta6ResourceBuilder.Block Bound, Matrix4x4 Place, float Margin, float Volume, Vector3 Centre, Vector3 Inertia);

    /// <summary>
    /// The composite bound of <paramref name="source"/> placed by <paramref name="place"/>, added to <paramref name="builder"/>; null
    /// when it has no solid parts. With <paramref name="moves"/> it is one a moving object can rest on.
    /// </summary>
    public static Gta6ResourceBuilder.Block? Build(Gta6ResourceBuilder builder, CollisionBound source, Matrix4x4 place, bool moves = false)
    {
        var solids = new List<Solid>();
        Collect(source, place, solids, moves);
        return Build(builder, solids, moves);
    }

    /// <summary>A bound of the model's own triangles, for a model that comes without one.</summary>
    public static Gta6ResourceBuilder.Block? Build(Gta6ResourceBuilder builder, IEnumerable<(Vector3[] Positions, ushort[] Indices)> meshes, bool moves = false)
    {
        var triangles = meshes.SelectMany(mesh => mesh.Indices.Chunk(3).Where(t => t.Length == 3)
            .Select(t => new Solid(Shape.Triangle, [mesh.Positions[t[0]], mesh.Positions[t[1]], mesh.Positions[t[2]]], 0, Material(null)))).ToList();
        return Build(builder, moves ? Hulls(triangles) : triangles, moves);
    }

    static Gta6ResourceBuilder.Block? Build(Gta6ResourceBuilder builder, List<Solid> solids, bool moves)
    {
        solids.RemoveAll(solid => solid.Shape == Shape.Triangle &&
            Vector3.Cross(solid.Points[1] - solid.Points[0], solid.Points[2] - solid.Points[0]).LengthSquared() < 1e-14f);
        if (solids.Count == 0)
            return null;
        bool Apart(Solid solid) => solid.Hull != null || Frame(solid) != null;
        bool apart = moves || solids.Count(Apart) <= MostSolids;
        var parts = solids.Where(solid => apart && Apart(solid)).ToList();
        var others = solids.Where(solid => !apart || !Apart(solid)).ToList();
        var pieces = new List<List<Solid>>();
        if (others.Count > 0)
            Split(others, pieces);
        // A BVH bound is in the composite's tree by its box.
        var bvhs = pieces.ToDictionary(piece => new Solid(Shape.Capsule,
            [piece.Select(solid => solid.Low).Aggregate(Vector3.Min), piece.Select(solid => solid.High).Aggregate(Vector3.Max)], 0, 0));
        parts.AddRange(bvhs.Keys);
        var nodes = new List<Node?>();
        var root = Grow(parts, 0, parts.Count, nodes, 1);

        var composite = builder.System(CompositeSize);
        var children = parts.Select(part => bvhs.TryGetValue(part, out var piece)
            ? new Child(BuildBvh(builder, piece), Matrix4x4.Identity, Margin, 0, Vector3.Zero, Vector3.Zero)
            : part.Hull != null ? BuildHull(builder, part, part.Hull) : BuildSolid(builder, part)).ToList();
        WriteHeader(composite, CompositeType, root.Low, root.High, children.Min(child => child.Margin));
        WriteMass(composite, children);
        if (children.Count > TreelessChildren)
            composite.Link(0xA0, Tree(builder, root, nodes));
        composite.Link(0x70, builder.Pointers([.. children.Select(child => child.Bound)]));
        var matrices = builder.System(children.Count * 64);
        var flags = builder.System(children.Count * 16);
        for (int i = 0; i < children.Count; i++)
        {
            for (int axis = 0; axis < 3; axis++)
                matrices.Vector(i * 64 + axis * 16, Axis(children[i].Place, axis));
            matrices.Vector(i * 64 + 0x30, children[i].Place.Translation);
            flags.U32(i * 16, SolidType);
            flags.U32(i * 16 + 8, SolidStops);
            flags.U32(i * 16 + 12, SolidExtra);
        }
        composite.Link(0x78, matrices);
        composite.Link(0x80, matrices);
        composite.Link(0x88, flags);
        composite.U16(0x98, children.Count);
        composite.U16(0x9A, children.Count);
        composite.U32(0x9C, bvhs.Count == children.Count ? TrianglesOnly : WithSolids);
        return composite;
    }

    static Vector3 Axis(Matrix4x4 place, int axis) => axis switch
    {
        0 => new Vector3(place.M11, place.M12, place.M13),
        1 => new Vector3(place.M21, place.M22, place.M23),
        _ => new Vector3(place.M31, place.M32, place.M33),
    };

    // Where a solid lies and its half sizes, a cylinder or capsule along its Y; null for triangles, hulls and flat ones.
    static (Matrix4x4 Place, Vector3 Half)? Frame(Solid solid)
    {
        var p = solid.Points;
        Vector3 middle, half, x, y;
        if (solid.Shape == Shape.Box)
        {
            middle = (p[0] + p[1] + p[2] + p[3]) / 4;
            (x, y) = ((p[1] + p[2] - p[0] - p[3]) / 4, (p[1] + p[3] - p[0] - p[2]) / 4);
            half = new Vector3(x.Length(), y.Length(), ((p[2] + p[3] - p[0] - p[1]) / 4).Length());
        }
        else if (solid.Shape is Shape.Cylinder or Shape.Capsule)
        {
            middle = (p[0] + p[1]) / 2;
            y = (p[1] - p[0]) / 2;
            x = Vector3.Cross(y, MathF.Abs(y.Z) < 0.9f * y.Length() ? Vector3.UnitZ : Vector3.UnitX);
            half = new Vector3(solid.Radius, y.Length(), solid.Radius);
        }
        else if (solid.Shape == Shape.Sphere)
            (middle, x, y, half) = (p[0], Vector3.UnitX, Vector3.UnitY, new Vector3(solid.Radius));
        else
            return null;
        if (Least(half) < LeastHalf)
            return null;
        if (solid.Shape == Shape.Capsule)
            half.Y += solid.Radius;
        (x, y) = (Vector3.Normalize(x), Vector3.Normalize(y));
        var z = Vector3.Cross(x, y);
        return (new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, middle.X, middle.Y, middle.Z, 1), half);
    }

    static float Least(Vector3 value) => MathF.Min(value.X, MathF.Min(value.Y, value.Z));

    static Child BuildSolid(Gta6ResourceBuilder builder, Solid solid)
    {
        var (place, half) = Frame(solid)!.Value;
        var (type, reach) = solid.Shape switch
        {
            Shape.Box => (BoxType, half.Length()),
            Shape.Cylinder => (CylinderType, MathF.Sqrt(half.X * half.X + half.Y * half.Y)),
            Shape.Capsule => (CapsuleType, half.Y),
            _ => (SphereType, half.X),
        };
        // The round ones are all margin.
        float margin = solid.Shape is Shape.Capsule or Shape.Sphere ? half.X : MathF.Min(MostSolidMargin, Least(half) / 4);
        var (volume, inertia) = Mass(solid.Shape, half);
        var bound = builder.System(SolidSize);
        WriteHeader(bound, type, -half, half, margin);
        bound.F32(0x14, reach);
        bound.U32(0x4C, solid.Material);
        bound.Vector(0x60, inertia, volume);
        return new Child(bound, place, margin, volume, place.Translation, inertia);
    }

    // A solid's volume and its inertia per unit mass.
    static (float Volume, Vector3 Inertia) Mass(Shape shape, Vector3 half)
    {
        var squares = half * half;
        if (shape == Shape.Box)
            return (8 * half.X * half.Y * half.Z, new Vector3(squares.Y + squares.Z, squares.X + squares.Z, squares.X + squares.Y) / 3);
        // The others are a cylinder, between the halves of a ball for a capsule; a sphere has only those.
        float radius = half.X, length = shape == Shape.Cylinder ? half.Y : half.Y - radius;
        float middle = 2 * MathF.PI * squares.X * length, ends = shape == Shape.Cylinder ? 0 : 4 * MathF.PI / 3 * squares.X * radius;
        float across = middle * (squares.X / 4 + length * length / 3) + ends * (0.4f * squares.X + length * length + 0.75f * length * radius);
        float along = middle * squares.X / 2 + ends * 0.4f * squares.X;
        return (middle + ends, new Vector3(across, along, across) / (middle + ends));
    }

    /// <summary>
    /// A hull: a BVH bound's fields but for its tree, its polygons all triangles, each naming its neighbours, and closed (+D9). Beside
    /// its corners (+B0) are those of its sides moved in by its margin (+78), the last polygon at every corner (+108), and for each
    /// eighth of the directions (+C0) the corners that can lie furthest along one. The game's own have a margin of 4 cm, halved until
    /// it fits.
    /// </summary>
    static Child BuildHull(Gta6ResourceBuilder builder, Solid solid, Gta6ConvexHull hull)
    {
        var corners = hull.Corners;
        var (low, high) = (solid.Low - new Vector3(HullPadding), solid.High + new Vector3(HullPadding));
        float margin = MostSolidMargin;
        while (margin > LeastHullMargin && (margin > Least(high - low) / 8 || hull.Shrink(margin) == null))
            margin /= 2;
        var bound = builder.System(HullSize);
        WriteHeader(bound, HullType, low, high, margin);
        bound.U8(0x11, HullKind);
        bound.F32(0x14, Vector3.Distance(high, low) / 2);
        bound.Vector(0x50, hull.Centre);
        bound.Vector(0x60, hull.Inertia, hull.Volume);
        var (origin, quantum) = ((low + high) / 2, (high - low) / 2 / Units);
        bound.Link(0x78, builder.System(Points(hull.Shrink(margin) ?? [.. corners], origin, quantum)));
        var order = corners.Select((corner, index) => (corner, index)).ToDictionary(pair => pair.corner, pair => pair.index);
        var rows = Polygons([.. hull.Triangles.Select(t => new Solid(Shape.Triangle, [corners[t.A], corners[t.B], corners[t.C]], 0, solid.Material))], order);
        WriteMesh(bound, builder, [.. corners], rows, origin, quantum, margin / 2, [solid.Material], new byte[hull.Triangles.Count]);
        bound.U8(0xD9, 1);

        var lists = Enumerable.Range(0, 8).Select(octant => Gta6VehicleCollision.Supports([.. corners], octant).Order().ToList()).ToList();
        var octants = builder.System(OctantsSize);
        for (int octant = 0; octant < lists.Count; octant++)
        {
            var list = builder.System(lists[octant].Count * 4);
            for (int i = 0; i < lists[octant].Count; i++)
                list.U32(i * 4, (uint)lists[octant][i]);
            octants.U32(octant * 4, (uint)lists[octant].Count);
            octants.Link(0x20 + octant * 8, list);
        }
        bound.Link(0xC0, octants);
        bound.Link(0xC8, octants, 0x20);

        var last = builder.System(corners.Count * 2);
        for (int t = 0; t < hull.Triangles.Count; t++)
            foreach (int corner in new[] { hull.Triangles[t].A, hull.Triangles[t].B, hull.Triangles[t].C })
                last.U16(corner * 2, t);
        var uses = builder.System(UsesSize);
        uses.U32(0x10, (uint)corners.Count);
        uses.U32(0x14, (uint)corners.Count);
        uses.Link(0x18, last);
        bound.Link(0x108, uses);
        return new Child(bound, Matrix4x4.Identity, margin, hull.Volume, hull.Centre, hull.Inertia);
    }

    /// <summary>
    /// <paramref name="triangles"/> as the convex hulls of their connected pieces, the larger ones and those that stick out; they stay
    /// triangles if every piece is flat.
    /// </summary>
    static List<Solid> Hulls(List<Solid> triangles)
    {
        var piece = new Dictionary<Vector3, Vector3>();
        Vector3 Spot(Vector3 point) => new(MathF.Round(point.X / Weld), MathF.Round(point.Y / Weld), MathF.Round(point.Z / Weld));
        Vector3 Root(Vector3 spot)
        {
            while (piece.TryGetValue(spot, out var next) && next != spot)
                spot = piece[spot] = piece.GetValueOrDefault(next, next);
            return spot;
        }
        foreach (var triangle in triangles)
            foreach (var point in triangle.Points)
                piece[Root(Spot(point))] = Root(Spot(triangle.Points[0]));
        var hulls = triangles.GroupBy(triangle => Root(Spot(triangle.Points[0])))
            .Select(group => (Hull: Gta6ConvexHull.Of(group.SelectMany(triangle => triangle.Points), 2 * LeastHalf),
                Material: group.GroupBy(triangle => triangle.Material).MaxBy(same => same.Count())!.Key))
            .Where(part => part.Hull != null).OrderByDescending(part => part.Hull!.Volume).ToList();
        if (hulls.Count == 0)
            return triangles;
        var taken = hulls.TakeWhile(part => part.Hull!.Volume >= LeastHull * hulls[0].Hull!.Volume).Take(MostHulls).ToList();
        var small = hulls.Skip(taken.Count).ToList();
        while (small.Count > 0 && taken.Count < MostHulls)
        {
            var whole = Gta6ConvexHull.Of(taken.SelectMany(part => part.Hull!.Corners), 2 * LeastHalf)!;
            var next = small.MaxBy(part => whole.Beyond(part.Hull!.Corners));
            if (whole.Beyond(next.Hull!.Corners) < LeastJut)
                break;
            small.Remove(next);
            taken.Add(next);
        }
        return [.. taken.Select(part => new Solid(Shape.Hull, [.. part.Hull!.Corners], 0, part.Material, part.Hull))];
    }

    // The composite's centre of gravity, volume and inertia per unit mass, by its solid parts. The game's own turn a
    // part's inertia by the absolute values of its axes, not their squares, so that a leaning part counts for more.
    static void WriteMass(Gta6ResourceBuilder.Block composite, List<Child> children)
    {
        float volume = children.Sum(child => child.Volume);
        if (volume == 0)
            return;
        var middle = children.Select(child => child.Centre * child.Volume).Aggregate(Vector3.Add) / volume;
        var inertia = Vector3.Zero;
        foreach (var child in children)
        {
            var away = child.Centre - middle;
            var own = new Vector3(away.LengthSquared()) - away * away;
            for (int axis = 0; axis < 3; axis++)
                own += Vector3.Abs(Axis(child.Place, axis)) * child.Inertia[axis];
            inertia += own * child.Volume / volume;
        }
        composite.Vector(0x50, middle);
        composite.Vector(0x60, inertia, volume);
    }

    static void WriteHeader(Gta6ResourceBuilder.Block bound, byte type, Vector3 low, Vector3 high, float margin)
    {
        var centre = (low + high) / 2;
        bound.U8(0x10, type);
        bound.U8(0x11, type == BvhType ? BvhKind : (byte)1);
        bound.F32(0x14, Vector3.Distance(high, centre));
        bound.Vector(0x20, high, margin);
        bound.Vector(0x30, low);
        bound.U32(0x3C, 1);
        bound.Vector(0x40, centre);
        bound.Vector(0x50, centre);
        bound.Vector(0x60, Vector3.One, 1);
    }

    // The bound's solid parts in the object's space, its children's among them.
    static void Collect(CollisionBound bound, Matrix4x4 transform, List<Solid> solids, bool moves)
    {
        foreach (var child in bound.Children)
            Collect(child.Bound, child.Transform * transform, solids, moves);
        Vector3 At(Vector3 point) => Vector3.Transform(point, transform);
        ushort material = Material(bound.MaterialId);
        var (low, high) = (bound.BoundsMin, bound.BoundsMax);
        switch (bound.Type)
        {
            case CollisionBoundType.Box:
                solids.Add(new Solid(Shape.Box, [At(low), At(new(high.X, high.Y, low.Z)), At(new(high.X, low.Y, high.Z)), At(new(low.X, high.Y, high.Z))], 0, material));
                break;
            case CollisionBoundType.Sphere:
                solids.Add(new Solid(Shape.Sphere, [At(bound.Center)], bound.SphereRadius, material));
                break;
            case CollisionBoundType.Capsule or CollisionBoundType.Cylinder or CollisionBoundType.Disc:
                solids.Add(Round(bound, At, material));
                break;
            case CollisionBoundType.Geometry or CollisionBoundType.Bvh:
                var polygons = bound.Polygons.Select(polygon => Polygon(polygon, bound, At)).OfType<Solid>().ToLookup(solid => moves && solid.Shape == Shape.Triangle);
                solids.AddRange(polygons[false]);
                solids.AddRange(Hulls([.. polygons[true]]));
                break;
        }
    }

    // A capsule, cylinder or disc by its two ends: they lie along the bound's odd axis out, the one unlike the two radii.
    static Solid Round(CollisionBound bound, Func<Vector3, Vector3> at, ushort material)
    {
        var half = (bound.BoundsMax - bound.BoundsMin) / 2;
        int axis = Enumerable.Range(0, 3).MinBy(k => MathF.Abs(half[(k + 1) % 3] - half[(k + 2) % 3]));
        float radius = half[(axis + 1) % 3];
        var reach = Vector3.Zero;
        reach[axis] = bound.Type == CollisionBoundType.Capsule ? MathF.Max(0.001f, half[axis] - radius) : half[axis];
        var middle = (bound.BoundsMin + bound.BoundsMax) / 2;
        return new Solid(bound.Type == CollisionBoundType.Capsule ? Shape.Capsule : Shape.Cylinder, [at(middle - reach), at(middle + reach)], radius, material);
    }

    static Solid? Polygon(CollisionPolygon polygon, CollisionBound bound, Func<Vector3, Vector3> at)
    {
        ushort material = Material(polygon.MaterialId);
        Vector3 Corner(int index) => at(bound.Vertices[index]);
        return polygon.Type switch
        {
            CollisionPolygonType.Triangle => new Solid(Shape.Triangle, [Corner(polygon.Vertex0), Corner(polygon.Vertex1), Corner(polygon.Vertex2)], 0, material),
            CollisionPolygonType.Sphere => new Solid(Shape.Sphere, [Corner(polygon.Vertex0)], polygon.Radius, material),
            CollisionPolygonType.Capsule => new Solid(Shape.Capsule, [Corner(polygon.Vertex0), Corner(polygon.Vertex1)], polygon.Radius, material),
            CollisionPolygonType.Cylinder => new Solid(Shape.Cylinder, [Corner(polygon.Vertex0), Corner(polygon.Vertex1)], polygon.Radius, material),
            CollisionPolygonType.Box => new Solid(Shape.Box,
                [Corner(polygon.Vertex0), Corner(polygon.Vertex1), Corner(polygon.Vertex2), Corner(polygon.Vertex3)], 0, material),
            _ => null,
        };
    }

    // GTA V's materials (its materials.dat's order) by what they are made of, to one the game's own props of that stuff use.
    internal static ushort Material(byte? gtav) => gtav switch
    {
        >= 55 and <= 68 => 0x7646,                  // metal
        >= 69 and <= 80 => 0x15B8,                  // wood
        >= 84 and <= 97 and not 85 => 0x7C2F,       // plastic, rubber, linoleum
        85 => 0x3139,                               // tarpaulin
        >= 98 and <= 110 => 0x3C26,                 // carpet, cloth, cardboard, foam, leather
        >= 113 and <= 116 => 0x6A79,                // glass
        null => 0x7646,
        _ => 0x1F8D,                                // stone, brick, concrete, ground
    };

    // A bound's polygons name their vertices in 15 bits: more than that is cut in halves along the longest side.
    static void Split(List<Solid> solids, List<List<Solid>> pieces)
    {
        if (solids.Count <= MostPolygons && solids.SelectMany(solid => solid.Points).Distinct().Count() <= MostVertices)
        {
            pieces.Add(solids);
            return;
        }
        Sort(solids, 0, solids.Count);
        Split(solids[..(solids.Count / 2)], pieces);
        Split(solids[(solids.Count / 2)..], pieces);
    }

    // Orders the solids from `first` along the side their middles are spread the most.
    static void Sort(List<Solid> solids, int first, int count)
    {
        var middles = solids.Skip(first).Take(count).Select(solid => solid.Low + solid.High).ToList();
        var spread = middles.Aggregate(Vector3.Max) - middles.Aggregate(Vector3.Min);
        int axis = spread.X >= spread.Y && spread.X >= spread.Z ? 0 : spread.Y >= spread.Z ? 1 : 2;
        solids.Sort(first, count, Comparer<Solid>.Create((a, b) => (a.Low[axis] + a.High[axis]).CompareTo(b.Low[axis] + b.High[axis])));
    }

    sealed record Node(Vector3 Low, Vector3 High, int First, int Count, int Subtree);

    // The tree over the solids from `first`, up to `most` of them to a leaf, depth first, putting them in its order: the node and its whole subtree go to `nodes`.
    static Node Grow(List<Solid> solids, int first, int count, List<Node?> nodes, int most)
    {
        int at = nodes.Count;
        nodes.Add(null);
        Node node;
        if (count <= most)
        {
            var leaf = solids.GetRange(first, count);
            node = new Node(leaf.Select(solid => solid.Low).Aggregate(Vector3.Min), leaf.Select(solid => solid.High).Aggregate(Vector3.Max), first, count, 1);
        }
        else
        {
            Sort(solids, first, count);
            var left = Grow(solids, first, count / 2, nodes, most);
            var right = Grow(solids, first + count / 2, count - count / 2, nodes, most);
            node = new Node(Vector3.Min(left.Low, right.Low), Vector3.Max(left.High, right.High), 0, 0, nodes.Count - at);
        }
        nodes[at] = node;
        return node;
    }

    static Gta6ResourceBuilder.Block BuildBvh(Gta6ResourceBuilder builder, List<Solid> solids)
    {
        var nodes = new List<Node?>();
        var root = Grow(solids, 0, solids.Count, nodes, LeafPolygons);
        var bound = builder.System(BvhSize);
        WriteHeader(bound, BvhType, root.Low, root.High, Margin);

        var vertices = new Dictionary<Vector3, int>();
        foreach (var point in solids.SelectMany(solid => solid.Points))
            vertices.TryAdd(point, vertices.Count);
        var (low, high) = (vertices.Keys.Aggregate(Vector3.Min), vertices.Keys.Aggregate(Vector3.Max));
        var origin = (low + high) / 2;
        var quantum = Vector3.Max((high - low) / 2, new Vector3(1e-3f)) / Units;
        var materials = solids.Select(solid => solid.Material).Distinct().ToList();
        WriteMesh(bound, builder, [.. vertices.Keys], Polygons(solids, vertices), origin, quantum, VertexMargin, materials,
            [.. solids.Select(solid => (byte)materials.IndexOf(solid.Material))]);
        bound.Link(0x130, Tree(builder, root, nodes));
        return bound;
    }

    // What a BVH bound and a hull have in common: the vertices, the polygons and their materials.
    static void WriteMesh(Gta6ResourceBuilder.Block bound, Gta6ResourceBuilder builder, Vector3[] vertices, byte[] polygons, Vector3 origin, Vector3 quantum,
        float margin, List<ushort> materials, byte[] polygonMaterials)
    {
        var materialTable = builder.System(materials.Count * 8);
        for (int i = 0; i < materials.Count; i++)
            materialTable.U64(i * 8, materials[i]);
        bound.U32(0x84, (uint)vertices.Length);
        bound.Link(0x88, builder.System(polygons));
        bound.Vector(0x90, quantum, margin / Units);
        bound.Vector(0xA0, origin, margin);
        bound.Link(0xB0, builder.System(Points(vertices, origin, quantum)));
        bound.U32(0xD0, (uint)vertices.Length);
        bound.U32(0xD4, (uint)polygonMaterials.Length);
        bound.U32(0xD8, 0x10000);
        bound.Link(0xF0, materialTable);
        bound.Link(0x118, builder.System(polygonMaterials));
        bound.U32(0x120, (uint)materials.Count);
    }

    static byte[] Points(Vector3[] points, Vector3 origin, Vector3 quantum)
    {
        var rows = new byte[points.Length * 6];
        for (int i = 0; i < points.Length; i++)
            for (int k = 0; k < 3; k++)
                BinaryPrimitives.WriteInt16LittleEndian(rows.AsSpan(i * 6 + k * 2), Quantize((points[i][k] - origin[k]) / quantum[k], MathF.Round));
        return rows;
    }

    static byte[] Polygons(List<Solid> solids, Dictionary<Vector3, int> vertices)
    {
        var rows = new byte[solids.Count * PolygonSize];
        var triangles = new List<(int A, int B, int C)>();
        var triangleRows = new List<int>();
        for (int i = 0; i < solids.Count; i++)
        {
            var row = rows.AsSpan(i * PolygonSize, PolygonSize);
            var solid = solids[i];
            var corners = solid.Points.Select(point => (ushort)vertices[point]).ToArray();
            row[3] = (byte)solid.Shape;
            row[10..].Fill(0xFF);
            if (solid.Shape is Shape.Triangle or Shape.Box)
                for (int k = 0; k < corners.Length; k++)
                    BinaryPrimitives.WriteUInt16LittleEndian(row[(4 + k * 2)..], corners[k]);
            else
            {
                BinaryPrimitives.WriteUInt16LittleEndian(row, corners[0]);
                BinaryPrimitives.WriteSingleLittleEndian(row[4..], solid.Radius);
                BinaryPrimitives.WriteUInt16LittleEndian(row[8..], corners.Length > 1 ? corners[1] : ushort.MaxValue);
            }
            if (solid.Shape == Shape.Triangle)
            {
                triangles.Add((corners[0], corners[1], corners[2]));
                triangleRows.Add(i);
            }
        }
        var neighbours = Gta6VehicleCollision.Neighbours(triangles);
        for (int t = 0; t < neighbours.Length; t++)
            if (neighbours[t] >= 0)
                BinaryPrimitives.WriteUInt16LittleEndian(rows.AsSpan(triangleRows[t / 3] * PolygonSize + 10 + t % 3 * 2), (ushort)triangleRows[neighbours[t]]);
        Gta6VehicleCollision.EdgeAngles(rows, [.. vertices.OrderBy(vertex => vertex.Value).Select(vertex => vertex.Key)]);
        return rows;
    }

    static Gta6ResourceBuilder.Block Tree(Gta6ResourceBuilder builder, Node root, List<Node?> nodes)
    {
        var tree = builder.System(TreeSize);
        var centre = (root.Low + root.High) / 2;
        var step = Vector3.Max((root.High - root.Low) / 2, new Vector3(1e-3f)) / Units;
        tree.Vector(0x00, root.Low);
        tree.U32(0x0C, 1);
        tree.Vector(0x10, root.High, Margin);
        tree.Vector(0x20, centre, VertexMargin);
        tree.Vector(0x30, Vector3.One / step, Units / VertexMargin);
        tree.Vector(0x40, step, VertexMargin / Units);
        var table = builder.System(nodes.Count * NodeSize);
        for (int i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i]!;
            for (int k = 0; k < 3; k++)
            {
                table.U16(i * NodeSize + k * 2, (ushort)Quantize((node.Low[k] - centre[k]) / step[k], MathF.Floor));
                table.U16(i * NodeSize + 6 + k * 2, (ushort)Quantize((node.High[k] - centre[k]) / step[k], MathF.Ceiling));
            }
            table.U16(i * NodeSize + 12, node.Count > 0 ? node.First : node.Subtree);
            table.U16(i * NodeSize + 14, node.Count);
        }
        tree.Link(0x50, table);
        tree.U32(0x58, (uint)nodes.Count);
        tree.U32(0x5C, (uint)nodes.Count);
        return tree;
    }

    static short Quantize(float value, Func<float, float> round) => (short)Math.Clamp(round(value), -Units, Units);
}
