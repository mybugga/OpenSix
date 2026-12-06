using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using OpenSix.App.Browsing;
using OpenSix.App.Services;

namespace OpenSix.App.Tools;

/// <summary>A small modeless window with two text lines and a progress bar, for copies and other long jobs.</summary>
public sealed class ProgressWindow : Window
{
    readonly ProgressBar bar = new() { Height = 16, Minimum = 0, Maximum = 1, Margin = new Thickness(0, 10, 0, 0) };
    readonly TextBlock caption;

    public ProgressWindow(Window owner, string title, string text)
    {
        SetResourceReference(BackgroundProperty, "AppWindowBrush");
        Owner = owner;
        Title = title;
        Width = 420;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.ToolWindow;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        // Fluent draws a bar this tall as a floating pill in the Windows accent colour, which reads as a second button
        // above Cancel. The dark appearance shows a thin line on a visible track in its own blue instead.
        if (App.IsDark)
        {
            bar.Height = 4;
            bar.Margin = new Thickness(0, 14, 0, 4);
            bar.SetResourceReference(ForegroundProperty, "ListSelectedBorderBrush");
            bar.SetResourceReference(BackgroundProperty, "TrackRailBrush");
        }
        Content = new StackPanel
        {
            Margin = new Thickness(16),
            Children = { (caption = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis }), bar },
        };
    }

    /// <summary>A progress window for work of unknown length that the user can stop with Cancel or by closing it.</summary>
    public ProgressWindow(Window owner, string title, string text, Action cancel)
        : this(owner, title, text)
    {
        bar.IsIndeterminate = true;
        var button = new Button
        {
            Content = InterfaceLocalization.Text("Ui.Common.Cancel"),
            Width = 75,
            // A minimum rather than a fixed height: Fluent's dark button needs more room for its padding.
            MinHeight = 23,
            Margin = new Thickness(0, 12, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            IsCancel = true,
        };
        button.Click += (_, _) => cancel();
        ((StackPanel)Content).Children.Add(button);
        Closing += (_, _) => cancel();
    }

    public void Report(double fraction) => bar.Value = Math.Clamp(fraction, 0, 1);

    /// <summary>Shows the item being worked on and how far the work has got.</summary>
    public void Report(string text, double fraction)
    {
        caption.Text = text;
        bar.IsIndeterminate = false;
        Report(fraction);
    }
}

/// <summary>
/// OpenIV's dialog footer: a light grey band under a thin rule along the bottom edge, holding the dialog's buttons.
/// </summary>
public static class DialogFooter
{
    public const double Height = 41;

    public static Border Create(UIElement content)
    {
        var footer = new Border { Height = Height, BorderThickness = new Thickness(0, 1, 0, 0), Child = content };
        footer.SetResourceReference(Border.BackgroundProperty, "DialogFooterBrush");
        footer.SetResourceReference(Border.BorderBrushProperty, "DialogFooterBorderBrush");
        return footer;
    }
}

/// <summary>The hint shown when an archive is opened in Read-only mode, laid out as OpenIV's 648 by 316 window.</summary>
public static class EditModeHelpWindow
{
    const string Tahoma = "Tahoma";

    /// <summary>Shows the hint; returns true when "Do not show this message again" was ticked.</summary>
    public static bool Show(Window owner)
    {
        var doNotShow = new CheckBox { Content = "Do not show this message again", FontFamily = new FontFamily(Tahoma), FontSize = 11 };
        var close = new Button { Content = "Close", Width = 75, Height = 25, IsDefault = true, IsCancel = true };
        var footer = new Canvas();
        Place(footer, doNotShow, 8, 12);
        Place(footer, close, 564, 7);

        var body = new Canvas { Width = 648, Height = 316 - DialogFooter.Height };
        body.SetResourceReference(Panel.BackgroundProperty, "AppSurfaceBrush");
        Place(body, new TextBlock { Text = "Edit mode", FontFamily = new FontFamily("Segoe UI Light"), FontSize = 19 }, 8, 6);
        Place(body, new TextBlock
        {
            Text = "To add or edit files, please switch to Edit mode.\nYou can set Edit mode as default in OpenSix configuration.",
            FontFamily = new FontFamily(Tahoma),
            FontSize = 11,
        }, 8, 39);
        Place(body, new TextBlock { Text = "\"Edit mode\" button allows you enable Edit mode", FontFamily = new FontFamily(Tahoma), FontSize = 11, FontWeight = FontWeights.Bold }, 40, 75);
        Place(body, Illustration(), 0, 88);

        var window = new Window
        {
            Title = "Edit mode - OpenSix",
            Owner = owner,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Content = new DockPanel { Children = { DockAt(DialogFooter.Create(footer), Dock.Bottom), body } },
        };
        close.Click += (_, _) => window.Close();
        window.ShowDialog();
        return doNotShow.IsChecked == true;
    }

