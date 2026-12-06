using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Viewers;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    bool TryOpenXenonParticleEffects(BrowserNode node)
    {
        try
        {
            if (!IsXenonParticleEffects(node))
                return false;
            var file = ReadXenonParticles(node);
            Window viewer;
            if (file.Drawables.Count > 0)
                viewer = new ModelViewerWindow(node.Name, file, settings);
            else if (file.Textures is { Dictionary.Textures.Count: > 0 } textures)
                viewer = new TextureViewerWindow(node.Name, textures.Dictionary, null, settings,
                    readOnlyGame: "GTA V Xbox 360 particle textures", issues: file.Issues);
            else
                viewer = new TextViewerWindow(settings, node.Name, [], hex: false,
                    contentKind: "GTA V Xbox 360 particle effects", displayText: DescribeXenonParticles(file),
                    textExportName: node.Name + ".txt");
            viewer.Owner = Application.Current.MainWindow;
            viewer.Show();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or NotSupportedException or OverflowException)
        {
            StatusMessage = $"Can't open {node.Name}. {error.Message}";
        }
        return true;
    }

    bool TryPreviewXenonParticleEffects(BrowserNode node, string summary)
    {
        if (node.Size is not < 64 * 1024 * 1024 || !IsXenonParticleEffects(node))
            return false;
        var file = ReadXenonParticles(node);
        if (file.Textures?.Dictionary.Textures.FirstOrDefault() is { } texture)
            PreviewImage = Thumbnail(texture, 256);
        PreviewText = summary + "\n\n" + DescribeXenonParticles(file);
        return true;
    }

    bool IsXenonParticleEffects(BrowserNode node)
    {
        string extension = Path.GetExtension(node.Name).ToLowerInvariant();
        return IsXenonResource(node, extension == ".xpt", extension == ".ypt", XenonParticleEffectsFile.ResourceVersion);
    }

    XenonParticleEffectsFile ReadXenonParticles(BrowserNode node) => XenonParticleEffectsFile.Load(ReadBytes(node)
        ?? throw new InvalidDataException("The Xbox 360 particle effects data is unavailable."), MetaNames.HashValue);

    static string DescribeXenonParticles(XenonParticleEffectsFile file)
    {
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(file.Name))
            lines.Add(file.Name);
        var textures = file.Textures?.Dictionary.Textures ?? [];
        lines.Add($"{textures.Count:N0} embedded {(textures.Count == 1 ? "texture" : "textures")}");
        lines.AddRange(textures.Select(texture => $"{texture.Name}  {texture.Width}×{texture.Height}  {texture.Format}  {texture.Levels} mip levels"));
        lines.Add($"{file.Drawables.Count:N0} displayable {(file.Drawables.Count == 1 ? "drawable" : "drawables")}");
        lines.AddRange(file.Drawables.Select(DescribeXenonGeometry));
        if (file.DrawableHashes.Count != file.Drawables.Count)
            lines.Add($"{file.DrawableHashes.Count:N0} stored drawable identifiers  {string.Join(", ", file.DrawableHashes.Select(hash => $"0x{hash:X8}"))}");
        lines.AddRange(file.Issues);
        return string.Join('\n', lines);
    }
}
