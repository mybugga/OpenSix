using System.Windows;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App.Viewers;

public partial class TextureImportOptionsWindow : Window
{
    sealed record FormatOption(string Label, TextureFormat? Format);

    internal static readonly TextureFormat[] GtaVFormats =
    [
        TextureFormat.DXT1, TextureFormat.DXT3, TextureFormat.DXT5,
        TextureFormat.ATI1, TextureFormat.ATI2, TextureFormat.BC7,
        TextureFormat.A1R5G5B5, TextureFormat.A8R8G8B8, TextureFormat.A8, TextureFormat.L8,
    ];

    internal static readonly TextureFormat[] GtaIvFormats =
    [
        TextureFormat.A8R8G8B8, TextureFormat.X8R8G8B8,
        TextureFormat.DXT1, TextureFormat.DXT3, TextureFormat.DXT5, TextureFormat.L8,
    ];

    internal static readonly TextureFormat[] MaxPayneFormats =
    [TextureFormat.A8R8G8B8, TextureFormat.DXT1, TextureFormat.DXT3, TextureFormat.DXT5];

    public TextureImportOptionsWindow(Window owner, bool generateMipmaps, IReadOnlyList<TextureFormat>? formats = null)
    {
        InitializeComponent();
        Owner = owner;
        formats ??= GtaVFormats;
        FormatChoice.ItemsSource = formats.Select(format => new FormatOption(format.ToString(), format))
            .Prepend(new FormatOption("Automatic", null)).ToArray();
        FormatChoice.SelectedIndex = 0;
        MipmapsChoice.IsChecked = generateMipmaps;
    }

    public TextureFormat? Format => (TextureFormat?)FormatChoice.SelectedValue;
    public bool GenerateMipmaps => MipmapsChoice.IsChecked == true;

    void Import_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
