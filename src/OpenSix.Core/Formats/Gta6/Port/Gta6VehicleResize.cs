using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>A wheel's size in metres.</summary>
public sealed record Gta6VehicleWheel(float Radius, float Width);

/// <summary>
/// A donor's body made bigger or smaller all round, for a model of another size to be built on at its own (an aircraft or a
/// boat: GTA VI has few of them, of widely differing sizes; the model used to be scaled to the donor instead, and the
/// Cessna 182 came out 1.38 times its size, the 747 two thirds of it, 2026-12-21).
/// </summary>
/// <remarks>
/// Everything in metres about the vehicle's origin: the skeleton's bones (their places, bind and inverse bind matrices) and
/// the fragment's other copies of their global places, the geometries' vertices, and the collision (its bounds, vertices,
/// rest copies, matrices and BVH, with volumes and inertia; masses stay). Angles, limits and shader values have no size,
/// nor do a vertex's damage values: they say where in the damage model it lies.
/// <para>
/// A fragment keeps more of it than its body (2026-12-22; left the donor's, a damaged Cessna 182's wheels, flaps and
/// elevators hung behind it, the bus's door beside its opening, and the F-22 grew the lazer's fins): the drawable of its
/// parts broken off (see <see cref="Drawables"/>), its damage model (see <see cref="DamageModel"/>), its panes' grids (see
/// <see cref="Panes"/>), the small bounds of its inside (see <see cref="InsideBounds"/>) and its turned boxes (see
/// <see cref="TurnedBoxes"/>).
/// </para>
/// </remarks>
public static class Gta6VehicleResize
{
    const byte GeometryType = 4, TreeGeometryType = 5, CompositeType = 6, DiscType = 8;

    /// <summary>
    /// The body (<paramref name="data"/>, left as it is) <paramref name="scale"/> times as big, the collision's wheel discs
    /// of the sizes given (by wheel bone; see <see cref="WheelSizes"/>).
    /// </summary>
    public static byte[] Scale(byte[] data, ulong flags, uint kind, float scale, IReadOnlyDictionary<string, Gta6VehicleWheel>? wheels = null)
    {
        if (!(scale > 0) || !float.IsFinite(scale))
            throw new ArgumentOutOfRangeException(nameof(scale));
        var result = (byte[])data.Clone();
        var resource = new Gta6Resource(data, flags);
        long drawable = kind == Gta6DrawableFile.FragmentKind ? resource.PointerAt(0x18) : 0;
        if (drawable < 0)
            throw new InvalidDataException("The donor body has no drawable.");
        // (Each number once, however many ways lead to it: bodies share vertex buffers and bounds.)
        var done = new HashSet<long>();
        void Times(long at, float by)
        {
            if (at >= 0 && done.Add(at))
                BinaryPrimitives.WriteSingleLittleEndian(result.AsSpan((int)at), resource.F32(at) * by);
        }
        void Vector(long at, float? by = null)
        {
            for (int k = 0; k < 3; k++)
                Times(at + k * 4, by ?? scale);
        }

        foreach (long each in Drawables(resource, drawable, kind))
        {
            Geometry(resource, each, Times, Vector, scale);
            // The drawable's bounds: +20 sphere centre, +2C radius, +30 minimum, +40 maximum.
            Vector(each + 0x20);
            Times(each + 0x2C, scale);
            Vector(each + 0x30);
            Vector(each + 0x40);
        }
        foreach (var (box, _) in TurnedBoxes(resource, drawable))
        {
            Vector(box);
            Vector(box + 0x10);
        }
        if (kind == Gta6DrawableFile.FragmentKind)
        {
            foreach (var (disc, wheel) in Discs(resource, drawable, wheels))
                Disc(resource, result, disc, wheel, done);
            Collision(resource, Times, Vector, scale);
            // The fragment's own centre of gravity (+60) and bounding sphere (+80, +8C its radius): left the donor's, the
            // 747 on jet2 had a sphere of 34 m about a body of 49 (2026-12-21).
            Vector(CentreAt);
            Vector(SphereAt);
            Times(SphereAt + 12, scale);
            foreach (var (at, what) in DamageModel(resource))
                if (what == Damage.Volume)
                    Times(at, scale * scale * scale);
                else if (what == Damage.Height)
                    Times(at, scale);
                else
                {
                    Vector(at);
                    if (what == Damage.Repeated)
                        Times(at + 12, scale);
                }
            foreach (long pane in Panes(resource))
            {
                // (Grid cells a metre, the first two columns; the third is how far off the pane a point lies.)
                for (int row = 0; row < 3; row++)
                    for (int k = 0; k < 2; k++)
                        Times(pane + row * 16 + k * 4, 1 / scale);
                Times(pane + 48 + 8, scale);
            }
            foreach (long place in InsideBounds(resource))
            {
                Vector(place + 0x10);
                InsideBound(resource, resource.PointerAt(place + 0x20), Times, Vector, scale);
            }
        }
        Bones(resource, drawable, done, Vector);
        return result;
    }

