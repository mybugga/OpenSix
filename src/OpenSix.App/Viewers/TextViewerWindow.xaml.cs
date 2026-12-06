using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Folding;
using OpenSix.App.Services;
using OpenSix.Core.Formats;
using OpenSix.Core.Formats.Gtav;
using Microsoft.Win32;

namespace OpenSix.App.Viewers;

/// <summary>
/// Text and hex view of a file. In Edit mode plain text files can be changed and saved back where they came from
/// (an archive or a folder), keeping their encoding, byte-order mark and line ends. The caption says "Text viewer"
/// or "Text editor" as in OpenIV.
/// </summary>
public partial class TextViewerWindow : Window
{
    readonly string name;
    byte[] data;
    readonly Func<byte[], string?>? saveBack;
    readonly Func<bool> canEdit;
    readonly Func<string, byte[]>? encodeProjectedFile;
    readonly bool isNameTable;
    readonly bool isBinaryText;
    readonly bool canEncodeGxt2;
    readonly bool isXml;
    readonly string? contentKind;
    readonly string? textExportName;
    readonly AppSettings settings;
    TextFormat format;
    string text;
    // The editor's text is read back into text only when it is needed, not on every keystroke.
    bool textOutdated;
    bool modified;
    bool showingText;
    bool localizationReady;
    // Set while content is put in the editor (not a user edit); loadingContent while a large document is being built.
    bool settingContent;
    bool loadingContent;
    int contentVersion;

    /// <param name="saveBack">Writes new content to the file's origin; returns an error message or null.</param>
    /// <param name="canEdit">Whether editing is allowed right now (Edit mode).</param>
    /// <param name="isXml">The content is XML (also for binary files shown as XML), so saving checks the syntax.</param>
    /// <param name="contentKind">What the shown text is, for the status bar (e.g. "PSO as XML").</param>
    public TextViewerWindow(AppSettings settings, string name, byte[] data, bool hex, Func<byte[], string?>? saveBack = null, Func<bool>? canEdit = null,
        bool isXml = false, string? contentKind = null, string? displayText = null, string? textExportName = null,
        Func<uint, string?>? resolveTextLabel = null)
    {
        InitializeComponent();
        this.settings = settings;
        Infrastructure.WindowDimensions.Apply(this, settings.TextViewerWidth, settings.TextViewerHeight);
        this.name = name;
        this.data = data;
        this.saveBack = displayText == null ? saveBack : null;
        this.canEdit = canEdit ?? (() => false);
        this.isXml = isXml || IsXmlName(name);
        this.contentKind = contentKind;
        this.textExportName = textExportName;
        isNameTable = IsNameTable(name);
        isBinaryText = displayText == null && !isNameTable && Gxt2File.IsGxt2(data);
        if (displayText != null)
        {
            text = displayText;
            format = new TextFormat(new UTF8Encoding(false), [], "\r\n");
        }
        else if (isNameTable)
        {
            (text, format) = DecodeText(data, useWindowsCodePage: true);
            text = text.Replace("\0", "\r\n");
            format = format with { NewLine = "\r\n" };
        }
        else if (isBinaryText && ReadGxt2AsText(data, resolveTextLabel) is { } document)
        {
            canEncodeGxt2 = true;
            text = document;
            format = new TextFormat(new UTF8Encoding(true), [0xEF, 0xBB, 0xBF], "\r\n");
        }
        else
            (text, format) = Decode(data);
        CheckXmlButton.Visibility = this.isXml ? Visibility.Visible : Visibility.Collapsed;
        (hex ? HexMode : TextMode).IsChecked = true;
        ShowContent(hex);
        WordWrap.IsChecked = settings.TextViewerWordWrap;
        ShowWhitespace.IsChecked = settings.TextViewerShowWhitespace;
        ApplyWordWrap();
        ApplyWhitespace();
        InitializeGutter();
        InitializeSearch();
        InitializeDecorations();
        InitializeMatchCarets();
        localizationReady = true;
        Activated += (_, _) => UpdateEditing();
    }

    static string ViewerText(string key) => InterfaceLocalization.Text("Ui.TextViewer." + key);

