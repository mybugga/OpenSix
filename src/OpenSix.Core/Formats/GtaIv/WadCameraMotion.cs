using System.Numerics;

namespace OpenSix.Core.Formats.GtaIv;

public readonly record struct WadCameraFrame(Vector3 Position, Vector3 LookDirection, Vector3 UpDirection, float VerticalFieldOfView);

/// <summary>Samples the position, rotation and projection tracks of a GTA IV cutscene camera.</summary>
public sealed class WadCameraMotion
{
    readonly WadAnimation animation;
    readonly WadTrackSampler position, rotation, fieldOfView;
    readonly WadTrackSampler? control;

    WadCameraMotion(WadAnimation animation, WadTrackSampler position, WadTrackSampler rotation, WadTrackSampler fieldOfView,
        WadTrackSampler? control)
    {
        this.animation = animation;
        this.position = position;
        this.rotation = rotation;
        this.fieldOfView = fieldOfView;
        this.control = control;
    }

    public static WadCameraMotion? Bind(WadFile dictionary, WadAnimation animation)
    {
        var position = dictionary.FindSceneSampler(animation, 7, 3);
        var rotation = dictionary.FindSceneSampler(animation, 8, 4);
        var fieldOfView = dictionary.FindSceneSampler(animation, 136, 1);
        return position == null || rotation == null || fieldOfView == null ? null :
            new WadCameraMotion(animation, position, rotation, fieldOfView, dictionary.FindSceneSampler(animation, 144, 1));
    }

    public WadCameraFrame Sample(float elapsed)
    {
        if (!float.IsFinite(elapsed))
            throw new ArgumentOutOfRangeException(nameof(elapsed));
        bool interpolate = control == null ||
            WadSceneInterval.At(animation, elapsed, control).Read(control, interpolate: false).X == -1;

        var positionValue = Read(position);
        var rotationValue = Read(rotation);
        float fov = Read(fieldOfView).X;
        if (!(fov > 0 && fov < 180))
            throw new InvalidDataException("The cutscene camera has an invalid field of view.");
        if (!(rotationValue.LengthSquared() > 0))
            throw new InvalidDataException("The cutscene camera has an invalid rotation.");

        // The native RH view builds its back vector from -Y and derives the final up axis from the -Z input.
        var matrix = Matrix4x4.CreateFromQuaternion(new Quaternion(rotationValue.X, rotationValue.Y, rotationValue.Z, rotationValue.W));
        var back = Normal(Vector3.TransformNormal(-Vector3.UnitY, matrix));
        var right = Vector3.Cross(back, Vector3.TransformNormal(-Vector3.UnitZ, matrix));
        var up = Normal(Vector3.Cross(back, right));
        return new WadCameraFrame(new Vector3(positionValue.X, positionValue.Y, positionValue.Z), -back, up, fov);

        Vector4 Read(WadTrackSampler track)
        {
            var value = WadSceneInterval.At(animation, elapsed, track).Read(track, interpolate);
            if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z) || !float.IsFinite(value.W))
                throw new InvalidDataException("A cutscene camera sample contains a non-finite value.");
            return value;
        }
    }

    static Vector3 Normal(Vector3 value)
    {
        float length = value.Length();
        return length > 0 && float.IsFinite(length) ? value / length :
            throw new InvalidDataException("The cutscene camera has an invalid direction.");
    }
}
