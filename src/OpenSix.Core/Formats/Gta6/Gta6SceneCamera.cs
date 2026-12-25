using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>What a camera of a scene sees: from where, which way, and how much.</summary>
/// <param name="Place">Without a turn it looks along -Y with its head up, as a ped does.</param>
/// <param name="FieldOfView">Degrees from the lower edge of the picture to the upper one, as the game has it.</param>
public readonly record struct Gta6CameraView(Gta6Placement Place, float FieldOfView)
{
    /// <summary>A picture's width by its height, as most screens have it. A wider screen shows more at the sides.</summary>
    public const float Aspect = 16 / 9f;

    const float Degree = MathF.PI / 180;

    /// <summary>Where it is, its height counted from the ground.</summary>
    public Vector3 At => Place.Position - Gta6Scene.OnGround;

    public Vector3 Forward => Vector3.Transform(-Vector3.UnitY, Place.Turn);
    public Vector3 Up => Vector3.Transform(Vector3.UnitZ, Place.Turn);

    /// <summary>The view on a picture of a size.</summary>
    internal Gta6PictureCamera On(int width, int height) => new(Place.Position, Vector3.Transform(-Vector3.UnitX, Place.Turn), Up, Forward,
        height / 2f / MathF.Tan(FieldOfView / 2 * Degree), new Vector2(width, height) / 2);

    /// <summary>The turn of a camera that looks from one point at another without leaning. For straight up or down, <paramref name="otherwise"/> says where the picture's upper edge is.</summary>
    public static Quaternion Towards(Vector3 from, Vector3 to, Quaternion otherwise)
    {
        const float Least = 1e-4f;
        var way = to - from;
        if (way.Length() < Least)
            throw new ArgumentException("A camera can't look at the place it is at.");
        float flat = new Vector2(way.X, way.Y).Length();
        return FromAngles(new Vector3(MathF.Atan2(-way.Z, flat) / Degree, 0, flat < Least ? ToAngles(otherwise).Z : MathF.Atan2(way.X, -way.Y) / Degree));
    }

    /// <summary>A turn as a tripod makes it, in degrees: how far the camera is tilted down (X), leans to its left (Y) and is turned to the left (Z).</summary>
    public static Vector3 ToAngles(Quaternion q)
    {
        const float Upright = 0.99999f;
        float down = 2 * (q.Y * q.Z + q.W * q.X);
        // Straight up or down, leaning is the same as turning to a side.
        var angles = MathF.Abs(down) > Upright
            ? new Vector3(MathF.CopySign(MathF.PI / 2, down), 0, MathF.Atan2(2 * (q.X * q.Y + q.W * q.Z), 1 - 2 * (q.Y * q.Y + q.Z * q.Z)))
            : new Vector3(MathF.Asin(down), MathF.Atan2(-2 * (q.X * q.Z - q.W * q.Y), 1 - 2 * (q.X * q.X + q.Y * q.Y)), MathF.Atan2(-2 * (q.X * q.Y - q.W * q.Z), 1 - 2 * (q.X * q.X + q.Z * q.Z)));
        return angles / Degree;
    }

    public static Quaternion FromAngles(Vector3 degrees)
    {
        var angles = degrees * Degree;
        return Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angles.Z) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, angles.X) *
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, angles.Y));
    }
}

/// <summary>
/// A camera that the game shows a scene through while it plays. It stays where it is put, or its keys move it from there, turn it and
/// change its field of view. When it is on, the project's cuts say (<see cref="Gta6AnimationProject.Cuts"/>). One that goes with something
/// (<see cref="Gta6TurnedPart.On"/>) has all its places and turns from there, and <see cref="Gta6Scene.Carrier"/> takes them into the scene.
/// </summary>
public sealed class Gta6SceneCamera : Gta6TurnedPart
{
    /// <summary>The bone the keys of the field of view are for: a key's offset has it as X, in degrees.</summary>
    public const string Zoom = "FOV";

    /// <summary>The field of view the game takes, in degrees.</summary>
    public const float LeastFieldOfView = 1, MostFieldOfView = 130;

    /// <summary>Its field of view while no key says another. At first it is about that of the game's own camera.</summary>
    public float FieldOfView { get; set; } = 50;

    /// <summary>What has keys: where it is and looks, and its field of view.</summary>
    public static readonly IReadOnlyList<string> Tracks = [Gta6SceneObject.Track, Zoom];

    public override string MovingBone => Gta6SceneObject.Track;

    /// <summary>What it sees at a frame, from what it goes with. In the scene: <see cref="Gta6Scene.View"/>.</summary>
    public Gta6CameraView View(float frame)
    {
        var key = Sample(MovingBone, frame);
        return new Gta6CameraView(new Gta6Placement(At + key.Offset + Gta6Scene.OnGround, Quaternion.Normalize(Placed.Turn * key.Rotation)),
            // One that flows through its keys may go a little past them.
            Math.Clamp(Sample(Zoom, frame).Offset.X, LeastFieldOfView, MostFieldOfView));
    }