    /// <summary>
    /// The sizes of the model's wheels for a donor's wheel bones: each bone's from the model's wheel of its corner, else of
    /// its axle's other side; none for a bone the model has no wheel for.
    /// </summary>
    public static Dictionary<string, Gta6VehicleWheel> WheelSizes(IEnumerable<Gta6VehiclePart> parts, IReadOnlyDictionary<string, Vector3> modelBones, IEnumerable<string> donorBones)
    {
        var own = new Dictionary<string, Gta6VehicleWheel>();
        foreach (var wheel in parts.Where(p => p.Bone.StartsWith("wheel_", StringComparison.OrdinalIgnoreCase)).GroupBy(p => p.Bone.Split('.')[0].ToLowerInvariant()))
        {
            var points = wheel.SelectMany(p => p.Positions).ToList();
            if (points.Count == 0 || !modelBones.TryGetValue(wheel.Key, out var axle))
                continue;
            float radius = points.Max(p => MathF.Sqrt((p.Y - axle.Y) * (p.Y - axle.Y) + (p.Z - axle.Z) * (p.Z - axle.Z)));
            float width = points.Max(p => p.X) - points.Min(p => p.X);
            if (radius is < 0.05f or > 2f)
                continue;
            // (Two wheels on one bone, side by side, or a wheel with its axle: a tyre is no wider than its radius or so.)
            own[wheel.Key] = new Gta6VehicleWheel(radius, width > radius * MaxWidth || width < 0.02f ? radius * UsualWidth : width);
        }
        var result = new Dictionary<string, Gta6VehicleWheel>();
        foreach (string bone in donorBones.Select(b => b.ToLowerInvariant()).Where(IsWheel).Distinct())
        {
            // (jet2's wheel_lm1_inr, the inner of a pair, as its outer.)
            string corner = bone.EndsWith("_inr", StringComparison.Ordinal) ? bone[..^4] : bone;
            string other = corner[..6] + (corner[6] == 'l' ? 'r' : 'l') + corner[7..];
            if ((own.GetValueOrDefault(corner) ?? own.GetValueOrDefault(other)) is { } wheel)
                result[bone] = wheel;
        }
        return result;
    }

    /// <summary>
    /// The body (<paramref name="data"/>, left as it is) moved by <paramref name="by"/> about the vehicle's origin: every bone
    /// but the root, the vertices, the collision and all their boxes.
    /// </summary>
    /// <remarks>
    /// The game puts a vehicle's occupants where the donor's in-seat clips say, metres from the vehicle's origin, wherever its
    /// seat bones are (calder's yacht clip 0.051, -0.014, 3.645): a donor made the model's size has its clips' seats where they
    /// were, and the Cessna 182's pilot sat with their head through the cowling, the Tecnomar's driver on its roof
    /// (2026-12-21). So the vehicle moves about its origin until the model's seat is there (see <see cref="ToSeat"/>).
    /// </remarks>
    public static byte[] Shift(byte[] data, ulong flags, uint kind, Vector3 by)
    {
        var result = (byte[])data.Clone();
        var resource = new Gta6Resource(data, flags);
        long drawable = kind == Gta6DrawableFile.FragmentKind ? resource.PointerAt(0x18) : 0;
        if (drawable < 0)
            throw new InvalidDataException("The donor body has no drawable.");
        var done = new HashSet<long>();
        void Set(long at, float value)
        {
            if (at >= 0 && done.Add(at))
                BinaryPrimitives.WriteSingleLittleEndian(result.AsSpan((int)at), value);
        }
        void Move(long at, Vector3 delta)
        {
            for (int k = 0; k < 3; k++)
                Set(at + k * 4, resource.F32(at + k * 4) + delta[k]);
        }

        foreach (long each in Drawables(resource, drawable, kind))
        {
            foreach (var (at, times) in Places(resource, each))
                for (int i = 0; i < times; i++)
                    Move(at + i * 16L, by);
            // (Boxes repeat their x as w where Scale scales it: see Geometry.)
            foreach (long at in BoxRepeats(resource, each))
                Set(at, resource.F32(at) + by.X);
            Move(each + 0x20, by);
            Move(each + 0x30, by);
            Move(each + 0x40, by);
        }
        foreach (var (box, axes) in TurnedBoxes(resource, drawable))
        {
            var along = new Vector3(Vector3.Dot(axes[0], by), Vector3.Dot(axes[1], by), Vector3.Dot(axes[2], by));
            Move(box, along);
            Move(box + 0x10, along);
        }
        if (kind == Gta6DrawableFile.FragmentKind)
        {
            foreach (var (at, what) in DamageModel(resource))
                if (what == Damage.Height)
                    Set(at, resource.F32(at) + by.Z);
                else if (what != Damage.Volume)
                {
                    Move(at, by);
                    if (what == Damage.Repeated)
                        Set(at + 12, resource.F32(at + 12) + by.X);
                }
            foreach (long pane in Panes(resource))
                for (int k = 0; k < 3; k++)
                    Set(pane + 48 + k * 4, resource.F32(pane + 48 + k * 4) - by.X * resource.F32(pane + k * 4)
                        - by.Y * resource.F32(pane + 16 + k * 4) - by.Z * resource.F32(pane + 32 + k * 4));
            foreach (long place in InsideBounds(resource))
                Move(place + 0x10, by);
        }
        ShiftBones(resource, drawable, done, Move, Set, by);
        if (kind == Gta6DrawableFile.FragmentKind)
        {
            ShiftCollision(resource, Move, by);
            Move(CentreAt, by);
            Move(SphereAt, by);
        }
        return result;
    }

