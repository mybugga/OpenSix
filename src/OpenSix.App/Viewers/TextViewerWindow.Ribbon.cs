using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using OpenSix.App.Services;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Folding;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Rendering;
using Microsoft.Win32;

namespace OpenSix.App.Viewers;

/// <summary>
/// OpenIV's text tool chrome: the Home and Search ribbon tabs, Export, and its editor gutter (a number on the first line
/// and every tenth, a dash every fifth, dots between) with XML folding and a highlighted caret line.
/// </summary>
public partial class TextViewerWindow
{
    static readonly Brush GutterBrush = Frozen(Color.FromRgb(0x99, 0x99, 0xCC));
    static readonly Brush CurrentLineBrush = Frozen(Color.FromRgb(0xFF, 0xFA, 0xE6));
    static readonly Brush DarkCurrentLineBrush = Frozen(Color.FromRgb(0x2A, 0x2E, 0x22));
    FoldingManager? foldingManager;
    readonly XmlFoldingStrategy xmlFolding = new() { ShowAttributesWhenFolded = true };

    static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    void InitializeGutter()
    {
        var margins = Body.TextArea.LeftMargins;
        margins.Insert(0, new OpenIvLineNumberMargin());
        Body.Options.HighlightCurrentLine = true;
        Body.TextArea.TextView.CurrentLineBorder = new Pen(Brushes.Transparent, 0);
        // Re-fold shortly after typing stops: parsing a large XML file on every keystroke would stall the editor.
        var refold = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        refold.Tick += (_, _) =>
        {
            refold.Stop();
            UpdateFoldings();
        };
        Body.TextChanged += (_, _) =>
        {
            refold.Stop();
            if (!settingContent)
                refold.Start();
        };
    }

    /// <summary>XML documents fold by element, as OpenIV's editor does; other text has no folding margin.</summary>
    /// <param name="foldings">Folds already found for the document (with the offset of its first XML error).</param>
    void UpdateFoldings(List<NewFolding>? foldings = null, int firstError = -1)
    {
        bool fold = isXml && showingText;
        if (!fold)
        {
            RemoveFoldings();
            return;
        }
        foldingManager ??= FoldingManager.Install(Body.TextArea);
        foreach (var margin in Body.TextArea.LeftMargins.OfType<FoldingMargin>())
        {
            margin.FoldingMarkerBrush = GutterBrush;
            margin.SelectedFoldingMarkerBrush = GutterBrush;
        }
        if (foldings != null)
        {
            foldingManager.UpdateFoldings(foldings, firstError);
            return;
        }
        if (Body.Document.TextLength < LargeDocuments.BackgroundLength)
        {
            xmlFolding.UpdateFoldings(foldingManager, Body.Document);
            return;
        }

        // A large document is folded from a snapshot on a worker thread (half a second for 28 MB); the folds are used if
        // the text has not changed in the meantime.
        var manager = foldingManager;
        var document = Body.Document;
        var snapshot = document.CreateSnapshot();
        Task.Run(() =>
        {
            var folds = CreateXmlFoldings(new TextDocument(snapshot), out int error);
            Dispatcher.BeginInvoke(() =>
            {
                if (manager == foldingManager && document == Body.Document && snapshot.Version!.CompareAge(document.Version) == 0)
                    manager.UpdateFoldings(folds, error);
            });
        });
    }

    void RemoveFoldings()
    {
        if (foldingManager == null)
            return;
        FoldingManager.Uninstall(foldingManager);
        foldingManager = null;
    }

    /// <summary>The folds <see cref="xmlFolding"/> gives a document, on whichever thread owns it.</summary>
    static List<NewFolding> CreateXmlFoldings(TextDocument document, out int firstError) =>
        new XmlFoldingStrategy { ShowAttributesWhenFolded = true }.CreateNewFoldings(document, out firstError).ToList();

    void HomeTab_Checked(object sender, RoutedEventArgs e)
    {
        // Also raised while the XAML loads (Home starts checked), before the search band exists.
        if (SearchPanel?.Visibility == Visibility.Visible)
            CloseSearch();
    }

