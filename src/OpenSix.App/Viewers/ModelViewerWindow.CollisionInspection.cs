using System.Windows.Controls;

namespace OpenSix.App.Viewers;

public partial class ModelViewerWindow
{
    void ConfigureCollisionInspection()
    {
        if (Current is not { CollisionEntries.Count: > 0 } model)
            return;

        var inspect = new MenuItem { Header = "Inspect collision bounds" };
        foreach (var entry in model.CollisionEntries)
        {
            var item = new MenuItem { Header = entry.Name, IsEnabled = entry.Bound != null, ToolTip = entry.Error };
            ToolTipService.SetShowOnDisabled(item, true);
            item.Click += (_, _) =>
            {
                if (entry.Bound is { } bound)
                    new SpatialViewerWindow($"{model.Name} · {entry.Name}", bound, settings) { Owner = this }.Show();
            };
            inspect.Items.Add(item);
        }
        DisplayMenu.Items.Add(inspect);
    }
}
