using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenSix.App.Infrastructure;
using OpenSix.App.Services;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Imaging;
using Microsoft.Win32;

namespace OpenSix.App.Viewers;

public partial class TextureViewerWindow : Window
{
    static readonly (TextureImageFormat Format, string Extension, string Name)[] ExportFormats =
    [
        (TextureImageFormat.Dds, ".dds", "DirectDraw Surface"),
        (TextureImageFormat.Png, ".png", "PNG image"),
        (TextureImageFormat.Bmp, ".bmp", "Bitmap image"),
        (TextureImageFormat.Jpeg, ".jpg", "JPEG image"),
    ];
    static readonly string[] CubeFaces = ["+X", "−X", "+Y", "−Y", "+Z", "−Z"];

    /// <param name="IsChanged">Whether the game's own texture is another one.</param>
    public sealed record TextureItem(Texture Texture, bool IsChanged = false)
    {
        public string Name => Texture.Name;
        public string SizeText => Texture.IsVolume ? $"{Texture.Width}x{Texture.Height}x{Texture.VolumeDepth}"
            : $"{Texture.Width}x{Texture.Height}";
        public string Format => Texture.Format.ToString();
        /// <summary>The list's second line, as OpenIV writes it: "128x128, DXT5, MipMaps: 1".</summary>
        public string Details => $"{SizeText}, {Format}, MipMaps: {Texture.Levels}";
        /// <summary>The preview header line: "Width: 128, Height: 128, Pixel Format: DXT5, MipMaps: 1".</summary>
        public string HeaderDetails => $"Width: {Texture.Width}, Height: {Texture.Height}, Pixel Format: {Format}, MipMaps: {Texture.Levels}";
    }

    public static readonly RoutedCommand ExportAllCommand = new(nameof(ExportAllCommand), typeof(TextureViewerWindow));

    readonly TextureDictionary dictionary;
    readonly string fileName;
    readonly Func<byte[], string?>? saveBack;
    readonly AppSettings settings;
    readonly string? readOnlyGame;
    readonly Func<Texture, string, Task<Texture?>>? replaceInGame;
    readonly bool embeddedTextures;
    readonly Func<byte[]> serialize;
    readonly Action<Texture>? validateTexture;
    readonly Func<Texture, bool>? canReplaceEmbedded;
    readonly IReadOnlyList<TextureFormat> editorFormats;
    readonly string saveFilter;
    readonly bool isWtd;
    readonly bool allowLegacyDdsVolumesAndCubemaps;
    readonly int skippedTextures;
    Size windowedSize = Size.Empty;
    BitmapSource? shown;
    bool dirty;
    bool changingPreviewChoices;

    /// <param name="saveBack">Writes the saved dictionary to where it came from and returns an error message or null.</param>
    /// <param name="replaceInGame">
    /// With <paramref name="readOnlyGame"/>: the viewer offers Replace only, and a texture is written at once by this (the
    /// texture and the chosen image file), which gives the texture to show in its place, or null when nothing was written
    /// (it tells the user why itself). For GTA VI, whose changed files are kept in the "mods" folder.
    /// </param>
    /// <param name="original">The game's own textures, to show beside those that were changed.</param>
    public TextureViewerWindow(string fileName, TextureDictionary dictionary, Func<byte[], string?>? saveBack, AppSettings settings,
        string? readOnlyGame = null, IReadOnlyList<string>? issues = null, Func<byte[]>? serialize = null,
        IReadOnlyList<TextureFormat>? editorFormats = null, Action<Texture>? validateTexture = null,
        Func<Texture, bool>? canReplaceEmbedded = null, bool embeddedTextures = false, bool allowLegacyDdsVolumesAndCubemaps = false,
        Func<Texture, string, Task<Texture?>>? replaceInGame = null, TextureDictionary? original = null)
    {
        this.readOnlyGame = readOnlyGame;
        this.replaceInGame = replaceInGame;
        InitializeComponent();
        this.embeddedTextures = embeddedTextures;
        WindowDimensions.Apply(this, embeddedTextures ? settings.EmbeddedTextureEditorWidth : settings.TextureEditorWidth,
            embeddedTextures ? settings.EmbeddedTextureEditorHeight : settings.TextureEditorHeight);
        SizeChanged += (_, e) =>
        {
            if (WindowState == WindowState.Normal)
                windowedSize = e.NewSize;
        };
        this.fileName = fileName;
        this.dictionary = dictionary;
        foreach (var texture in original?.Textures ?? [])
            originals.TryAdd(texture.Name, texture);
        this.saveBack = saveBack;
        this.settings = settings;
        this.serialize = serialize ?? dictionary.Save;
        this.validateTexture = validateTexture;
        this.canReplaceEmbedded = canReplaceEmbedded;
        this.allowLegacyDdsVolumesAndCubemaps = allowLegacyDdsVolumesAndCubemaps;
        isWtd = fileName.EndsWith(".wtd", StringComparison.OrdinalIgnoreCase);
        this.editorFormats = editorFormats ?? (isWtd ? TextureImportOptionsWindow.GtaIvFormats : TextureImportOptionsWindow.GtaVFormats);
        string extension = isWtd ? ".wtd" : ".ytd";
        saveFilter = $"Texture dictionary (*{extension})|*{extension}";
        skippedTextures = issues?.Count ?? 0;
        if (skippedTextures != 0)
            Status.ToolTip = string.Join(Environment.NewLine, issues!);
        InitializePreviewOptions();
        InitializeTextureLayout();
        SaveButton.IsEnabled = saveBack != null;
        if (saveBack == null)
            SaveButton.ToolTip = "Saving back into an archive needs Edit mode. Use Save as... for now.";
        if (readOnlyGame != null)
        {
            // OpenIV's read-only Texture viewer has no import, editing or save actions, and Close in place of Cancel.
            AllowDrop = false;
            UIElement[] editControls = [SaveButton, SaveAsButton, AddButton, TextureActions];
            foreach (var control in editControls)
                control.Visibility = Visibility.Collapsed;
            CancelButton.Content = "Close";
            if (replaceInGame != null)
            {
                TextureActions.Visibility = Visibility.Visible;
                foreach (var control in new UIElement[] { PropertiesButton, RenameButton, RemoveButton })
                    control.Visibility = Visibility.Collapsed;
                ReplaceButton.ToolTip = "Replace this texture with an image of the same size (kept in the \"mods\" folder).";
            }
        }
        else if (canReplaceEmbedded != null)
        {
            AllowDrop = false;
            UIElement[] controls = [SaveAsButton, AddButton, RemoveButton, RenameButton, PropertiesButton];
            foreach (var control in controls)
                control.Visibility = Visibility.Collapsed;
        }
        Reload();
    }

