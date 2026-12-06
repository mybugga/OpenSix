using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenSix.App.Services;

namespace OpenSix.App;

/// <summary>
/// The startup screen, laid out as OpenIV's preloader (TPreloaderWindow, 600 × 154): the logo across the top, a loading
/// line with a marquee bar, and the game platform and app version along the bottom.
/// </summary>
sealed class SplashWindow : Window
{
    readonly TextBlock gamePlatform;

    public SplashWindow()
    {
        Title = "OpenSix";
        Width = 600;
        Height = 154;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true;
        Topmost = false;
        FontFamily = new FontFamily("Tahoma");
        FontSize = 11;
        BorderThickness = new Thickness(1);
        SetResourceReference(BorderBrushProperty, "AppBorderBrush");
        SetResourceReference(BackgroundProperty, "AppSurfaceBrush");
        SetResourceReference(ForegroundProperty, "AppTextBrush");

        // appLogo: 48 pixels high, centred, and the window is dragged by it.
        var logo = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Height = 48, Margin = new Thickness(0, 3, 0, 0) };
        logo.Children.Add(new Image
        {
            Source = new BitmapImage(new Uri("pack://application:,,,/OpenSix.App;component/Assets/Logo.png", UriKind.Absolute)),
            Width = 48, Height = 48,
        });
        logo.Children.Add(new TextBlock
        {
            Text = "OpenSix", FontFamily = new FontFamily("Segoe UI Light"), FontSize = 34, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, -4, 0, 0),
        });
        logo.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                DragMove();
        };

        // paneLoading: the 19-pixel Tahoma line over a marquee progress bar with 8-pixel sides.
        var loading = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        loading.Children.Add(new TextBlock { Text = "Loading...", FontSize = 19, Height = 30, Padding = new Thickness(8, 3, 8, 0) });
        var progress = new ProgressBar { IsIndeterminate = true, Height = 17, Margin = new Thickness(8, 3, 8, 0) };
        // Fluent would draw the bar in the Windows accent colour; the dark palette keeps its own blue.
        if (App.IsDark)
        {
            progress.Height = 4;
            progress.Margin = new Thickness(8, 10, 8, 0);
            progress.SetResourceReference(ForegroundProperty, "ListSelectedBorderBrush");
            progress.SetResourceReference(BackgroundProperty, "TrackRailBrush");
        }
        loading.Children.Add(progress);

        // paneStatus: 37 pixels, the game platform on the left and the version on the right.
        var status = new DockPanel { Height = 37, LastChildFill = false };
        status.SetResourceReference(Panel.BackgroundProperty, "DialogFooterBrush");
        var version = ReleaseUpdates.CurrentVersion;
        var appVersion = new TextBlock { Text = $"Version {version.Major}.{version.Minor} (Build {version.Build})", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        appVersion.SetResourceReference(TextBlock.ForegroundProperty, "AppMutedTextBrush");
        DockPanel.SetDock(appVersion, Dock.Right);
        gamePlatform = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        gamePlatform.SetResourceReference(TextBlock.ForegroundProperty, "AppMutedTextBrush");
        DockPanel.SetDock(gamePlatform, Dock.Left);
        status.Children.Add(appVersion);
        status.Children.Add(gamePlatform);

        var root = new DockPanel();
        DockPanel.SetDock(logo, Dock.Top);
        DockPanel.SetDock(status, Dock.Bottom);
        root.Children.Add(logo);
        root.Children.Add(status);
        root.Children.Add(loading);
        Content = root;
    }

    /// <summary>
    /// Lets the splash lay out and draw while startup keeps the UI thread busy: a frame runs until a Background-priority
    /// item, which comes after layout and rendering.
    /// </summary>
    public void Paint()
    {
        var frame = new DispatcherFrame();
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    /// <summary>Names the game being opened, as OpenIV's lbGamePlatform does ("Grand Theft Auto V (PC)").</summary>
    public void ShowGame(GameInstallation game) => gamePlatform.Text = $"{game.Title} ({game.Platform})";
}