    /// <summary>Puts it somewhere: at a frame, when it has keys, and otherwise for all of them.</summary>
    public void Put(int frame, Gta6Placement place)
    {
        if (Keys.Count > 0)
            KeyPlace(frame, place, null);
        else
            Stand(place);
    }

    /// <summary>Puts it somewhere for as long as no key moves it.</summary>
    internal void Stand(Gta6Placement place)
    {
        var angles = Gta6CameraView.ToAngles(place.Turn);
        (At, Heading, Turn) = (place.Position - Gta6Scene.OnGround, angles.Z, Gta6CameraView.FromAngles(angles with { Z = 0 }));
    }

    /// <summary>Gives it another field of view: at a frame, when it has keys, and otherwise for all of them.</summary>
    public void PutFieldOfView(int frame, float degrees)
    {
        if (Keys.Count > 0)
            KeyFieldOfView(frame, degrees, null);
        else
            FieldOfView = Checked(degrees);
    }

    /// <summary>Keys where it is at a frame.</summary>
    public void KeyPlace(int frame, Gta6Placement place, Gta6KeyEase? ease) => Key(MovingBone, Zoom, frame,
        new Gta6PoseKey(Quaternion.Conjugate(Placed.Turn) * place.Turn, place.Position - Gta6Scene.OnGround - At), ease);

    public void KeyFieldOfView(int frame, float degrees, Gta6KeyEase? ease) => Key(Zoom, MovingBone, frame, new Gta6PoseKey(Quaternion.Identity, new Vector3(Checked(degrees), 0, 0)), ease);

    // A camera that has moved and now zooms for the first time, or the other way round, does so from its key before on: with a single key it would have been so all the time.
    void Key(string bone, string other, int frame, Gta6PoseKey key, Gta6KeyEase? ease)
    {
        if (!Keys.ContainsKey(bone) && Keys.TryGetValue(other, out var keyed) && keyed.LastOrDefault(item => item.Key < frame) is { Value: { } before, Key: var last })
            SetKey(new Gta6KeyPlace(bone, last), Rest(bone) with { Ease = before.Ease });
        SetKey(new Gta6KeyPlace(bone, frame), key with { Ease = ease ?? Sample(bone, frame).Ease });
    }

    /// <summary>A field of view, if the game takes it.</summary>
    public static float Checked(float degrees) => degrees is >= LeastFieldOfView and <= MostFieldOfView ? degrees
        : throw new ArgumentException($"A camera's field of view is {LeastFieldOfView:0} to {MostFieldOfView:0} degrees.");

    public override Gta6PoseKey Rest(string bone) => bone == Zoom ? Gta6PoseKey.Rest with { Offset = new Vector3(FieldOfView, 0, 0) } : base.Rest(bone);

    // From a key to the next it pans, tilts and leans each by itself, as on a tripod. Turned the short way, as other things are, its horizon would lean meanwhile.
    protected override Gta6PoseKey Between(string bone, SortedList<int, Gta6PoseKey> track, int index, float frame)
    {
        var key = base.Between(bone, track, index, frame);
        if (bone != MovingBone || frame == track.Keys[index] || key.Ease == Gta6KeyEase.Hold)
            return key;
        // The key before and the one after them say how fast it goes through the two.
        int first = Math.Max(0, index - 1), last = Math.Min(track.Count - 1, index + 2);
        var stands = Placed.Turn;
        var angles = new SortedList<int, Gta6PoseKey>();
        for (int i = first; i <= last; i++)
        {
            var turned = Gta6CameraView.ToAngles(stands * track.Values[i].Rotation);
            angles.Add(track.Keys[i], new Gta6PoseKey(Quaternion.Identity, i == first ? turned : Nearest(turned, angles.Values[^1].Offset), track.Values[i].Ease));
        }
        return key with { Rotation = Quaternion.Normalize(Quaternion.Conjugate(stands) * Gta6CameraView.FromAngles(Gta6KeyCurve.Between(angles, index - first, frame).Offset)) };
    }

    // The same turn can be made by two sets of angles, each with any number of whole turns more: the set nearest to other angles.
    static Vector3 Nearest(Vector3 angles, Vector3 to)
    {
        static float Short(float way) => MathF.IEEERemainder(way, 360);
        Vector3 Beside(Vector3 way) => to + new Vector3(Short(way.X - to.X), Short(way.Y - to.Y), Short(way.Z - to.Z));
        var (one, other) = (Beside(angles), Beside(new Vector3(180 - angles.X, angles.Y + 180, angles.Z + 180)));
        return Vector3.Distance(one, to) <= Vector3.Distance(other, to) ? one : other;
    }

    public Gta6SceneCamera Clone()
    {
        var copy = new Gta6SceneCamera { Name = Name, FieldOfView = FieldOfView };
        CopyTo(copy);
        return copy;
    }
}
