using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;

namespace OpenSix.App;

/// <summary>
/// Replacing textures of GTA VI in Edit mode: of its texture database files (<c>data/ttdb/**/*.ttpf</c>), of texture
/// dictionaries, and those a model embeds. The new image keeps the texture's size and format, and in a database it is fitted
/// into the old one's place (<see cref="Gta6TexturePack.ReplaceTexture(string, ulong, byte[], int, int, int)"/>).
/// The change is kept in the "mods" folder as for any other file (<see cref="Gta6FileToChange"/>), and textures of databases
/// have a list of their own (<see cref="Gta6TextureEdits"/>).
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>The texture viewer's in-game Replace for a texture database file, in Edit mode for GTA VI; else null.</summary>
    Func<Texture, string, Task<Texture?>>? Gta6TexturePackReplace(string path) =>
        IsEditMode && Mods is { LoadedByRunner: true } mods && mods.IsInGame(path) ? (texture, image) => ReplaceGta6PackTexture(path, texture, image) : null;

    async Task<Texture?> ReplaceGta6PackTexture(string path, Texture texture, string image)
    {
        if (Mods is not { LoadedByRunner: true } mods)
            return null;
        ulong hash = texture.Name.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && ulong.TryParse(texture.Name[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong parsed)
            ? parsed : Gta6TextureDatabase.NameHash(texture.Name);
        string relative = Gta6ModsArchive.NameOf(mods.GameRoot, path), name = Path.GetFileName(path);
        bool inGameFile = settings.Gta6EditTarget == Gta6EditTarget.GameFile && !EditOnlyInMods && !Gta6LooseFile.Exists(Path.Combine(mods.Root, relative));
        if (!inGameFile && !await ReadyGta6Loader(relative))
            return null;
        Gta6TexturePack Loaded() => Gta6TexturePack.Open(inGameFile ? path : Gta6ModsArchive.TexturesPath(mods.GameRoot, mods.Root, relative));
        Gta6PackedTexture? entry;
        string? changedBy;
        try
        {
            entry = await Task.Run(() => Loaded().Find(hash));
            changedBy = inGameFile ? null : Gta6TextureEdits.ChangedBy(mods.Root, relative, hash);
        }
        catch (Exception error) when (IsGta6ChangeError(error))
        {
            AppMessageBox.Show($"{name} could not be read.\n\n{error.Message}", "OpenSix - Error", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
        if (entry == null)
        {
            AppMessageBox.Show($"{texture.Name} was not found in {name}.", "OpenSix - Error", MessageBoxButton.OK, MessageBoxImage.Error);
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
        Texture replaced;
        IsBusy = true;
        try
        {
            replaced = await Task.Run(() =>
            {
                if (inGameFile)
                    Gta6TexturePack.ReplaceTexture(path, hash, bgra, entry.Width, entry.Height);
                else
                    Gta6TextureEdits.Replace(mods.GameRoot, mods.Root, relative, hash, bgra, entry.Width, entry.Height);
                var pack = Loaded();
                return pack.ReadTexture(pack.Find(hash)!, texture.Name, out _, Gta6TexturePackSize);
            });
        }
        catch (Gta6TextureDoesNotFitException error)
        {
            AppMessageBox.Show($"{texture.Name} could not be replaced: the new image doesn't compress into the place the texture has in the file.\n\n" +
                $"{error.Message}\n\nAn image with less fine detail (or noise) fits more easily.", "OpenSix - Replace texture", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
        catch (Exception error) when (IsGta6ChangeError(error))
        {
            AppMessageBox.Show($"{texture.Name} could not be replaced.\n\n{error.Message}", "OpenSix - Error", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
        finally
        {
            IsBusy = false;
            RefreshGta6Changes();
        }
        StatusMessage = inGameFile ? InterfaceLocalization.Text("Ui.Edit.ReplacedInGame", texture.Name, name)
            : InterfaceLocalization.Text("Ui.Edit.Replaced", $"{texture.Name} ({name})");
        if (changedBy != null && !Gta6ModsEdits.IsUsers(changedBy))
            AppMessageBox.Show(InterfaceLocalization.Text("Ui.Edit.OverMod", texture.Name, Gta6OwnerText(mods, changedBy)), "OpenSix", MessageBoxButton.OK, MessageBoxImage.Information);
        return replaced;
    }

    /// <summary>The in-game Replace of a viewer that shows textures of a file in a GTA VI archive, in Edit mode; else null.</summary>
    /// <param name="root">See <see cref="ReplaceGta6DictionaryTexture"/>.</param>
    Func<Texture, string, Task<Texture?>>? Gta6TextureReplace(Rpf9FileNode node, long root)
    {
        if (!CanReplaceGta6Entry(node))
            return null;
        string path = node.DisplayPath;
        return async (texture, image) =>
        {
            if (await Gta6FileToChange(path) is not { } file)
                return null;
            path = file.DisplayPath;
            return await ReplaceGta6DictionaryTexture(file, texture, image, root);
        };
    }

    /// <summary>
    /// Replaces a texture of a texture dictionary in a resource with one of the same size and format, and gives the texture as
    /// it now reads: of a <c>.ztd</c> with <paramref name="root"/> 0, or with -1 of the textures a model embeds, wherever its
    /// drawables keep them.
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
        if (!await WriteGta6Replacement(node, Rpf9Replacement.FromResource(data, flags, entry.Flags), texture.Name))
            return null;
        if (root == 0)
            return Gta6TextureDictionary.Load(data, flags).Dictionary.Textures.FirstOrDefault(t => t.Name == texture.Name) ?? texture;
        return Gta6DrawableFile.Load(data, flags, entry.Flags).Drawables.Select(d => d.Model.EmbeddedTextures?.Textures
            .FirstOrDefault(t => string.Equals(t.Name, texture.Name, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(t => t != null) ?? texture;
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
