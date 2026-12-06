using System.IO;
using System.Windows.Controls;
using OpenSix.App.Services;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Imaging;
using Microsoft.Win32;

namespace OpenSix.App.Viewers;

public partial class ModelViewerWindow
{
    internal ModelViewerWindow(string fileName, GtaIvParticleEffectsFile file, byte[] source, AppSettings settings)
        : this(fileName, file.Models.Select(model => model.Drawable).ToArray(), new TextureLookup([]), settings,
            particleEffects: null, sharedTextures: file.Textures, particleContainer: true)
    {
        if (file.Issues.Count > 0)
            Status.ToolTip = string.Join(Environment.NewLine, file.Issues);
        if (file.Models.Count == 0)
        {
            Status.Content = "This particle effects library has no displayable models or textures.";
            return;
        }

        var menu = Drawables.ContextMenu!;
        var export = new MenuItem { Header = "Export model as ODR…" };
        menu.Items.Add(export);
        menu.Opened += (_, _) => export.IsEnabled = SelectedEntry != null;
        export.Click += (_, _) =>
        {
            if (SelectedEntry is not { } entry)
                return;
            var model = file.Models.Single(candidate => ReferenceEquals(candidate.Drawable, entry.Drawable));
            var dialog = new SaveFileDialog
            {
                FileName = model.Drawable.Name + ".odr",
                Filter = "GTA IV openFormats drawable (*.odr)|*.odr",
                DefaultExt = ".odr",
                AddExtension = true,
            };
            if (dialog.ShowDialog(this) == true)
                ExportIvParticleModel(dialog.FileName, source, model.Hash);
        };
    }

    void ExportIvParticleModel(string path, byte[] source, uint hash)
    {
        try
        {
            TextureImageFormat format = Enum.IsDefined(settings.OpenFormatsTextureExportFormat)
                ? settings.OpenFormatsTextureExportFormat : TextureImageFormat.Dds;
            GtaIvParticleEffectsFile.ExportModel(path, source, hash, format, TextureFileImages.Encode);
            Status.Content = $"Exported {Path.GetFileName(path)}.";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or NotSupportedException or OverflowException or ArgumentException)
        {
            Status.Content = $"Couldn't export the particle model. {error.Message}";
        }
    }
}
