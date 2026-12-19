using System.Buffers.Binary;
using System.IO.Compression;

namespace OpenSix.Core.Imaging;

/// <summary>
/// PNG reading and writing without a UI framework, for the command-line tool: 8- and 16-bit greyscale, grey with alpha,
/// RGB, RGBA and palette images (not interlaced) are read as BGRA; images are written as 8-bit RGBA.
/// </summary>
public static class PngCodec
{
    static readonly byte[] Signature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
    static readonly uint[] CrcTable = BuildCrcTable();

    public static bool IsPng(ReadOnlySpan<byte> file) => file.Length >= 8 && file[..8].SequenceEqual(Signature);

    /// <summary>Reads a PNG file as BGRA pixels, top row first.</summary>
    public static (byte[] Bgra, int Width, int Height) Read(byte[] file)
    {
        if (!IsPng(file))
            throw new InvalidDataException("This is not a PNG file.");
        int width = 0, height = 0, depth = 0, colour = 0;
        byte[]? palette = null, transparency = null;
        var compressed = new MemoryStream();
        for (int at = 8; at + 12 <= file.Length;)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at));
            string type = System.Text.Encoding.ASCII.GetString(file, at + 4, 4);
            if (length < 0 || at + 12 + length > file.Length)
                throw new InvalidDataException("The PNG file is cut short.");
            var body = file.AsSpan(at + 8, length);
            switch (type)
            {
                case "IHDR":
                    width = BinaryPrimitives.ReadInt32BigEndian(body);
                    height = BinaryPrimitives.ReadInt32BigEndian(body[4..]);
                    depth = body[8];
                    colour = body[9];
                    if (body[12] != 0)
                        throw new NotSupportedException("Interlaced PNG files are not supported; save the image without interlacing.");
                    break;
                case "PLTE":
                    palette = body.ToArray();
                    break;
                case "tRNS":
                    transparency = body.ToArray();
                    break;
                case "IDAT":
                    compressed.Write(body);
                    break;
            }
            at += 12 + length;
            if (type == "IEND")
                break;
        }
        if (width <= 0 || height <= 0)
            throw new InvalidDataException("The PNG file has no image header.");
        int channels = colour switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => throw new NotSupportedException($"PNG colour type {colour} is not supported.") };
        if (depth is not (8 or 16) && !(colour == 3 && depth is 1 or 2 or 4 or 8))
            throw new NotSupportedException($"{depth}-bit PNG images of colour type {colour} are not supported.");
        int bitsPerPixel = channels * depth;
        int stride = (width * bitsPerPixel + 7) / 8, pixelBytes = Math.Max(1, bitsPerPixel / 8);
        var raw = new byte[(stride + 1) * height];
        compressed.Position = 0;
        using (var inflate = new ZLibStream(compressed, CompressionMode.Decompress))
            inflate.ReadExactly(raw);
        var rows = new byte[stride * height];
        for (int y = 0; y < height; y++)
            Unfilter(raw[y * (stride + 1)], raw.AsSpan(y * (stride + 1) + 1, stride), y == 0 ? default : rows.AsSpan((y - 1) * stride, stride),
                rows.AsSpan(y * stride, stride), pixelBytes);
        var bgra = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            var row = rows.AsSpan(y * stride, stride);
            for (int x = 0; x < width; x++)
            {
                int o = (y * width + x) * 4;
                byte r, g, b, a = 255;
                if (colour == 3)
                {
                    int index = depth == 8 ? row[x] : row[x * depth / 8] >> (8 - depth - x * depth % 8) & ((1 << depth) - 1);
                    if (palette == null || index * 3 + 2 >= palette.Length)
                        throw new InvalidDataException("The PNG palette is missing or too short.");
                    (r, g, b) = (palette[index * 3], palette[index * 3 + 1], palette[index * 3 + 2]);
                    if (transparency != null && index < transparency.Length)
                        a = transparency[index];
                }
                else
                {
                    // A 16-bit sample keeps its high byte (stored first).
                    int first = x * channels * (depth / 8), step = depth / 8;
                    r = row[first];
                    (g, b) = colour is 0 or 4 ? (r, r) : (row[first + step], row[first + 2 * step]);
                    if (colour is 4 or 6)
                        a = row[first + (channels - 1) * step];
                }
                (bgra[o], bgra[o + 1], bgra[o + 2], bgra[o + 3]) = (b, g, r, a);
            }
        }
        return (bgra, width, height);
    }

    /// <summary>Writes BGRA pixels, top row first, as an 8-bit RGBA PNG file.</summary>
    public static byte[] Write(ReadOnlySpan<byte> bgra, int width, int height)
    {
        if (bgra.Length < width * height * 4)
            throw new ArgumentException("There are fewer pixels than the size says.", nameof(bgra));
        var raw = new byte[(width * 4 + 1) * height];
        for (int y = 0; y < height; y++)
        {
            int row = y * (width * 4 + 1);
            for (int x = 0; x < width; x++)
            {
                int s = (y * width + x) * 4, d = row + 1 + x * 4;
                (raw[d], raw[d + 1], raw[d + 2], raw[d + 3]) = (bgra[s + 2], bgra[s + 1], bgra[s], bgra[s + 3]);
            }
        }
        var data = new MemoryStream();
        using (var deflate = new ZLibStream(data, CompressionLevel.Optimal, leaveOpen: true))
            deflate.Write(raw);
        var output = new MemoryStream();
        output.Write(Signature);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        (header[8], header[9]) = (8, 6);
        WriteChunk(output, "IHDR", header);
        WriteChunk(output, "IDAT", data.ToArray());
        WriteChunk(output, "IEND", []);
        return output.ToArray();
    }

    static void Unfilter(byte filter, ReadOnlySpan<byte> source, ReadOnlySpan<byte> above, Span<byte> row, int pixelBytes)
    {
        for (int i = 0; i < source.Length; i++)
        {
            int left = i >= pixelBytes ? row[i - pixelBytes] : 0, up = above.IsEmpty ? 0 : above[i];
            int corner = i >= pixelBytes && !above.IsEmpty ? above[i - pixelBytes] : 0;
            row[i] = (byte)(source[i] + filter switch
            {
                0 => 0,
                1 => left,
                2 => up,
                3 => (left + up) / 2,
                4 => Paeth(left, up, corner),
                _ => throw new InvalidDataException($"Unknown PNG row filter {filter}."),
            });
        }
    }

    static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    static void WriteChunk(Stream output, string type, byte[] body)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, body.Length);
        output.Write(number);
        byte[] typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        output.Write(typeBytes);
        output.Write(body);
        uint crc = Crc(Crc(0xFFFFFFFF, typeBytes), body) ^ 0xFFFFFFFF;
        BinaryPrimitives.WriteUInt32BigEndian(number, crc);
        output.Write(number);
    }

    static uint Crc(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (byte value in bytes)
            crc = CrcTable[(crc ^ value) & 0xFF] ^ crc >> 8;
        return crc;
    }

    static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320 ^ c >> 1 : c >> 1;
            table[n] = c;
        }
        return table;
    }
}

