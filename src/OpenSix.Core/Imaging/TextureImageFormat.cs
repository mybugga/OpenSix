namespace OpenSix.Core.Imaging;

public enum TextureImageFormat
{
    Dds,
    Png,
    Bmp,
    Jpeg,
}

/// <summary>A single image level in packed BGRA32 format.</summary>
public readonly record struct TexturePixels(int Width, int Height, byte[] Bgra);
