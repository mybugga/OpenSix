using System.Buffers.Binary;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Imaging;

/// <summary>Writes textures as DirectDraw Surface files (DX10 header only where a FourCC can't express the format).</summary>
public static class DdsWriter
{
    const uint DdsMagic = 0x20534444; // "DDS "
    const uint DDSD_CAPS = 0x1, DDSD_HEIGHT = 0x2, DDSD_WIDTH = 0x4, DDSD_PITCH = 0x8, DDSD_PIXELFORMAT = 0x1000;
    const uint DDSD_MIPMAPCOUNT = 0x20000, DDSD_LINEARSIZE = 0x80000, DDSD_DEPTH = 0x800000;
    const uint DDPF_ALPHAPIXELS = 0x1, DDPF_ALPHA = 0x2, DDPF_FOURCC = 0x4, DDPF_RGB = 0x40, DDPF_LUMINANCE = 0x20000;
    const uint DDSCAPS_COMPLEX = 0x8, DDSCAPS_TEXTURE = 0x1000, DDSCAPS_MIPMAP = 0x400000;
    const uint FourCcDx10 = 0x30315844; // "DX10"
    const byte DxgiFormatBc7Unorm = 98, DxgiFormatBc6hUf16 = 95;
    const uint D3D10ResourceDimensionTexture2D = 3;

    public static byte[] Write(Texture texture)
    {
        bool dx10 = texture.DxgiFormat != null || texture.Format is TextureFormat.BC7 or TextureFormat.BC6H;
        int legacySurfaces = texture.IsCubeMap ? 6 : 1;
        if (texture.SurfaceCount < 1 || (texture.IsCubeMap && texture.SurfaceCount % 6 != 0) ||
            (!dx10 && (texture.SurfaceCount != legacySurfaces || (texture.IsCubeMap && texture.Width != texture.Height))))
            throw new InvalidDataException("The DDS surface count does not match its layout.");
        if (texture.IsVolume && (texture.IsCubeMap || dx10 || texture.Levels < 1 || texture.VolumeDepth > ushort.MaxValue ||
            texture.Data.Length != texture.GetLevelOffset(texture.Levels)))
            throw new InvalidDataException("The DDS volume does not have a supported classic layout.");
        int headerSize = 4 + 124 + (dx10 ? 20 : 0);
        var result = new byte[headerSize + texture.Data.Length];
        var s = result.AsSpan();

        uint flags = DDSD_CAPS | DDSD_HEIGHT | DDSD_WIDTH | DDSD_PIXELFORMAT;
        uint pitch;
        if (texture.IsBlockCompressed)
        {
            flags |= DDSD_LINEARSIZE;
            pitch = (uint)texture.GetLevelSize(0);
        }
        else
        {
            flags |= DDSD_PITCH;
            pitch = (uint)(texture.Width * texture.BytesPerPixel);
        }
        if (texture.Levels > 1)
            flags |= DDSD_MIPMAPCOUNT;
        if (texture.IsVolume)
            flags |= DDSD_DEPTH;

        BinaryPrimitives.WriteUInt32LittleEndian(s, DdsMagic);
        BinaryPrimitives.WriteUInt32LittleEndian(s[4..], 124);
        BinaryPrimitives.WriteUInt32LittleEndian(s[8..], flags);
        BinaryPrimitives.WriteUInt32LittleEndian(s[12..], (uint)texture.Height);
        BinaryPrimitives.WriteUInt32LittleEndian(s[16..], (uint)texture.Width);
        BinaryPrimitives.WriteUInt32LittleEndian(s[20..], pitch);
        BinaryPrimitives.WriteUInt32LittleEndian(s[24..], texture.IsVolume ? (uint)texture.VolumeDepth : 0);
        BinaryPrimitives.WriteUInt32LittleEndian(s[28..], (uint)texture.Levels);

        // DDS_PIXELFORMAT at 76
        var pf = s[76..];
        BinaryPrimitives.WriteUInt32LittleEndian(pf, 32);
        if (dx10)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(pf[4..], DDPF_FOURCC);
            BinaryPrimitives.WriteUInt32LittleEndian(pf[8..], FourCcDx10);
        }
        else switch (texture.Format)
        {
            case TextureFormat.DXT1 or TextureFormat.DXT3 or TextureFormat.DXT5 or TextureFormat.ATI1 or TextureFormat.ATI2:
                BinaryPrimitives.WriteUInt32LittleEndian(pf[4..], DDPF_FOURCC);
                BinaryPrimitives.WriteUInt32LittleEndian(pf[8..], (uint)texture.Format);
                break;
            case TextureFormat.A8R8G8B8:
                RgbMasks(pf, DDPF_RGB | DDPF_ALPHAPIXELS, 32, 0x00FF0000, 0x0000FF00, 0x000000FF, 0xFF000000);
                break;
            case TextureFormat.X8R8G8B8:
                RgbMasks(pf, DDPF_RGB, 32, 0x00FF0000, 0x0000FF00, 0x000000FF, 0);
                break;
            case TextureFormat.R5G6B5:
                RgbMasks(pf, DDPF_RGB, 16, 0xF800, 0x07E0, 0x001F, 0);
                break;
            case TextureFormat.A8B8G8R8:
                RgbMasks(pf, DDPF_RGB | DDPF_ALPHAPIXELS, 32, 0x000000FF, 0x0000FF00, 0x00FF0000, 0xFF000000);
                break;
            case TextureFormat.A1R5G5B5:
                RgbMasks(pf, DDPF_RGB | DDPF_ALPHAPIXELS, 16, 0x7C00, 0x03E0, 0x001F, 0x8000);
                break;
            case TextureFormat.A4R4G4B4:
                RgbMasks(pf, DDPF_RGB | DDPF_ALPHAPIXELS, 16, 0x0F00, 0x00F0, 0x000F, 0xF000);
                break;
            case TextureFormat.A8:
                RgbMasks(pf, DDPF_ALPHA, 8, 0, 0, 0, 0xFF);
                break;
            case TextureFormat.L8:
                RgbMasks(pf, DDPF_LUMINANCE, 8, 0xFF, 0, 0, 0);
                break;
            case TextureFormat.L16:
                RgbMasks(pf, DDPF_LUMINANCE, 16, 0xFFFF, 0, 0, 0);
                break;
        }

