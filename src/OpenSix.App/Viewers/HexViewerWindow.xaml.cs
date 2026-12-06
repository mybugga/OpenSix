using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using OpenSix.App.Infrastructure;
using OpenSix.App.Services;
using OpenSix.Core.Formats;
using Microsoft.Win32;

namespace OpenSix.App.Viewers;

public partial class HexViewerWindow : Window
{
    readonly BinaryViewSource source;
    readonly string filename;
    CancellationTokenSource? pendingSearch;
    long? lastMatch;
    bool closed;
    bool saving;
    readonly FullScreenWindow fullScreen = new();

    internal HexViewerWindow(string filename, Stream input)
    {
        InitializeComponent();
        this.filename = filename;
        source = new BinaryViewSource(input);
        Title = $"{filename} – {Label("Title")}";
        Bytes.SetSource(source);
        Bytes.Changed += RefreshPosition;
        Rows.ValueChanged += (_, _) => Bytes.ScrollTo((long)Rows.Value);
        Loaded += (_, _) =>
        {
            RefreshPosition();
            Bytes.Focus();
        };
    }

    static string Label(string name) => InterfaceLocalization.Text("Ui.Hex." + name);

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (IsLoaded && e.Property == LanguageProperty)
        {
            Title = $"{filename} – {Label("Title")}";
            RefreshPosition();
        }
    }

    void RefreshPosition()
    {
        Rows.Maximum = Bytes.MaximumRow;
        Rows.LargeChange = Bytes.VisibleRows;
        Rows.ViewportSize = Bytes.VisibleRows;
        Rows.Value = Bytes.FirstRow;
        FileStatus.Content = string.Format(CultureInfo.CurrentUICulture, Label("Status"),
            Bytes.CaretOffset, source.Length, Bytes.SelectionLength);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        bool control = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (control && e.Key == Key.G)
            GoToOffset();
        else if (control && e.Key == Key.F)
            ShowFind();
        else if (control && e.Key == Key.C && Bytes.IsKeyboardFocusWithin)
            CopySelection(hex: !shift);
        else if (e.Key == Key.F3 || (e.Key == Key.Enter && Query.IsFocused))
            _ = Find(shift);
        else if (e.Key == Key.F11 && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (!e.IsRepeat)
                ToggleFullScreen();
        }
        else if (e.Key == Key.Escape)
        {
            if (FindPanel.Visibility == Visibility.Visible)
                CloseFind();
            else if (fullScreen.IsEnabled)
                ToggleFullScreen();
            else
                Close();
        }
        else
        {
            base.OnPreviewKeyDown(e);
            return;
        }
        e.Handled = true;
    }

    void GoTo_Click(object sender, RoutedEventArgs e) => GoToOffset();
    void ShowFind_Click(object sender, RoutedEventArgs e) => ShowFind();
    void CloseFind_Click(object sender, RoutedEventArgs e) => CloseFind();
    void CopyHex_Click(object sender, RoutedEventArgs e) => CopySelection(hex: true);
    void CopyText_Click(object sender, RoutedEventArgs e) => CopySelection(hex: false);
    async void FindNext_Click(object sender, RoutedEventArgs e) => await Find(false);
    async void FindPrevious_Click(object sender, RoutedEventArgs e) => await Find(true);

    void GoToOffset()
    {
        string? entered = Prompt.Show(this, Label("GoTo"), Label("OffsetPrompt"), $"0x{Bytes.CaretOffset:X}");
        if (entered == null)
            return;
        if (!TryOffset(entered, out long offset))
        {
            ActionStatus.Content = Label("InvalidOffset");
            return;
        }
        Bytes.SelectBytes(offset);
        Bytes.Focus();
        ActionStatus.Content = null;
    }

    internal static bool TryOffset(string text, out long offset)
    {
        text = text.Trim();
        bool hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        return long.TryParse(hex ? text.AsSpan(2) : text.AsSpan(), hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None,
            CultureInfo.InvariantCulture, out offset) && offset >= 0;
    }

    void ShowFind()
    {
        FindPanel.Visibility = Visibility.Visible;
        Query.Focus();
        Query.SelectAll();
    }

    void CloseFind()
    {
        pendingSearch?.Cancel();
        FindPanel.Visibility = Visibility.Collapsed;
        Bytes.Focus();
        ActionStatus.Content = null;
    }

    void Query_Changed(object sender, RoutedEventArgs e)
    {
        pendingSearch?.Cancel();
        lastMatch = null;
        if (ActionStatus != null)
            ActionStatus.Content = null;
    }

    async Task Find(bool backwards)
    {
        string query = Query.Text;
        if (query.Length == 0)
        {
            ShowFind();
            return;
        }
        byte[] pattern;
        try
        {
            pattern = QueryKind.SelectedIndex == 0 ? ParseHex(query) : Encoding.UTF8.GetBytes(query);
        }
        catch (FormatException)
        {
            ActionStatus.Content = Label("InvalidPattern");
            return;
        }

        pendingSearch?.Cancel();
        using var cancellation = new CancellationTokenSource();
        pendingSearch = cancellation;
        long start = lastMatch is { } previous && Bytes.SelectionStart == previous && Bytes.SelectionLength == pattern.Length
            ? previous + (backwards ? -1 : 1)
            : Bytes.CaretOffset;
        ActionStatus.Content = Label("Searching");
        try
        {
            var token = cancellation.Token;
            long result = await Task.Run(() =>
            {
                long found = source.Find(pattern, start, backwards, token);
                return found >= 0 ? found : source.Find(pattern, backwards ? source.Length - 1 : 0, backwards, token);
            }, token);
            if (closed || cancellation.IsCancellationRequested)
                return;
            lastMatch = result >= 0 ? result : null;
            if (result >= 0)
                Bytes.SelectBytes(result, pattern.Length);
            ActionStatus.Content = result >= 0
                ? string.Format(CultureInfo.CurrentUICulture, Label("Found"), result)
                : Label("NotFound");
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or ObjectDisposedException)
        {
            if (!closed && !cancellation.IsCancellationRequested)
                ActionStatus.Content = error.Message;
        }
        finally
        {
            if (ReferenceEquals(pendingSearch, cancellation))
                pendingSearch = null;
        }
    }

    static byte[] ParseHex(string value)
    {
        string digits = string.Concat(value.Where(ch => !char.IsWhiteSpace(ch)));
        if (digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            digits = digits[2..];
        if (digits.Length == 0)
            throw new FormatException();
        return Convert.FromHexString(digits);
    }

    void CopySelection(bool hex)
    {
        long length = Bytes.SelectionLength;
        if (length == 0)
            return;
        if (length > (Array.MaxLength - 1) / (hex ? 4 : 2))
        {
            ActionStatus.Content = Label("SelectionTooLarge");
            return;
        }
        try
        {
            var bytes = new byte[(int)length];
            source.Read(Bytes.SelectionStart, bytes);
            string text = hex ? Convert.ToHexString(bytes) :
                string.Create(bytes.Length, bytes, (characters, selected) =>
                {
                    for (int i = 0; i < selected.Length; i++)
                        characters[i] = HexDump.Printable(selected[i]);
                });
            Clipboard.SetText(text);
        }
        catch (Exception error) when (error is IOException or ExternalException)
        {
            ActionStatus.Content = error.Message;
        }
    }

    async void SaveAs_Click(object sender, RoutedEventArgs e)
    {
        if (saving)
            return;
        var dialog = new SaveFileDialog { FileName = filename + ".hex.txt", Filter = "Text files (*.txt)|*.txt" };
        if (dialog.ShowDialog(this) != true)
            return;

        saving = true;
        try
        {
            await Task.Run(() => MainViewModel.WriteContentFile(dialog.FileName, output =>
            {
                using var writer = new StreamWriter(output);
                byte[] buffer = new byte[64 * 1024];
                for (long offset = 0; offset < source.Length;)
                {
                    Span<byte> bytes = buffer.AsSpan(0, (int)Math.Min(buffer.Length, source.Length - offset));
                    source.Read(offset, bytes);
                    writer.Write(HexDump.FormatRange(bytes, offset));
                    offset += bytes.Length;
                }
            }));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            if (!closed)
                ActionStatus.Content = error.Message;
        }
        finally
        {
            saving = false;
        }
    }

    void FullScreen_Click(object sender, RoutedEventArgs e) => ToggleFullScreen();

    void ToggleFullScreen() => fullScreen.Set(this, !fullScreen.IsEnabled);

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        pendingSearch?.Cancel();
        source.Dispose();
        base.OnClosed(e);
    }
}
