using System.IO;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace OpenSix.App.Viewers;

/// <summary>Another model shown with the viewport's own.</summary>
/// <param name="Motion">Its pose at a time, for one that moves by its bones.</param>
/// <param name="Place">Where the whole of it is at a time, for one that keeps its shape.</param>
/// <param name="SeeThrough">Whether what is in it shows, as a driver in a car.</param>
internal sealed record SceneCompanion(AnimationModel Model, ModelViewerWindow.VehiclePose.ReadLocalPose? Motion, Func<double, Matrix3D>? Place, bool SeeThrough);

public partial class AnimatedModelViewport
{
    static readonly Material GlassMaterial = Glass();

    sealed record ShownCompanion(SceneCompanion Companion, Model3DGroup Group, ModelViewerWindow.VehiclePose? Pose, MatrixTransform3D? Transform, int Vertices, int Triangles)
    {
        public void ShowTime(double seconds)
        {
            Pose?.Apply((float)seconds);
            if (Transform != null)
                Transform.Matrix = Companion.Place!(seconds);
        }
    }

    readonly List<ShownCompanion> companions = [];

    /// <summary>Shows other models with the viewport's own from now on. Those shown already are kept as they are.</summary>
    internal void SetCompanions(IReadOnlyList<SceneCompanion> shown)
    {
        var kept = companions.ToDictionary(companion => companion.Companion, ReferenceEqualityComparer.Instance);
        companions.Clear();
        // What is seen through is drawn last, over what is in it.
        companions.AddRange(shown.OrderBy(companion => companion.SeeThrough).Select(companion => kept.TryGetValue(companion, out var built) ? built : Build(companion)));
        ShowScene();
        if (!cameraMoved)
            FrameModel();
    }

    ShownCompanion Build(SceneCompanion companion)
    {
        var posed = companion.Motion == null ? null : new ModelViewerWindow.VehiclePose(companion.Model.Skeleton, companion.Motion);
        var (group, vertices, triangles) = BuildModel(companion.Model, posed, companion.SeeThrough ? GlassMaterial : null);
        var transform = companion.Place == null ? null : new MatrixTransform3D();
        if (transform != null)
            group.Transform = transform;
        return new ShownCompanion(companion, group, posed, transform, vertices, triangles);
    }

    void ShowCompanions(double seconds)
    {
        try
        {
            foreach (var companion in companions)
                companion.ShowTime(seconds);
        }
        catch (InvalidDataException error)
        {
            PoseFailed?.Invoke(error.Message);
        }
    }

    static MaterialGroup Glass()
    {
        var glass = new MaterialGroup { Children = { new DiffuseMaterial(FrozenBrush(Color.FromArgb(0x58, 0x9C, 0xB4, 0xD0))) } };
        glass.Freeze();
        return glass;
    }
}
