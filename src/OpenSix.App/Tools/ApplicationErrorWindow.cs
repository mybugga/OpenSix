using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OpenSix.App.Services;

namespace OpenSix.App.Tools;

/// <summary>
/// OpenIV's application error window (TErrorWindow): a 700 by 540 blue page with a large ":(", the restart notice, the
/// error's time, type and message, report links, "Additional tools" and a Close button. As in OpenIV, closing it closes
/// OpenSix, since the error may have left the application in an unknown state.
/// </summary>
public sealed class ApplicationErrorWindow : Window
{
    const string SegoeUi = "Segoe UI";
    // OpenIV's form colour 11040286 (BGR 0xA8761E), and clMaroon for a link under the mouse.
    static readonly Brush PageBrush = Frozen(Color.FromRgb(0x1E, 0x76, 0xA8));
    static readonly Brush LinkHoverBrush = Frozen(Color.FromRgb(0x80, 0x00, 0x00));

    static ApplicationErrorWindow? shown;

    readonly string details;
    readonly bool fatal;

    ApplicationErrorWindow(Exception error, bool fatal)
    {
        this.fatal = fatal;
        DateTime time = DateTime.Now;
        string type = error.GetType().Name;
        string message = error.Message;
        string timeLine = Text("Ui.Error.Time") + time.ToString("G", CultureInfo.CurrentCulture);
        string typeLine = Text("Ui.Error.Type") + type;
        string messageLine = Text("Ui.Error.Message") + message;
        details = $"{timeLine}\r\n{typeLine}\r\n{messageLine}\r\n" +
                  (error.StackTrace != null || error.InnerException != null
                      ? $"{Text("Ui.Error.AdditionalInformation")}\r\n{error}"
                      : Text("Ui.Error.NoAdditionalInformation")) +
                  $"\r\nOpenSix {ReleaseUpdates.CurrentVersion}";
        SaveCrashLog(details, time);

        Title = Text("Ui.Error.Title");
        ResizeMode = ResizeMode.CanMinimize;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Tahoma");
        FontSize = 11;
        Background = PageBrush;

        var page = new StackPanel { Margin = new Thickness(62, 0, 8, 0), Width = 630 };
        page.Children.Add(Label(":(", 64, new Thickness(0)));
        page.Children.Add(Label(Text("Ui.Error.Heading"), 19, new Thickness(0, 6, 0, 0), height: 50));
        page.Children.Add(Label(timeLine, 16, new Thickness(0, 14, 0, 0)));
        var summary = Label($"{typeLine}\n{messageLine}", 16, new Thickness(0, 6, 0, 0), height: 52);
        summary.ToolTip = message;
        page.Children.Add(summary);

        // OpenIV's report links lead to its site and forums. OpenSix shows only the pages this build has addresses for.
        var reportLinks = new (ProjectLink Link, string Caption)[]
        {
            (ProjectLink.Website, Text("Ui.Error.Website")),
            (ProjectLink.Discussion, Text("Ui.Error.Forum")),
            (ProjectLink.BugReport, Text("Ui.Main.ReportBug")),
        }.Where(entry => ProjectLinks.IsAvailable(entry.Link)).ToArray();
        if (reportLinks.Length > 0)
        {
            page.Children.Add(Label(Text("Ui.Error.ReportHere"), 16, new Thickness(0, 6, 0, 0)));
            for (int index = 0; index < reportLinks.Length; index++)
            {
                var link = reportLinks[index].Link;
                page.Children.Add(Link(reportLinks[index].Caption, new Thickness(12, index == 0 ? 14 : 10, 0, 0), () => ProjectLinks.Open(link)));
            }
        }
        page.Children.Add(Label(Text("Ui.Error.AdditionalTools"), 16, new Thickness(0, reportLinks.Length > 0 ? 23 : 14, 0, 0)));
        page.Children.Add(Link(Text("Ui.Error.CopyInformation"), new Thickness(12, 14, 0, 0), CopyInformation));
        page.Children.Add(Link(Text("Ui.Main.RecordSteps"), new Thickness(12, 10, 0, 0), () => StepsRecorder.Start()));

        var close = new Button
        {
            Content = Text("Ui.Error.Close"), Width = 101, Height = 25, IsCancel = true, IsDefault = true,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 8, 8),
        };
        close.Click += (_, _) => Close();
        var version = new TextBlock
        {
            Text = $"OpenSix {ReleaseUpdates.CurrentVersion}", FontFamily = new FontFamily("Consolas"), FontSize = 11, Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(62, 0, 0, 14),
        };
        Content = new Grid { Width = 700, Height = 540, Children = { page, version, close } };
    }

    /// <summary>
    /// Reports an error the application did not handle. The window is modeless, as in OpenIV; while it is open, further
    /// errors are not reported again, and closing it closes OpenSix.
    /// </summary>
    internal static void Report(Exception error)
    {
        if (shown != null)
            return;
        try
        {
            var window = new ApplicationErrorWindow(error, fatal: false);
            shown = window;
            window.Show();
            window.Activate();
        }
        catch (Exception)
        {
            // The error window itself failed: fall back to a message box, then close as the window would have.
            shown = null;
            AppMessageBox.Show($"{error.GetType().Name}: {error.Message}", "OpenSix", MessageBoxButton.OK, MessageBoxImage.Error);
            CloseApplication();
        }
    }

    /// <summary>
    /// Shows an error that will end the process (one from another thread), modally, as OpenIV's ShowFatalError does.
    /// The runtime ends OpenSix when the window closes.
    /// </summary>
    internal static void ShowFatal(Exception error) => new ApplicationErrorWindow(error, fatal: true).ShowDialog();

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        if (fatal)
            return;
        shown = null;
        CloseApplication();
    }

    static void CloseApplication()
    {
        var application = Application.Current;
        if (application == null)
            return;
        try
        {
            (application.MainWindow as MainWindow)?.CloseAfterError();
        }
        catch (Exception)
        {
            // The main window could not save its session; OpenSix still closes, as the error window promised.
        }
        finally
        {
            application.Shutdown();
        }
    }

    /// <summary>
    /// Keeps the details in the data folder too (logs\crash-&lt;time&gt;.txt), so they outlive the window and can go with a report.
    /// </summary>
    static void SaveCrashLog(string details, DateTime time)
    {
        try
        {
            string folder = Path.Combine(Core.AppDataFolder.Path, "logs");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, $"crash-{time:yyyyMMdd-HHmmss}.txt"), details);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>"Copy error information" copies the details, says so, and closes the window as OpenIV does.</summary>
    void CopyInformation()
    {
        try
        {
            Clipboard.SetText(details);
        }
        catch (COMException failure)
        {
            AppMessageBox.Show(this, failure.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        AppMessageBox.Show(this, Text("Ui.Error.Copied"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
        Close();
    }

    /// <summary>A white Segoe UI label. Lines are spaced as GDI spaces them, so OpenIV's 50 and 52 pixel boxes hold two lines.</summary>
    static TextBlock Label(string text, double size, Thickness margin, double height = double.NaN) => new()
    {
        Text = text,
        FontFamily = new FontFamily(SegoeUi),
        FontSize = size,
        LineHeight = Math.Round(size * 1.33),
        LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
        Foreground = Brushes.White,
        TextWrapping = TextWrapping.Wrap,
        TextTrimming = TextTrimming.CharacterEllipsis,
        Height = height,
        Margin = margin,
    };

    /// <summary>OpenIV's white underlined labels that turn maroon under the mouse, as buttons for keyboard and automation.</summary>
    static Button Link(string text, Thickness margin, Action open)
    {
        var caption = new TextBlock
        {
            Text = text,
            FontFamily = new FontFamily(SegoeUi),
            FontSize = 13,
            Foreground = Brushes.White,
            TextDecorations = TextDecorations.Underline,
        };
        var link = new Button
        {
            Content = caption,
            Template = LinkTemplate,
            Cursor = Cursors.Hand,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = margin,
        };
        System.Windows.Automation.AutomationProperties.SetName(link, text);
        link.MouseEnter += (_, _) => caption.Foreground = LinkHoverBrush;
        link.MouseLeave += (_, _) => caption.Foreground = Brushes.White;
        link.Click += (_, _) => open();
        return link;
    }

    static readonly ControlTemplate LinkTemplate = new(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };

    static string Text(string key) => InterfaceLocalization.Text(key);

    static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