/// <summary>Image files as BGRA pixels for the command-line tool: PNG, DDS and TGA.</summary>
public static class ImageFile
{
    /// <summary>Reads an image file's first mip as BGRA pixels, top row first.</summary>
    public static (byte[] Bgra, int Width, int Height) Read(string path)
    {
        byte[] file = File.ReadAllBytes(path);
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension == ".dds")
        {
            var dds = DdsReader.Read(file, Path.GetFileNameWithoutExtension(path));
            return (BcDecoder.DecodeToBgra(dds, 0), dds.Width, dds.Height);
        }
        if (extension == ".tga")
        {
            using var input = new MemoryStream(file);
            var tga = TgaReader.Read(input);
            return (tga.Bgra, tga.Width, tga.Height);
        }
        if (PngCodec.IsPng(file))
            return PngCodec.Read(file);
        throw new NotSupportedException($"{Path.GetFileName(path)}: use a PNG, DDS or TGA image.");
    }

    /// <summary>Reads an image and scales it (bilinear) to <paramref name="width"/> x <paramref name="height"/> when it isn't that size.</summary>
    public static byte[] ReadAs(string path, int width, int height, bool resize)
    {
        var (bgra, w, h) = Read(path);
        if (w == width && h == height)
            return bgra;
        if (!resize)
            throw new ArgumentException($"{Path.GetFileName(path)} is {w}x{h}; the texture is {width}x{height}.");
        return Resize(bgra, w, h, width, height);
    }

    /// <summary>Bilinear scaling of BGRA pixels.</summary>
    public static byte[] Resize(byte[] bgra, int width, int height, int newWidth, int newHeight)
    {
        var output = new byte[newWidth * newHeight * 4];
        for (int y = 0; y < newHeight; y++)
        {
            double sy = Math.Clamp((y + 0.5) * height / newHeight - 0.5, 0, height - 1);
            int y0 = (int)sy, y1 = Math.Min(y0 + 1, height - 1);
            double fy = sy - y0;
            for (int x = 0; x < newWidth; x++)
            {
                double sx = Math.Clamp((x + 0.5) * width / newWidth - 0.5, 0, width - 1);
                int x0 = (int)sx, x1 = Math.Min(x0 + 1, width - 1);
                double fx = sx - x0;
                for (int c = 0; c < 4; c++)
                {
                    double top = bgra[(y0 * width + x0) * 4 + c] * (1 - fx) + bgra[(y0 * width + x1) * 4 + c] * fx;
                    double bottom = bgra[(y1 * width + x0) * 4 + c] * (1 - fx) + bgra[(y1 * width + x1) * 4 + c] * fx;
                    output[(y * newWidth + x) * 4 + c] = (byte)Math.Round(top * (1 - fy) + bottom * fy);
                }
            }
        }
        return output;
    }
}
