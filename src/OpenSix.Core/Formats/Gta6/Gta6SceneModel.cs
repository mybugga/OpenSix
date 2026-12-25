using System.Numerics;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>An object of a scene as it is drawn and measured, in its own space (<see cref="Gta6ScenePart"/>: its front at -Y).</summary>
/// <param name="Drawables">What is drawn, in the model's space: <see cref="Facing"/> turns it into the object's.</param>
/// <param name="Spots">Places on it by name, such as a vehicle's seats and steering wheel, each turned as the object is when its bone is not turned.</param>
/// <param name="Sources">The game's drawables behind it, for their textures; none for a box.</param>
public sealed record Gta6SceneModel(Vector3 Low, Vector3 High, IReadOnlyDictionary<string, Gta6Placement> Spots, IReadOnlyList<Drawable> Drawables,
    Skeleton Skeleton, IReadOnlyList<Gta6Drawable> Sources)
{
    /// <summary>The game's models face +Y, a scene's parts -Y.</summary>
    public static readonly Quaternion Facing = new(0, 0, 1, 0);

    readonly Lazy<Gta6ModelParts> parts = new(() => new Gta6ModelParts(Skeleton, Drawables));

    /// <summary>What there is of it as a weapon; null for everything else.</summary>
    public Gta6SceneWeapon? Weapon { get; init; }

    /// <summary>What of it moves by itself.</summary>
    public Gta6ModelParts Parts => parts.Value;

    /// <summary>The place of a spot on an object of this model at a frame, which goes with the parts that move; null when there is no such spot.</summary>
    internal Gta6Placement? SpotOf(Gta6SceneObject thing, string spot, float frame) =>
        Parts.PlaceOf(thing, spot, frame) is { } moved ? SpotOf(moved.Position, moved.Turn) : Spots.TryGetValue(spot, out var still) ? still : null;

    /// <summary>The names of the seats among the <see cref="Spots"/>.</summary>
    public IEnumerable<string> Seats => Spots.Keys.Where(IsSeat);

    /// <summary>An occupant's place, not a part of a seat (<c>seat_base_lf</c>).</summary>
    internal static bool IsSeat(string bone) => bone is "seat_f" or "seat_r" || bone.StartsWith("seat_dside_", StringComparison.Ordinal) || bone.StartsWith("seat_pside_", StringComparison.Ordinal);

    /// <summary>A box that stands on its origin.</summary>
    public static Gta6SceneModel Box(Vector3 size)
    {
        var half = size with { Z = 0 } / 2;
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var triangles = new List<ushort>();
        foreach (var normal in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ })
        {
            var across = MathF.Abs(normal.Z) > 0 ? Vector3.UnitX : Vector3.UnitZ;
            var along = Vector3.Cross(normal, across);
            int first = positions.Count;
            foreach (var (u, v) in new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) })
            {
                // From -1..1 on each axis to the box, whose floor is at 0.
                var corner = normal + across * u + along * v;
                positions.Add(new Vector3(corner.X * half.X, corner.Y * half.Y, (corner.Z + 1) / 2 * size.Z));
                normals.Add(normal);
            }
            triangles.AddRange(new[] { 0, 1, 2, 0, 2, 3 }.Select(corner => (ushort)(first + corner)));
        }
        var drawable = new Drawable { Name = "box", BoundsMin = -half, BoundsMax = half + new Vector3(0, 0, size.Z) };
        drawable.Lods[0].Add(Gta6PortWatch.Geometry(0, positions, normals, [], [.. triangles]));
        return new Gta6SceneModel(drawable.BoundsMin, drawable.BoundsMax, new Dictionary<string, Gta6Placement>(), [drawable], OneBone("box"), []);
    }

    // A place in the model's space as one in the object's.
    static Gta6Placement SpotOf(Vector3 position, Quaternion turn) => new(Vector3.Transform(position, Facing), Quaternion.Normalize(Facing * turn * Quaternion.Conjugate(Facing)));

    static Skeleton OneBone(string name) => new() { Bones = { new Bone(name, 0, -1, Matrix4x4.Identity) { Global = Matrix4x4.Identity } } };

    /// <summary>A model of the game's.</summary>
    /// <param name="far">The model for a distance, which has the wheels a vehicle's detailed body lacks; the same file without one.</param>
    internal static Gta6SceneModel From(string name, Gta6DrawableFile file, Gta6DrawableFile far)
    {
        var drawables = file.Drawables.Where(drawable => drawable.Model.Lods.Any(lod => lod.Count > 0)).ToArray();
        if (drawables.Length == 0)
            throw new InvalidDataException($"{name} has nothing to show.");
        var skeleton = drawables[0].Skeleton is { Bones.Count: > 0 } bones ? bones.ToSkeleton() : OneBone(name);
        var spots = new Dictionary<string, Gta6Placement>(StringComparer.OrdinalIgnoreCase);
        foreach (var bone in skeleton.Bones)
            if (bone.Name.Length > 0)
                spots.TryAdd(bone.Name.ToLowerInvariant(), SpotOf(bone.Global.Translation, Quaternion.CreateFromRotationMatrix(bone.Global)));
        var points = drawables.Concat(far.Drawables).SelectMany(drawable => new[] { drawable.Model.BoundsMin, drawable.Model.BoundsMax }).Select(point => Vector3.Transform(point, Facing)).ToArray();
        return new Gta6SceneModel(points.Aggregate(Vector3.Min), points.Aggregate(Vector3.Max), spots,
            [.. drawables.Select(drawable => drawable.Model), .. file == far ? [] : far.Drawables.Select(vehicle => Wheels(vehicle, skeleton)).OfType<Drawable>()], skeleton, drawables);
    }

    /// <summary>A model in one piece of several of the game's, each at its place in it. Of spots with the same name the first one's is taken.</summary>
    /// <param name="pieces">One that isn't seen has only its spots.</param>
    internal static Gta6SceneModel Of(string name, IEnumerable<(Gta6Drawable Model, Matrix4x4 Place, bool IsSeen)> pieces)
    {
        var spots = new Dictionary<string, Gta6Placement>(StringComparer.OrdinalIgnoreCase);
        var drawables = new List<Drawable>();
        var sources = new List<Gta6Drawable>();
        foreach (var (piece, place, isSeen) in pieces)
        {
            foreach (var bone in piece.Skeleton?.ToSkeleton().Bones ?? [])
            {
                var at = bone.Global * place;
                if (bone.Name.Length > 0 && Matrix4x4.Decompose(at, out _, out var turn, out var position))
                    spots.TryAdd(bone.Name.ToLowerInvariant(), SpotOf(position, turn));
            }
            if (!isSeen)
                continue;
            DrawableGeometry[] geometries = [.. (piece.Model.Lods.FirstOrDefault(lod => lod.Count > 0) ?? []).Where(geometry => geometry.LayoutMatchesStride()).Select(geometry => Gta6PortWatch.Placed(geometry, place))];
            if (geometries.Length == 0)
                continue;
            var ends = geometries.SelectMany(geometry => geometry.Positions()).ToArray();
            var drawable = new Drawable { Name = piece.Model.Name, BoundsMin = ends.Aggregate(Vector3.Min), BoundsMax = ends.Aggregate(Vector3.Max), EmbeddedTextures = piece.Model.EmbeddedTextures };
            drawable.Shaders.AddRange(piece.Model.Shaders);
            drawable.Lods[0].AddRange(geometries);
            drawables.Add(drawable);
            sources.Add(piece);
        }
        if (drawables.Count == 0)
            throw new InvalidDataException($"{name} has nothing to show.");
        var points = drawables.SelectMany(drawable => new[] { drawable.BoundsMin, drawable.BoundsMax }).Select(point => Vector3.Transform(point, Facing)).ToArray();
        return new Gta6SceneModel(points.Aggregate(Vector3.Min), points.Aggregate(Vector3.Max), spots, drawables, OneBone(name), sources);
    }

    // The triangles of a vehicle that turn with its wheels, each wheel's on its bone of the body's skeleton.
    static Drawable? Wheels(Gta6Drawable vehicle, Skeleton body)
    {
        var bones = vehicle.Skeleton?.ToSkeleton().Bones ?? [];
        var wheels = new Drawable { Name = vehicle.Model.Name, BoundsMin = vehicle.Model.BoundsMin, BoundsMax = vehicle.Model.BoundsMax };
        foreach (var geometry in vehicle.Model.Lods.FirstOrDefault(lod => lod.Count > 0) ?? [])
        {
            if (!geometry.LayoutMatchesStride())
                continue;
            var wheelOf = Gta6VehicleBody.VertexBones(geometry).Select(bone => bone >= 0 && bone < bones.Count && bones[bone].Name.StartsWith("wheel_", StringComparison.OrdinalIgnoreCase) ? bone : -1).ToArray();
            var (positions, normals) = (geometry.Positions(), geometry.Normals());
            foreach (var wheel in geometry.Indices.Chunk(3).Where(triangle => triangle.Length == 3 && triangle.All(corner => wheelOf[corner] >= 0)).GroupBy(triangle => wheelOf[triangle[0]]))
            {
                ushort[] corners = [.. wheel.SelectMany(triangle => triangle)], used = [.. corners.Distinct()];
                var turning = Gta6PortWatch.Geometry(0, Array.ConvertAll(used, corner => positions[corner]), normals == null ? [] : Array.ConvertAll(used, corner => normals[corner]), [],
                    Array.ConvertAll(corners, corner => (ushort)Array.IndexOf(used, corner)));
                turning.RigidBoneIndex = body.Bones.FindIndex(bone => bone.Name.Equals(bones[wheel.Key].Name, StringComparison.OrdinalIgnoreCase)) is >= 0 and var index ? index : null;
                wheels.Lods[0].Add(turning);
            }
        }
        return wheels.Lods[0].Count > 0 ? wheels : null;
    }
}
