using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenSix.Core.Formats.GtaIv;

namespace OpenSix.App.Viewers;

internal sealed record IvCutsceneCamcorderTextures(BitmapSource? Background, BitmapSource? Record,
    BitmapSource? Meter, BitmapSource? Battery)
{
    public static IvCutsceneCamcorderTextures? Load(string gameFolder)
    {
        string path = Path.Combine(gameFolder, "pc", "textures", "cutscene.wtd");
        if (!File.Exists(path))
            return null;
        var textures = new TextureLookup([]);
        try
        {
            textures.Add(WtdTextureDictionary.Load(File.ReadAllBytes(path)).Dictionary);
        }
        catch (Exception error) when (IvCutsceneWindow.IsPreviewError(error))
        {
            return null;
        }
        var background = Find("camcorder_background");
        var record = Find("camcorder_rec");
        var meter = Find("camcorder_meter");
        var battery = Find("camcorder_battery");
        return background == null && record == null && meter == null && battery == null ? null :
            new IvCutsceneCamcorderTextures(background, record, meter, battery);

        BitmapSource? Find(string name)
        {
            try { return textures.Find(name); }
            catch (Exception error) when (IvCutsceneWindow.IsPreviewError(error)) { return null; }
        }
    }
}

public partial class ModelViewerWindow
{
    Grid? cutsceneCamcorderOverlay;
    IReadOnlyList<IvCutsceneCamcorderCue> camcorderCues = [];
    TimeSpan camcorderSectionStart;

    internal void ConfigureCutsceneCamcorder(IReadOnlyList<IvCutsceneCamcorderCue> cues,
        IvCutsceneCamcorderTextures textures, TimeSpan startTime)
    {
        camcorderCues = cues;
        camcorderSectionStart = startTime;
        var overlay = new Grid { ClipToBounds = true, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(overlay, "Camcorder overlay");
        if (textures.Background is { } background)
        {
            var viewfinder = new Image { Source = background, Stretch = Stretch.Uniform };
            AutomationProperties.SetName(viewfinder, "Camcorder viewfinder");
            overlay.Children.Add(viewfinder);
        }
        AddIndicator(textures.Record, "Recording indicator", HorizontalAlignment.Left, VerticalAlignment.Top, 42);
        AddIndicator(textures.Battery, "Battery indicator", HorizontalAlignment.Right, VerticalAlignment.Top, 32);
        AddIndicator(textures.Meter, "Camcorder meter", HorizontalAlignment.Right, VerticalAlignment.Bottom, 92);

        var content = new Grid();
        ViewportHost.Child = null;
        content.Children.Add(Viewport);
        content.Children.Add(overlay);
        ViewportHost.Child = content;
        cutsceneCamcorderOverlay = overlay;
        UpdateCutsceneCamcorder();

        void AddIndicator(BitmapSource? source, string name, HorizontalAlignment horizontal, VerticalAlignment vertical, double width)
        {
            if (source == null)
                return;
            var image = new Image
            {
                Source = source, Width = width, Stretch = Stretch.Uniform, Margin = new Thickness(16),
                HorizontalAlignment = horizontal, VerticalAlignment = vertical,
            };
            AutomationProperties.SetName(image, name);
            overlay.Children.Add(image);
        }
    }

    void UpdateCutsceneCamcorder()
    {
        if (cutsceneCamcorderOverlay == null)
            return;
        // The camcorder ranges use the cumulative millisecond clock, even when playback is silent.
        double elapsed = Math.Truncate(camcorderSectionStart.TotalMilliseconds + Transport.Position * 1000);
        bool showing = cutsceneCameraHasPose && ReferenceEquals(Viewport.Camera, cutsceneCamera) &&
            camcorderCues.Any(cue => cue.Contains(elapsed));
        cutsceneCamcorderOverlay.Visibility = showing ? Visibility.Visible : Visibility.Collapsed;
    }
}