    /// <summary>
    /// How far a vehicle moves about its origin for the model's driver's seat (<paramref name="fitted"/>, as the fit puts it)
    /// to be where the donor's clips sit its driver (<paramref name="donorSeat"/>, on the donor as it ships): along and up
    /// only (a body off its middle line would lean), none for less than <see cref="SeatSlack"/> or more than
    /// <see cref="SeatReach"/> (a 747's pilot, 10 m from a smaller jet's, is out of sight inside it).
    /// </summary>
    public static Vector3 ToSeat(Vector3 fitted, Vector3 donorSeat)
    {
        var by = (donorSeat - fitted) with { X = 0 };
        return by.Length() is < SeatSlack or > SeatReach ? Vector3.Zero : by;
    }

    /// <summary>The least and the most a vehicle is moved for its driver's seat, in metres.</summary>
    public const float SeatSlack = 0.05f, SeatReach = 4f;

    const int DrawableSize = 0x110;
    const uint PanesMagic = 0x56475748;

    enum Damage { Place, Repeated, Height, Volume }

    /// <summary>
    /// A body's drawables: its own and, where the fragment names one (+D8, an index from its own in steps of 0x110, FFFF for
    /// none), the one its damaged parts are drawn from. Only aircraft have the second so far: mammatus's 13 models are its
    /// wheels, elevators, rudder, flaps and ailerons, lazer's 8 its fins and wings, polmav's 7 its tail and blades.
    /// </summary>
    internal static IEnumerable<long> Drawables(Gta6Resource resource, long drawable, uint kind)
    {
        yield return drawable;
        if (kind != Gta6DrawableFile.FragmentKind || resource.U16(DamagedAt) is var index && index is 0 or 0xFFFF)
            yield break;
        long damaged = drawable + index * (long)DrawableSize;
        if (damaged + DrawableSize > resource.SystemSize || resource.PointerAt(damaged + 0x50) < 0)
            throw new InvalidDataException("The donor body's damaged drawable isn't where its fragment says.");
        yield return damaged;
    }

    // The fragment's damage model (+A0; a body's farthest level has it, and not every vehicle's), all of it in metres in the
    // vehicle's space: +40 nodes (three floats each, count +48), +90 a record a part (0x30 each; its height at +28), +D0 a box
    // a cell (two corners, x repeated as w), +F0 the solids it is bent as (0x168 each: +00 their corners with an inverse
    // mass, +50 cells of 0x2C: eight corners' numbers and at +10 the volume at rest), +100 its box, with six part boxes at
    // +28 and, at +48 to +78, the corners again, each time more crushed (counts eight bytes before each list). Its nodes
    // are kept a second time at the fragment's +E8 (+10: a head of counts, the third the nodes', the fifth where they
    // start, in sixteens). Not in metres: the cells' distances (+E0, in cells) and the vertices' weights (+70, +A0, +B0).
    static IEnumerable<(long At, Damage What)> DamageModel(Gta6Resource resource)
    {
        long model = resource.PointerAt(0xA0);
        if (model < 0)
            yield break;
        (long First, int Count) List(long at) => resource.PointerAt(at) is var first and >= 0 ? (first, resource.U16(at + 8)) : (0, 0);
        var (nodes, count) = List(model + 0x40);
        for (int i = 0; i < count; i++)
            yield return (nodes + i * 12L, Damage.Place);
        (nodes, count) = List(model + 0x90);
        for (int i = 0; i < count; i++)
            if (resource.F32(nodes + i * 0x30L + 0x28) != 0)
                yield return (nodes + i * 0x30L + 0x28, Damage.Height);
        (nodes, count) = List(model + 0xD0);
        for (int i = 0; i < count * 2; i++)
            yield return (nodes + i * 16L, Damage.Repeated);
        var (solids, solidCount) = List(model + 0xF0);
        for (int s = 0; s < solidCount; s++)
        {
            (nodes, count) = List(solids + s * 0x168L);
            for (int i = 0; i < count; i++)
                yield return (nodes + i * 16L, Damage.Place);
            (nodes, count) = List(solids + s * 0x168L + 0x50);
            for (int i = 0; i < count; i++)
                yield return (nodes + i * 0x2CL + 0x10, Damage.Volume);
        }
        if (resource.PointerAt(model + 0x100) is var whole and >= 0)
        {
            yield return (whole, Damage.Repeated);
            yield return (whole + 0x10, Damage.Repeated);
            foreach (int list in new[] { 0x28, 0x48, 0x58, 0x68, 0x78 })
                if (resource.PointerAt(whole + list) is var points and >= 0)
                    for (int i = 0; i < resource.U32(whole + list - 8) * (list == 0x28 ? 2 : 1); i++)
                        yield return (points + i * 16L, Damage.Repeated);
        }
        long copy = resource.PointerAt(0xE8), copied = copy < 0 ? -1 : resource.PointerAt(copy + 0x10);
        for (int i = 0; copied >= 0 && i < resource.U32(copied + 8); i++)
            yield return (copied + (resource.U32(copied + 0x10) + i) * 16L, Damage.Repeated);
    }