    void SearchTab_Checked(object sender, RoutedEventArgs e)
    {
        if (SearchPanel.Visibility != Visibility.Visible)
            OpenSearch();
    }

    void ShowRibbonPanel(bool search)
    {
        SearchPanel.Visibility = search ? Visibility.Visible : Visibility.Collapsed;
        HomePanel.Visibility = search ? Visibility.Collapsed : Visibility.Visible;
        (search ? SearchTab : HomeTab).IsChecked = true;
    }

    /// <summary>Save, Cut and Paste only exist while the file can be edited, as in OpenIV's viewer/editor split.</summary>
    void UpdateRibbonCommands(bool editable)
    {
        var visibility = editable ? Visibility.Visible : Visibility.Collapsed;
        SaveButton.Visibility = CanSave ? Visibility.Visible : Visibility.Collapsed;
        SaveSeparator.Visibility = SaveButton.Visibility;
        CutButton.Visibility = visibility;
        PasteButton.Visibility = visibility;
    }

    void Export_Click(object sender, RoutedEventArgs e)
    {
        var menu = ExportButton.ContextMenu!;
        ExportHtmlItem.IsEnabled = showingText;
        menu.PlacementTarget = ExportButton;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>Writes the shown text as an HTML page with the editor's syntax colors.</summary>
    void ExportHtml_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = ViewerText("ExportHtml"),
            FileName = name + ".html",
            Filter = "HTML (*.html)|*.html",
        };
        if (dialog.ShowDialog(this) != true)
            return;
        IHighlighter? highlighter = highlightingDefinition is { } definition ? new DocumentHighlighter(Body.Document, definition) : null;
        string body = HtmlClipboard.CreateHtmlFragment(Body.Document, highlighter, new TextSegment { StartOffset = 0, Length = Body.Document.TextLength },
            new HtmlOptions(Body.Options));
        string page = "<!DOCTYPE html>\r\n<html>\r\n<head>\r\n<meta charset=\"utf-8\">\r\n<title>" + System.Net.WebUtility.HtmlEncode(name) +
            "</title>\r\n</head>\r\n<body style=\"font-family: 'Courier New', monospace; font-size: 13px;\">\r\n" + body + "\r\n</body>\r\n</html>\r\n";
        try
        {
            File.WriteAllText(dialog.FileName, page);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppMessageBox.Show(this, error.Message, ViewerText("SaveFailed"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>OpenIV's line numbers: the first line and every tenth are numbered, every fifth gets a dash, others a dot.</summary>
    sealed class OpenIvLineNumberMargin : AbstractMargin
    {
        const double Width = 55;

        protected override Size MeasureOverride(Size availableSize) => new(Width, 0);

        protected override void OnTextViewChanged(TextView? oldTextView, TextView? newTextView)
        {
            if (oldTextView != null)
                oldTextView.VisualLinesChanged -= Redraw;
            base.OnTextViewChanged(oldTextView, newTextView);
            if (newTextView != null)
                newTextView.VisualLinesChanged += Redraw;
            InvalidateVisual();
        }

        void Redraw(object? sender, EventArgs e) => InvalidateVisual();

        protected override void OnRender(DrawingContext drawing)
        {
            var view = TextView;
            if (view is not { VisualLinesValid: true })
                return;
            drawing.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            var typeface = new Typeface(new FontFamily("Courier New"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            foreach (var line in view.VisualLines)
            {
                int number = line.FirstDocumentLine.LineNumber;
                string label = number == 1 || number % 10 == 0 ? number.ToString(CultureInfo.InvariantCulture)
                    : number % 5 == 0 ? "–" : "·";
                var text = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 11, GutterBrush, dip);
                double y = line.GetTextLineVisualYPosition(line.TextLines[0], VisualYPosition.TextMiddle) - view.VerticalOffset;
                drawing.DrawText(text, new Point(Width - 6 - text.Width, y - text.Height / 2));
            }
        }
    }
}
