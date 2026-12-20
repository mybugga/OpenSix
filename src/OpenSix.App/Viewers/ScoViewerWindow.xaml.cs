using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml;
using OpenSix.App.Infrastructure;
using OpenSix.App.Services;
using OpenSix.Core.Formats.GtaIv;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Folding;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;
using Microsoft.Win32;

namespace OpenSix.App.Viewers;

/// <summary>What the script viewer shows of a compiled script: its build caption and the three generated views. The
/// views are produced on a background thread, one after another.</summary>
public interface IScriptViewerSource
{
    string BuildName { get; }
    IReadOnlyList<ScoAsmRow> Asm();
    ScoListing ControlFlow();
    ScoListing HighLevel();
}

/// <summary>A GTA IV or EFLC script, through OpenSix's SCO decompiler.</summary>
public sealed class ScoViewerSource(ScoScript script, IReadOnlyDictionary<uint, string>? nativeNames = null) : IScriptViewerSource
{
    readonly Lazy<ScoDecompiler> decompiler = new(() => new ScoDecompiler(script, nativeNames));

    public string BuildName => ScoDecompiler.BuildName(script.Signature);
    public IReadOnlyList<ScoAsmRow> Asm() => decompiler.Value.Asm();
    public ScoListing ControlFlow() => decompiler.Value.ControlFlow();
    public ScoListing HighLevel() => decompiler.Value.HighLevel();
}

/// <summary>
/// OpenIV's SCO Viewer for GTA IV and EFLC scripts: decompiled High Level Code, the Control Flow ASM listing and the
/// ASM code list, each generated in the background as OpenIV's script thread does. GTA VI scripts open in it too,
/// through their own <see cref="IScriptViewerSource"/>.
/// </summary>
public partial class ScoViewerWindow : Window
{
    // OpenIV loads ScriptsHighLevelCodeIV.json and ScriptsAsmWithControlFlowCodeIV.json with the Visual Studio color
    // scheme: blue reserved words, strings and numbers, green comments.
    static readonly Lazy<IHighlightingDefinition> HighLevelDefinition = new(() => Definition("""
        <SyntaxDefinition name="SCO high level code" xmlns="http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008">
          <Color name="Comment" foreground="Green" />
          <Color name="String" foreground="Blue" />
          <Color name="Keyword" foreground="Blue" />
          <Color name="Number" foreground="Blue" />
          <RuleSet>
            <Span color="Comment" begin="//" />
            <Span color="Comment" multiline="true" begin="/\*" end="\*/" />
            <Span color="String"><Begin>"</Begin><End>"</End><RuleSet><Span begin="\\" end="." /></RuleSet></Span>
            <Keywords color="Keyword">
              <Word>if</Word><Word>else</Word><Word>while</Word><Word>for</Word><Word>switch</Word><Word>case</Word>
              <Word>default</Word><Word>break</Word><Word>continue</Word><Word>return</Word><Word>void</Word><Word>int</Word>
              <Word>float</Word><Word>string</Word><Word>char</Word><Word>true</Word><Word>false</Word><Word>not</Word>
              <Word>ref</Word><Word>null</Word>
            </Keywords>
            <Rule color="Number">\b[0-9]+(\.[0-9]+)?\b</Rule>
          </RuleSet>
        </SyntaxDefinition>
        """));

    static readonly Lazy<IHighlightingDefinition> FlowDefinition = new(() => Definition("""
        <SyntaxDefinition name="SCO control flow" xmlns="http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008">
          <Color name="Comment" foreground="Green" />
          <Color name="String" foreground="Blue" />
          <Color name="Keyword" foreground="Blue" />
          <Color name="Number" foreground="Blue" />
          <RuleSet>
            <Span color="Comment" begin=";" />
            <Span color="String"><Begin>"</Begin><End>"</End><RuleSet><Span begin="\\" end="." /></RuleSet></Span>
            <Keywords color="Keyword">
              <Word>asm</Word><Word>while</Word><Word>native</Word><Word>ret</Word><Word>enter</Word><Word>if</Word>
              <Word>true</Word><Word>false</Word><Word>call</Word><Word>else</Word>
            </Keywords>
            <Rule color="Number">(?&lt;![\w])-?[0-9]+(\.[0-9]+)?\b</Rule>
          </RuleSet>
        </SyntaxDefinition>
        """));

