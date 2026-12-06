using System.Buffers.Binary;
using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Resources;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    bool TryOpenOrbisTextureDictionary(BrowserNode node)
    {
        try
        {
            if (!IsOrbisResource(node, ".otd", ".ytd", OrbisTextureDictionary.ResourceVersion))
                return false;
            var textures = ReadOrbisTextures(node);
            new Viewers.TextureViewerWindow(node.Name, textures.Dictionary, null, settings,
                readOnlyGame: "GTA V PlayStation 4", issues: textures.Issues)
                { Owner = Application.Current.MainWindow }.Show();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or OverflowException)
        {
            StatusMessage = $"Can't open {node.Name}. {error.Message}";
        }
        return true;
    }

    bool TryPreviewOrbisTextureDictionary(BrowserNode node, string summary)
    {
        if (node.Size is not < 64 * 1024 * 1024 || !IsOrbisResource(node, ".otd", ".ytd", OrbisTextureDictionary.ResourceVersion))
            return false;
        var textures = ReadOrbisTextures(node);
        if (textures.Dictionary.Textures.FirstOrDefault() is { } first)
            PreviewImage = Thumbnail(first, 256);
        PreviewText = summary + $"\n\n{textures.Dictionary.Textures.Count:N0} textures\n" +
            string.Join('\n', textures.Dictionary.Textures.Select(texture => $"{texture.Name}  {texture.Width}×{texture.Height}  {texture.Format}  {texture.Levels} mip levels"));
        if (textures.Issues.Count > 0)
            PreviewText += $"\n\n{textures.Issues.Count:N0} textures could not be read";
        return true;
    }

    OrbisTextureDictionary ReadOrbisTextures(BrowserNode node) => OrbisTextureDictionary.Load(ReadBytes(node)
        ?? throw new InvalidDataException("The PlayStation 4 texture dictionary data is unavailable."));

    bool IsOrbisResource(BrowserNode node, string extension, string pcExtension, uint version)
    {
        bool nativeName = node.Name.EndsWith(extension, StringComparison.OrdinalIgnoreCase);
        bool pcName = node.Name.EndsWith(pcExtension, StringComparison.OrdinalIgnoreCase);
        if (node is ArchiveFileNode archive)
            return (nativeName || pcName) && archive.Owner.Archive.Platform == Rpf7Platform.PlayStation4;
        if (node is not DiskFileNode file || (!nativeName && !(pcName && Game?.ArchivePlatform == Rpf7Platform.PlayStation4)))
            return false;
        // Some loose console extensions also identify text descriptors.
        Span<byte> header = stackalloc byte[16];
        using var input = file.Info.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return input.ReadAtLeast(header, header.Length, false) == header.Length &&
            BinaryPrimitives.ReadUInt32LittleEndian(header) == Rsc7Resource.Magic &&
            BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) == version;
    }
}