    TextureItem? Current => TextureList.SelectedItem as TextureItem;
    int SelectedSurface => Math.Max(0, SurfaceChoice.SelectedIndex);

    void Reload(string? select = null)
    {
        var items = dictionary.Textures.OrderBy(t => t.Name, NaturalNameComparer.Instance).Select(t => new TextureItem(t, OriginalOf(t) != null)).ToList();
        var view = CollectionViewSource.GetDefaultView(items);
        view.Filter = TextureMatchesFilter;
        TextureList.ItemsSource = view;
        TextureList.SelectedItem = view.Cast<TextureItem>().FirstOrDefault(item => item.Name == select)
            ?? view.Cast<TextureItem>().FirstOrDefault();
        UpdateTitle();
        if (Current == null)
            ClearPreview();
    }

    void MarkDirty()
    {
        dirty = true;
        UpdateTitle();
    }

    void UpdateTitle() =>
        Title = readOnlyGame != null ? $"{fileName} - OpenSix Texture viewer" :
            $"{fileName}{(dirty ? " *" : "")} - OpenSix Texture editor{(dictionary.IsGen9 ? " (GTA V Enhanced)" : "")}";

    void TextureList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        PropertiesButton.IsEnabled = EditableTexture != null;
        if (canReplaceEmbedded != null)
            ReplaceButton.IsEnabled = TextureList.SelectedItems.Count == 1 && Current is { Texture: var selected } && canReplaceEmbedded(selected);
        if (Current == null)
        {
            ClearPreview();
            return;
        }
        SetPreviewChoices(Current.Texture);
        Render();
        CenterPreview();
    }

    void SetPreviewChoices(Texture? texture)
    {
        changingPreviewChoices = true;
        try
        {
            MipLevel.ItemsSource = texture != null ? Enumerable.Range(0, texture.Levels).ToArray() : null;
            MipLevel.SelectedIndex = MipLevel.HasItems ? 0 : -1;
            SetSurfaceChoices(texture, 0, 0);
        }
        finally
        {
            changingPreviewChoices = false;
        }
    }

    void SetSurfaceChoices(Texture? texture, int level, int selected)
    {
        int count = texture?.GetSurfaceCount(level) ?? 0;
        bool show = count > 1 || texture?.IsVolume == true;
        SurfaceOptions.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        SurfaceLabel.Text = texture?.IsVolume == true ? "Slice" : texture?.IsCubeMap == true ? "Face" : "Layer";
        SurfaceChoice.ItemsSource = show
            ? Enumerable.Range(0, count).Select(index => SurfaceName(texture!, index)).ToArray()
            : null;
        SurfaceChoice.SelectedIndex = show ? Math.Min(selected, count - 1) : -1;
    }

    static string SurfaceName(Texture texture, int index)
    {
        if (!texture.IsCubeMap)
            return (index + 1).ToString();
        string face = CubeFaces[index % CubeFaces.Length];
        return texture.SurfaceCount > CubeFaces.Length ? $"Cube {index / CubeFaces.Length + 1} · {face}" : face;
    }

    void PreviewChoice_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (changingPreviewChoices)
            return;
        if (sender == MipLevel && MipLevel.SelectedItem is int level && Current?.Texture is { IsVolume: true } texture)
        {
            changingPreviewChoices = true;
            try { SetSurfaceChoices(texture, level, SelectedSurface); }
            finally { changingPreviewChoices = false; }
        }
        Render();
        CenterPreview();
    }

    void ShowAlpha_Click(object sender, RoutedEventArgs e) => Render();

    void Render()
    {
        if (Current == null || MipLevel.SelectedItem is not int level)
            return;
        var t = Current.Texture;
        ShowOriginal(ShowThumbnails ? null : OriginalOf(t));
        int w = Math.Max(1, t.Width >> level), h = Math.Max(1, t.Height >> level);
        // The preview header and the texture count already describe the selection, as in OpenIV; the status line
        // only reports what they cannot show.
        string details = TextureIssues().TrimStart();
        if (level > 0)
            details = $"Mip {level + 1} of {t.Levels}: {w} x {h}   {details}".TrimEnd();
        if (ShowThumbnails)
        {
            shown = null;
            Preview.Source = null;
            Status.Content = details;
            return;
        }
        try
        {
            shown = Picture(t, level, SelectedSurface);
            Preview.Source = shown;
            Status.Content = details;
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or InvalidDataException)
        {
            shown = null;
            Preview.Source = null;
            Status.Content = $"Can't display {t.Name}: {ex.Message}";
        }
    }

    void ClearPreview()
    {
        shown = null;
        Preview.Source = null;
        ShowOriginal(null);
        SetPreviewChoices(null);
        Status.Content = (dictionary.Textures.Count == 0 ? "This dictionary has no displayable textures."
            : TextureList.Items.Count == 0 ? "No matching textures." : $"{TextureList.Items.Count:N0} textures shown") + TextureIssues();
    }

    string TextureIssues() => skippedTextures == 0 ? "" : $"   {skippedTextures:N0} textures could not be read";

    void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (canReplaceEmbedded != null)
            return;
        var selected = TextureList.SelectedItems.Cast<TextureItem>().ToList();
        if (selected.Count == 0)
            return;
        if (AppMessageBox.Show(this, $"Remove {selected.Count} texture(s)?", "Texture Editor", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        foreach (var item in selected)
            dictionary.Textures.Remove(item.Texture);
        MarkDirty();
        Reload();
    }

    void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (canReplaceEmbedded != null || Current == null)
            return;
        var name = Prompt.Show(this, "Rename texture", "New name:", Current.Name)?.Trim();
        if (string.IsNullOrWhiteSpace(name) || name == Current.Name)
            return;
        if (isWtd && !WtdTextureDictionary.IsValidTextureName(name))
        {
            AppMessageBox.Show(this, "This name cannot be stored in a WTD dictionary.", "Texture Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        uint hash = GtaHash.Joaat(name);
        if (dictionary.Textures.Any(t => t != Current.Texture && GtaHash.Joaat(t.Name) == hash))
        {
            AppMessageBox.Show(this, $"A texture named \"{name}\" already exists.", "Texture Editor", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        int index = dictionary.Textures.IndexOf(Current.Texture);
        dictionary.Textures[index] = Current.Texture with { Name = name };
        MarkDirty();
        Reload(name);
    }

    void Save_Executed(object sender, ExecutedRoutedEventArgs e) => Save_Click(sender, e);

    void Save_CanExecute(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = readOnlyGame == null;

    void Save_Click(object sender, RoutedEventArgs e)
    {
        if (readOnlyGame != null)
            return;
        if (saveBack == null)
        {
            SaveAs_Click(sender, e);
            return;
        }
        if (TrySave(saveBack))
            Status.Content = $"Saved {fileName}.";
    }

    /// <summary>OpenIV's Save button writes the dictionary back and closes the editor.</summary>
    void SaveAndClose_Click(object sender, RoutedEventArgs e)
    {
        if (readOnlyGame != null)
            return;
        if (saveBack != null ? TrySave(saveBack) : SaveAsForClose())
            Close();
    }

    /// <summary>Cancel closes without saving, as OpenIV's does; in the viewer it is Close (also Escape).</summary>
    void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (importingTextures)
            return;
        dirty = false;
        Close();
    }

    void SaveAs_Click(object sender, RoutedEventArgs e)
    {
        if (canReplaceEmbedded != null)
            return;
        var dialog = new SaveFileDialog { FileName = fileName, Filter = saveFilter };
        if (dialog.ShowDialog(this) == true && TrySave(data => SaveDictionaryFile(dialog.FileName, data)))
            Status.Content = $"Saved {dialog.FileName}.";
    }

    bool TrySave(Func<byte[], string?> write)
    {
        try
        {
            var error = write(serialize());
            if (error != null)
            {
                AppMessageBox.Show(this, error, "Texture Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            dirty = false;
            UpdateTitle();
            return true;
        }
        catch (Exception ex) when (IsImageImportError(ex) || ex is InvalidOperationException)
        {
            AppMessageBox.Show(this, ex.Message, "Texture Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (importingTextures)
            e.Cancel = true;
        else if (dirty)
        {
            var answer = AppMessageBox.Show(this, $"Save changes to {fileName}?", "Texture Editor", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel)
                e.Cancel = true;
            else if (answer == MessageBoxResult.Yes)
                e.Cancel = !(saveBack != null ? TrySave(saveBack) : SaveAsForClose());
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (windowedSize is { IsEmpty: false, Width: > 0, Height: > 0 })
        {
            if (embeddedTextures)
            {
                settings.EmbeddedTextureEditorWidth = windowedSize.Width;
                settings.EmbeddedTextureEditorHeight = windowedSize.Height;
            }
            else
            {
                settings.TextureEditorWidth = windowedSize.Width;
                settings.TextureEditorHeight = windowedSize.Height;
            }
            settings.Save();
        }
        ((TextureThumbnailConverter)FindResource("TextureThumbnailSource")).Cancel();
        base.OnClosed(e);
    }

    bool SaveAsForClose()
    {
        var dialog = new SaveFileDialog { FileName = fileName, Filter = saveFilter };
        return dialog.ShowDialog(this) == true && TrySave(data => SaveDictionaryFile(dialog.FileName, data));
    }

    static string? SaveDictionaryFile(string path, byte[] data)
    {
        MainViewModel.WriteContentFile(path, stream => stream.Write(data));
        return null;
    }

    void ExportSelected_Click(object sender, RoutedEventArgs e) => Export(TextureList.SelectedItems.Cast<TextureItem>().ToList());

    void ExportAll_Click(object sender, RoutedEventArgs e) => Export(dictionary.Textures
        .OrderBy(texture => texture.Name, NaturalNameComparer.Instance).Select(texture => new TextureItem(texture)).ToArray());

    void Export(IReadOnlyList<TextureItem> items)
    {
        if (items.Count == 0)
            return;

        var formats = items.Count == 1 && (items[0].Texture.Format == TextureFormat.BC6H || items[0].Texture.IsVolume)
            ? ExportFormats[..1] : ExportFormats;
        int defaultIndex = Math.Max(0, Array.FindIndex(formats, f => f.Format == settings.DefaultTextureExportFormat));
        try
        {
            if (items.Count == 1)
            {
                var save = new SaveFileDialog
                {
                    FileName = items[0].Name,
                    Filter = string.Join('|', formats.Select(f => $"{f.Name} (*{f.Extension})|*{f.Extension}")),
                    FilterIndex = defaultIndex + 1,
                };
                if (save.ShowDialog(this) == true)
                {
                    var item = items[0];
                    int surface = !ShowThumbnails && item == Current ? SelectedSurface : 0;
                    MainViewModel.WriteContentFile(save.FileName,
                        output => TextureFileImages.Encode(output, item.Texture, formats[save.FilterIndex - 1].Format, surface));
                    Status.Content = $"Exported {save.FileName}";
                }
                return;
            }

            var folder = new OpenFolderDialog { Title = "Export textures to" };
            if (folder.ShowDialog(this) != true)
                return;

            int ddsFallback = TextureFileImages.ExportMany(folder.FolderName, items.Select(item => item.Texture).ToArray(), formats[defaultIndex].Format);
            Status.Content = $"Exported {items.Count} textures to {folder.FolderName}" +
                (ddsFallback > 0 ? $". Saved {ddsFallback} as DDS." : "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException or NotSupportedException)
        {
            AppMessageBox.Show(this, ex.Message, "Texture export", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    static void WriteBitmap(string destination, BitmapSource bitmap, BitmapEncoder encoder)
    {
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(destination);
        encoder.Save(stream);
    }

    void SavePng_Click(object sender, RoutedEventArgs e)
    {
        if (shown == null || Current == null)
            return;
        var save = new SaveFileDialog { FileName = Current.Name + ".png", Filter = "PNG image (*.png)|*.png" };
        if (save.ShowDialog(this) != true)
            return;
        WriteBitmap(save.FileName, shown, new PngBitmapEncoder());
    }
}