    // The matrices that lay the panes' grids on them (+F0, "VGWH": count at +06, then a number and where its pane starts for
    // each from +0C): a place (x, y, z, 1) times four rows is its column and row in the grid and its distance from the pane.
    static IEnumerable<long> Panes(Gta6Resource resource)
    {
        long panes = resource.PointerAt(0xF0);
        if (panes < 0 || resource.U32(panes) != PanesMagic)
            yield break;
        for (int i = 0; i < resource.U16(panes + 6); i++)
            yield return panes + resource.U32(panes + 0x10 + i * 8L);
    }

    // The small bounds of a vehicle's inside (+38: a list, its count at +10; 0x40 each: +00 how it is turned, +10 its place in
    // the vehicle's space, +20 its bound): seats, sills, wheel and dashboard, down to 1 cm knobs.
    static IEnumerable<long> InsideBounds(Gta6Resource resource)
    {
        long list = resource.PointerAt(0x38), first = list < 0 ? -1 : resource.PointerAt(list);
        for (int i = 0; first >= 0 && i < resource.U32(list + 0x10); i++)
            if (resource.PointerAt(first + i * 0x40L + 0x20) >= 0)
                yield return first + i * 0x40L;
    }

    // One of them of another size: the bound's own numbers, a box's (13) eight corners at +70 and a capsule's or cylinder's
    // (2, 14) three sizes there.
    static void InsideBound(Gta6Resource resource, long at, Action<long, float> times, Action<long, float?> vector, float scale)
    {
        Bound(at, times, vector, scale);
        byte type = resource.U8(at + 0x10);
        for (int i = 0; i < (type == 13 ? 8 : type is 2 or 14 ? 1 : 0); i++)
            vector(at + 0x70 + i * 16, null);
    }

    // The leaves of the drawable's tree of turned boxes (+B0: a list at +40; 0x50 each: +00 minimum and +10 maximum along the
    // box's own axes, the three rows at +20).
    static IEnumerable<(long At, Vector3[] Axes)> TurnedBoxes(Gta6Resource resource, long drawable)
    {
        long tree = resource.PointerAt(drawable + 0xB0), boxes = tree < 0 ? -1 : resource.PointerAt(tree + 0x40);
        for (int i = 0; boxes >= 0 && i < resource.U16(tree + 0x48); i++)
        {
            long at = boxes + i * 0x50L;
            yield return (at, [.. Enumerable.Range(2, 3).Select(row => Gta6Resource.ReadVector3(resource.Slice(at + row * 16, 12)))]);
        }
    }

    // The vertices' places and what they are packed about, as (first, how many 16 bytes apart); a loose stream one by one.
    static IEnumerable<(long At, int Times)> Places(Gta6Resource resource, long drawable)
    {
        var buffers = new HashSet<long>();
        foreach (long model in Models(resource, drawable))
        {
            var geometries = resource.PointerArray(model + 0x08);
            if (resource.PointerAt(model + 0x18) is var bounds and >= 0)
                yield return (bounds, (geometries.Length > 1 ? geometries.Length + 1 : 1) * 2);
            foreach (long geometry in geometries)
            {
                long buffer = resource.PointerAt(geometry + 0x08);
                if (!buffers.Add(buffer))
                    continue;
                var (elements, count) = Gta6DrawableGeometry.ReadDeclaration(resource, buffer);
                long data = resource.PointerAt(buffer + 0x18);
                var positions = elements.First(e => e.Slot == 0);
                if (positions.Stride < 12)
                    yield return (data + 0x60, 1);
                else
                    for (int v = 0; v < count; v++)
                        yield return (data + positions.Offset + v * (long)positions.Stride, 1);
            }
        }
    }

    static IEnumerable<long> Models(Gta6Resource resource, long drawable)
    {
        for (int lod = 0; lod < 4; lod++)
            if (resource.PointerAt(drawable + 0x50 + lod * 8) is var models and >= 0)
                foreach (long model in resource.PointerArray(models))
                    yield return model;
    }

