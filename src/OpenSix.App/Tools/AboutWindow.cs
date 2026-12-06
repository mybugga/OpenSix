using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using OpenSix.App.Services;

namespace OpenSix.App.Tools;

/// <summary>
/// The About window in OpenIV's 520 by 480 layout: the product name on a black banner, version and build date, links to
/// the third-party notices and debug information shown in place, and a Close button.
/// </summary>
public sealed class AboutWindow : Window
{
    readonly ContentControl page = new();
    readonly Border home;

    public AboutWindow()
    {
        Title = "About OpenSix";
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        SetResourceReference(BackgroundProperty, "DialogFooterBrush");

        var banner = new Border
        {
            Height = 110,
            Background = Brushes.Black,
            Child = new TextBlock
            {
                Text = "OpenSix", FontFamily = new FontFamily("Segoe UI Light"), FontSize = 92, Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -14, 0, 0),
            },
        };
        var version = ReleaseUpdates.CurrentVersion;
        var info = new StackPanel { Margin = new Thickness(33, 24, 33, 0) };
        info.Children.Add(Line("OpenSix with openFormats", FontWeights.SemiBold));
        info.Children.Add(Line($"Version {version.Major}.{version.Minor} (Build {version.Build}; Date {BuildDate():yyyy-MM-dd})"));
        info.Children.Add(Line("Developed by OpenSix contributors."));
        info.Children.Add(Link("Third party", () => ShowText("Third party", ThirdPartyNotices()), new Thickness(0, 14, 0, 0)));
        info.Children.Add(Link("Debug information", () => ShowText("Debug information", DebugInformation())));
        home = new Border { Child = info };
        page.Content = home;

        var close = new Button { Content = "Close", Width = 90, Height = 32, FontSize = 15, IsCancel = true, IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => Close();
        var footer = new DockPanel { Margin = new Thickness(33, 0, 16, 16), Height = 32 };
        DockPanel.SetDock(close, Dock.Right);
        footer.Children.Add(close);

        Content = new DockPanel
        {
            Width = 520,
            Height = 480,
            Children = { Docked(banner, Dock.Top), Docked(footer, Dock.Bottom), page },
        };
    }

    static TextBlock Line(string text, FontWeight? weight = null) =>
        new() { Text = text, FontSize = 16, FontWeight = weight ?? FontWeights.Normal, Margin = new Thickness(0, 0, 0, 3) };

    static TextBlock Link(string text, Action open, Thickness? margin = null)
    {
        var link = new Hyperlink(new Run(text)) { TextDecorations = null };
        link.SetResourceReference(TextElement.ForegroundProperty, "AppInfoTextBrush");
        link.Click += (_, _) => open();
        return new TextBlock(link) { FontSize = 15, Margin = margin ?? new Thickness(0, 6, 0, 0) };
    }

    /// <summary>Shows a page of text in place of the summary, with a link back, as OpenIV's About pages do.</summary>
    void ShowText(string heading, string text)
    {
        var body = new DockPanel { Margin = new Thickness(33, 16, 24, 8) };
        var back = Link("Back", () => page.Content = home, new Thickness(0, 6, 0, 0));
        DockPanel.SetDock(back, Dock.Bottom);
        var title = Line(heading, FontWeights.SemiBold);
        DockPanel.SetDock(title, Dock.Top);
        body.Children.Add(back);
        body.Children.Add(title);
        body.Children.Add(new TextBox
        {
            Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Consolas"), FontSize = 11,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, BorderThickness = new Thickness(1),
        });
        page.Content = body;
    }

    static string ThirdPartyNotices()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.md");
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"The third-party notices could not be read from {path}. {e.Message}";
        }
    }

    static string DebugInformation() =>
        $"OpenSix {ReleaseUpdates.CurrentVersion}\n" +
        $"Build date: {BuildDate():yyyy-MM-dd}\n" +
        $"Runtime: {RuntimeInformation.FrameworkDescription}\n" +
        $"Operating system: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})\n" +
        $"Location: {AppContext.BaseDirectory}";

    static DateTime BuildDate()
    {
        string location = Assembly.GetExecutingAssembly().Location;
        return location.Length > 0 && File.Exists(location) ? File.GetLastWriteTime(location) : DateTime.Today;
    }

    static UIElement Docked(UIElement element, Dock dock)
    {
        DockPanel.SetDock(element, dock);
        return element;
    }
}
