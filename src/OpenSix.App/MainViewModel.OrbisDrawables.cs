using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Viewers;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    bool TryOpenOrbisDrawable(BrowserNode node)
    {
        try
        {
            if (!IsOrbisDrawable(node))
                return false;
            var file = ReadOrbisDrawable(node);
            Window viewer = file.Drawables.Count > 0
                ? new ModelViewerWindow(node.Name, file, OrbisDrawableTextures(node), settings)
                : new TextViewerWindow(settings, node.Name, [], hex: false, contentKind: "GTA V PlayStation 4 drawable",
                    displayText: DescribeOrbisDrawables(file), textExportName: node.Name + ".txt");
            viewer.Owner = Application.Current.MainWindow;
            viewer.Show();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or OverflowException)
        {
            StatusMessage = $"Can't open {node.Name}. {error.Message}";
        }
        return true;
    }

    bool TryPreviewOrbisDrawable(BrowserNode node, string summary)
    {
        if (node.Size is not < 64 * 1024 * 1024 || !IsOrbisDrawable(node))
            return false;
        var file = ReadOrbisDrawable(node);
        var thumbnail = file.Drawables.SelectMany(drawable => drawable.EmbeddedTextures?.Textures ?? []).FirstOrDefault();
        if (thumbnail != null)
            PreviewImage = Thumbnail(thumbnail, 256);
        PreviewText = summary + "\n\n" + DescribeOrbisDrawables(file);
        return true;
    }

    TextureLookup OrbisDrawableTextures(BrowserNode node)
    {
        string baseName = Path.GetFileNameWithoutExtension(node.Name);
        bool pcTextureNames = node is ArchiveFileNode || Game?.ArchivePlatform == Rpf7Platform.PlayStation4;
        var candidates = (node.Parent?.Children ?? [])
            .Where(candidate => candidate.Name.EndsWith(".otd", StringComparison.OrdinalIgnoreCase) ||
                pcTextureNames && candidate.Name.EndsWith(".ytd", StringComparison.OrdinalIgnoreCase))
            .OrderBy(candidate => Path.GetFileNameWithoutExtension(candidate.Name).Equals(baseName, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .Select(candidate => (candidate.Name, (Func<byte[]>)(() => ReadBytes(candidate) ?? [])));
        return new TextureLookup(candidates, bytes => OrbisTextureDictionary.Load(bytes).Dictionary);
    }

    bool IsOrbisDrawable(BrowserNode node) =>
        IsOrbisResource(node, ".odr", ".ydr", OrbisDrawableFile.ResourceVersion) ||
        IsOrbisResource(node, ".odd", ".ydd", OrbisDrawableFile.ResourceVersion);

    static OrbisDrawableFile ReadOrbisDrawable(BrowserNode node) => OrbisDrawableFile.Load(ReadBytes(node)
        ?? throw new InvalidDataException("The PlayStation 4 drawable data is unavailable."), node.Name);

    static string DescribeOrbisDrawables(OrbisDrawableFile file)
    {
        var lines = new List<string> { $"{file.Drawables.Count:N0} displayable drawables" };
        foreach (var drawable in file.Drawables)
        {
            lines.Add(DescribeOrbisGeometry(drawable));
            if (file.CollisionBounds.TryGetValue(drawable, out var bound))
                lines.Add(DescribeOrbisDrawableCollision(bound));
        }
        lines.AddRange(file.Issues);
        return string.Join('\n', lines);
    }

    static string DescribeOrbisDrawableCollision(CollisionBound bound) => bound.Type switch
    {
        CollisionBoundType.Composite => $"Collision {bound.Type} · {bound.Children.Count:N0} child {(bound.Children.Count == 1 ? "bound" : "bounds")}",
        CollisionBoundType.Geometry or CollisionBoundType.Bvh => $"Collision {bound.Type} · {bound.Vertices.Count:N0} vertices · {bound.Polygons.Count:N0} polygons",
        _ => $"Collision {bound.Type}",
    };

    static string DescribeOrbisGeometry(Drawable drawable)
    {
        var geometries = drawable.Lods.SelectMany(lod => lod);
        string description = $"{drawable.Name}  {geometries.Sum(geometry => (long)geometry.Indices.Length / 3):N0} triangles across LODs";
        return geometries.Any(geometry => geometry.HasPackedBoneWeights) ? description + " · Skinned geometry (bind pose)" : description;
    }
}