    static IEnumerable<long> BoxRepeats(Gta6Resource resource, long drawable)
    {
        foreach (long model in Models(resource, drawable))
        {
            int geometries = resource.PointerArray(model + 0x08).Length;
            if (resource.PointerAt(model + 0x18) is var bounds and >= 0)
                for (int i = 0; i < (geometries > 1 ? geometries + 1 : 1) * 2; i++)
                    yield return bounds + i * 16L + 12;
        }
    }

    // The bones by their own place, each one's inverse bind and the other copies of its global place. The root stays, being
    // the vehicle's origin, and those under it that lie there with it (chassis, bodyshell): their copies are zeros among
    // zeros, and what hangs on them moves all the same.
    static void ShiftBones(Gta6Resource resource, long drawable, HashSet<long> done, Action<long, Vector3> move, Action<long, float> set, Vector3 by)
    {
        long header = resource.PointerAt(drawable + 0x18);
        if (header < 0)
            return;
        var skeleton = Gta6Skeleton.Read(resource, header);
        long bones = resource.PointerAt(header + 0x28), inverse = resource.PointerAt(header + 0x30), locals = resource.PointerAt(header + 0x38);
        if (bones < 0 || inverse < 0 || locals < 0)
            return;
        var global = skeleton.ToSkeleton();
        var still = new HashSet<int>();
        foreach (var bone in skeleton.Bones)
        {
            if (bone.Parent < 0 || still.Contains(bone.Parent) && global.Bones[bone.Index].Global.Translation.LengthSquared() <= 1e-6f)
            {
                still.Add(bone.Index);
                continue;
            }
            if (still.Contains(bone.Parent))
            {
                var local = Matrix4x4.Invert(global.Bones[bone.Parent].Global, out var parent) ? Vector3.TransformNormal(by, parent) : by;
                move(bones + bone.Index * 0x50L + 0x10, local);
                move(locals + bone.Index * 64L + 48, local);
            }
            var pose = global.Bones[bone.Index].Global;
            pose.Translation += by;
            if (!Matrix4x4.Invert(pose, out var inverted))
                continue;
            for (int k = 0; k < 3; k++)
                set(inverse + bone.Index * 64L + 48 + k * 4, inverted.Translation[k]);
        }
        foreach (long at in PlaceCopies(resource, skeleton, global, bones, inverse, locals, done))
            move(at, by);
    }

    // The composite's boxes and its BVH, and each child: by its matrix, or its own numbers where it lies in the vehicle's
    // space (a hull's geometry, its matrix none). The pieces a vehicle breaks into are shapes of no child, on their
    // records alone: about their group's bone, so left, but for the groups that lie in the vehicle's space (a tail fin).
    static void ShiftCollision(Gta6Resource resource, Action<long, Vector3> move, Vector3 by)
    {
        long physics = resource.PointerAt(0x10);
        long composite = physics < 0 ? -1 : resource.PointerAt(physics + 0x20);
        if (composite < 0 || resource.U8(composite + 0x10) != CompositeType)
            return;
        void Bound(long at)
        {
            foreach (int field in new[] { 0x20, 0x30, 0x40, 0x50 })
                move(at + field, by);
        }
        void Shape(long at)
        {
            Bound(at);
            move(at + 0xA0, by);
            foreach (long box in ShapeBoxes(resource, at))
            {
                move(box, by);
                move(box + 0x10, by);
            }
            if (Tree(resource, at) is var tree and >= 0)
                for (int k = 0; k < 3; k++)
                    move(tree + k * 16L, by);
        }
        Bound(composite);
        long children = resource.PointerAt(composite + 0x70), first = resource.PointerAt(composite + 0x78);
        var matrices = new[] { first, resource.PointerAt(composite + 0x80) }.Where(m => m >= 0).Distinct().ToList();
        var records = Records(resource).ToList();
        var recordOf = RecordsByChild(resource);
        var inPlace = new HashSet<int>();
        for (int i = 0; children >= 0 && i < resource.U16(composite + 0x98); i++)
        {
            long at = resource.PointerAt(children + i * 8L);
            if (at < 0)
                continue;
            bool recorded = recordOf.TryGetValue(i, out var record);
            if (IsGeometry(resource, at) && first >= 0 && Gta6Resource.ReadVector3(resource.Slice(first + i * 64L + 48, 12)) == Vector3.Zero)
            {
                Shape(at);
                if (recorded)
                    inPlace.Add(record.Group);
                continue;
            }
            foreach (long matrix in matrices)
                move(matrix + i * 64L + 48, by);
            // (A wheel's inner disc lies at its wheel, its place a rounding error off zero: bus2's and lazer's were moved
            // off their wheels, 2026-12-22.)
            if (recorded && Gta6Resource.ReadVector3(resource.Slice(record.At + 0x10, 12)).LengthSquared() > 1e-6f)
                move(record.At + 0x10, by);
        }
        foreach (var piece in records.Where(r => r.Child < 0 && r.Shape >= 0 && inPlace.Contains(r.Group) && IsGeometry(resource, r.Shape)))
            Shape(piece.Shape);
        if (Tree(resource, composite) is var bvh and >= 0)
            for (int k = 0; k < 3; k++)
                move(bvh + k * 16L, by);
    }

