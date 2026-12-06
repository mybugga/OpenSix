using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public sealed class OrbisTextureDictionaryTests
{
    [Fact]
    public void ReadsLinearRgbaTilesAndUsesTheOffsetsInTheMipTable()
    {
        byte[] stored = new byte[160];
        byte[] expected =
        [
            .. Enumerable.Range(0, 16).SelectMany(index => new byte[] { (byte)(20 + index), 40, 80, 255 }),
            .. Enumerable.Range(0, 4).SelectMany(index => new byte[] { (byte)(90 + index), 60, 100, 255 }),
        ];
        // Each adjacent pair of columns uses two elements from the first line, then two from the second.
        int[] baseStorageOrder = [0, 1, 8, 9, 2, 3, 10, 11, 4, 5, 12, 13, 6, 7, 14, 15];
        for (int i = 0; i < baseStorageOrder.Length; i++)
            expected.AsSpan(baseStorageOrder[i] * 4, 4).CopyTo(stored.AsSpan(16 + i * 4));
        expected.AsSpan(64, 8).CopyTo(stored.AsSpan(96));
        expected.AsSpan(72, 8).CopyTo(stored.AsSpan(112));
        var result = OrbisTextureDictionary.Load(Fixture(new Input("linear", 28, 8, 2, stored, [(32, 16), (16, 96)])));
        Assert.Empty(result.Issues);
        var texture = Assert.Single(result.Dictionary.Textures);
        Assert.Equal(("linear", TextureFormat.A8B8G8R8, 8, 2, 2), (texture.Name, texture.Format, texture.Width, texture.Height, texture.Levels));
        Assert.Equal(expected, texture.Data);
        Assert.Equal(new byte[] { 100, 60, 90, 255 }, BcDecoder.DecodeToBgra(texture, 1)[..4]);
        var dds = DdsReader.Read(DdsWriter.Write(texture), texture.Name);
        Assert.Equal(2, dds.Levels);
        Assert.Equal(expected, dds.Data);
    }

    [Theory]
    [InlineData(64, 64, 64, 1)]
    [InlineData(128, 128, 32, 2)]
    public void UntilesKnownMortonPagesInMultipleMipLevels(ushort width, ushort height, int pageGroups, int pagesAcross)
    {
        byte[] basePixels = BcBlocks(width / 4, height / 4);
        byte[] lowerPixels = BcBlocks(width / 8, height / 8);
        byte[] stored = [.. PackMorton(basePixels, width / 4, pageGroups, pagesAcross),
            .. PackMorton(lowerPixels, width / 8, 64, 1)];
        var input = new Input("morton", 71, width, height, stored,
            [((ushort)(width * 2), 0), ((ushort)width, basePixels.Length)]);
        var result = OrbisTextureDictionary.Load(Fixture(input));
        Assert.Empty(result.Issues);
        var texture = Assert.Single(result.Dictionary.Textures);
        Assert.Equal(TextureFormat.DXT1, texture.Format);
        Assert.Equal(2, texture.Levels);
        Assert.Equal(basePixels, texture.Data[..basePixels.Length]);
        Assert.Equal(lowerPixels, texture.Data[basePixels.Length..]);
        Assert.Equal(texture.Data, DdsReader.Read(DdsWriter.Write(texture), texture.Name).Data);
    }

    [Theory]
    [InlineData(20, 20, 16, 64)]
    [InlineData(64, 32, 32, 256)]
    [InlineData(32, 32, 64, 128)]
    public void MortonMipRowsUseRecordedPitchAndExportOnlyVisibleBlocks(ushort width, ushort height, int pageGroups, ushort pitch)
    {
        int columns = width / 4;
        byte[] expected = BcBlocks(columns, height / 4);
        byte[] stored = PackMorton(expected, columns, pageGroups, 1, fullPage: true);
        var result = OrbisTextureDictionary.Load(Fixture(new Input("padded", 71, width, height, stored, [(pitch, 0)])));
        Assert.Empty(result.Issues);
        var texture = Assert.Single(result.Dictionary.Textures);
        Assert.Equal(expected, texture.Data);
        Assert.Equal(expected, DdsReader.Read(DdsWriter.Write(texture), texture.Name).Data);
    }

    [Theory]
    [InlineData(48)]
    [InlineData(65)]
    public void SkipsMortonTexturesWhoseRowPitchCannotHoldWholeBlocks(ushort pitch)
    {
        byte[] stored = PackMorton(BcBlocks(8, 8), 8, 64, 1, fullPage: true);
        var result = OrbisTextureDictionary.Load(Fixture(
            new Input("bad_pitch", 71, 32, 32, stored, [(pitch, 0)]),
            new Input("readable", 61, 1, 1, [91], [(1, 0)])));
        Assert.Contains("bad_pitch: The Morton mip row pitch", Assert.Single(result.Issues));
        Assert.Equal("readable", Assert.Single(result.Dictionary.Textures).Name);
    }

    [Fact]
    public void ReadsSmallTilesAndDirectMipRecords()
    {
        byte[] expected = BcBlocks(1, 4);
        byte[] stored = new byte[144];
        int[] offsets = [0, 16, 64, 80];
        for (int block = 0; block < offsets.Length; block++)
            expected.AsSpan(block * 8, 8).CopyTo(stored.AsSpan(offsets[block]));
        byte[] lower = BcBlocks(1, 2);
        lower.CopyTo(stored, 128);
        var result = OrbisTextureDictionary.Load(Fixture(new Input("narrow", 71, 4, 16, stored, [(8, 0), (8, 128)])));
        Assert.Empty(result.Issues);
        var texture = Assert.Single(result.Dictionary.Textures);
        Assert.Equal(expected, texture.Data[..32]);
        Assert.Equal(lower, texture.Data[32..]);
    }

    [Fact]
    public void KeepsTheUsableEntryAndAppliesTheNativeBaseOnlyFlag()
    {
        byte[] pixels = [0, 0xF8, 0, 0, 0, 0, 0, 0, 0x1F, 0, 0, 0, 0, 0, 0, 0];
        var result = OrbisTextureDictionary.Load(Fixture(
            new Input("unknown", 127, 1, 1, [60], [(1, 0)]),
            new Input("single", 71, 4, 4, pixels, [(8, 0), (8, 8)], Flags: 0x80)));
        Assert.Contains("DXGI 127", Assert.Single(result.Issues));
        var texture = Assert.Single(result.Dictionary.Textures);
        Assert.Equal(1, texture.Levels);
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, BcDecoder.DecodeToBgra(texture, 0)[..4]);
    }

    [Fact]
    public void ReadsEmbeddedTextureMipsAndDrawableHashesFromOrbisParticleEffects()
    {
        byte[] red = [0, 0xF8, 0, 0, 0, 0, 0, 0];
        byte[] green = [0xE0, 7, 0, 0, 0, 0, 0, 0];
        var dictionary = Fixture(new Input("sparks", 71, 4, 4, [.. red, .. green], [(8, 0), (8, 8)]));
        var result = OrbisParticleEffectsFile.Load(ParticleEffectsFixture(dictionary));
        Assert.Equal(new uint[] { 0x12345678, 0xAABBCCDD }, result.DrawableHashes);
        Assert.NotNull(result.Textures);
        Assert.Empty(result.Textures.Issues);
        var texture = Assert.Single(result.Textures.Dictionary.Textures);
        Assert.Equal("sparks", texture.Name);
        Assert.Equal(2, texture.Levels);
        Assert.Equal(new byte[] { 0, 255, 0, 255 }, BcDecoder.DecodeToBgra(texture, 1)[..4]);
        Assert.Equal(texture.Data, DdsReader.Read(DdsWriter.Write(texture), texture.Name).Data);
    }

    [Fact]
    public void ListsDrawableHashesWhenAnOrbisParticleFileHasNoEmbeddedTextures()
    {
        var result = OrbisParticleEffectsFile.Load(ParticleEffectsFixture(Fixture(), hasTextures: false));
        Assert.Null(result.Textures);
        Assert.Equal(2, result.DrawableHashes.Count);
        Assert.Throws<InvalidDataException>(() => OrbisParticleEffectsFile.Load(Fixture()));
    }

    static byte[] BcBlocks(int columns, int rows) =>
        Enumerable.Range(0, columns * rows).SelectMany(index => new byte[]
        {
            (byte)index, (byte)(index >> 8), 0xE0, 7, 0, 0, 0, 0,
        }).ToArray();

    static byte[] PackMorton(byte[] pixels, int columns, int groupsPerPage, int pagesAcross, bool fullPage = false)
    {
        byte[] packed = new byte[fullPage ? groupsPerPage * 32 : pixels.Length];
        if (fullPage)
            Array.Fill(packed, (byte)0xCC);
        int tileColumns = groupsPerPage == 16 ? 4 : 8;
        int tileRows = groupsPerPage / tileColumns;
        int pageCount = Math.Max(1, pixels.Length / (groupsPerPage * 32));
        for (int page = 0; page < pageCount; page++)
            for (int y = 0; y < tileRows; y++)
                for (int x = 0; x < tileColumns; x++)
                {
                    // Scatter square groups of four BC blocks by interleaving their coordinates.
                    int index = (x & 1) + (y & 1) * 2 + (x & 2) * 2 + (y & 2) * 4 + (x & 4) * 4 + (y & 4) * 8;
                    int row = page / pagesAcross * tileRows * 2 + y * 2;
                    int column = page % pagesAcross * 16 + x * 2;
                    int rows = pixels.Length / (columns * 8);
                    if (column >= columns || row >= rows)
                        continue;
                    int source = (row * columns + column) * 8;
                    int destination = (page * groupsPerPage + index) * 32;
                    int visible = Math.Min(2, columns - column) * 8;
                    pixels.AsSpan(source, visible).CopyTo(packed.AsSpan(destination));
                    if (row + 1 < rows)
                        pixels.AsSpan(source + columns * 8, visible).CopyTo(packed.AsSpan(destination + 16));
                }
        return packed;
    }

    sealed record Input(string Name, byte Dxgi, ushort Width, ushort Height, byte[] Pixels,
        (ushort Pitch, int Offset)[] Mips, byte Flags = 0);

    static byte[] Fixture(params Input[] entries)
    {
        const ulong virtualBase = 0x50000000;
        const ulong physicalBase = 0x60000000;
        const int virtualSize = 1024;
        const int physicalSize = 32768;
        byte[] pages = new byte[virtualSize + physicalSize];
        Quad(pages.AsSpan(0x20), virtualBase + 0x40);
        Half(pages.AsSpan(0x28), (ushort)entries.Length);
        Half(pages.AsSpan(0x2A), (ushort)entries.Length);
        Quad(pages.AsSpan(0x30), virtualBase + 0x50);
        Half(pages.AsSpan(0x38), (ushort)entries.Length);
        Half(pages.AsSpan(0x3A), (ushort)entries.Length);
        for (int i = 0; i < entries.Length; i++)
        {
            var input = entries[i];
            int texture = 0x80 + i * 0x80;
            int name = 0x300 + i * 0x20;
            int mips = 0x200 + i * 0x40;
            int graphics = i * 0x4000;
            Word(pages.AsSpan(0x40 + i * 4), 0xA1B2C300u + (uint)i);
            Quad(pages.AsSpan(0x50 + i * 8), virtualBase + (uint)texture);
            pages[texture + 0x10] = input.Dxgi;
            pages[texture + 0x11] = (byte)input.Mips.Length;
            Half(pages.AsSpan(texture + 0x18), input.Width);
            Half(pages.AsSpan(texture + 0x1A), input.Height);
            Quad(pages.AsSpan(texture + 0x28), virtualBase + (uint)name);
            pages[texture + 0x32] = input.Flags;
            Word(pages.AsSpan(texture + 0x40), (uint)(input.Pixels.Length + 127) & ~127u);
            Quad(pages.AsSpan(texture + 0x48), physicalBase + (uint)graphics);
            Word(pages.AsSpan(texture + 0x50), (uint)input.Pixels.Length);
            Quad(pages.AsSpan(texture + 0x58), virtualBase + (uint)mips);
            Encoding.ASCII.GetBytes(input.Name, pages.AsSpan(name));
            for (int level = 0; level < input.Mips.Length; level++)
            {
                int record = mips + level * 8;
                var (pitch, offset) = input.Mips[level];
                Half(pages.AsSpan(record), pitch);
                Word(pages.AsSpan(record + 2), (uint)offset << 4 | 2);
            }
            input.Pixels.CopyTo(pages, virtualSize + graphics);
        }
        return PackResource(pages, 13, 0x04000000, 0xD0001000);
    }

    static byte[] ParticleEffectsFixture(byte[] textureDictionary, bool hasTextures = true)
    {
        const ulong virtualBase = 0x50000000;
        var resource = Rsc7Resource.Load(textureDictionary);
        Span<byte> system = resource.Virtual;
        system[..0x40].CopyTo(system[0x380..]);
        system[..0x40].Clear();

        // Native ptxFxList stores the texture dictionary at +0x20 and drawable dictionary at +0x30.
        Quad(system[0x20..], hasTextures ? virtualBase + 0x380 : ulong.MaxValue);
        Quad(system[0x30..], virtualBase + 0x3C0);
        Span<byte> drawableDictionary = system[0x3C0..];
        Quad(drawableDictionary[0x20..], virtualBase + 0x60);
        Half(drawableDictionary[0x28..], 2);
        Half(drawableDictionary[0x2A..], 2);
        Quad(drawableDictionary[0x30..], virtualBase + 0x68);
        Half(drawableDictionary[0x38..], 2);
        Half(drawableDictionary[0x3A..], 2);
        Word(system[0x60..], 0x12345678);
        Word(system[0x64..], 0xAABBCCDD);
        Quad(system[0x68..], virtualBase + 0x280);
        Quad(system[0x70..], virtualBase + 0x2C0);

        return PackResource([.. resource.Virtual, .. resource.Physical], 68, 0x44000000, 0x40001000);
    }

    static byte[] PackResource(byte[] pages, uint version, uint systemFlags, uint graphicsFlags)
    {
        using var file = new MemoryStream();
        byte[] header = new byte[16];
        "RSC7"u8.CopyTo(header);
        Word(header.AsSpan(4), version);
        Word(header.AsSpan(8), systemFlags);
        Word(header.AsSpan(12), graphicsFlags);
        file.Write(header);
        using (var deflate = new DeflateStream(file, CompressionLevel.Fastest, leaveOpen: true))
            deflate.Write(pages);
        return file.ToArray();
    }

    static void Word(Span<byte> target, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(target, value);
    static void Half(Span<byte> target, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(target, value);
    static void Quad(Span<byte> target, ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(target, value);
}
