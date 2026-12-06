using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenSix.Core.Formats.GtaIv;
using Microsoft.Win32;

namespace OpenSix.App.Viewers;

public partial class GxtViewerWindow : Window
{
    readonly string name;
    readonly GxtFile document;
    readonly IReadOnlyDictionary<uint, string>? labels;
    EntryRow[] tableRows = [];

    public sealed record EntryRow(string Label, string HexHash, string Text);

    public GxtViewerWindow(string name, GxtFile document, IReadOnlyDictionary<uint, string>? labels)
    {
        this.name = name;
        this.document = document;
        this.labels = labels;
        InitializeComponent();
        Title = $"{name} - OpenSix GXT Viewer";
        TablePicker.ItemsSource = document.Tables;
        TablePicker.SelectedIndex = document.Tables.Count == 0 ? -1 : 0;
        ApplyFilter();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                FilterBox.Focus();
                FilterBox.SelectAll();
                e.Handled = true;
            }
        };
    }

    void Table_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (TablePicker.SelectedItem is GxtTable table)
        {
            tableRows = table.Entries.Select(entry => new EntryRow(GxtFile.Label(entry.Hash, labels), $"0x{entry.Hash:X8}", entry.Text)).ToArray();
            TablePicker.ScrollIntoView(table);
        }
        else
            tableRows = [];
        ApplyFilter();
    }

    void Filter_Changed(object sender, TextChangedEventArgs e) => ApplyFilter();

    void ApplyFilter()
    {
        if (EntriesGrid == null || ResultCount == null)
            return;
        string term = FilterBox.Text.Trim();
        var visible = term.Length == 0 ? tableRows : tableRows.Where(row =>
            row.Label.Contains(term, StringComparison.OrdinalIgnoreCase) || row.HexHash.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            row.Text.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
        EntriesGrid.ItemsSource = visible;
        EntriesGrid.SelectedIndex = visible.Length == 0 ? -1 : 0;
        string tables = $"Tables Count: {document.Tables.Count}";
        ResultCount.Text = visible.Length == tableRows.Length ? tables : $"{tables}    {visible.Length:N0} of {tableRows.Length:N0} entries";
    }

    void Entry_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (SelectedEntryText != null)
            SelectedEntryText.Text = (EntriesGrid.SelectedItem as EntryRow)?.Text ?? "";
    }

    void Export_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            FileName = Path.GetFileNameWithoutExtension(name) + ".txt",
            Filter = "GXT text export|*.txt",
            DefaultExt = ".txt",
        };
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            using var output = new StreamWriter(dialog.FileName, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            document.WriteText(output, labels);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppMessageBox.Show(this, error.Message, "GXT text export", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