        uint caps = DDSCAPS_TEXTURE | (texture.Levels > 1 ? DDSCAPS_COMPLEX | DDSCAPS_MIPMAP : 0);
        if (texture.SurfaceCount > 1 || texture.IsVolume)
            caps |= DDSCAPS_COMPLEX;
        BinaryPrimitives.WriteUInt32LittleEndian(s[108..], caps);
        if (texture.IsCubeMap)
            BinaryPrimitives.WriteUInt32LittleEndian(s[112..], 0xFE00); // Cubemap and all six face flags.
        else if (texture.IsVolume)
            BinaryPrimitives.WriteUInt32LittleEndian(s[112..], 0x200000);

        if (dx10)
        {
            var ext = s[128..];
            uint format = texture.DxgiFormat ?? (texture.Format == TextureFormat.BC6H ? DxgiFormatBc6hUf16 : DxgiFormatBc7Unorm);
            BinaryPrimitives.WriteUInt32LittleEndian(ext, format);
            BinaryPrimitives.WriteUInt32LittleEndian(ext[4..], D3D10ResourceDimensionTexture2D);
            BinaryPrimitives.WriteUInt32LittleEndian(ext[8..], texture.IsCubeMap ? 4U : 0);
            BinaryPrimitives.WriteInt32LittleEndian(ext[12..], texture.IsCubeMap ? texture.SurfaceCount / 6 : texture.SurfaceCount);
            BinaryPrimitives.WriteUInt32LittleEndian(ext[16..], 0);
        }

        texture.Data.CopyTo(s[headerSize..]);
        return result;
    }

    static void RgbMasks(Span<byte> pf, uint flags, uint bits, uint r, uint g, uint b, uint a)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(pf[4..], flags);
        BinaryPrimitives.WriteUInt32LittleEndian(pf[12..], bits);
        BinaryPrimitives.WriteUInt32LittleEndian(pf[16..], r);
        BinaryPrimitives.WriteUInt32LittleEndian(pf[20..], g);
        BinaryPrimitives.WriteUInt32LittleEndian(pf[24..], b);
        BinaryPrimitives.WriteUInt32LittleEndian(pf[28..], a);
    }
}
