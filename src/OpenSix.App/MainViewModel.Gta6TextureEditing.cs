using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;
using OpenSix.Core.Mods;

namespace OpenSix.App;

/// <summary>
/// Replacing textures of GTA VI's texture database files (<c>data/ttdb/**/*.ttpf</c>) in Edit mode: in the file's copy in
/// the "mods" folder (made first, with mods support installed when it isn't), which larp loads through OpenSix's plugin, or
/// in the game's own file when the user chooses. The new image keeps the texture's size and format, and is fitted
/// in place (<see cref="Gta6TexturePack.ReplaceTexture(string, ulong, byte[], int, int, int, List{ValueTuple{long, long}}?)"/>).
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>The texture viewer's in-game Replace for a texture database file, in Edit mode for GTA VI; else null.</summary>
    Func<Texture, string, Task<Texture?>>? Gta6TexturePackReplace(string path) =>
        IsEditMode && Mods is { LoadedByRunner: true } mods && (mods.IsInMods(path) || mods.IsInGame(path))
            ? (texture, image) => ReplaceGta6PackTexture(path, texture, image)
            : null;

    async Task<Texture?> ReplaceGta6PackTexture(string path, Texture texture, string image)
    {
        if (Mods is not { LoadedByRunner: true } mods)
            return null;
        ulong hash = texture.Name.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && ulong.TryParse(texture.Name[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong parsed)
            ? parsed : Gta6TextureDatabase.NameHash(texture.Name);
        string? target = mods.IsInMods(path) ? path : await Gta6ModsFileCopy(path, texture.Name);
        if (target == null)
            return null;
        Gta6TexturePack pack;
        try
        {
            pack = await Task.Run(() => Gta6TexturePack.Open(target));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
        {
            AppMessageBox.Show($"{Path.GetFileName(target)} could not be read.\n\n{error.Message}", "OpenSix - Error", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
        if (pack.Find(hash) is not { } entry)
        {
            AppMessageBox.Show($"{texture.Name} was not found in {Path.GetFileName(target)}.", "OpenSix - Error", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
        byte[] bgra;
        try
        {
            bgra = await Task.Run(() => ReadImageBgra(image, entry.Width, entry.Height, out _, out _));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException or FileFormatException or ArgumentException)
        {
            AppMessageBox.Show($"{Path.GetFileName(image)} could not be read.\n\n{error.Message}", "OpenSix - Error", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
        var (width, height) = ImageSize(image);
        if ((width, height) != (entry.Width, entry.Height) && AppMessageBox.Show(
                $"{Path.GetFileName(image)} is {width}x{height}; {texture.Name} is {entry.Width}x{entry.Height}, and a texture of the game keeps its size.\n\n" +
                "Resize the image to fit?", "OpenSix - Replace texture", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return null;
        IsBusy = true;
        try
        {
            await Task.Run(() => Gta6TexturePack.ReplaceTexture(target, hash, bgra, entry.Width, entry.Height));
            StatusMessage = $"{texture.Name} replaced in {Path.GetFileName(target)}" + (mods.IsInMods(target) ? " (the copy in the \"mods\" folder)." : ".");
            return await Task.Run(() => Gta6TexturePack.Open(target).ReadTexture(entry, texture.Name, out _, Gta6TexturePackSize));
        }
        catch (Gta6TextureDoesNotFitException error)
        {
            AppMessageBox.Show($"{texture.Name} could not be replaced: the new image doesn't compress into the place the texture has in the file.\n\n" +
                $"{error.Message}\n\nAn image with less fine detail (or noise) fits more easily.", "OpenSix - Replace texture", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
        {
            AppMessageBox.Show($"{texture.Name} could not be replaced.\n\n{error.Message}", "OpenSix - Error", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// The texture viewer's in-game Replace for a texture dictionary (<c>.ztd</c>) in a GTA VI archive, in Edit mode; else
    /// null. The first replacement moves to the archive's copy in the "mods" folder (made when needed); later ones use it.
    /// </summary>
    Func<Texture, string, Task<Texture?>>? Gta6DictionaryReplace(Rpf9FileNode node)
    {
        if (!IsEditMode || !CanReplaceGta6Entry(node))
            return null;
        string path = node.DisplayPath;
        return async (texture, image) =>
        {
            if (FindNode(path) is not Rpf9FileNode current)
            {
                AppMessageBox.Show($"{Path.GetFileName(path)} is no longer open.", "OpenSix - Error", MessageBoxButton.OK, MessageBoxImage.Error);
                return null;
            }
            if (!IsInGta6Mods(current))
            {
                if (await Gta6ModsTwin(current, "replaces the texture") is not { } twin)
                    return null;
                current = twin;
                path = twin.DisplayPath;
            }
            return await ReplaceGta6DictionaryTexture(current, texture, image, root: 0);
        };
    }

    /// <summary>
    /// The model viewer's in-game Replace for the textures a GTA VI model embeds, in Edit mode; else null. As
    /// <see cref="Gta6DictionaryReplace"/>: the first replacement moves to the archive's copy in the "mods" folder.
    /// </summary>
    Func<Texture, string, Task<Texture?>>? Gta6EmbeddedReplace(Rpf9FileNode node)
    {
        if (!IsEditMode || !CanReplaceGta6Entry(node))
            return null;
        string path = node.DisplayPath;
        return async (texture, image) =>
        {
            if (FindNode(path) is not Rpf9FileNode current)
            {
                AppMessageBox.Show($"{Path.GetFileName(path)} is no longer open.", "OpenSix - Error", MessageBoxButton.OK, MessageBoxImage.Error);
                return null;
            }
            if (!IsInGta6Mods(current))
            {
                if (await Gta6ModsTwin(current, "replaces the texture") is not { } twin)
                    return null;
                current = twin;
                path = twin.DisplayPath;
            }
            return await ReplaceGta6DictionaryTexture(current, texture, image, root: -1);
        };
    }

    /// <summary>
    /// Replaces a texture of a texture dictionary in a resource of a "mods" archive copy (a <c>.ztd</c>, or a drawable's
    /// embedded textures at <paramref name="root"/>): same size and format, the resource written back in place when it fits,
    /// else redirected (<see cref="WriteGta6Replacement"/>). Gives the texture as it now reads.
    /// </summary>
    async Task<Texture?> ReplaceGta6DictionaryTexture(Rpf9FileNode node, Texture texture, string image, long root)
    {
        if (node.Entry is not { IsResource: true, ResourceFlags: ulong flags } entry)
            return null;
        var (width, height) = (texture.Width, texture.Height);
        var (imageWidth, imageHeight) = ImageSize(image);
        if ((imageWidth, imageHeight) != (width, height) && AppMessageBox.Show(
                $"{Path.GetFileName(image)} is {imageWidth}x{imageHeight}; {texture.Name} is {width}x{height}, and a texture of the game keeps its size.\n\n" +
                "Resize the image to fit?", "OpenSix - Replace texture", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return null;
        byte[] data;
        try
        {
            data = await Task.Run(() =>
            {
                var resource = node.Extract();
                var bgra = ReadImageBgra(image, width, height, out _, out _);
                // root -1: the textures a drawable resource embeds, wherever its drawables keep them.
                if (root < 0)
                    Gta6TextureDictionary.ReplaceEmbeddedTexture(resource, flags, entry.Flags, texture.Name, bgra, width, height);
                else
                    Gta6TextureDictionary.ReplaceTexture(resource, flags, root, texture.Name, bgra, width, height);
                return resource;
            });
        }
        catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException or ArgumentException or FileFormatException)
        {
            AppMessageBox.Show($"{texture.Name} could not be replaced.\n\n{error.Message}", "OpenSix - Replace texture", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
        await WriteGta6Replacement(node, Core.Archives.Rpf9.Rpf9Replacement.FromResource(data, flags, entry.Flags),
            $"{texture.Name} replaced in {node.Name}" + (IsInGta6Mods(node) ? " (the copy in the \"mods\" folder)." : "."));
        if (root == 0)
            return Gta6TextureDictionary.Load(data, flags).Dictionary.Textures.FirstOrDefault(t => t.Name == texture.Name) ?? texture;
        return Gta6DrawableFile.Load(data, flags, entry.Flags).Drawables.Select(d => d.Model.EmbeddedTextures?.Textures
            .FirstOrDefault(t => string.Equals(t.Name, texture.Name, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(t => t != null) ?? texture;
    }

    /// <summary>
    /// The file to change for a loose file of the game (a texture database): its copy in the "mods" folder (recommended;
    /// made after asking, with mods support installed when it isn't) or, when the user chooses, the game's own file. Null when
    /// declined or when it fails. As for archives (<see cref="Gta6ModsTwin"/>), the game's own file isn't offered when the user
    /// chose to edit only in the "mods" folder or when it has a copy there.
    /// </summary>
    async Task<string?> Gta6ModsFileCopy(string path, string what)
    {
        if (Mods is not { LoadedByRunner: true } mods || !mods.IsInGame(path))
            return null;
        string relative = path[(mods.GameRoot.Length + 1)..];
        string twin = Path.Combine(mods.Root, relative);
        if (File.Exists(twin) && mods.IsPluginInstalled)
            return twin;
        bool install = !mods.IsPluginInstalled;
        bool direct = !EditOnlyInMods && !File.Exists(twin);
        if (direct && settings.Gta6EditTarget == Gta6EditTarget.GameFile)
            return path;
        if (!direct || settings.Gta6EditTarget != Gta6EditTarget.ModsCopy)
        {
            var answer = AskGta6EditTarget(
                $"{Path.GetFileName(path)} is one of GTA VI's own files. Where should OpenSix make the change ({what})?\n\n" +
                (File.Exists(twin) ? "Yes: change its copy in the \"mods\" folder" : "Yes: copy it to the \"mods\" folder and change the copy") +
                " (recommended: the game's own files stay as they are, and the game loads the copy" +
                (install ? " once OpenSix's mods support, a plugin beside larp.exe, is installed" : "") + ")." +
                (direct ? "\n\nNo: change the game's own file." : ""), direct);
            if (direct && answer == MessageBoxResult.No)
                return path;
            if (answer is not (MessageBoxResult.Yes or MessageBoxResult.OK))
                return null;
        }
        if (install && !await InstallGta6ModsSupport())
            return null;
        if (!File.Exists(twin) && !await CopyToModsWithProgress(relative))
            return null;
        RefreshDiskListing(Path.GetDirectoryName(twin)!);
        return twin;
    }

    static (int Width, int Height) ImageSize(string image)
    {
        if (Path.GetExtension(image).Equals(".dds", StringComparison.OrdinalIgnoreCase))
        {
            var dds = DdsReader.Read(File.ReadAllBytes(image), Path.GetFileNameWithoutExtension(image));
            return (dds.Width, dds.Height);
        }
        using var input = File.OpenRead(image);
        var frame = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        return (frame.PixelWidth, frame.PixelHeight);
    }

    /// <summary>An image file's pixels as BGRA, scaled to <paramref name="width"/> x <paramref name="height"/> when it isn't that size.</summary>
    static byte[] ReadImageBgra(string image, int width, int height, out int sourceWidth, out int sourceHeight)
    {
        BitmapSource source;
        if (Path.GetExtension(image).Equals(".dds", StringComparison.OrdinalIgnoreCase))
        {
            var dds = DdsReader.Read(File.ReadAllBytes(image), Path.GetFileNameWithoutExtension(image));
            var pixels = BcDecoder.DecodeToBgra(dds, 0);
            source = BitmapSource.Create(dds.Width, dds.Height, 96, 96, PixelFormats.Bgra32, null, pixels, dds.Width * 4);
        }
        else if (Path.GetExtension(image).Equals(".tga", StringComparison.OrdinalIgnoreCase))
        {
            using var input = File.OpenRead(image);
            var tga = TgaReader.Read(input);
            source = BitmapSource.Create(tga.Width, tga.Height, 96, 96, PixelFormats.Bgra32, null, tga.Bgra, tga.Width * 4);
        }
        else
        {
            using var input = File.OpenRead(image);
            source = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        }
        sourceWidth = source.PixelWidth;
        sourceHeight = source.PixelHeight;
        if (source.Format != PixelFormats.Bgra32)
            source = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        if (source.PixelWidth != width || source.PixelHeight != height)
            source = new TransformedBitmap(source, new ScaleTransform((double)width / source.PixelWidth, (double)height / source.PixelHeight));
        var result = new byte[width * height * 4];
        source.CopyPixels(result, width * 4, 0);
        return result;
    }
}
