using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Formats.GtaIv;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    /// <summary>Opens a GTA IV or EFLC script in the SCO Viewer, as OpenIV does on double click.</summary>
    bool TryOpenIvScript(BrowserNode node)
    {
        if (!node.Name.EndsWith(".sco", StringComparison.OrdinalIgnoreCase))
            return false;
        try
        {
            if (ReadBytes(node) is not { } data || ReadIvScript(data) is not { } script)
                return false;
            new Viewers.ScoViewerWindow(settings, node.Name, script) { Owner = Application.Current.MainWindow }.Show();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            StatusMessage = $"Can't open {node.Name}. {error.Message}";
        }
        return true;
    }

    /// <summary>View as Text keeps the plain disassembly listing in the text viewer.</summary>
    bool TryViewIvScriptText(BrowserNode node, byte[] data)
    {
        ScoScript? script;
        try
        {
            script = node.Name.EndsWith(".sco", StringComparison.OrdinalIgnoreCase) ? ReadIvScript(data) : null;
        }
        catch (InvalidDataException)
        {
            script = null;
        }
        if (script == null)
            return false;
        new Viewers.TextViewerWindow(settings, node.Name, data, hex: false, contentKind: "SCO disassembly",
            displayText: script.ToDisassembly(), textExportName: Path.ChangeExtension(node.Name, ".txt"))
            { Owner = Application.Current.MainWindow }.Show();
        return true;
    }

    ScoScript? ReadIvScript(byte[] data)
    {
        bool isIv = Game is { Kind: GameKind.GtaIv or GameKind.Eflc };
        if (!isIv && !ScoScript.HasSignature(data))
            return null;
        return (isIv ? LegacyArchives?.ReadScript(data) : null) ?? ScoScript.Load(data);
    }
}
