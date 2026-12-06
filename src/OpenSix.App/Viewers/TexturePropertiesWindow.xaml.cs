using System.Windows;
using OpenSix.App.Services;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App.Viewers;

public partial class TexturePropertiesWindow : Window
{
    internal TexturePropertiesWindow(Window owner, Texture texture, IReadOnlyList<TextureFormat> formats)
    {
        InitializeComponent();
        Owner = owner;
        TextureName.Text = texture.Name;
        TextureName.ToolTip = texture.Name;
        TextureDimensions.Text = $"{texture.Width} × {texture.Height}";
        FormatChoice.ItemsSource = formats.Append(texture.Format).Distinct().ToArray();
        FormatChoice.SelectedItem = texture.Format;
        int maximum = Math.Max(texture.Levels, TextureFileImages.AutomaticMipCount(texture.Width, texture.Height));
        MipChoice.ItemsSource = Enumerable.Range(1, maximum).ToArray();
        MipChoice.SelectedItem = texture.Levels;
    }

    internal TextureFormat Format => (TextureFormat)FormatChoice.SelectedItem;
    internal int Levels => (int)MipChoice.SelectedItem;

    void Apply_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
