using System.IO;
using System.Windows;
using OpenSix.App.Services;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using Microsoft.Win32;

namespace OpenSix.App.Viewers;

public partial class TextureViewerWindow
{
    const string ImageFilters = "Texture images (*.dds;*.png;*.tga;*.bmp;*.jpg;*.jpeg)|*.dds;*.png;*.tga;*.bmp;*.jpg;*.jpeg";
    const string DdsFilter = "DirectDraw Surface (*.dds)|*.dds";
    bool importingTextures;

    bool CanReplaceFromRaster(Texture texture) =>
        texture is { SurfaceCount: 1, IsCubeMap: false, IsVolume: false } && dictionary.IsRegularTexture(texture);

    async void Replace_Click(object sender, RoutedEventArgs e)
    {
        if (replaceInGame != null)
        {
            await ReplaceInGame();
            return;
        }
        if (readOnlyGame != null || importingTextures || Current is not { Texture: var original } ||
            (canReplaceEmbedded != null && (TextureList.SelectedItems.Count != 1 || !canReplaceEmbedded(original))))
            return;
        bool regular = CanReplaceFromRaster(original);
        var dialog = new OpenFileDialog
        {
            Title = $"Replace {original.Name}",
            FileName = original.Name,
            Filter = regular ? ImageFilters + "|" + DdsFilter : DdsFilter,
        };
        if (dialog.ShowDialog(this) == true)
            await ReplaceTextureFileAsync(original, dialog.FileName);
    }

    // A game's own texture, written at once by the caller (GTA VI: into the "mods" folder).
    async Task ReplaceInGame()
    {
        if (importingTextures || Current is not { Texture: var original } || replaceInGame == null)
            return;
        var dialog = new OpenFileDialog
        {
            Title = $"Replace {original.Name}",
            Filter = "Images (*.png;*.dds;*.tga;*.bmp;*.jpg;*.jpeg)|*.png;*.dds;*.tga;*.bmp;*.jpg;*.jpeg",
        };
        if (dialog.ShowDialog(this) != true)
            return;
        importingTextures = true;
        try
        {
            if (await replaceInGame(original, dialog.FileName) is { } updated)
            {
                originals.TryAdd(original.Name, original);
                int index = dictionary.Textures.IndexOf(original);
                if (index >= 0)
                    dictionary.Textures[index] = updated;
                Reload(updated.Name);
            }
        }
        finally
        {
            importingTextures = false;
        }
    }

