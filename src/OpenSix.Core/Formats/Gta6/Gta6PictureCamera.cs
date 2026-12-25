using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>What a picture of a scene or of particles is seen by.</summary>
/// <param name="Scale">How many pixels a metre is: one metre before the eye, or anywhere in a view without perspective.</param>
/// <param name="Middle">Where on the picture the point straight ahead of the eye is.</param>
/// <param name="IsFlat">Whether it has no perspective.</param>
public readonly record struct Gta6PictureCamera(Vector3 Eye, Vector3 Right, Vector3 Up, Vector3 Forward, float Scale, Vector2 Middle, bool IsFlat = false)
{
    /// <summary>What is nearer before the eye isn't seen, in metres.</summary>
    public const float Near = 0.05f;

    /// <summary>Half of what a <see cref="Gta6ParticleView"/> sees, in degrees.</summary>
    internal const float FieldAngle = 25;
    const float Degree = MathF.PI / 180;

    /// <summary>A view on a picture of a size.</summary>
    public static Gta6PictureCamera Of(Gta6ParticleView view, int width, int height)
    {
        float yaw = view.Yaw * Degree, pitch = view.Pitch * Degree;
        var forward = new Vector3(-MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Cos(yaw) * MathF.Cos(pitch), -MathF.Sin(pitch));
        var right = new Vector3(MathF.Cos(yaw), MathF.Sin(yaw), 0);
        return new Gta6PictureCamera(view.Target - forward * view.Distance, right, Vector3.Cross(right, forward), forward,
            Math.Min(width, height) / 2f / MathF.Tan(FieldAngle * Degree), new Vector2(width, height) / 2);
    }

    /// <summary>The same camera for a scene that is turned half a turn about the vertical: the one the game sees where <see cref="Gta6Placement.InGame"/> has things.</summary>
    internal Gta6PictureCamera InGame => this with { Eye = Turned(Eye), Right = Turned(Right), Up = Turned(Up), Forward = Turned(Forward) };

    static Vector3 Turned(Vector3 way) => new(-way.X, -way.Y, way.Z);

    /// <summary>Where a point is on the picture and how many pixels a metre is there; false behind the camera.</summary>
    public bool Project(Vector3 point, out Vector2 at, out float metre, out float depth)
    {
        var from = point - Eye;
        depth = Vector3.Dot(from, Forward);
        metre = IsFlat ? Scale : Scale / Math.Max(depth, Near);
        at = new Vector2(Middle.X + Vector3.Dot(from, Right) * metre, Middle.Y - Vector3.Dot(from, Up) * metre);
        return IsFlat || depth > Near;
    }
}
