using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Viewers;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    bool TryOpenOrbisFragment(BrowserNode node)
    {
        try
        {
            if (!IsOrbisFragment(node))
                return false;
            var viewer = new ModelViewerWindow(node.Name, ReadOrbisFragment(node), OrbisDrawableTextures(node), settings)
            {
                Owner = Application.Current.MainWindow,
            };
            viewer.Show();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or OverflowException)
        {
            StatusMessage = $"Can't open {node.Name}. {error.Message}";
        }
        return true;
    }

    bool TryPreviewOrbisFragment(BrowserNode node, string summary)
    {
        if (node.Size is not < 64 * 1024 * 1024 || !IsOrbisFragment(node))
            return false;
        var file = ReadOrbisFragment(node);
        var image = file.Drawable.EmbeddedTextures?.Textures.FirstOrDefault();
        if (image != null)
            PreviewImage = Thumbnail(image, 256);
        var lines = new List<string> { summary, "", DescribeOrbisGeometry(file.Drawable), $"{file.Drawable.Parts.Count:N0} displayable child models" };
        lines.AddRange(file.Drawable.Parts.Select(part => DescribeOrbisGeometry(part.Drawable)));
        if (file.Drawable.DamagedDrawable is { } damaged)
            lines.Add(DescribeOrbisGeometry(damaged));
        if (file.Drawable.DamagedParts.Count > 0)
            lines.Add($"{file.Drawable.DamagedParts.Count:N0} damaged child models");
        if (file.PhysicsLods.Count > 1 || file.PhysicsLods.FirstOrDefault()?.Number > 1)
            lines.Add($"Physics LODs {string.Join(", ", file.PhysicsLods.Select(level => level.Number))}");
        int collisionCount = file.PhysicsLods.Sum(level => level.Collisions.Count + level.DamagedCollisions.Count);
        if (collisionCount > 0)
            lines.Add($"{collisionCount:N0} stored collision {(collisionCount == 1 ? "bound" : "bounds")}");
        lines.AddRange(file.Issues);
        PreviewText = string.Join('\n', lines);
        return true;
    }

    bool IsOrbisFragment(BrowserNode node) => IsOrbisResource(node, ".oft", ".yft", OrbisFragmentFile.ResourceVersion);

    static OrbisFragmentFile ReadOrbisFragment(BrowserNode node) => OrbisFragmentFile.Load(ReadBytes(node)
        ?? throw new InvalidDataException("The PlayStation 4 fragment data is unavailable."), node.Name);
}
