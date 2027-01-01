using System.Buffers.Binary;
using System.Numerics;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// The cage a vehicle's dents bend: boxes between shared corner points, each box belonging to one panel. Once a panel is
/// dented or knocked loose the game draws each of its vertices where its box's corners put it, no longer at its own place.
/// </summary>
/// <remarks>
/// The base body has it (the fragment's +E8, +10), for the close and the middle body too: a head of counts (+08 the corner
/// points, +0C the boxes, +10 and +14 where the two start, in sixteens of a byte), the points (x, y, z and x again) and
/// eight point numbers a box. A vertex's damage values (vertex slot 33) are its box and its place between the corners along
/// the box's three directions, 0 to 65535: of six donors' 850,000 vertices 99% are put within 0.1 mm of their own places
/// (2027-01-01). What lies outside its box is held at its face, in the game's own cars too. 232 vehicles have a cage; bikes,
/// airliners, trailers and trains have none, and no dents.
/// <para>
/// A value of 0x8000 + a bone is a part that doesn't dent (lamps, wipers, the steering wheel). Its three numbers are its
/// own place in a cube of 8 m about the vehicle's origin.
/// </para>
/// </remarks>
public sealed class Gta6VehicleDamageCage
{
    internal const int ValueSize = 8;
    internal const int Undented = 0x8000;
    // How near to a vertex's own place its box has to put it for its values to be right as they are.
    internal const float Exact = 0.001f;
    const float Cube = 8;
    // How much nearer a box of another bone, and another box of the same bone, has to put a vertex to be taken instead.
    const float OtherBone = 0.01f, OtherBox = 0.0005f;

    readonly Vector3[] points;
    readonly ushort[] corners;
    readonly (Vector3 Low, Vector3 High)[] bounds;

    internal Gta6VehicleDamageCage(Vector3[] points, ushort[] corners)
    {
        if (corners.Length % 8 != 0 || corners.Any(c => c >= points.Length))
            throw new InvalidDataException("The donor's damage cage does not read.");
        this.points = points;
        this.corners = corners;
        bounds = [.. corners.Chunk(8).Select(box => (box.Select(c => points[c]).Aggregate(Vector3.Min), box.Select(c => points[c]).Aggregate(Vector3.Max)))];
    }

    /// <summary>How many boxes it has.</summary>
    public int Count => bounds.Length;

    /// <summary>The cage of a base body, null when it has none.</summary>
    public static Gta6VehicleDamageCage? Read(byte[] data, ulong flags, uint kind)
    {
        if (kind != Gta6DrawableFile.FragmentKind)
            return null;
        var resource = new Gta6Resource(data, flags);
        long holder = resource.PointerAt(0xE8), head = holder < 0 ? -1 : resource.PointerAt(holder + 0x10);
        if (head < 0)
            return null;
        int pointCount = checked((int)resource.U32(head + 0x08)), boxCount = checked((int)resource.U32(head + 0x0C));
        long pointsAt = head + resource.U32(head + 0x10) * 16L, boxesAt = head + resource.U32(head + 0x14) * 16L;
        if (pointCount == 0 || boxCount is 0 or > Undented)
            return null;
        var points = new Vector3[pointCount];
        for (int i = 0; i < pointCount; i++)
            points[i] = Gta6Resource.ReadVector3(resource.Slice(pointsAt + i * 16L, 12));
        var corners = new ushort[boxCount * 8];
        for (int i = 0; i < corners.Length; i++)
            corners[i] = resource.U16(boxesAt + i * 2L);
        return new Gta6VehicleDamageCage(points, corners);
    }

    /// <summary>Where a box puts a vertex with these values (each 0 to 1).</summary>
    public Vector3 Place(int box, Vector3 at)
    {
        var sum = Vector3.Zero;
        for (int corner = 0; corner < 8; corner++)
            sum += points[corners[box * 8 + corner]] * ((corner & 4) != 0 ? at.X : 1 - at.X) * ((corner & 2) != 0 ? at.Y : 1 - at.Y)
                * ((corner & 1) != 0 ? at.Z : 1 - at.Z);
        return sum;
    }