    // The fragment's records of its shapes (+28, count +36; 0x50 each): +10 its place, +20 its angular inertia, +30 the
    // shape, +48 its group, +4A which of the composite's children it is, -1 for a piece the vehicle breaks into (aircraft's
    // wings, fins, legs and blades).
    static IEnumerable<(long At, long Shape, int Group, int Child)> Records(Gta6Resource resource)
    {
        long records = resource.PointerAt(0x28);
        for (int i = 0; records >= 0 && i < resource.U16(0x36); i++)
        {
            long at = records + i * 0x50L;
            yield return (at, resource.PointerAt(at + 0x30), resource.U16(at + 0x48), (short)resource.U16(at + 0x4A));
        }
    }

    /// <summary>
    /// The record of each of the composite's children, by the child's index. Not the records' own order: aircraft have the
    /// pieces they break into between them.
    /// </summary>
    internal static Dictionary<int, (long At, long Shape, int Group, int Child)> RecordsByChild(Gta6Resource resource) =>
        Records(resource).Where(r => r.Child >= 0).DistinctBy(r => r.Child).ToDictionary(r => r.Child);

    static bool IsGeometry(Gta6Resource resource, long shape) => resource.U8(shape + 0x10) is GeometryType or TreeGeometryType;

    // A tree of boxes: the composite's of its children, or a geometry's of its triangles (minimum, maximum, middle, then the
    // steps its nodes are counted in, one over them and themselves).
    static long Tree(Gta6Resource resource, long shape) => resource.U8(shape + 0x10) switch
    {
        CompositeType => resource.PointerAt(shape + 0xA0),
        TreeGeometryType => resource.PointerAt(shape + 0x130),
        _ => -1,
    };

    // The boxes of the clusters of a geometry's rest copy.
    static IEnumerable<long> ShapeBoxes(Gta6Resource resource, long shape) =>
        resource.U8(shape + 0x10) == GeometryType && resource.PointerAt(shape + 0xF8) is var copy and >= 0
            ? Clusters(resource, resource.PointerAt(copy + 0x20)).Select(c => c.At) : [];

    /// <summary>
    /// The clusters of a geometry's rest copy, from their first table down (see <see cref="Gta6VehicleCollision"/>'s
    /// remarks): each of a table's two is cut into the two of the table its +50 points at, where it has one (the lazer's 28
    /// geometries have 312 in all, 56 of them in first tables).
    /// </summary>
    internal static IEnumerable<(long At, int Which)> Clusters(Gta6Resource resource, long table)
    {
        var tables = new Stack<long>([table]);
        var seen = new HashSet<long>();
        while (tables.TryPop(out long each))
            for (int c = 0; each >= 0 && (c == 1 || seen.Add(each)) && c < 2; c++)
            {
                long node = each + 0x10 + c * 0x60L;
                yield return (node, c);
                tables.Push(resource.PointerAt(node + 0x50));
            }
    }

    const float MaxWidth = 1.2f, UsualWidth = 0.65f;
    const long CentreAt = 0x60, SphereAt = 0x80, DamagedAt = 0xD8;

    // A wheel's own bone (wheel_lf, wheel_rm1, wheel_lr_inr), not the ones that drive or turn it (wheel_lf_drive, wheel_turn_lf).
    static bool IsWheel(string bone) => bone.Length >= 8 && bone.StartsWith("wheel_", StringComparison.Ordinal) && bone[6] is 'l' or 'r'
        && (!bone[6..].Contains('_') || bone.EndsWith("_inr", StringComparison.Ordinal));

    // The composite's wheel discs on the wheel bones given, by their matrices' places.
    static IEnumerable<(long At, Gta6VehicleWheel Wheel)> Discs(Gta6Resource resource, long drawable, IReadOnlyDictionary<string, Gta6VehicleWheel>? wheels)
    {
        long physics = resource.PointerAt(0x10), header = resource.PointerAt(drawable + 0x18);
        long composite = physics < 0 ? -1 : resource.PointerAt(physics + 0x20);
        if (wheels == null || header < 0 || composite < 0 || resource.U8(composite + 0x10) != CompositeType)
            yield break;
        var bones = Gta6Skeleton.Read(resource, header).ToSkeleton().Bones.Where(b => wheels.ContainsKey(b.Name.ToLowerInvariant())).ToList();
        long children = resource.PointerAt(composite + 0x70), matrices = resource.PointerAt(composite + 0x78);
        for (int i = 0; bones.Count > 0 && children >= 0 && matrices >= 0 && i < resource.U16(composite + 0x98); i++)
        {
            long at = resource.PointerAt(children + i * 8L);
            if (at < 0 || resource.U8(at + 0x10) != DiscType)
                continue;
            var place = Gta6Resource.ReadVector3(resource.Slice(matrices + i * 64L + 48, 12));
            var bone = bones.MinBy(b => Vector3.DistanceSquared(b.Global.Translation, place))!;
            if (Vector3.Distance(bone.Global.Translation, place) < 0.1f)
                yield return (at, wheels[bone.Name.ToLowerInvariant()]);
        }
    }