    /// <summary>
    /// A drawing of OpenSix's navigation row with a red rule leading from the caption to the Edit mode button,
    /// in place of OpenIV's screenshot of the same row.
    /// </summary>
    static Canvas Illustration()
    {
        var art = new Canvas { Width = 648, Height = 185, ClipToBounds = true };
        var red = new SolidColorBrush(Color.FromRgb(0xE0, 0x10, 0x10));
        var frame = new Border
        {
            Width = 640,
            Height = 160,
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x9C, 0xB6, 0xD2)),
            Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF)),
        };
        // The drawing shows the light window in either appearance.
        TextElement.SetForeground(frame, Brushes.Black);
        Place(art, frame, 4, 28);
        var row = new Canvas();
        frame.Child = row;
        var caption = new Border { Width = 638, Height = 22, Background = new SolidColorBrush(Color.FromRgb(0xF3, 0xF3, 0xF3)) };
        Place(row, caption, 0, 0);
        Place(row, new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(1),
            BorderBrush = Brushes.Gray, Background = Brushes.White,
            Child = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        }, 8, 32);
        Place(row, new Border
        {
            Width = 210, Height = 22, BorderThickness = new Thickness(1), BorderBrush = Brushes.Silver, Background = Brushes.White,
            Child = new TextBlock { Text = "  OpenSix  ›  GTA V  ›  x64a.rpf  ›", FontSize = 12, VerticalAlignment = VerticalAlignment.Center },
        }, 36, 32);
        Place(row, new Border
        {
            Width = 92, Height = 22, BorderThickness = new Thickness(1), BorderBrush = Brushes.Silver, Background = Brushes.White,
            Child = new TextBlock { Text = "Edit mode", FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        }, 252, 32);
        Place(row, new Line { X1 = 248, Y1 = 58, X2 = 348, Y2 = 58, Stroke = red, StrokeThickness = 2 }, 0, 0);
        Place(row, new Border { Width = 200, Height = 22, BorderThickness = new Thickness(1), BorderBrush = Brushes.Silver, Background = Brushes.White }, 352, 32);
        Place(row, new TextBlock { Text = "File   Edit   View   Favorites   Tools   Help", FontSize = 12, Foreground = Brushes.DimGray }, 8, 66);
        // The callout runs over the drawing, from the caption's underline down to the button's.
        art.Children.Add(new Line { X1 = 36, Y1 = 4, X2 = 420, Y2 = 4, Stroke = red, StrokeThickness = 2 });
        art.Children.Add(new Line { X1 = 210, Y1 = 4, X2 = 302, Y2 = 86, Stroke = red, StrokeThickness = 2 });
        return art;
    }

    static void Place(Canvas canvas, UIElement element, double left, double top)
    {
        Canvas.SetLeft(element, left);
        Canvas.SetTop(element, top);
        canvas.Children.Add(element);
    }

    static UIElement DockAt(UIElement element, Dock dock)
    {
        DockPanel.SetDock(element, dock);
        return element;
    }
}

/// <summary>Offered after installing the mods plugin when the game has no "mods" folder yet.</summary>
public static class CreateModsFolderWindow
{
    public static (bool Notify, bool OnlyInMods)? Ask(Window owner)
    {
        var notify = new CheckBox { Content = "Show notification while editing archive outside of \"mods\" folder", IsChecked = true, Margin = new Thickness(0, 10, 0, 4) };
        var onlyInMods = new CheckBox { Content = "Allow edit mode only for archives inside \"mods\" folder", Margin = new Thickness(18, 0, 0, 14) };
        notify.Checked += (_, _) => onlyInMods.IsEnabled = true;
        notify.Unchecked += (_, _) => { onlyInMods.IsEnabled = false; onlyInMods.IsChecked = false; };
        var yes = new Button { Content = "Yes", MinWidth = 80, Padding = new Thickness(10, 4, 10, 4), IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var no = new Button { Content = "No", MinWidth = 80, Padding = new Thickness(10, 4, 10, 4), IsCancel = true };
        var window = new Window
        {
            Title = "Create \"mods\" folder?",
            Owner = owner,
            Width = 480,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Content = new StackPanel
            {
                Margin = new Thickness(18),
                Children =
                {
                    new TextBlock { Text = "Create the \"mods\" folder?", FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) },
                    new TextBlock
                    {
                        Text = "With the plugin installed, the game prefers archives copied into the \"mods\" folder. Edit those copies " +
                               "and keep the original game files untouched: to undo your mods, delete the folder.",
                        TextWrapping = TextWrapping.Wrap,
                    },
                    notify,
                    onlyInMods,
                    new TextBlock { Text = "You can change these settings later in Tools > Options.", Style = (Style)Application.Current.FindResource("AppMutedTextStyle"), Margin = new Thickness(0, 0, 0, 12) },
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { yes, no } },
                },
            },
        };
        yes.Click += (_, _) => window.DialogResult = true;
        window.SetResourceReference(Window.BackgroundProperty, "AppWindowBrush");
        return window.ShowDialog() == true ? (notify.IsChecked == true, onlyInMods.IsChecked == true) : null;
    }
}

