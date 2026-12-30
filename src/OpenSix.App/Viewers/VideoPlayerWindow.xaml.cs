using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenSix.Core.Animation;
using OpenSix.Core.Media;

namespace OpenSix.App.Viewers;

/// <summary>
/// Plays a Bink 2 video with the shared transport bar: the bar keeps the clock, and each position it reports is shown
/// as the frame at that time. The soundtrack plays while the video runs forward at normal speed.
/// </summary>
public partial class VideoPlayerWindow : Window
{
    readonly Bink2Video video;
    readonly string? temporaryFile;
    readonly WriteableBitmap bitmap;
    readonly byte[] pixels;
    readonly int stride;
    int shown = -1;

    /// <param name="temporaryFile">A copy made for the library to read, deleted when the window closes.</param>
    public VideoPlayerWindow(string fileName, Bink2Video video, string? temporaryFile)
    {
        this.video = video;
        this.temporaryFile = temporaryFile;
        InitializeComponent();
        Title = $"{fileName} - {video.Width} × {video.Height}, {video.FrameRate:0.##} fps";
        stride = video.Width * 4;
        pixels = new byte[stride * video.Height];
        bitmap = new WriteableBitmap(video.Width, video.Height, 96, 96, PixelFormats.Bgr32, null);
        Picture.Source = bitmap;
        Transport.SetTimeline(fileName, AnimationTimeline.FromFrameRate(video.Duration, video.FrameRate));
        Transport.PositionChanged += position => ShowFrame(Transport.Timeline.FrameAt(position));
        Transport.PlayingChanged += _ => UpdateSound();
        Transport.SpeedChanged += _ => UpdateSound();
        Transport.Seeked += UpdateSound;
        ShowFrame(0);
        if (!ViewerPair.OpensOriginal)
            Loaded += (_, _) => Transport.Play();
        Closed += (_, _) =>
        {
            Transport.Pause();
            video.Dispose();
            if (temporaryFile != null)
                TryDelete(temporaryFile);
        };
    }

    void ShowFrame(int frame)
    {
        if (frame == shown)
            return;
        video.DecodeFrame(frame, pixels, stride);
        bitmap.WritePixels(new Int32Rect(0, 0, video.Width, video.Height), pixels, stride, 0);
        shown = frame;
    }

    // Bink plays the soundtrack as frames are decoded, so it is heard only while the video runs forward at 1×.
    void UpdateSound()
    {
        bool audible = Transport.IsPlaying && Transport.Direction > 0 && Transport.Speed == 1;
        video.SetSound(audible);
        video.SetPaused(!audible);
    }

    static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
