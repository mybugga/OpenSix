using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Imaging;

/// <summary>Reads DDS files into GTA V textures (formats the game supports only).</summary>
public static class DdsReader
{
    const uint DdsMagic = 0x20534444;
    const uint DDPF_ALPHA = 0x2, DDPF_FOURCC = 0x4, DDPF_RGB = 0x40, DDPF_LUMINANCE = 0x20000;
    const uint DDSD_MIPMAPCOUNT = 0x20000, DDSD_DEPTH = 0x800000;

    [Flags]
    enum Layout { Regular = 1, Cube = 2, Volume = 4 }

    public static Texture Read(byte[] file, string name) => Read(file, name, legacyPc: false);

    public static Texture ReadLegacyPc(byte[] file, string name) => Read(file, name, legacyPc: true);

    public static Texture ReadLegacyPc(byte[] file, string name, bool allowCubemaps, bool allowVolumes = false) =>
        Read(file, name, legacyPc: true,
            Layout.Regular | (allowCubemaps ? Layout.Cube : 0) | (allowVolumes ? Layout.Volume : 0));

    public static Texture ReadLegacyPcCubemap(byte[] file, string name) => Read(file, name, legacyPc: true, Layout.Cube);
    public static Texture ReadLegacyPcVolume(byte[] file, string name) => Read(file, name, legacyPc: true, Layout.Volume);

