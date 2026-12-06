using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Formats.Meta;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    static bool IsMaxPayneCutsceneName(string name) => Path.GetExtension(name).Equals(".cut", StringComparison.OrdinalIgnoreCase);

    bool TryOpenMaxPayneCutscene(BrowserNode node, bool edit)
    {
        if (node is not (DiskFileNode or LegacyArchiveFileNode) || LegacySessionFor(node)?.Kind != GameKind.MaxPayne3 ||
            !IsMaxPayneCutsceneName(node.Name))
            return false;

        try
        {
            byte[] data = ReadBytes(node) ?? throw new InvalidDataException("Could not read the cutscene definition.");
            var viewer = TextViewerWindow.CreateMaxPayneCutsceneViewer(settings, node.Name, data, RbfFile.ToXml(data),
                SaveBackFor(node), edit ? CanEditFor(node) : static () => false);
            viewer.Owner = Application.Current.MainWindow;
            viewer.Show();
        }
        catch (Exception error) when (IsOpenFormatsFileError(error))
        {
            StatusMessage = $"Can't open {node.Name}. {error.Message}";
        }
        return true;
    }
}