/// <summary>Explains Administrator mode and can open the game folder to normal accounts.</summary>
public sealed class AdminModeWindow : Window
{
    public AdminModeWindow(string gameFolder)
    {
        SetResourceReference(BackgroundProperty, "AppWindowBrush");
        Title = "Administrator - OpenSix";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        var set = new Button { Content = "Set permissions", Padding = new Thickness(14, 6, 14, 6), HorizontalAlignment = HorizontalAlignment.Left, ToolTip = gameFolder };
        var close = new Button { Content = "Close", MinWidth = 90, Padding = new Thickness(10, 4, 10, 4), IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
        set.Click += (_, _) =>
        {
            try
            {
                AdminMode.GrantUsersAccess(gameFolder);
                AppMessageBox.Show(this, "All done. Your user account can now change the game folder.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                AppMessageBox.Show(this, "Unable to set permissions.\n\n" + e.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        };
        close.Click += (_, _) => Close();
        Content = new StackPanel
        {
            Margin = new Thickness(18),
            Children =
            {
                new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 14),
                    Text = "OpenSix never needs administrator rights. Running it as administrator stops some features from working, such as " +
                           "dragging files in from Windows Explorer.\n\nPeople usually do it because the game is installed in a protected folder " +
                           "(such as C:\\Program Files) that normal accounts can't write to. \"Set permissions\" lets normal accounts change the " +
                           "game folder; after that, restart OpenSix without administrator rights.",
                },
                set,
                close,
            },
        };
    }
}

/// <summary>
/// OpenIV's "Archive information" window: the archive's name and folder under its icon, then right-aligned bold labels in
/// three groups (archive, game, module) and a footer band with Close.
/// </summary>
public sealed class ArchivePropertiesWindow : Window
{
    public ArchivePropertiesWindow(BrowserArchiveNode archive, string game, string platform)
    {
        SetResourceReference(BackgroundProperty, "AppSurfaceBrush");
        Title = "Archive information";
        FontFamily = new FontFamily("Tahoma");
        FontSize = 11;
        Width = 387;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.ToolWindow;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        string name = archive.Name.Length > 0 && char.IsAsciiLetterLower(archive.Name[0]) ? char.ToUpperInvariant(archive.Name[0]) + archive.Name[1..] : archive.Name;
        string location = System.IO.Path.GetDirectoryName(archive.DisplayPath) ?? "";
        if (location.Length > 0 && !location.EndsWith('\\'))
            location += "\\";
        int items;
        try
        {
            items = archive.ArchiveItemCount;
        }
        catch (Exception e) when (e is System.IO.IOException or System.IO.InvalidDataException or InvalidOperationException)
        {
            items = 0;
        }
        var version = Assembly.GetExecutingAssembly().GetName().Version is { } v ? $"{v.Major}.{v.Minor}" : "";
        var grid = new Grid { Margin = new Thickness(0, 10, 0, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        // A null row is the blank line OpenIV leaves between groups.
        (string, string)?[] rows =
        [
            ("Type:", archive.ArchiveType),
            ("Version:", archive.ArchiveVersion > 0 ? archive.ArchiveVersion.ToString() : "Unknown"),
            ("Items count:", items.ToString()),
            null,
            ("Current game:", game),
            ("Current platform:", platform),
            null,
            ("Module:", "OpenSix"),
            ("Module version:", version),
        ];
        foreach (var row in rows)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = row == null ? new GridLength(11) : GridLength.Auto });
            if (row is not var (label, value))
                continue;
            var l = new TextBlock { Text = label, FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Right, Margin = new Thickness(0, 2, 4, 2) };
            var t = new TextBlock { Text = value, Margin = new Thickness(0, 2, 0, 2) };
            Grid.SetRow(l, grid.RowDefinitions.Count - 1);
            Grid.SetRow(t, grid.RowDefinitions.Count - 1);
            Grid.SetColumn(t, 1);
            grid.Children.Add(l);
            grid.Children.Add(t);
        }
        var close = new Button { Content = "Close", Width = 75, Height = 25, IsCancel = true, IsDefault = true,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 11, 0) };
        close.Click += (_, _) => Close();
        var header = new DockPanel { Margin = new Thickness(12, 10, 12, 0) };
        var icon = new Image { Source = (ImageSource)Application.Current.FindResource("FileIcon.Archive"), Width = 32, Height = 32,
            Margin = new Thickness(0, 2, 10, 0), VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(icon, Dock.Left);
        header.Children.Add(icon);
        header.Children.Add(new StackPanel
        {
            Children =
            {
                new TextBlock { Text = name, FontSize = 18, FontWeight = FontWeights.Bold },
                new TextBlock { Text = location, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = location, Margin = new Thickness(0, 2, 0, 0) },
            },
        });
        var rule = new Border { Height = 1, Margin = new Thickness(12, 8, 12, 0) };
        rule.SetResourceReference(Border.BackgroundProperty, "DialogFooterBorderBrush");
        grid.Margin = new Thickness(0, 10, 12, 6);
        Content = new StackPanel { Children = { header, rule, grid, DialogFooter.Create(close) } };
    }
}
