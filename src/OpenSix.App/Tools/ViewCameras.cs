using System.Numerics;
using System.Windows;
using System.Windows.Media.Media3D;
using OpenSix.Core.Formats.Gta6;
using Quaternion = System.Numerics.Quaternion;

namespace OpenSix.App.Tools;

/// <summary>
/// Between a viewport's camera and those of scenes and pictures. A viewport's field of view is the one across, a scene's the one from
/// the lower edge of the picture to the upper one.
/// </summary>
static class ViewCameras
{
    const double Degree = Math.PI / 180;

    /// <summary>For drawing over a viewport of a size: where its camera has things.</summary>
    public static Gta6PictureCamera On(this PerspectiveCamera camera, double width, double height)
    {
        var (right, up, forward) = Axes(camera);
        double scale = width / 2 / Math.Tan(camera.FieldOfView * Degree / 2);
        return new Gta6PictureCamera(ToVector((Vector3D)camera.Position), ToVector(right), ToVector(up), ToVector(forward), (float)scale, new Vector2((float)width, (float)height) / 2);
    }

    /// <summary>The part of a viewport of a size that shows a scene camera's picture.</summary>
    public static Rect Frame(double width, double height)
    {
        double across = Math.Min(width, height * Gta6CameraView.Aspect), high = across / Gta6CameraView.Aspect;
        return new Rect((width - across) / 2, (height - high) / 2, across, high);
    }

    /// <summary>The scene's camera that sees what a viewport of a size has in its frame.</summary>
    public static Gta6CameraView Seen(this PerspectiveCamera camera, double width, double height)
    {
        var (right, up, forward) = Axes(camera);
        Vector3 x = ToVector(-right), y = ToVector(-forward), z = ToVector(up);
        var turn = Quaternion.CreateFromRotationMatrix(new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1));
        double field = 2 * Math.Atan(Frame(width, height).Height / width * Math.Tan(camera.FieldOfView * Degree / 2)) / Degree;
        return new Gta6CameraView(new Gta6Placement(ToVector((Vector3D)camera.Position), Quaternion.Normalize(turn)), (float)field);
    }

    /// <summary>The camera a viewport of a size needs to have in its frame what a scene's camera sees.</summary>
    public static PerspectiveCamera For(Gta6CameraView seen, double width, double height)
    {
        double field = 2 * Math.Atan(width / Frame(width, height).Height * Math.Tan(seen.FieldOfView * Degree / 2)) / Degree;
        var at = seen.Place.Position;
        return new PerspectiveCamera(new Point3D(at.X, at.Y, at.Z), new Vector3D(seen.Forward.X, seen.Forward.Y, seen.Forward.Z), new Vector3D(seen.Up.X, seen.Up.Y, seen.Up.Z), field);
    }

    static (Vector3D Right, Vector3D Up, Vector3D Forward) Axes(PerspectiveCamera camera)
    {
        var forward = camera.LookDirection;
        forward.Normalize();
        var right = Vector3D.CrossProduct(forward, camera.UpDirection);
        right.Normalize();
        return (right, Vector3D.CrossProduct(right, forward), forward);
    }

    static Vector3 ToVector(Vector3D way) => new((float)way.X, (float)way.Y, (float)way.Z);
}
