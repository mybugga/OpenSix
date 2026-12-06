using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenSix.App.Services;
using OpenSix.Core.Formats;

namespace OpenSix.App.Tools;

/// <summary>
/// OpenIV's openFormats validator window (TopenFormatsValidatorWindow), 630 by 350: a navy heading, a borderless read-only
/// list of messages in OpenIV's wording ("file(Line n): message") and a footer band with Close. Importers report errors as
/// "source path, newline, message"; any importer that reports that way is shown here without further changes.
/// </summary>
public sealed class OpenFormatsValidatorWindow : Window
{
    OpenFormatsValidatorWindow(Window owner, string heading, string report)
    {
        Owner = owner;
        Title = Text("Ui.OfValidator.Title");
        SizeToContent = SizeToContent.WidthAndHeight;
        MinWidth = 320;
        MinHeight = 200;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Tahoma");
        FontSize = 11;
        SetResourceReference(BackgroundProperty, "AppSurfaceBrush");

        var title = new TextBlock
        {
            Text = heading, FontFamily = new FontFamily("Segoe UI"), FontSize = 19, Margin = new Thickness(8, 8, 8, 0),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "DialogHeadingBrush");
        var output = new TextBox
        {
            Text = report,
            IsReadOnly = true,
            BorderThickness = new Thickness(0),
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Visible,
            Margin = new Thickness(0, 41, 0, 0),
            Padding = new Thickness(1, 0, 0, 0),
        };
        output.SetResourceReference(BackgroundProperty, "AppSurfaceBrush");
        output.SetResourceReference(ForegroundProperty, "AppTextBrush");
        System.Windows.Automation.AutomationProperties.SetName(output, heading);

        var close = new Button
        {
            Content = Text("Ui.Common.Close"), Width = 75, Height = 25, IsCancel = true, IsDefault = true,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 11, 0),
        };
        close.Click += (_, _) => Close();
        var footer = DialogFooter.Create(close);
        DockPanel.SetDock(footer, Dock.Bottom);
        // OpenIV's 630 by 350 client area to start with; the window can then be resized.
        var page = new DockPanel { Width = 630, Height = 350, Children = { footer, new Grid { Children = { output, title } } } };
        Content = page;
        Loaded += (_, _) =>
        {
            SizeToContent = SizeToContent.Manual;
            page.Width = page.Height = double.NaN;
        };
    }

    /// <summary>OpenIV's import report: the files that were not imported and why.</summary>
    internal static void ShowImportErrors(Window owner, IReadOnlyList<string> issues) =>
        new OpenFormatsValidatorWindow(owner, Text("Ui.OfValidator.ImportReport"), Report(issues, [])).Show();

    /// <summary>
    /// The result of checking openFormats files without importing them: each error, then a line from
    /// <see cref="Passed"/> for each file that passed.
    /// </summary>
    internal static void ShowValidation(Window owner, IReadOnlyList<string> issues, IReadOnlyList<string> passed) =>
        new OpenFormatsValidatorWindow(owner, Text("Ui.OfValidator.Validator"), Report(issues, passed)).Show();

    /// <summary>"file is valid.", with the number of entries or textures when the check counted them.</summary>
    internal static string Passed(string file, int? entries = null, bool textures = false) => entries is not { } count
        ? Format("Ui.OfValidator.Valid", file)
        : Format(textures ? "Ui.OfValidator.ValidTextures" : "Ui.OfValidator.ValidEntries", file, count);

    /// <summary>
    /// The list as OpenIV writes it: "Some files not imported, more information below." and then each message after a
    /// blank line.
    /// </summary>
    internal static string Report(IReadOnlyList<string> issues, IReadOnlyList<string> passed)
    {
        var report = new StringBuilder();
        if (issues.Count > 0)
        {
            report.Append(Text("Ui.OfValidator.NotImported"));
            foreach (string issue in issues)
                report.Append("\r\n\r\n").Append(Describe(OpenFormatsIssue.Parse(issue)));
        }
        foreach (string line in passed)
        {
            if (report.Length > 0)
                report.Append("\r\n\r\n");
            report.Append(line);
        }
        return report.ToString();
    }

    /// <summary>One message in the words of OpenIV's validator strings.</summary>
    internal static string Describe(OpenFormatsIssue issue) => issue switch
    {
        { Kind: OpenFormatsIssueKind.FileNotFound, File: { } file, Line: { } line } => Format("Ui.OfValidator.FileNotFoundOnLine", file, line, issue.Detail),
        { Kind: OpenFormatsIssueKind.FileNotFound } => Format("Ui.OfValidator.FileNotFound", issue.Detail),
        { Kind: OpenFormatsIssueKind.PropertyNotFound, File: { } file, Line: { } line } => Format("Ui.OfValidator.PropertyNotFound", file, line, issue.Detail),
        { File: { } file, Line: { } line } => Format("Ui.OfValidator.LineMessage", file, line, issue.Message),
        { File: { } file } => Format("Ui.OfValidator.FileMessage", file, issue.Message),
        _ => issue.Message,
    };

    static string Format(string key, params object?[] values) => string.Format(CultureInfo.CurrentCulture, Text(key), values);

    static string Text(string key) => InterfaceLocalization.Text(key);
}