    /// <summary>The values that put a vertex nearest to <paramref name="point"/> by a box, and how far off it then is.</summary>
    public (Vector3 At, float Off) Find(int box, Vector3 point)
    {
        var at = new Vector3(0.5f);
        var best = (At: at, Off: Vector3.Distance(Place(box, at), point));
        for (int step = 0; step < 24; step++)
        {
            var off = point - Place(box, at);
            var along = Along(box, at);
            var pull = new Vector3(Vector3.Dot(along.X, off), Vector3.Dot(along.Y, off), Vector3.Dot(along.Z, off));
            // A value at its end that the point lies beyond stays there, and the others are found alone.
            bool Held(int k) => at[k] <= 0 && pull[k] <= 0 || at[k] >= 1 && pull[k] >= 0;
            var (x, y, z) = (Held(0), Held(1), Held(2));
            if (x && y && z)
                break;
            var (ax, ay, az) = (x ? Vector3.Zero : along.X, y ? Vector3.Zero : along.Y, z ? Vector3.Zero : along.Z);
            float ease = 1e-7f * (ax.LengthSquared() + ay.LengthSquared() + az.LengthSquared());
            var square = new Matrix4x4(
                Vector3.Dot(ax, ax) + ease + (x ? 1 : 0), Vector3.Dot(ax, ay), Vector3.Dot(ax, az), 0,
                Vector3.Dot(ax, ay), Vector3.Dot(ay, ay) + ease + (y ? 1 : 0), Vector3.Dot(ay, az), 0,
                Vector3.Dot(ax, az), Vector3.Dot(ay, az), Vector3.Dot(az, az) + ease + (z ? 1 : 0), 0,
                0, 0, 0, 1);
            if (!Matrix4x4.Invert(square, out var inverse))
                break;
            var next = Vector3.Clamp(at + Vector3.Transform(new Vector3(x ? 0 : pull.X, y ? 0 : pull.Y, z ? 0 : pull.Z), inverse), Vector3.Zero, Vector3.One);
            float moved = Vector3.Distance(next, at), distance = Vector3.Distance(Place(box, next), point);
            at = next;
            if (distance < best.Off)
                best = (at, distance);
            if (moved < 1e-6f || distance < 1e-6f)
                break;
        }
        return best;
    }

    // How a box's place changes along each of its directions.
    (Vector3 X, Vector3 Y, Vector3 Z) Along(int box, Vector3 at)
    {
        Vector3 x = Vector3.Zero, y = Vector3.Zero, z = Vector3.Zero;
        for (int corner = 0; corner < 8; corner++)
        {
            var point = points[corners[box * 8 + corner]];
            float u = (corner & 4) != 0 ? at.X : 1 - at.X, v = (corner & 2) != 0 ? at.Y : 1 - at.Y, w = (corner & 1) != 0 ? at.Z : 1 - at.Z;
            x += point * ((corner & 4) != 0 ? v * w : -v * w);
            y += point * ((corner & 2) != 0 ? u * w : -u * w);
            z += point * ((corner & 1) != 0 ? u * v : -u * v);
        }
        return (x, y, z);
    }

    /// <summary>
    /// Writes a vertex's damage values for its own place: in the box it has (<paramref name="value"/>'s), or in another of
    /// <paramref name="boxes"/> that puts it nearer (one of another bone, by <paramref name="bone"/>, only when 1 cm nearer).
    /// How far off its place it is then put.
    /// </summary>
    internal float Seat(Span<byte> value, Vector3 point, IReadOnlyCollection<int> boxes, Func<int, int> bone)
    {
        int own = BinaryPrimitives.ReadUInt16LittleEndian(value);
        if (own >= Undented)
            return SeatUndented(value, point);
        if (own < Count && Vector3.Distance(Place(own, Values(value)), point) is var now && now <= Exact)
            return now;
        int ownBone = bone(own), box = -1;
        float least = float.MaxValue;
        (Vector3 At, float Off) found = default;
        void Try(int candidate)
        {
            float extra = candidate == own ? 0 : bone(candidate) == ownBone ? OtherBox : OtherBone;
            var (low, high) = bounds[candidate];
            if (Vector3.Distance(Vector3.Clamp(point, low, high), point) + extra >= least)
                return;
            var here = Find(candidate, point);
            if (here.Off + extra < least)
                (least, found, box) = (here.Off + extra, here, candidate);
        }
        if (own < Count && (boxes.Count == 0 || boxes.Contains(own)))
            Try(own);
        foreach (int candidate in boxes)
            if (least > OtherBox)
                Try(candidate);
        if (box < 0)
            return float.MaxValue;
        BinaryPrimitives.WriteUInt16LittleEndian(value, (ushort)box);
        for (int k = 0; k < 3; k++)
            BinaryPrimitives.WriteUInt16LittleEndian(value[(2 + k * 2)..], (ushort)MathF.Round(found.At[k] * ushort.MaxValue));
        return found.Off;
    }

    /// <summary>Writes the place of a vertex that doesn't dent (see the remarks), unless it has it already.</summary>
    internal static float SeatUndented(Span<byte> value, Vector3 point)
    {
        for (int k = 0; k < 3; k++)
        {
            ushort place = (ushort)MathF.Round(Math.Clamp(point[k] / Cube + 0.5f, 0, 1) * ushort.MaxValue);
            if (Math.Abs(BinaryPrimitives.ReadUInt16LittleEndian(value[(2 + k * 2)..]) - place) > 1)
                BinaryPrimitives.WriteUInt16LittleEndian(value[(2 + k * 2)..], place);
        }
        return 0;
    }

    static Vector3 Values(ReadOnlySpan<byte> value) => new Vector3(BinaryPrimitives.ReadUInt16LittleEndian(value[2..]),
        BinaryPrimitives.ReadUInt16LittleEndian(value[4..]), BinaryPrimitives.ReadUInt16LittleEndian(value[6..])) / ushort.MaxValue;
}