    // A disc of another size: +14 its radius, +20 and +30 its box (half its width, its radius twice; +2C half the width
    // again), +60 its inertia per unit mass, +6C its volume.
    static void Disc(Gta6Resource resource, byte[] result, long at, Gta6VehicleWheel wheel, HashSet<long> done)
    {
        void Set(long to, float value)
        {
            if (done.Add(to))
                BinaryPrimitives.WriteSingleLittleEndian(result.AsSpan((int)to), value);
        }
        float half = wheel.Width / 2, wider = half / resource.F32(at + 0x20), larger = wheel.Radius / resource.F32(at + 0x14);
        if (!float.IsFinite(wider) || !float.IsFinite(larger))
            return;
        Set(at + 0x14, wheel.Radius);
        foreach (var (box, sign) in new[] { (at + 0x20, 1), (at + 0x30, -1) })
        {
            Set(box, sign * half);
            Set(box + 4, sign * wheel.Radius);
            Set(box + 8, sign * wheel.Radius);
        }
        Set(at + 0x2C, half);
        for (int k = 0; k < 3; k++)
            Set(at + 0x60 + k * 4, resource.F32(at + 0x60 + k * 4) * larger * larger);
        Set(at + 0x6C, resource.F32(at + 0x6C) * larger * larger * wider);
    }

    /// <summary>
    /// A built body's box: its drawable's bounds and its collision's together, for the vehicle's record in its class registry
    /// (see <see cref="Gta6VehicleRegistry.SetSize"/>).
    /// </summary>
    public static (Vector3 Low, Vector3 High) Box(byte[] data, ulong flags, uint kind)
    {
        var resource = new Gta6Resource(data, flags);
        Vector3 At(long at) => Gta6Resource.ReadVector3(resource.Slice(at, 12));
        long drawable = kind == Gta6DrawableFile.FragmentKind ? resource.PointerAt(0x18) : 0;
        var (low, high) = (At(drawable + 0x30), At(drawable + 0x40));
        long physics = kind == Gta6DrawableFile.FragmentKind ? resource.PointerAt(0x10) : -1;
        long composite = physics < 0 ? -1 : resource.PointerAt(physics + 0x20);
        return composite < 0 || resource.U8(composite + 0x10) != CompositeType ? (low, high)
            : (Vector3.Min(low, At(composite + 0x30)), Vector3.Max(high, At(composite + 0x20)));
    }

    static void Bones(Gta6Resource resource, long drawable, HashSet<long> done, Action<long, float?> vector)
    {
        long header = resource.PointerAt(drawable + 0x18);
        if (header < 0)
            return;
        var skeleton = Gta6Skeleton.Read(resource, header);
        long bones = resource.PointerAt(header + 0x28), inverse = resource.PointerAt(header + 0x30), locals = resource.PointerAt(header + 0x38);
        if (bones < 0 || inverse < 0 || locals < 0)
            return;
        int count = skeleton.Bones.Count;
        for (int i = 0; i < count; i++)
        {
            vector(bones + i * 0x50L + 0x10, null);
            vector(locals + i * 64L + 48, null);
            // (A pose's inverse moves by the size as the pose does: its rotation is the same.)
            vector(inverse + i * 64L + 48, null);
        }
        foreach (long at in PlaceCopies(resource, skeleton, skeleton.ToSkeleton(), bones, inverse, locals, done))
            vector(at, null);
    }

    // The other copies of the bones' global places, as Gta6VehicleBody.MoveBones finds them.
    static List<long> PlaceCopies(Gta6Resource resource, Gta6Skeleton skeleton, Skeleton global, long bones, long inverse, long locals, HashSet<long> done)
    {
        int count = skeleton.Bones.Count;
        var copies = new List<long>();
        long first = Math.Min(bones, Math.Min(inverse, locals)), end = Math.Max(bones + count * 0x50L, Math.Max(inverse, locals) + count * 64L);
        static (int, int, int) Cell(Vector3 v) => ((int)MathF.Floor(v.X * 100), (int)MathF.Floor(v.Y * 100), (int)MathF.Floor(v.Z * 100));
        var places = new Dictionary<(int, int, int), List<Vector3>>();
        foreach (var bone in global.Bones)
        {
            var at = bone.Global.Translation;
            if (at.LengthSquared() <= 1e-6f)
                continue;
            var (x, y, z) = Cell(at);
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                    for (int dz = -1; dz <= 1; dz++)
                        (places.TryGetValue((x + dx, y + dy, z + dz), out var list) ? list : places[(x + dx, y + dy, z + dz)] = []).Add(at);
        }
        for (long at = 0; at + 12 <= resource.SystemSize; at += 4)
        {
            if (at >= first && at < end || done.Contains(at) || done.Contains(at + 4) || done.Contains(at + 8) || copies.Count > 0 && at < copies[^1] + 12)
                continue;
            var value = Gta6Resource.ReadVector3(resource.Slice(at, 12));
            if (MathF.Abs(value.X) < 1000 && MathF.Abs(value.Y) < 1000 && MathF.Abs(value.Z) < 1000 && places.TryGetValue(Cell(value), out var near)
                && near.Any(place => Vector3.DistanceSquared(value, place) < 1e-9f))
                copies.Add(at);
        }
        return copies;
    }

