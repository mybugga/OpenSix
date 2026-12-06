using System.IO;
using System.Text;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Formats.Rdr2;
using OpenSix.Core.Resources;
using Microsoft.Win32;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    public Rdr2ArchiveSession? Rdr2 { get; private set; }

    void InitializeRdr2(GameInstallation game) => Rdr2 = game.IsRdr2 ? new Rdr2ArchiveSession(game.Folder) : null;

    static bool IsRdr2LanguageTableName(string name) => Path.GetExtension(name).Equals(".yldb", StringComparison.OrdinalIgnoreCase);

    /// <summary>A language table in a folder while RDR2 is selected, which Edit mode can rebuild.</summary>
    bool IsLooseRdr2LanguageTable(BrowserNode node) => Rdr2 != null && IsRdr2LanguageTableName(node.Name) &&
        node is DiskFileNode { Parent: DiskFolderNode };

    bool TryOpenRdr2LanguageTable(BrowserNode node, bool edit = false)
    {
        if (!IsRdr2LanguageTableName(node.Name))
            return false;
        try
        {
            if (ReadBytes(node) is not { } bytes)
                return true;
            if (edit && Rdr2 is { } session && IsLooseRdr2LanguageTable(node) &&
                EditableRdr2LanguageText(session.LoadLanguageTable(bytes), session.TextLabel) is { } editable)
            {
                string? oodle = session.OodleLibrary;
                var editor = Viewers.TextViewerWindow.CreateRdr2LanguageTableEditor(settings, node.Name, bytes, editable,
                    text => YldbFile.FromText(text).Save(oodle), SaveBackFor(node), CanEditFor(node));
                editor.Owner = Application.Current.MainWindow;
                editor.Show();
                return true;
            }
            string display = ReadRdr2LanguageTable(bytes);
            new Viewers.TextViewerWindow(settings, node.Name, bytes, hex: false, contentKind: "Red Dead Redemption 2 language table",
                displayText: display, textExportName: Path.ChangeExtension(node.Name, ".txt"))
                { Owner = Application.Current.MainWindow }.Show();
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException)
        {
            StatusMessage = $"Can't open {node.Name}: {e.Message}";
        }
        return true;
    }

    bool TryPreviewRdr2LanguageTable(BrowserNode node)
    {
        if (!IsRdr2LanguageTableName(node.Name) || node.Size is not <= 256 * 1024 ||
            ReadBytes(node) is not { } bytes)
            return false;
        string text = ReadRdr2LanguageTable(bytes);
        PreviewText = text[..Math.Min(8192, text.Length)];
        return true;
    }

    string ReadRdr2LanguageTable(byte[] bytes) => Rdr2?.ReadLanguageTable(bytes) ?? YldbFile.Load(Rsc8Resource.Load(bytes)).ToText();

    /// <summary>
    /// The text view of a table that can be saved back: names only where they hash back to their label, and no value
    /// with a line break, which one "label = text" line cannot hold. Returns null for a table that must stay read-only.
    /// </summary>
    static string? EditableRdr2LanguageText(YldbFile table, Func<uint, string?> names) =>
        table.Entries.Any(entry => entry.Text.AsSpan().ContainsAny('\r', '\n')) ? null
            : table.ToText(hash => YldbFile.SafeName(hash, names(hash)));

    /// <summary>Exports the selected language table as OpenIV's Version 5 40 openFormats text.</summary>
    void ExportRdr2LanguageTableOxt(BrowserNode node)
    {
        try
        {
            if (Rdr2 is not { } session || ReadBytes(node) is not { } bytes)
                return;
            var dialog = new SaveFileDialog
            {
                Title = InterfaceLocalization.Text("Ui.Main.ExportYldbOxtTitle"),
                FileName = Path.GetFileNameWithoutExtension(node.Name) + ".oxt",
                Filter = "openFormats text tables (*.oxt)|*.oxt",
            };
            if (dialog.ShowDialog() != true)
                return;
            WriteContentText(dialog.FileName, session.LoadLanguageTable(bytes).ToOpenFormats(session.TextLabel), OxtEncoding);
            StatusMessage = $"Exported {dialog.FileName}.";
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppMessageBox.Show(e.Message, InterfaceLocalization.Text("Ui.Main.ExportYldbOxtTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>Rebuilds a language table from openFormats text, compressed with the installation's Oodle library.</summary>
    static byte[] ImportRdr2LanguageTable(string path, string? oodleLibrary)
    {
        try
        {
            return YldbFile.FromOpenFormats(File.ReadAllText(path, new UTF8Encoding(false, throwOnInvalidBytes: true))).Save(oodleLibrary);
        }
        catch (DecoderFallbackException error)
        {
            throw new InvalidDataException("The OXT file contains invalid text.", error);
        }
    }

    async void ImportRdr2Names()
    {
        if (Rdr2 is not { } session || IsBusy || Application.Current.MainWindow is not { } owner)
            return;
        var dialog = new OpenFileDialog
        {
            Title = "Import archive name lists named after their RPFs",
            Filter = "RDR2 archive name lists (*.txt)|*.txt",
            Multiselect = true,
        };
        if (dialog.ShowDialog(owner) != true)
            return;

        IsBusy = true;
        StatusMessage = "Importing Red Dead Redemption 2 archive names…";
        try
        {
            int added = await Task.Run(() => session.ImportNames(dialog.FileNames));
            if (ReferenceEquals(Rdr2, session))
                RefreshAfterExternalChange();
            StatusMessage = added == 0 ? "These archive names are already imported." : $"Imported {added:N0} RDR2 archive names.";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            StatusMessage = "Red Dead Redemption 2 name import failed.";
            AppMessageBox.Show(owner, error.Message, dialog.Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            IsBusy = false;
        }
    }

    async void ImportRdr2Keys()
    {
        if (Rdr2 is not { } session || IsBusy || Application.Current.MainWindow is not { } owner)
            return;
        var dialog = new OpenFileDialog
        {
            Title = "Import Red Dead Redemption 2 archive keys",
            Filter = "OpenIV or RDR2 key file|OpenIV.exe;*.bin|OpenIV 4.1 build 1502|OpenIV.exe|RDR2 key file|*.bin",
        };
        if (dialog.ShowDialog(owner) != true)
            return;

        IsBusy = true;
        StatusMessage = "Importing Red Dead Redemption 2 archive keys…";
        try
        {
            string? namesError = await Task.Run(() => session.ImportKeys(dialog.FileName));
            if (ReferenceEquals(Rdr2, session))
                RefreshAfterExternalChange();
            StatusMessage = namesError == null ? "Red Dead Redemption 2 archive keys imported." :
                $"Red Dead Redemption 2 archive keys imported. A name list could not be imported. {namesError}";
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusMessage = "Red Dead Redemption 2 key import failed.";
            AppMessageBox.Show(owner, e.Message, dialog.Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            IsBusy = false;
        }
    }
}
