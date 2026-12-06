using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;

namespace OpenSix.App.Viewers;

public partial class TextureViewerWindow
{
    Texture? EditableTexture => readOnlyGame == null && canReplaceEmbedded == null && TextureList.SelectedItems.Count == 1 &&
        Current is { Texture: { SurfaceCount: 1, IsCubeMap: false, IsVolume: false } texture } && dictionary.IsRegularTexture(texture) ? texture : null;

    async void TextureList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject origin ||
            ItemsControl.ContainerFromElement(TextureList, origin) is not ListViewItem)
            return;
        e.Handled = true;
        await EditTexturePropertiesAsync();
    }

    async void TextureProperties_Click(object sender, RoutedEventArgs e) => await EditTexturePropertiesAsync();

    async Task EditTexturePropertiesAsync()
    {
        if (importingTextures || EditableTexture is not { } original)
            return;
        var dialog = new TexturePropertiesWindow(this, original, editorFormats);
        if (dialog.ShowDialog() != true || (dialog.Format == original.Format && dialog.Levels == original.Levels))
            return;
        await ReformatTextureAsync(original, dialog.Format, dialog.Levels);
    }

    async Task ReformatTextureAsync(Texture original, TextureFormat format, int levels)
    {
        int index = dictionary.Textures.IndexOf(original);
        if (index < 0)
            return;
        string previousStatus = Status.Content?.ToString() ?? "";
        importingTextures = true;
        IsEnabled = false;
        Status.Content = "Updating texture properties…";
        try
        {
            var converted = await Task.Run(() => TextureEncoder.Reformat(original, format, levels));
            if (!dictionary.IsGen9 && converted.Stride > ushort.MaxValue)
                throw new InvalidDataException("The selected format produces a row pitch that does not fit this texture dictionary.");
            validateTexture?.Invoke(converted);
            dictionary.Textures[index] = converted;
            MarkDirty();
            Reload(converted.Name);
        }
        catch (Exception error) when (IsImageImportError(error))
        {
            Status.Content = previousStatus;
            AppMessageBox.Show(this, error.Message, "Texture properties", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            importingTextures = false;
            IsEnabled = true;
        }
    }
}
