using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Viewers;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    bool TryOpenOrbisParticleEffects(BrowserNode node)
    {
        try
        {
            if (!IsOrbisResource(node, ".opt", ".ypt", OrbisParticleEffectsFile.ResourceVersion))
                return false;
            var file = ReadOrbisParticles(node);
            Window viewer;
            if (file.Drawables.Count > 0)
                viewer = new ModelViewerWindow(node.Name, file, settings);
            else if (file.Textures is { Dictionary.Textures.Count: > 0 } textures)
                viewer = new TextureViewerWindow(node.Name, textures.Dictionary, null, settings,
                    readOnlyGame: "GTA V PlayStation 4 particle textures", issues: textures.Issues);
            else
                viewer = new TextViewerWindow(settings, node.Name, [], hex: false,
                    contentKind: "GTA V PlayStation 4 particle effects",
                    displayText: DescribeOrbisParticles(file), textExportName: node.Name + ".txt");
            viewer.Owner = Application.Current.MainWindow;
            viewer.Show();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or OverflowException)
        {
            StatusMessage = $"Can't open {node.Name}. {error.Message}";
        }
        return true;
    }

    bool TryPreviewOrbisParticleEffects(BrowserNode node, string summary)
    {
        if (node.Size is not < 64 * 1024 * 1024 || !IsOrbisResource(node, ".opt", ".ypt", OrbisParticleEffectsFile.ResourceVersion))
            return false;
        var file = ReadOrbisParticles(node);
        if (file.Textures?.Dictionary.Textures.FirstOrDefault() is { } first)
            PreviewImage = Thumbnail(first, 256);
        PreviewText = summary + "\n\n" + DescribeOrbisParticles(file);
        return true;
    }

    static OrbisParticleEffectsFile ReadOrbisParticles(BrowserNode node) => OrbisParticleEffectsFile.Load(ReadBytes(node)
        ?? throw new InvalidDataException("The PlayStation 4 particle effects data is unavailable."));

    static string DescribeOrbisParticles(OrbisParticleEffectsFile file)
    {
        var textures = file.Textures?.Dictionary.Textures ?? [];
        var lines = new List<string> { $"{textures.Count:N0} embedded textures" };
        lines.AddRange(textures.Select(texture => $"{texture.Name}  {texture.Width}×{texture.Height}  {texture.Format}  {texture.Levels} mip levels"));
        if (file.Textures is { Issues.Count: > 0 } embedded)
            lines.AddRange(embedded.Issues);
        lines.Add("");
        lines.Add($"{file.DrawableHashes.Count:N0} embedded drawable identifiers");
        lines.AddRange(file.DrawableHashes.Select(hash => $"0x{hash:X8}"));
        if (file.Drawables.Count > 0)
        {
            lines.Add("");
            lines.Add($"{file.Drawables.Count:N0} displayable drawables");
            lines.AddRange(file.Drawables.Select(DescribeOrbisGeometry));
        }
        if (file.DrawableIssues.Count > 0)
            lines.AddRange(file.DrawableIssues);
        return string.Join('\n', lines);
    }
}