    static readonly Brush NavyBrush = Frozen(0x000080), GreenBrush = Frozen(0x008000), TealBrush = Frozen(0x008080),
        MaroonBrush = Frozen(0x800000), BlueBrush = Frozen(0x0000FF), PurpleBrush = Frozen(0x800080), BlackBrush = Frozen(0x000000),
        EnterBrush = Frozen(0x008000), ReturnBrush = Frozen(0xFF0000);

    readonly AppSettings settings;
    readonly string name;
    readonly IScriptViewerSource source;
    readonly FullScreenWindow fullScreen = new();
    readonly Stack<int> jumpHistory = new();
    FoldingManager codeFolding, flowFolding;
    AsmRowView[] asmRows = [];
    bool generated;

    /// <summary>One row of the ASM list with OpenIV's colors (boxASMDrawItem).</summary>
    public sealed class AsmRowView(ScoAsmRow row)
    {
        public ScoAsmRow Row { get; } = row;
        public string Address => Row.Address?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
        public string Opcode => Row.Opcode;
        public string Parameters => Row.Parameters;

        public Brush ParameterBrush => Row.Opcode switch
        {
            "native" => NavyBrush,
            "spush" => GreenBrush,
            _ when Row.Opcode.StartsWith('f') => TealBrush,
            _ when Row.Opcode.StartsWith('i') => MaroonBrush,
            _ when Row.Parameters.StartsWith('@') => BlueBrush,
            _ when Row.Parameters.StartsWith('|') => PurpleBrush,
            _ => BlackBrush,
        };

        // A green line opens each function (enter) and a red one closes it (ret).
        public Brush? Separator => Row.Opcode switch { "enter" => EnterBrush, "ret" => ReturnBrush, _ => null };
        public Thickness SeparatorThickness => Row.Opcode switch
        {
            "enter" => new Thickness(0, 1, 0, 0),
            "ret" => new Thickness(0, 0, 0, 1),
            _ => default,
        };
    }

    public ScoViewerWindow(AppSettings settings, string name, ScoScript script, IReadOnlyDictionary<uint, string>? nativeNames = null)
        : this(settings, name, new ScoViewerSource(script, nativeNames))
    {
    }

    public ScoViewerWindow(AppSettings settings, string name, IScriptViewerSource source)
    {
        InitializeComponent();
        this.settings = settings;
        this.name = name;
        this.source = source;
        WindowDimensions.Apply(this, settings.ScoViewerWidth, settings.ScoViewerHeight);
        Title = string.Format(Text("Caption"), Path.GetFileName(name));
        BuildLink.Text = source.BuildName;
        CodeText.SyntaxHighlighting = HighLevelDefinition.Value;
        FlowText.SyntaxHighlighting = FlowDefinition.Value;
        CodeText.Text = FlowText.Text = Text("Loading");
        codeFolding = FoldingManager.Install(CodeText.TextArea);
        flowFolding = FoldingManager.Install(FlowText.TextArea);
        foreach (var editor in new[] { CodeText, FlowText })
        {
            editor.TextArea.SelectionBrush = Frozen(0x3399FF);
            editor.TextArea.SelectionForeground = Brushes.White;
            editor.TextArea.TextView.CurrentLineBackground = Frozen(0xFFFFF0);
            editor.InputBindings.Add(new KeyBinding(new RelayCommand(_ => CopyAll(editor)), Key.C, ModifierKeys.Control | ModifierKeys.Shift));
        }
        Loaded += async (_, _) => await GenerateAsync();
    }

    static string Text(string key) => InterfaceLocalization.Text("Ui.Sco." + key);