    static string ViewerFormat(string key, params object[] args) => string.Format(CultureInfo.CurrentUICulture, ViewerText(key), args);

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (localizationReady && e.Property == LanguageProperty)
        {
            UpdateEditing();
            UpdateStatus();
        }
    }

    /// <summary>How the file's bytes map to text, so saving writes them back the same way.</summary>
    sealed record TextFormat(Encoding Encoding, byte[] Preamble, string NewLine);

    static readonly Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);

    /// <summary>OpenIV's text view of a GXT2 table: "label = text" with a blank line between, sorted by label.</summary>
    static string? ReadGxt2AsText(byte[] data, Func<uint, string?>? resolveLabel)
    {
        try
        {
            var table = Gxt2File.Load(data);
            // One entry per line: a value with a line break or NUL could not be saved back, so it stays read-only.
            if (table.Entries.Any(entry => entry.Text.AsSpan().ContainsAny('\r', '\n', '\0')))
                return null;
            string text = table.ToRawText(resolveLabel, sortByLabel: true);
            // A resolved name must hash back to its entry; otherwise show numeric labels, which always do.
            if (!Gxt2File.FromRawText(text).Entries.ToHashSet().SetEquals(table.Entries))
                text = table.ToRawText(sortByLabel: true);
            return text;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    internal static bool IsNameTable(string name) => Path.GetExtension(name).Equals(".nametable", StringComparison.OrdinalIgnoreCase);

    internal static string PreviewNameTable(byte[] bytes)
    {
        string preview = DecodeText(bytes, useWindowsCodePage: true).Text;
        return preview[..Math.Min(preview.Length, 8192)].Replace("\0", "\r\n");
    }

    (string Text, TextFormat Format) Decode(byte[] bytes)
    {
        if (isBinaryText)
        {
            try
            {
                return (Gxt2File.Load(bytes).ToText(), new TextFormat(Encoding.UTF8, [], "\r\n"));
            }
            catch (InvalidDataException)
            {
            }
        }
        return DecodeText(bytes);
    }

    static (string Text, TextFormat Format) DecodeText(byte[] bytes, bool useWindowsCodePage = false)
    {
        Encoding encoding;
        byte[] preamble = [];
        int skip = 0;
        string? decoded = null;
        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            (encoding, preamble, skip) = (Encoding.UTF8, [0xEF, 0xBB, 0xBF], 3);
        }
        else if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
        {
            (encoding, preamble, skip) = (Encoding.Unicode, [0xFF, 0xFE], 2);
        }
        else if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            (encoding, preamble, skip) = (Encoding.BigEndianUnicode, [0xFE, 0xFF], 2);
        }
        else if (useWindowsCodePage)
        {
            encoding = CodePagesEncodingProvider.Instance.GetEncoding(0) ?? Core.Packages.OivPackage.AnsiEncoding;
        }
        else
        {
            // Without a byte-order mark: UTF-8 if the bytes are valid UTF-8 (decoded once), otherwise the Windows code page.
            try
            {
                decoded = StrictUtf8.GetString(bytes);
                encoding = new UTF8Encoding(false);
            }
            catch (DecoderFallbackException)
            {
                encoding = Core.Packages.OivPackage.AnsiEncoding;
            }
        }
        decoded ??= encoding.GetString(bytes, skip, bytes.Length - skip);
        int lineBreak = decoded.AsSpan().IndexOfAny('\r', '\n');
        string newLine = lineBreak < 0 ? "\r\n" : decoded.AsSpan(lineBreak).StartsWith("\r\n", StringComparison.Ordinal)
            ? "\r\n" : decoded[lineBreak].ToString();
        return (decoded, new TextFormat(encoding, preamble, newLine));
    }

    static bool IsXmlName(string name) =>
        Path.GetExtension(name).ToLowerInvariant() is ".xml" or ".meta" or ".ymt.xml" or ".ytyp.xml" or ".ymap.xml";

    bool CanSave => !isNameTable && saveBack != null && (!isBinaryText || canEncodeGxt2) && canEdit();

    void UpdateEditing()
    {
        bool editable = CanSave && showingText;
        Body.IsReadOnly = !editable || loadingContent;
        UpdateRibbonCommands(editable);
        Title = $"{name}{(modified ? " *" : "")} - {ViewerText(CanSave ? "EditorTitle" : "ViewerTitle")}";
        CommandManager.InvalidateRequerySuggested();
    }

    void ShowContent(bool hex)
    {
        showingText = !hex;
        string content = hex ? HexDump.Format(data) : CurrentText();
        int version = ++contentVersion;
        loadingContent = content.Length >= LargeDocuments.BackgroundLength;
        SetContent(() => Body.Text = loadingContent ? "" : content);
        if (loadingContent)
            LoadLargeContent(content, version);
        ShowContentFeatures();
    }

    void ShowContentFeatures(List<NewFolding>? foldings = null, int firstError = -1)
    {
        ResetDocumentSearch();
        ShowWhitespace.IsEnabled = showingText;
        ApplyWhitespace();
        UpdateFoldings(foldings, firstError);
        ApplyColorScheme();
        UpdateStatus();
        UpdateEditing();
    }

    void SetContent(Action set)
    {
        Body.TextChanged -= Body_TextChanged;
        settingContent = true;
        try
        {
            set();
        }
        finally
        {
            settingContent = false;
            Body.TextChanged += Body_TextChanged;
        }
    }

    /// <summary>
    /// Builds a large document, with its XML folds, on a worker thread while the window shows an empty read-only editor,
    /// then puts it in place; a newer ShowContent call supersedes it.
    /// </summary>
    void LoadLargeContent(string content, int version)
    {
        bool fold = isXml && showingText;
        Task.Run(() =>
        {
            List<NewFolding>? foldings = null;
            int firstError = -1;
            TextDocument? document;
            try
            {
                document = LargeDocuments.Build(content, built =>
                {
                    if (fold)
                        foldings = CreateXmlFoldings(built, out firstError);
                });
            }
            catch (Exception error) when (error is OutOfMemoryException or InvalidOperationException or ArgumentException)
            {
                document = null; // Shown the usual way below.
            }
            Dispatcher.BeginInvoke(() =>
            {
                if (version != contentVersion || closed)
                    return;
                loadingContent = false;
                RemoveFoldings();
                SetContent(() =>
                {
                    if (document != null)
                        Body.Document = LargeDocuments.Adopt(document);
                    else
                        Body.Text = content;
                });
                ShowContentFeatures(foldings, firstError);
            });
        });
    }

    /// <summary>The text being edited, read back from the editor if it has changed since.</summary>
    string CurrentText()
    {
        if (textOutdated)
        {
            text = Body.Text;
            textOutdated = false;
        }
        return text;
    }

    void UpdateStatus()
    {
        string kind = !showingText ? ViewerText("HexStatus")
            : canEncodeGxt2 ? ViewerText("Gxt2AsOxt")
            : isBinaryText ? ViewerText("Gxt2ReadOnly")
            : ContentStatus();
        Status.Content = ViewerFormat("Status", name, data.Length, kind, modified ? "   " + ViewerText("Modified") : "");
    }

    string ContentStatus() => contentKind switch
    {
        "RBF as XML (read only)" => ViewerText("RbfAsXml"),
        "PSO as XML" => ViewerText("PsoAsXml"),
        "meta resource as XML" => ViewerText("MetaAsXml"),
        "Red Dead Redemption 2 language table" => ViewerText("Rdr2LanguageTable"),
        MainViewModel.DecompiledScriptKind => ViewerText("DecompiledScript"),
        null => ViewerFormat("TextStatus", EncodingName(), format.NewLine switch { "\r" => "CR", "\n" => "LF", _ => "CR LF" }),
        _ => contentKind,
    };

    string EncodingName() => format.Encoding switch
    {
        UTF8Encoding => format.Preamble.Length > 0 ? ViewerText("Utf8Bom") : "UTF-8",
        UnicodeEncoding u when u.Equals(Encoding.BigEndianUnicode) => "UTF-16 BE",
        UnicodeEncoding => "UTF-16",
        var e => e.WebName,
    };

    void Body_TextChanged(object? sender, EventArgs e)
    {
        if (!updatingMatchCarets)
            ClearMatchCarets();
        RefreshSearchAfterEdit();
        InvalidateDecorations();
        if (!showingText || Body.IsReadOnly)
            return;
        textOutdated = true;
        if (!modified)
        {
            modified = true;
            UpdateEditing();
        }
        UpdateStatus();
    }

    void Mode_Click(object sender, RoutedEventArgs e)
    {
        if (modified && HexMode.IsChecked == true && !TryEncodeForFile(out data))
        {
            TextMode.IsChecked = true;
            return;
        }
        ShowContent(HexMode.IsChecked == true);
    }

    void WordWrap_Click(object sender, RoutedEventArgs e)
    {
        settings.TextViewerWordWrap = WordWrap.IsChecked == true;
        settings.Save();
        ApplyWordWrap();
    }

    void ApplyWordWrap()
    {
        Body.WordWrap = WordWrap.IsChecked == true;
        InvalidateDecorations();
    }

    internal void ApplyColorScheme()
    {
        InvalidateDecorations();
        (uint Background, uint Foreground, uint Selection, bool Dark) colors = settings.TextEditorColors switch
        {
            TextEditorColors.Paper => (0xFBF6E9u, 0x29261Fu, 0xCEAE77u, false),
            TextEditorColors.Slate => (0x242831u, 0xF0F2F6u, 0x6085B7u, true),
            TextEditorColors.Ocean => (0x102B38u, 0xDFEDF1u, 0x518BA2u, true),
            TextEditorColors.Blue => (0xF0F7FEu, 0x21384Du, 0xA3C9E7u, false),
            TextEditorColors.Classic => (0x142356u, 0xE8EDFFu, 0x6B79A8u, true),
            TextEditorColors.Monokai => (0x272922u, 0xF5F4E5u, 0x525547u, true),
            TextEditorColors.Purple => (0xFAF4FEu, 0x382345u, 0xE2C5F0u, false),
            TextEditorColors.Twilight => (0x191721u, 0xF1EBF5u, 0x675880u, true),
            TextEditorColors.VisualStudio => (0xFAFAFAu, 0x222222u, 0xAFCFF5u, false),
            _ when App.IsDark => (0x1C222Cu, 0xE6EBF2u, 0x3B5C7Cu, true),
            _ => (0xFFFFFFu, 0x20252Cu, 0xB7D7F5u, false),
        };
        Body.Background = CreateBrush(colors.Background);
        Body.Foreground = CreateBrush(colors.Foreground);
        Body.TextArea.Caret.CaretBrush = Body.Foreground;
        Body.TextArea.SelectionBrush = CreateBrush(colors.Selection);
        Body.TextArea.SelectionForeground = Body.Foreground;
        Body.TextArea.TextView.CurrentLineBackground = colors.Dark ? DarkCurrentLineBrush : CurrentLineBrush;
        Body.TextArea.TextView.NonPrintableCharacterBrush =
            CreateBrush(colors.Dark ? 0x90A0B5u : 0x758296u);
        ApplyHighlighting(colors.Dark);
    }

    static SolidColorBrush CreateBrush(uint rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }

    byte[] Encode() => [.. format.Preamble, .. format.Encoding.GetBytes(CurrentText())];

    bool TryEncodeForFile(out byte[] bytes)
    {
        try
        {
            bytes = encodeProjectedFile != null ? encodeProjectedFile(CurrentText()) : canEncodeGxt2 ? Gxt2File.FromRawText(CurrentText()).Save() : Encode();
            return true;
        }
        catch (Exception e) when (e is InvalidDataException or OverflowException)
        {
            AppMessageBox.Show(this, e.Message, ViewerText("EditorTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            bytes = data;
            return false;
        }
    }

    void SaveCommand_CanExecute(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = CanSave && modified;

    void SaveCommand_Executed(object sender, ExecutedRoutedEventArgs e) => Save();

    /// <summary>Saves into the file's origin after an XML check for XML files. Returns false if nothing was saved.</summary>
    bool Save()
    {
        if (!CanSave)
            return false;
        if (isXml && CheckXml(quietWhenValid: true) is { } error)
        {
            var answer = AppMessageBox.Show(this, $"{error}\n\n{ViewerText("XmlContinue")}", ViewerText("XmlErrorTitle"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes)
                return false;
        }
        if (!TryEncodeForFile(out var bytes))
            return false;
        string? failure;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            failure = saveBack!(bytes);
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
        if (failure != null)
        {
            AppMessageBox.Show(this, failure, ViewerText("SaveFailed"), MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        data = bytes;
        modified = false;
        UpdateEditing();
        UpdateStatus();
        return true;
    }

    /// <summary>Returns the XML error (with line and column) or null; reports success unless asked to stay quiet.</summary>
    string? CheckXml(bool quietWhenValid)
    {
        try
        {
            var document = new XmlDocument();
            document.LoadXml(CurrentText().TrimStart('﻿'));
            if (!quietWhenValid)
                AppMessageBox.Show(this, ViewerText("XmlOk"), ViewerText("CheckXml"), MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }
        catch (XmlException e)
        {
            return ViewerFormat("XmlError", e.LineNumber, e.LinePosition, e.Message);
        }
    }

    void CheckXml_Click(object sender, RoutedEventArgs e)
    {
        if (CheckXml(quietWhenValid: false) is { } error)
            AppMessageBox.Show(this, error, ViewerText("CheckXml"), MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    void SaveAs_Click(object sender, RoutedEventArgs e)
    {
        bool hex = HexMode.IsChecked == true;
        var dialog = new SaveFileDialog
        {
            Title = ViewerText("SaveAs"),
            FileName = hex ? name + ".hex.txt"
                : textExportName ?? (canEncodeGxt2 ? Path.GetFileNameWithoutExtension(name) + ".txt"
                    : isBinaryText || isNameTable ? name + ".txt" : name),
        };
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            if (hex || (isBinaryText && !canEncodeGxt2))
                File.WriteAllText(dialog.FileName, Body.Text);
            else
                File.WriteAllBytes(dialog.FileName, Encode());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppMessageBox.Show(this, error.Message, ViewerText("SaveFailed"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (modified && CanSave)
        {
            var answer = AppMessageBox.Show(this, ViewerText("Unsaved"), Title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel || (answer == MessageBoxResult.Yes && !Save()))
                e.Cancel = true;
        }
        base.OnClosing(e);
        var bounds = fullScreen.WindowedBounds(this);
        if (e.Cancel || !IsLoaded || bounds.IsEmpty)
            return;
        settings.TextViewerWidth = bounds.Width;
        settings.TextViewerHeight = bounds.Height;
        settings.Save();
    }
}
