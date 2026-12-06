using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Input;
using OpenSix.App.Browsing;
using OpenSix.App.Infrastructure;
using OpenSix.App.Services;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    /// <summary>The text viewer's content kind for decompiled scripts; it picks the C-like highlighting.</summary>
    internal const string DecompiledScriptKind = "Decompiled script";

    public ICommand DecompileScriptCommand { get; private set; } = null!;

    void InitializeScripts() =>
        DecompileScriptCommand = new RelayCommand(p => DecompileScripts(Selected(p).ToArray()),
            p => !IsBusy && Selected(p).Any(IsDecompilableScript));

    /// <summary>One script opens as code in the viewer; several are decompiled into a folder as .c files.</summary>
    void DecompileScripts(IReadOnlyList<BrowserNode> selected)
    {
        var scripts = selected.Where(IsDecompilableScript).ToArray();
        if (scripts.Length == 1)
            DecompileScript(scripts[0]);
        else if (scripts.Length > 1)
            SaveDecompiledScripts(scripts);
    }

    /// <summary>
    /// Decompiles several scripts into a chosen folder, each as &lt;name&gt;.c written exactly as the tool produced it, with
    /// the same progress window and Cancel as Save content.
    /// </summary>
    async void SaveDecompiledScripts(BrowserNode[] scripts)
    {
        if (IsBusy || Application.Current.MainWindow is not { } owner)
            return;
        string title = InterfaceLocalization.Text("Ui.Script.Title");
        if (settings.FindScriptDecompiler() is not { } executable)
        {
            AppMessageBox.Show(owner, InterfaceLocalization.Text("Ui.Script.EngineMissing"), title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (ChooseArchiveExportFolder(owner, title) is not { } folder)
            return;
        var decompiler = new ScriptDecompiler(executable);
        await SaveWithProgress(owner, title, scripts.Length,
            saved => saved == 1 ? "Decompiled 1 script." : $"Decompiled {saved:N0} scripts.",
            (reportItem, issues) => RunContentExport(scripts, folder, raw: false, issues, reportItem, decompiler));
    }

    /// <summary>A GTA V (PC) script, which GTA V Script Decompiler can read.</summary>
    static bool IsDecompilableScript(BrowserNode node) =>
        !node.IsContainer && node.Name.EndsWith(".ysc", StringComparison.OrdinalIgnoreCase) && UsesGtaVFormats(node);

    /// <summary>
    /// Shows a script as the code the user's GTA V Script Decompiler writes for it, read-only. OpenSix does not include
    /// that tool, so without it this only says how to set it up.
    /// </summary>
    async void DecompileScript(BrowserNode? node)
    {
        if (node == null || !IsDecompilableScript(node) || Application.Current.MainWindow is not { } owner)
            return;
        string title = InterfaceLocalization.Text("Ui.Script.Title");
        if (settings.FindScriptDecompiler() is not { } executable)
        {
            AppMessageBox.Show(owner, InterfaceLocalization.Text("Ui.Script.EngineMissing"), title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        using var cancel = new CancellationTokenSource();
        string decompiling = string.Format(InterfaceLocalization.Text("Ui.Script.Decompiling"), node.Name);
        var progress = new Tools.ProgressWindow(owner, title, decompiling, cancel.Cancel);
        progress.Show();
        StatusMessage = decompiling;
        byte[] data, code;
        try
        {
            data = await Task.Run(() => ReadBytes(node), cancel.Token) ?? throw new IOException($"{node.Name} could not be read.");
            code = await new ScriptDecompiler(executable).DecompileAsync(data, node.Name, cancel.Token);
        }
        catch (OperationCanceledException)
        {
            progress.Close();
            StatusMessage = string.Format(InterfaceLocalization.Text("Ui.Script.Cancelled"), node.Name);
            return;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            progress.Close();
            StatusMessage = string.Format(InterfaceLocalization.Text("Ui.Script.Failed"), node.Name);
            AppMessageBox.Show(owner, StatusMessage + "\n\n" + e.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        progress.Close();
        StatusMessage = "";
        // The tool writes UTF-8 without a BOM, so Save As in the viewer writes these bytes back unchanged.
        new Viewers.TextViewerWindow(settings, node.Name, data, hex: false, contentKind: DecompiledScriptKind,
            displayText: new UTF8Encoding(false).GetString(code), textExportName: Path.ChangeExtension(node.Name, ".c"))
            { Owner = owner }.Show();
    }
}