    static Brush Frozen(uint rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }

    static IHighlightingDefinition Definition(string xml)
    {
        using var reader = XmlReader.Create(new StringReader(xml));
        return HighlightingLoader.Load(reader, HighlightingManager.Instance);
    }

    // OpenIV runs the stages one after another and shows each tab as it is ready, ending on High Level Code.
    async Task GenerateAsync()
    {
        try
        {
            var asm = await Task.Run(source.Asm);
            ShowAsm(asm);
            Pages.SelectedItem = AsmPage;
            var flow = await Task.Run(() => PrepareListing(source.ControlFlow()));
            flowFolding = ShowListing(FlowText, FlowFunctions, flowFolding, flow);
            Pages.SelectedItem = FlowPage;
            var code = await Task.Run(() => PrepareListing(source.HighLevel()));
            codeFolding = ShowListing(CodeText, CodeFunctions, codeFolding, code);
            Pages.SelectedItem = CodePage;
        }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or ArgumentException)
        {
            CodeText.Text = string.Format(Text("Failed"), error.Message);
        }
        generated = true;
        Progress.IsIndeterminate = false;
        Progress.Value = Progress.Maximum;
        SaveButton.IsEnabled = true;
    }

    void ShowAsm(IReadOnlyList<ScoAsmRow> rows)
    {
        asmRows = rows.Select(row => new AsmRowView(row)).ToArray();
        var filters = new List<string> { Text("ShowAll") };
        var seen = new HashSet<string>();
        foreach (var row in rows)
            if (row.Kind == ScoAsmRowKind.Instruction && seen.Add(row.Opcode))
                filters.Add(row.Opcode);
        AsmFilter.ItemsSource = filters;
        AsmFilter.SelectedIndex = 0;
        AsmList.ItemsSource = asmRows;
    }

    // A listing of many megabytes (a decompiled script can be 24 MB) is laid out, and its folds found, on the worker thread.
    static (ScoListing Listing, TextDocument Document, List<NewFolding> Foldings) PrepareListing(ScoListing listing)
    {
        var foldings = new List<NewFolding>();
        var document = LargeDocuments.Build(listing.Text, built => foldings.AddRange(BraceFoldings(built)));
        return (listing, document, foldings);
    }

    /// <summary>Shows a prepared listing and returns the editor's folding manager, which is bound to the new document.</summary>
    static FoldingManager ShowListing(TextEditor editor, ListBox functions, FoldingManager folding,
        (ScoListing Listing, TextDocument Document, List<NewFolding> Foldings) prepared)
    {
        FoldingManager.Uninstall(folding);
        editor.Document = LargeDocuments.Adopt(prepared.Document);
        folding = FoldingManager.Install(editor.TextArea);
        folding.UpdateFoldings(prepared.Foldings, -1);
        if (editor.TextArea.TextView.GetService(typeof(IHighlighter)) is IHighlighter highlighter)
            LargeDocuments.WarmUpHighlighting(highlighter, editor.Dispatcher);
        functions.ItemsSource = prepared.Listing.Functions;
        return folding;
    }

    // Code folding on the brace lines the listings put on their own lines, as TBCEditor folds { and }.
    static IEnumerable<NewFolding> BraceFoldings(TextDocument document)
    {
        var open = new Stack<int>();
        var foldings = new List<NewFolding>();
        foreach (var line in document.Lines)
        {
            string text = document.GetText(line).Trim();
            if (text == "{" && line.PreviousLine != null)
                open.Push(line.PreviousLine.Offset);
            else if (text == "}" && open.Count > 0)
            {
                int start = open.Pop();
                if (line.EndOffset > start)
                    foldings.Add(new NewFolding(start, line.EndOffset) { Name = document.GetText(document.GetLineByOffset(start)).Trim() + " ..." });
            }
        }
        return foldings.OrderBy(folding => folding.StartOffset);
    }

    void Functions_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox { SelectedItem: ScoListingFunction function } list)
            return;
        var editor = ReferenceEquals(list, CodeFunctions) ? CodeText : FlowText;
        int line = Math.Clamp(function.Line + 1, 1, editor.Document.LineCount);
        editor.TextArea.Caret.Line = line;
        editor.TextArea.Caret.Column = 1;
        editor.ScrollTo(line, 1);
        editor.ScrollToVerticalOffset(editor.TextArea.TextView.GetVisualTopByDocumentLine(line));
    }

    // btnCodeListClick / btnCFListClick: hide or show the function list and move the button with it.
    void HideList_Click(object sender, RoutedEventArgs e)
    {
        var (list, button) = ReferenceEquals(sender, CodeListButton) ? (CodeFunctions, CodeListButton) : (FlowFunctions, FlowListButton);
        bool show = list.Visibility != Visibility.Visible;
        list.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        button.Margin = new Thickness(0, 11, show ? 153 : 23, 0);
    }

    TextEditor? ActiveEditor => Pages.SelectedItem == CodePage ? CodeText : Pages.SelectedItem == FlowPage ? FlowText : null;

    void CodeMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is ContextMenu { PlacementTarget: TextEditor editor } menu && menu.Items[0] is MenuItem copy)
            copy.IsEnabled = editor.SelectionLength > 0;
    }

    void CopyText_Click(object sender, RoutedEventArgs e) => ActiveEditor?.Copy();
    void SelectAll_Click(object sender, RoutedEventArgs e) => ActiveEditor?.SelectAll();

    void CopyAll_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveEditor is { } editor)
            CopyAll(editor);
    }

    static void CopyAll(TextEditor editor)
    {
        if (editor.Document.TextLength > 0)
            Infrastructure.SafeClipboard.SetText(editor.Document.Text);
    }

    // ---- ASM code ----

    AsmRowView? SelectedRow => AsmList.SelectedItem as AsmRowView;

    void AsmFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AsmList == null)
            return;
        var selected = SelectedRow;
        AsmList.ItemsSource = AsmFilter.SelectedIndex <= 0 || AsmFilter.SelectedItem is not string opcode
            ? asmRows
            : asmRows.Where(row => row.Row.Kind == ScoAsmRowKind.Instruction && row.Row.Opcode == opcode).ToArray();
        if (selected != null)
            Select(selected);
    }

    void Select(AsmRowView row)
    {
        AsmList.SelectedItem = row;
        if (AsmList.SelectedItem == null)
            return;
        AsmList.ScrollIntoView(row);
        AsmList.UpdateLayout();
        if (AsmList.ItemContainerGenerator.ContainerFromItem(row) is ListBoxItem item)
            item.Focus();
    }

    void AsmMenu_Opened(object sender, RoutedEventArgs e) => JumpMenu.IsEnabled = SelectedRow?.Row.Target != null;

    void AsmList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(AsmList, source) is ListBoxItem)
            Jump();
    }

    void AsmList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Jump();
            e.Handled = true;
        }
        else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
        {
            CopyLine();
            e.Handled = true;
        }
    }

    void Jump_Click(object sender, RoutedEventArgs e) => Jump();

    // boxASMDblClick: with a filter on, the click returns to the full list at that line; otherwise calls, jumps and
    // switch cases go to their target and remember where they came from for << Back.
    void Jump()
    {
        if (SelectedRow is not { } row)
            return;
        if (AsmFilter.SelectedIndex > 0)
        {
            AsmFilter.SelectedIndex = 0;
            Select(row);
            return;
        }
        if (row.Row.Target is not int target || Array.FindIndex(asmRows, r => r.Row.Address == target) is not (>= 0 and var index))
        {
            System.Media.SystemSounds.Beep.Play();
            return;
        }
        jumpHistory.Push(Array.IndexOf(asmRows, row));
        BackButton.IsEnabled = true;
        Select(asmRows[index]);
    }

    void Back_Click(object sender, RoutedEventArgs e)
    {
        if (jumpHistory.Count > 0)
        {
            AsmFilter.SelectedIndex = 0;
            Select(asmRows[jumpHistory.Pop()]);
        }
        BackButton.IsEnabled = jumpHistory.Count > 0;
    }

    void CopyLine_Click(object sender, RoutedEventArgs e) => CopyLine();

    void CopyLine()
    {
        if (SelectedRow is { } row)
            Infrastructure.SafeClipboard.SetText(row.Row.Text);
    }

    void FilterThis_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRow is { Row.Kind: ScoAsmRowKind.Instruction } row && AsmFilter.ItemsSource is List<string> filters)
            AsmFilter.SelectedIndex = Math.Max(0, filters.IndexOf(row.Row.Opcode));
    }

    // ---- footer ----

    // btnSaveClick drops the save menu down from the split button.
    void Save_Click(object sender, RoutedEventArgs e)
    {
        SaveMenu.PlacementTarget = SaveButton;
        SaveMenu.Placement = PlacementMode.Bottom;
        SaveMenu.IsOpen = true;
    }

    // pmCodeSavePopup: HTML export only covers the two code editors.
    void SaveMenu_Opened(object sender, RoutedEventArgs e) => SaveHtmlMenu.IsEnabled = Pages.SelectedItem != AsmPage;

    void SaveText_Click(object sender, RoutedEventArgs e)
    {
        string? text = ActiveEditor?.Document.Text ??
            string.Concat(AsmList.Items.OfType<AsmRowView>().Select(row => row.Row.Text + "\r\n"));
        var dialog = new SaveFileDialog
        {
            FileName = Path.ChangeExtension(Path.GetFileName(name), ".txt"),
            Filter = InterfaceLocalization.Text("Ui.TextViewer.Text") + "|*.txt|*|*",
            DefaultExt = ".txt",
        };
        if (dialog.ShowDialog(this) == true)
            Write(dialog.FileName, text);
    }

    void SaveHtml_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveEditor is not { } editor)
            return;
        var dialog = new SaveFileDialog
        {
            FileName = Path.ChangeExtension(Path.GetFileName(name), ".html"),
            Filter = "HTML|*.html;*.htm",
            DefaultExt = ".html",
        };
        if (dialog.ShowDialog(this) != true)
            return;
        var highlighter = new DocumentHighlighter(editor.Document, editor.SyntaxHighlighting);
        string fragment = HtmlClipboard.CreateHtmlFragment(editor.Document, highlighter, new TextSegment { StartOffset = 0, Length = editor.Document.TextLength },
            new HtmlOptions(editor.Options));
        string html = "<!DOCTYPE html>\r\n<html>\r\n<head>\r\n<meta charset=\"utf-8\">\r\n<title>" + System.Net.WebUtility.HtmlEncode(Title) +
            "</title>\r\n</head>\r\n<body style=\"font-family: 'Courier New', monospace; font-size: 10pt; white-space: pre;\">\r\n" + fragment +
            "\r\n</body>\r\n</html>\r\n";
        Write(dialog.FileName, html);
    }

    void Write(string path, string text)
    {
        try
        {
            File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppMessageBox.Show(this, error.Message, InterfaceLocalization.Text("Ui.TextViewer.SaveFailed"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11)
        {
            fullScreen.Set(this, !fullScreen.IsEnabled);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && fullScreen.IsEnabled)
        {
            fullScreen.Set(this, false);
            e.Handled = true;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        var bounds = fullScreen.WindowedBounds(this);
        if (e.Cancel || !IsLoaded || bounds.IsEmpty)
            return;
        settings.ScoViewerWidth = bounds.Width;
        settings.ScoViewerHeight = bounds.Height;
        settings.Save();
    }

    protected override void OnClosed(EventArgs e)
    {
        FoldingManager.Uninstall(codeFolding);
        FoldingManager.Uninstall(flowFolding);
        base.OnClosed(e);
    }

    /// <summary>For UI Automation checks: whether every stage has finished.</summary>
    internal bool IsGenerated => generated;
}
