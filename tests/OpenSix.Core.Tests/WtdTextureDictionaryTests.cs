using System.Buffers.Binary;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Tests;

public class WtdTextureDictionaryTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadsPcDictionaryAndPreservesDdsTextureFormats(bool compressed)
    {
        var file = WtdTextureDictionary.Load(WtdTestFixture.Create(compressed));
        Assert.Empty(file.Issues);
        Assert.Equal(3, file.Dictionary.Textures.Count);
        var gradient = Find("gradient");
        Assert.Equal(TextureFormat.X8R8G8B8, gradient.Format);
        Assert.Equal(2, gradient.Levels);
        Assert.Equal(40, gradient.Data.Length);
        Assert.All(gradient.Data[..16], value => Assert.Equal(0x12, value));
        Assert.All(gradient.Data[16..32], value => Assert.Equal(0x34, value));
        Assert.All(gradient.Data[32..], value => Assert.Equal(0x56, value));
        Assert.Equal(new byte[] { 0x12, 0x12, 0x12, 255 }, BcDecoder.DecodeToBgra(gradient)[..4]);
        var gradientDds = DdsWriter.Write(gradient);
        Assert.Equal(0x40u, Word(gradientDds, 80));
        Assert.Equal(0u, Word(gradientDds, 104));
        Assert.Equal(gradient.Data, gradientDds[128..]);

        var palette = Find("palette");
        Assert.Equal(TextureFormat.R5G6B5, palette.Format);
        Assert.Equal(new byte[] { 0, 255, 0, 255, 0, 0, 255, 255 }, BcDecoder.DecodeToBgra(palette));
        var paletteDds = DdsWriter.Write(palette);
        Assert.Equal(16u, Word(paletteDds, 88));
        Assert.Equal(0xF800u, Word(paletteDds, 92));
        Assert.Equal(0x07E0u, Word(paletteDds, 96));
        Assert.Equal(palette.Data, paletteDds[128..]);

        var tiles = Find("tiles");
        Assert.Equal(TextureFormat.DXT1, tiles.Format);
        Assert.Equal(3, tiles.Levels);
        Assert.Equal(48, tiles.Data.Length);
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, BcDecoder.DecodeToBgra(tiles, 2)[..4]);
        Assert.Equal(tiles.Data, DdsReader.Read(DdsWriter.Write(tiles), "tiles").Data);

        Texture Find(string name) => Assert.Single(file.Dictionary.Textures, texture => texture.Name == name);
    }

    [Fact]
    public void ReportsBadGraphicsPointerAndKeepsReadableTextures()
    {
        var file = WtdTextureDictionary.Load(WtdTestFixture.Create(compressed: true, includeBrokenTexture: true));
        Assert.Equal(3, file.Dictionary.Textures.Count);
        Assert.Contains("outside its WTD segment", Assert.Single(file.Issues));
        Assert.Throws<InvalidOperationException>(file.Save);
    }

    [Fact]
    public void SavesEditedPixelsNameAndTextureScale()
    {
        var file = WtdTextureDictionary.Load(WtdTestFixture.Create(compressed: true));
        int index = file.Dictionary.Textures.FindIndex(texture => texture.Name == "tiles");
        var edited = TextureEncoder.Reformat(file.Dictionary.Textures[index], TextureFormat.R5G6B5, 2) with { Name = "véhicule" };
        var scale = edited.RawBlock ?? throw new InvalidOperationException("WTD texture block was discarded.");
        BinaryPrimitives.WriteSingleLittleEndian(scale.AsSpan(0x28), 1.25f);
        file.Dictionary.Textures[index] = edited;

        var saved = WtdTextureDictionary.Load(file.Save());
        Assert.Empty(saved.Issues);
        var texture = Assert.Single(saved.Dictionary.Textures, item => item.Name == edited.Name);
        Assert.Equal((TextureFormat.R5G6B5, 2), (texture.Format, texture.Levels));
        Assert.Equal(edited.Data, texture.Data);
        Assert.Equal(1.25f, BinaryPrimitives.ReadSingleLittleEndian(texture.RawBlock.AsSpan(0x28)));
    }

    [Fact]
    public void RejectsOtherRsc5ResourceTypes()
    {
        var file = WtdTestFixture.Create(compressed: true);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), 110);
        Assert.Throws<InvalidDataException>(() => WtdTextureDictionary.Load(file));
    }

    static uint Word(byte[] bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset));
}
