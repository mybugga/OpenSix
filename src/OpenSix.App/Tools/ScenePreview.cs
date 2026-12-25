using System.Numerics;
using System.Windows.Media.Media3D;
using OpenSix.App.Viewers;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App.Tools;

/// <summary>Shows the peds and objects of an animation project in a viewport, as the project has them at each time.</summary>
/// <param name="current">The scene of the project as it is at the moment: undo and edits make new ones.</param>
/// <param name="looks">Lucia (true) and Jason.</param>
sealed class ScenePreview(AnimatedModelViewport view, Func<Gta6Scene> current, Gta6SceneAssets assets, IReadOnlyDictionary<bool, AnimationModel> looks)
{
    // What a companion was built for: another one is needed when any of it changes.
    sealed record Look(string Name, bool Female, Gta6ObjectKind? Kind, string? Model, Vector3 Size, bool SeeThrough, bool MovesParts);

    readonly Dictionary<Look, SceneCompanion> companions = [];
    Look[] shown = [];
    // The ped that is the viewport's own model.
    (string Name, bool Female)? first;

    /// <summary>Takes over who and what is in the scene, when they are others than those shown.</summary>
    public void Show()
    {
        var project = current().Project;
        var ped = project.Peds[0];
        if (first != (ped.Name, ped.Female))
        {
            first = (ped.Name, ped.Female);
            view.ShowModel(looks[ped.Female]);
            view.SetMotion(Motion(ped.Name, ped.Female));
        }
        Look[] wanted = [.. project.Peds.Skip(1).Select(other => new Look(other.Name, other.Female, null, null, default, false, false)),
            .. project.Objects.Select(thing => new Look(thing.Name, false, thing.Kind, thing.Model, thing.Kind == Gta6ObjectKind.Box ? thing.Size : default, project.IsUsed(thing), assets.Model(thing).Parts.Moved(thing).Any()))];
        if (wanted.SequenceEqual(shown))
            return;
        shown = wanted;
        foreach (var gone in companions.Keys.Except(wanted).ToArray())
            companions.Remove(gone);
        foreach (var look in wanted)
            if (!companions.ContainsKey(look))
                companions[look] = look.Kind == null ? new SceneCompanion(looks[look.Female], Motion(look.Name, look.Female), null, false) : Companion(look, project.Object(look.Name)!);
        view.SetCompanions([.. wanted.Select(look => companions[look])]);
    }

    ModelViewerWindow.VehiclePose.ReadLocalPose Motion(string name, bool female) => (elapsed, pose) =>
    {
        // Until the preview follows a change of the project, it may have no such ped.
        var scene = current();
        if (scene.Project.Ped(name) is not { } ped || ped.Female != female)
            return;
        float frame = elapsed * scene.Project.FramesPerSecond;
        scene.Pose(ped, frame, pose);
        Gta6Scene.Stand(scene.Place(ped, frame), assets.Skeleton(female), pose);
    };

    SceneCompanion Companion(Look look, Gta6SceneObject built)
    {
        var model = assets.Model(built);
        var companion = new AnimationModel(look.Name, model.Drawables, MainViewModel.Gta6ModelTextures(look.Name, model.Sources, null), model.Skeleton);
        var last = Matrix3D.Identity;
        ModelViewerWindow.VehiclePose.ReadLocalPose? parts = !look.MovesParts ? null : (elapsed, pose) =>
        {
            var project = current().Project;
            if (project.Object(look.Name) is { } thing)
                model.Parts.Pose(thing, elapsed * project.FramesPerSecond, pose);
        };
        return new SceneCompanion(companion, parts, seconds =>
        {
            var scene = current();
            if (scene.Project.Object(look.Name) is not { } thing)
                return last;
            var place = scene.Place(thing, (float)(seconds * scene.Project.FramesPerSecond)).Apply(new Gta6Placement(Vector3.Zero, Gta6SceneModel.Facing));
            return last = ModelViewerWindow.ToMatrix3D(Matrix4x4.CreateFromQuaternion(place.Turn) * Matrix4x4.CreateTranslation(place.Position));
        }, look.SeeThrough);
    }
}