    static Texture Read(byte[] file, string name, bool legacyPc, Layout supported = Layout.Regular)
    {
        if (file.Length < 128 || BinaryPrimitives.ReadUInt32LittleEndian(file) != DdsMagic)
            throw new InvalidDataException("Not a DDS file.");
        var h = file.AsSpan(4, 124);
        const uint cubeFaces = 0xFE00, volumeFlag = 0x200000;
        uint caps2 = BinaryPrimitives.ReadUInt32LittleEndian(h[108..]);
        bool cube = (caps2 & cubeFaces) != 0;
        bool volume = (caps2 & volumeFlag) != 0;
        Layout layout = cube ? Layout.Cube : volume ? Layout.Volume : Layout.Regular;
        if ((supported & layout) == 0)
            throw new InvalidDataException("The DDS texture layout is unsupported for this import.");
        if (cube && (volume || (caps2 & cubeFaces) != cubeFaces))
            throw new InvalidDataException("A cubemap requires all six DDS faces.");
        if ((cube || volume) && (BinaryPrimitives.ReadUInt32LittleEndian(h) != 124 ||
            BinaryPrimitives.ReadUInt32LittleEndian(h[72..]) != 32))
            throw new InvalidDataException("A cubemap or volume requires a classic DDS header.");
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(h[4..]);
        int height = BinaryPrimitives.ReadInt32LittleEndian(h[8..]);
        int width = BinaryPrimitives.ReadInt32LittleEndian(h[12..]);
        int depth = volume ? BinaryPrimitives.ReadInt32LittleEndian(h[20..]) : 0;
        if (volume && ((flags & DDSD_DEPTH) == 0 || depth is < 1 or > ushort.MaxValue))
            throw new InvalidDataException("The DDS volume has an invalid depth.");
        int mips = (flags & DDSD_MIPMAPCOUNT) != 0 ? Math.Max(1, BinaryPrimitives.ReadInt32LittleEndian(h[24..])) : 1;
        var pf = h[72..];
        uint pfFlags = BinaryPrimitives.ReadUInt32LittleEndian(pf[4..]);
        uint fourCc = BinaryPrimitives.ReadUInt32LittleEndian(pf[8..]);
        int bits = BinaryPrimitives.ReadInt32LittleEndian(pf[12..]);
        uint rMask = BinaryPrimitives.ReadUInt32LittleEndian(pf[16..]);
        uint gMask = BinaryPrimitives.ReadUInt32LittleEndian(pf[20..]);
        uint bMask = BinaryPrimitives.ReadUInt32LittleEndian(pf[24..]);
        uint aMask = BinaryPrimitives.ReadUInt32LittleEndian(pf[28..]);

        int dataOffset = 128;
        TextureFormat format;
        if ((pfFlags & DDPF_FOURCC) != 0 && fourCc == 0x30315844) // "DX10"
        {
            if (cube || volume)
                throw new InvalidDataException("A classic DDS cubemap or volume requires a Direct3D 9 pixel format.");
            if (file.Length < 148)
                throw new InvalidDataException("The DDS DX10 header is truncated.");
            if (BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(132)) != 3 ||
                (BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(136)) & 4) != 0 ||
                BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(140)) != 1)
                throw new InvalidDataException("Only single regular 2D DDS textures are supported.");
            uint dxgi = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(128));
            dataOffset += 20;
            format = dxgi switch
            {
                71 or 72 => TextureFormat.DXT1,
                74 or 75 => TextureFormat.DXT3,
                77 or 78 => TextureFormat.DXT5,
                80 => TextureFormat.ATI1,
                83 => TextureFormat.ATI2,
                98 or 99 => TextureFormat.BC7,
                87 or 91 => TextureFormat.A8R8G8B8,
                28 or 29 => TextureFormat.A8B8G8R8,
                65 => TextureFormat.A8,
                61 => TextureFormat.L8,
                56 => TextureFormat.L16,
                85 when legacyPc => TextureFormat.R5G6B5,
                86 => TextureFormat.A1R5G5B5,
                115 when legacyPc => TextureFormat.A4R4G4B4,
                88 or 93 when legacyPc => TextureFormat.X8R8G8B8,
                _ => throw new InvalidDataException($"DXGI format {dxgi} is not supported by GTA V textures."),
            };
        }
        else if ((pfFlags & DDPF_FOURCC) != 0)
        {
            format = fourCc switch
            {
                0x31545844 => TextureFormat.DXT1,
                0x33545844 or 0x32545844 => TextureFormat.DXT3,
                0x35545844 or 0x34545844 => TextureFormat.DXT5,
                0x31495441 or 0x55344342 => TextureFormat.ATI1, // ATI1, BC4U
                0x32495441 or 0x55354342 => TextureFormat.ATI2, // ATI2, BC5U
                _ => throw new InvalidDataException($"DDS FourCC 0x{fourCc:X8} is not supported by GTA V textures."),
            };
        }
        else if ((pfFlags & DDPF_RGB) != 0 && bits == 32)
        {
            format = legacyPc && (rMask, gMask, bMask, aMask) == (0x00FF0000u, 0x0000FF00u, 0x000000FFu, 0u)
                ? TextureFormat.X8R8G8B8
                : rMask == 0x00FF0000 ? TextureFormat.A8R8G8B8 : TextureFormat.A8B8G8R8;
        }
        else if (legacyPc && (pfFlags & DDPF_RGB) != 0 && bits == 16 &&
                 (rMask, gMask, bMask, aMask) == (0xF800u, 0x07E0u, 0x001Fu, 0u))
        {
            format = TextureFormat.R5G6B5;
        }
        else if ((pfFlags & DDPF_RGB) != 0 && bits == 16 && aMask == 0x8000)
        {
            format = TextureFormat.A1R5G5B5;
        }
        else if (legacyPc && (pfFlags & DDPF_RGB) != 0 && bits == 16 &&
                 (rMask, gMask, bMask, aMask) == (0x0F00u, 0x00F0u, 0x000Fu, 0xF000u))
        {
            format = TextureFormat.A4R4G4B4;
        }
        else if ((pfFlags & DDPF_ALPHA) != 0 && bits == 8)
        {
            format = TextureFormat.A8;
        }
        else if ((pfFlags & DDPF_LUMINANCE) != 0 && bits == 8)
        {
            format = TextureFormat.L8;
        }
        else if ((pfFlags & DDPF_LUMINANCE) != 0 && bits == 16)
        {
            format = TextureFormat.L16;
        }
        else
        {
            throw new InvalidDataException("This DDS pixel format is not supported by GTA V textures.");
        }

        if (width <= 0 || height <= 0 || width > 16384 || height > 16384 || (cube && width != height))
            throw new InvalidDataException("Invalid texture size.");
        if (mips > BitOperations.Log2((uint)Math.Max(Math.Max(width, height), depth)) + 1)
            throw new InvalidDataException("The DDS mip count exceeds its texture dimensions.");
        long length = 0;
        for (int level = 0; level < mips; level++)
            length += (long)Texture.GetLevelSize(format, width, height, level) * Math.Max(1, depth >> level);
        int surfaces = cube ? 6 : 1;
        length *= surfaces;
        if (dataOffset + length > file.Length)
            throw new InvalidDataException("The DDS file is shorter than its header says.");
        if (volume && dataOffset + length != file.Length)
            throw new InvalidDataException("The DDS volume payload does not match its dimensions and mip levels.");

        return new Texture
        {
            Name = name,
            Width = width,
            Height = height,
            Levels = mips,
            Stride = Texture.ComputeStride(format, width),
            Format = format,
            Data = file.AsSpan(dataOffset, (int)length).ToArray(),
            SurfaceCount = surfaces,
            IsCubeMap = cube,
            VolumeDepth = depth,
        };
    }
}
