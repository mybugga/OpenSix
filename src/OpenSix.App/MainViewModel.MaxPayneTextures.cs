using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Formats.MaxPayne3;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    bool TryOpenMaxPayneTextureDictionary(BrowserNode node, bool edit)
    {
        if (Game is not { Kind: GameKind.MaxPayne3 } game ||
            !node.Name.EndsWith(".wtd", StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            byte[] bytes = ReadBytes(node) ?? throw new InvalidDataException("Could not read the texture dictionary.");
            var textures = MaxPayneDrawable.LoadTextures(bytes, out var issues);
            bool editable = edit && issues.Count == 0 && MaxPayneTextureDictionaryWriter.CanWrite(textures.Textures);
            new TextureViewerWindow(node.Name, textures, editable ? SaveBackFor(node) : null, settings,
                readOnlyGame: editable ? null : game.Title, issues: issues,
                serialize: () => MaxPayneTextureDictionaryWriter.Write(textures.Textures),
                editorFormats: TextureImportOptionsWindow.MaxPayneFormats, validateTexture: MaxPayneTextureDictionaryWriter.ValidateTexture,
                allowLegacyDdsVolumesAndCubemaps: true)
                { Owner = Application.Current.MainWindow }.Show();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            StatusMessage = $"Can't open {node.Name}: {error.Message}";
        }
        return true;
    }
}
