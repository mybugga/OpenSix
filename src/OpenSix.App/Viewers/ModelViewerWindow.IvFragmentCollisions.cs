using System.Windows.Controls;
using System.Windows.Media.Media3D;
using OpenSix.Core.Formats.GtaIv;

namespace OpenSix.App.Viewers;

public partial class ModelViewerWindow
{
    WftCollisionData? ivFragmentCollisions;
    bool showIvFragmentCollisions;
    readonly Dictionary<WftCollisionPart, Model3DGroup> ivFragmentBoundMeshes = [];

    internal void ConfigureIvFragmentCollisions(WftCollisionData collisions)
    {
        if (collisions.Root != null || collisions.RootError != null)
        {
            var inspect = new MenuItem { Header = "Inspect root collision…", IsEnabled = collisions.Root != null, ToolTip = collisions.RootError };
            ToolTipService.SetShowOnDisabled(inspect, true);
            inspect.Click += (_, _) =>
            {
                if (collisions.Root is { } root)
                    new SpatialViewerWindow($"{Current?.Name} · root collision", root, settings) { Owner = this }.Show();
            };
            DisplayMenu.Items.Add(inspect);
        }

        if (collisions.Intact.Count == 0 && collisions.Damaged.Count == 0 && collisions.Unreadable == 0)
            return;
        ivFragmentCollisions = collisions;
        var option = new MenuItem { Header = "Collision bounds", IsCheckable = true };
        option.Click += (_, _) =>
        {
            showIvFragmentCollisions = option.IsChecked;
            BuildScene(resetCamera: true);
        };
        DisplayMenu.Items.Add(option);
    }

    void ShowIvFragmentCollisions(bool resetCamera)
    {
        if (Current is not { } model || ivFragmentCollisions is not { } collisions)
            return;
        var scene = new Model3DGroup();
        var parts = damagedView ? model.DamagedParts : model.Parts;
        foreach (var collision in damagedView ? collisions.Damaged : collisions.Intact)
        {
            if (parts.Find(part => part.SourceIndex == collision.SourceIndex) is { } part && fragmentVisibility?.Includes(part) == false)
                continue;
            if (!ivFragmentBoundMeshes.TryGetValue(collision, out var mesh))
            {
                mesh = SpatialGeometry.FromCollision(collision.Bound, collision.Transform).Model;
                ivFragmentBoundMeshes.Add(collision, mesh);
            }
            scene.Children.Add(mesh);
        }
        ShowSceneGeometry(scene);
        overlays.SetScene(scene);
        if (resetCamera)
            FrameVisible();
        Status.Content = $"{model.Name}   {(damagedView ? "Damaged" : "Intact")} collision   {scene.Children.Count:N0} visible bounds" +
            (collisions.Unreadable > 0 ? $"   {collisions.Unreadable:N0} unreadable bounds" : "");
    }
}