    static void Geometry(Gta6Resource resource, long drawable, Action<long, float> times, Action<long, float?> vector, float scale)
    {
        var buffers = new HashSet<long>();
        for (int lod = 0; lod < 4; lod++)
        {
            long models = resource.PointerAt(drawable + 0x50 + lod * 8);
            foreach (long model in models < 0 ? [] : resource.PointerArray(models))
            {
                var geometries = resource.PointerArray(model + 0x08);
                // +18 the bounds (the union first when there are several geometries): minimum and maximum, w repeating x.
                long bounds = resource.PointerAt(model + 0x18);
                for (int i = 0; bounds >= 0 && i < (geometries.Length > 1 ? geometries.Length + 1 : 1) * 8; i++)
                    times(bounds + i * 4L, scale);
                foreach (long geometry in geometries)
                {
                    long buffer = resource.PointerAt(geometry + 0x08);
                    if (!buffers.Add(buffer))
                        continue;
                    var (elements, count) = Gta6DrawableGeometry.ReadDeclaration(resource, buffer);
                    long data = resource.PointerAt(buffer + 0x18);
                    var positions = elements.First(e => e.Slot == 0);
                    // (Packed positions are whole numbers times a step from a minimum, both in the stream's header.)
                    if (positions.Stride < 12)
                    {
                        vector(data + 0x60, null);
                        vector(data + 0x70, null);
                    }
                    else
                        for (int v = 0; v < count; v++)
                            vector(data + positions.Offset + v * (long)positions.Stride, null);
                }
            }
        }
    }

    // What every bound has: its radius, box, margin, centres, inertia per unit mass and volume.
    static void Bound(long at, Action<long, float> times, Action<long, float?> vector, float scale)
    {
        times(at + 0x14, scale);
        vector(at + 0x20, null);
        times(at + 0x2C, scale);
        vector(at + 0x30, null);
        vector(at + 0x40, null);
        vector(at + 0x50, null);
        vector(at + 0x60, scale * scale);
        times(at + 0x6C, scale * scale * scale);
    }

    // The collision (see Gta6VehicleCollision's remarks for the layout).
    static void Collision(Gta6Resource resource, Action<long, float> times, Action<long, float?> vector, float scale)
    {
        long physics = resource.PointerAt(0x10);
        long composite = physics < 0 ? -1 : resource.PointerAt(physics + 0x20);
        if (composite < 0 || resource.U8(composite + 0x10) != CompositeType)
            return;
        float square = scale * scale;
        Bound(composite, times, vector, scale);
        // The angular inertia and its inverse (the composite's times the mass, which stays).
        vector(physics + 0x40, square);
        vector(physics + 0x50, 1 / square);
        long children = resource.PointerAt(composite + 0x70);
        int count = resource.U16(composite + 0x98);
        foreach (long matrices in new[] { resource.PointerAt(composite + 0x78), resource.PointerAt(composite + 0x80) }.Where(m => m >= 0).Distinct())
            for (int i = 0; i < count; i++)
                vector(matrices + i * 64L + 48, null);
        var shapes = new List<long>();
        for (int i = 0; children >= 0 && i < count; i++)
            shapes.Add(resource.PointerAt(children + i * 8L));
        foreach (var record in Records(resource))
        {
            vector(record.At + 0x10, null);
            vector(record.At + 0x20, square);
            if (record.Child < 0)
                shapes.Add(record.Shape);
        }
        foreach (long at in shapes.Where(at => at >= 0))
        {
            Bound(at, times, vector, scale);
            if (!IsGeometry(resource, at))
                continue;
            // Its vertices are whole numbers of a quantum about an origin, its rest copy's too; the copy's clusters have boxes.
            vector(at + 0x90, null);
            vector(at + 0xA0, null);
            foreach (long box in ShapeBoxes(resource, at))
            {
                vector(box, null);
                vector(box + 0x10, null);
                times(box + 0x1C, scale);
            }
            Boxes(at);
        }
        Boxes(composite);

        void Boxes(long shape)
        {
            if (Tree(resource, shape) is not (var tree and >= 0))
                return;
            vector(tree, null);
            vector(tree + 0x10, null);
            vector(tree + 0x20, null);
            vector(tree + 0x30, 1 / scale);
            vector(tree + 0x40, null);
        }
    }
}