    async Task ReplaceTextureFileAsync(Texture original, string path)
    {
        if (canReplaceEmbedded != null && !canReplaceEmbedded(original))
            return;
        if (!CanReplaceFromRaster(original) && !TextureFileImages.IsDds(path))
        {
            AppMessageBox.Show(this, "This texture type requires a DDS replacement.", "Texture import", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var replacements = await DecodeTexturesAsync([path], original.Format, original.Levels > 1, original);
        if (replacements.Count == 0)
            return;

        int index = dictionary.Textures.IndexOf(original);
        var replacement = replacements[0];
        // A Max Payne DDS can change texture type. Its old WTD record only applies when the type matches.
        bool changedType = original.IsCubeMap != replacement.IsCubeMap || original.IsVolume != replacement.IsVolume;
        byte[]? rawBlock = allowLegacyDdsVolumesAndCubemaps && changedType ? null : original.RawBlock;
        dictionary.Textures[index] = canReplaceEmbedded != null ? original with { Data = replacement.Data }
            : replacement with { RawBlock = rawBlock };
        MarkDirty();
        Reload(original.Name);
    }

    async void Add_Click(object sender, RoutedEventArgs e)
    {
        if (readOnlyGame != null || importingTextures || canReplaceEmbedded != null)
            return;
        var dialog = new OpenFileDialog { Title = "Add textures", Filter = ImageFilters + "|" + DdsFilter, Multiselect = true };
        if (dialog.ShowDialog(this) == true)
            await AddTextureFilesAsync(dialog.FileNames);
    }

    void TextureFiles_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            return;
        e.Effects = readOnlyGame == null && canReplaceEmbedded == null && !importingTextures && e.Data.GetData(DataFormats.FileDrop) is string[] paths
            && paths.Any(TextureFileImages.CanImport) && e.AllowedEffects.HasFlag(DragDropEffects.Copy)
                ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    async void TextureFiles_Drop(object sender, DragEventArgs e)
    {
        if (readOnlyGame == null && canReplaceEmbedded == null && !importingTextures && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            e.Handled = true;
            await AddTextureFilesAsync(paths.Where(TextureFileImages.CanImport).ToArray());
        }
    }

    async Task AddTextureFilesAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
            return;
        TextureFormat? format = null;
        bool mipmaps = false;
        if (paths.Any(path => !TextureFileImages.IsDds(path)))
        {
            var options = new TextureImportOptionsWindow(this, settings.TextureEditorGenerateMipmaps, editorFormats);
            if (options.ShowDialog() != true)
                return;
            format = options.Format;
            settings.TextureEditorGenerateMipmaps = mipmaps = options.GenerateMipmaps;
            settings.Save();
        }
        var textures = await DecodeTexturesAsync(paths, format, mipmaps);
        if (textures.Count == 0)
            return;
        dictionary.Textures.AddRange(textures);
        MarkDirty();
        Reload(textures[^1].Name);
    }

    async Task<IReadOnlyList<Texture>> DecodeTexturesAsync(IReadOnlyList<string> paths, TextureFormat? format, bool mipmaps,
        Texture? replacement = null)
    {
        bool legacy = !dictionary.IsGen9;
        var occupied = dictionary.Textures.Select(texture => GtaHash.Joaat(texture.Name)).ToHashSet();
        string previousStatus = Status.Content?.ToString() ?? "";
        importingTextures = true;
        IsEnabled = false;
        Status.Content = paths.Count == 1 ? "Importing texture…" : $"Importing {paths.Count:N0} textures…";
        var imported = new List<Texture>();
        var problems = new List<string>();
        try
        {
            await Task.Run(() =>
            {
                foreach (string path in paths)
                {
                    try
                    {
                        string name = replacement?.Name ?? Path.GetFileNameWithoutExtension(path);
                        if (replacement == null && string.IsNullOrWhiteSpace(name))
                            throw new InvalidDataException("The image file needs a texture name.");
                        uint hash = GtaHash.Joaat(name);
                        if (replacement == null && occupied.Contains(hash))
                            throw new InvalidDataException($"'{name}' conflicts with a texture in this dictionary. Use Replace to update an existing texture.");
                        if (replacement == null && occupied.Count >= ushort.MaxValue)
                            throw new InvalidDataException("The texture dictionary is full.");
                        if (isWtd && !WtdTextureDictionary.IsValidTextureName(name))
                            throw new InvalidDataException($"'{name}' cannot be used in a WTD dictionary.");
                        var texture = TextureFileImages.ReadTexture(path, name, format, mipmaps, legacy, wtd: isWtd,
                            rasterLevels: canReplaceEmbedded != null ? replacement?.Levels : null,
                            allowLegacyDdsVolumesAndCubemaps: allowLegacyDdsVolumesAndCubemaps);
                        if (canReplaceEmbedded != null && replacement != null)
                            EmbeddedTextureReplacement.Validate(replacement, texture);
                        if (validateTexture != null)
                            validateTexture(texture);
                        else if (isWtd && (texture.SurfaceCount != 1 || texture.IsCubeMap || texture.IsVolume || !WtdTextureDictionary.IsSupportedFormat(texture.Format)))
                            throw new InvalidDataException($"{texture.Format} or this texture type cannot be stored in a WTD dictionary.");
                        imported.Add(texture);
                        occupied.Add(hash);
                    }
                    catch (Exception error) when (IsImageImportError(error))
                    {
                        problems.Add($"{Path.GetFileName(path)}: {error.Message}");
                    }
                }
            });
        }
        finally
        {
            importingTextures = false;
            IsEnabled = true;
            Status.Content = previousStatus;
        }
        if (problems.Count > 0)
            AppMessageBox.Show(this, string.Join("\n\n", problems), "Texture import", MessageBoxButton.OK, MessageBoxImage.Warning);
        return imported;
    }

    static bool IsImageImportError(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException or
        ArgumentException or NotSupportedException or FormatException or OverflowException;
}
