using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Viewers;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    bool TryOpenXenonFragment(BrowserNode node)
    {
        if (!IsXenonFragment(node))
            return false;
        var viewer = new ModelViewerWindow(node.Name, ReadXenonFragment(node), XenonDrawableTextures(node), settings)
        {
            Owner = Application.Current.MainWindow,
        };
        viewer.Show();
        return true;
    }

    bool TryPreviewXenonFragment(BrowserNode node, string summary)
    {
        if (!IsXenonFragment(node))
            return false;
        var file = ReadXenonFragment(node);
        if (file.Drawable.EmbeddedTextures?.Textures.FirstOrDefault() is { } texture)
            PreviewImage = Thumbnail(texture, 256);
        var lines = new List<string> { summary, "", DescribeXenonGeometry(file.Drawable) };
        if (file.ClothPart is { } cloth)
            lines.Add($"Cloth geometry · {DescribeXenonGeometry(cloth.Drawable)}");
        if (file.PhysicsLods.Count > 1)
        {
            string levels = string.Join(", ", file.PhysicsLods.Select(level => level.Number));
            lines.Add($"Physics LODs {levels} · Opens at {file.DefaultPhysicsLod?.Number}");
        }
        if (file.Drawable.Parts.Count > 0)
        {
            int count = file.Drawable.Parts.Count;
            lines.Add($"{count:N0} intact child {(count == 1 ? "model" : "models")}");
            lines.AddRange(file.Drawable.Parts.Select(part => DescribeXenonGeometry(part.Drawable)));
        }
        if (file.Drawable.DamagedParts.Count > 0)
        {
            int count = file.Drawable.DamagedParts.Count;
            lines.Add($"{count:N0} damaged child {(count == 1 ? "model" : "models")}");
            lines.AddRange(file.Drawable.DamagedParts.Select(part => DescribeXenonGeometry(part.Drawable)));
        }
        if (file.RootCollision is { } bound)
            lines.Add($"Root collision · {bound.Type}");
        if (file.ChildCollisions.Count > 0)
        {
            int count = file.ChildCollisions.Count;
            lines.Add($"{count:N0} child collision {(count == 1 ? "bound" : "bounds")}");
        }
        lines.AddRange(file.Issues);
        PreviewText = string.Join('\n', lines);
        return true;
    }

    bool IsXenonFragment(BrowserNode node)
    {
        string extension = Path.GetExtension(node.Name).ToLowerInvariant();
        return IsXenonResource(node, extension == ".xft", extension == ".yft", XenonFragmentFile.ResourceVersion);
    }

    static XenonFragmentFile ReadXenonFragment(BrowserNode node) => XenonFragmentFile.Load(ReadBytes(node)
        ?? throw new InvalidDataException("The Xbox 360 fragment data is unavailable."), node.Name);
}
