using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Formats.GtaIv;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    bool TryOpenIvTextureDictionary(BrowserNode node, bool edit)
    {
        if (Game is not { Kind: GameKind.GtaIv or GameKind.Eflc } game ||
            !node.Name.EndsWith(".wtd", StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            var bytes = ReadBytes(node) ?? throw new InvalidDataException("Could not read the texture dictionary.");
            var textures = WtdTextureDictionary.Load(bytes);
            bool editable = edit && textures.Issues.Count == 0;
            new TextureViewerWindow(node.Name, textures.Dictionary, editable ? SaveBackFor(node) : null, settings,
                readOnlyGame: editable ? null : game.Title, issues: textures.Issues, serialize: textures.Save)
                { Owner = Application.Current.MainWindow }.Show();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            StatusMessage = $"Can't open {node.Name}: {error.Message}";
        }
        return true;
    }
}
