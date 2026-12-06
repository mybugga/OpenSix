using System.Buffers.Binary;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public class TextureTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReplacesResourcePixelsWithoutChangingSystemOrOtherTextures(bool enhanced)
    {
        var dictionary = new TextureDictionary { IsGen9 = enhanced };
        dictionary.Textures.Add(Make("embedded_target", TextureFormat.DXT1, 16, 8, 3));
        dictionary.Textures.Add(Make("neighbor", TextureFormat.A8R8G8B8, 4, 4, 1));
        byte[] file = dictionary.Save();
        var originals = TextureDictionary.Load(file).Textures;
        var source = originals.Single(texture => texture.Name == "embedded_target");
        var other = originals.Single(texture => texture.Name == "neighbor");
        var replacement = source with { Data = Enumerable.Repeat((byte)0x91, source.Data.Length).ToArray() };

        Assert.True(EmbeddedTextureReplacement.CanReplace(source, originals));
        byte[] changed = EmbeddedTextureReplacement.Apply(file, [(source, replacement)], originals);
        Assert.Equal(file[..16], changed[..16]);
        var before = Rsc7Resource.Load(file);
        var after = Rsc7Resource.Load(changed);
        Assert.Equal(before.Virtual, after.Virtual);
        int pointerOffset = enhanced ? 0x38 : 0x70;
        int dataOffset = checked((int)(BinaryPrimitives.ReadUInt64LittleEndian(source.RawBlock!.AsSpan(pointerOffset)) - 0x60000000));
        replacement.Data.CopyTo(before.Physical.AsSpan(dataOffset));
        Assert.Equal(before.Physical, after.Physical);
        Assert.Equal(replacement.Data, TextureDictionary.Load(changed).Textures.Single(texture => texture.Name == source.Name).Data);

        Assert.Throws<InvalidDataException>(() => EmbeddedTextureReplacement.Apply(file, [(source, replacement with { Levels = 1 })], originals));
        Assert.Throws<InvalidDataException>(() => EmbeddedTextureReplacement.Apply(changed, [(source, replacement)], originals));

        var aliasBlock = other.RawBlock!.ToArray();
        source.RawBlock.AsSpan(pointerOffset, 8).CopyTo(aliasBlock.AsSpan(pointerOffset));
        Assert.False(EmbeddedTextureReplacement.CanReplace(source, [source, other with { RawBlock = aliasBlock }]));
    }

    [Theory]
    [InlineData(TextureFormat.DXT1)]
    [InlineData(TextureFormat.DXT5)]
    [InlineData(TextureFormat.A8R8G8B8)]
    public void ThumbnailSamplesAcrossBlocksAndPreservesAspectRatio(TextureFormat format)
    {
        const int width = 13, height = 7;
        var source = Make("thumbnail", format, width, height, 1);
        var full = BcDecoder.DecodeToBgra(source);
        var thumbnail = BcDecoder.DecodeThumbnail(source, 5, 4);

        Assert.Equal((5, 3), (thumbnail.Width, thumbnail.Height));
        int[] columns = [1, 3, 6, 9, 11];
        int[] rows = [1, 3, 5];
        for (int y = 0; y < rows.Length; y++)
            for (int x = 0; x < columns.Length; x++)
                Assert.True(full.AsSpan((rows[y] * width + columns[x]) * 4, 4)
                    .SequenceEqual(thumbnail.Bgra.AsSpan((y * columns.Length + x) * 4, 4)));
    }

    [Fact]
    public void ThumbnailUsesTheMatchingMip()
    {
        var source = Make("thumbnail_mip", TextureFormat.A8R8G8B8, 16, 8, 3);
        var thumbnail = BcDecoder.DecodeThumbnail(source, 4, 2);
        Assert.Equal((4, 2), (thumbnail.Width, thumbnail.Height));
        Assert.Equal(BcDecoder.DecodeToBgra(source, 2), thumbnail.Bgra);
    }

    [Fact]
    public void LegacyWriterRejectsStrideThatWouldWrapToZero()
    {
        var dictionary = new TextureDictionary();
        dictionary.Textures.Add(Make("wide", TextureFormat.A8R8G8B8, 16384, 1, 1));
        Assert.Throws<InvalidDataException>(() => dictionary.Save());
    }

    static Texture Make(string name, TextureFormat format, int width, int height, int levels)
    {
        int length = 0;
        for (int i = 0; i < levels; i++)
            length += Texture.GetLevelSize(format, width, height, i);
        var data = new byte[length];
        new Random(name.GetHashCode()).NextBytes(data);
        return new Texture
        {
            Name = name, Width = width, Height = height, Levels = levels, Format = format,
            Stride = Texture.ComputeStride(format, width), Data = data,
        };
    }

    [Fact]
    public void DictionaryRoundTrip()
    {
        var dict = new TextureDictionary();
        dict.Textures.Add(Make("Body_Diffuse", TextureFormat.DXT5, 1024, 512, 10));
        dict.Textures.Add(Make("body_n", TextureFormat.DXT1, 512, 512, 9));
        dict.Textures.Add(Make("mask", TextureFormat.A8, 64, 64, 1));
        dict.Textures.Add(Make("lut", TextureFormat.A8R8G8B8, 16, 1, 1));

        var loaded = TextureDictionary.Load(dict.Save());

        Assert.Equal(dict.Textures.Count, loaded.Textures.Count);
        foreach (var original in dict.Textures)
        {
            var copy = loaded.Textures.Single(t => t.Name == original.Name);
            Assert.Equal((original.Width, original.Height, original.Levels, original.Format), (copy.Width, copy.Height, copy.Levels, copy.Format));
            Assert.Equal(original.Data, copy.Data);
        }
        // Stored in name-hash order so the game can binary-search them.
        var hashes = loaded.Textures.Select(t => Hashing.GtaHash.Joaat(t.Name)).ToList();
        Assert.Equal(hashes.Order(), hashes);
    }

    [Fact]
    public void EnhancedDictionaryRoundTrip()
    {
        var dict = new TextureDictionary { IsGen9 = true };
        dict.Textures.Add(Make("Body_Diffuse", TextureFormat.DXT5, 1024, 512, 10));
        dict.Textures.Add(Make("body_n", TextureFormat.DXT1, 512, 512, 9));
        dict.Textures.Add(Make("mask", TextureFormat.A8, 64, 64, 1));
        dict.Textures.Add(Make("lut", TextureFormat.A8R8G8B8, 16, 1, 1));

        var bytes = dict.Save();
        Assert.Equal(TextureDictionary.Gen9ResourceVersion, Rsc7Resource.Load(bytes).Version);
        var loaded = TextureDictionary.Load(bytes);
        Assert.True(loaded.IsGen9);
        foreach (var original in dict.Textures)
        {
            var copy = loaded.Textures.Single(t => t.Name == original.Name);
            Assert.Equal((original.Width, original.Height, original.Levels, original.Format), (copy.Width, copy.Height, copy.Levels, copy.Format));
            Assert.Equal(original.Data, copy.Data);
            // +0x08 counts the 4x4 blocks (or pixels) of all mip levels, +0x0C is the size of one.
            int unit = copy.IsBlockCompressed ? copy.BlockSize : copy.BytesPerPixel;
            Assert.Equal(copy.Data.Length / unit, BinaryPrimitives.ReadInt32LittleEndian(copy.RawBlock.AsSpan(0x08)));
            Assert.Equal(unit, BinaryPrimitives.ReadInt32LittleEndian(copy.RawBlock.AsSpan(0x0C)));
        }

        // A changed texture keeps the fields of its block (usage word, sRGB format variant) and takes the new size.
        var body = loaded.Textures.Single(t => t.Name == "body_n");
        var raw = body.RawBlock!.ToArray();
        raw[0x40] = 22; // usage NORMAL
        raw[0x1F] = 72; // BC1 sRGB
        int index = loaded.Textures.IndexOf(body);
        loaded.Textures[index] = body with
        {
            RawBlock = raw, Width = 256, Height = 128, Levels = 1,
            Data = new byte[Texture.GetLevelSize(TextureFormat.DXT1, 256, 128, 0)],
        };
        var again = TextureDictionary.Load(loaded.Save()).Textures.Single(t => t.Name == "body_n");
        Assert.Equal((256, 128, 1, TextureFormat.DXT1), (again.Width, again.Height, again.Levels, again.Format));
        Assert.Equal((22, 72), (again.RawBlock![0x40], again.RawBlock[0x1F]));

        // A new format replaces the sRGB variant.
        loaded.Textures[index] = again with { Format = TextureFormat.DXT5, Data = new byte[Texture.GetLevelSize(TextureFormat.DXT5, 256, 128, 0)] };
        Assert.Equal(77, TextureDictionary.Load(loaded.Save()).Textures.Single(t => t.Name == "body_n").RawBlock![0x1F]);
    }

    [Fact]
    public void EmptyDictionaryRoundTrip() => Assert.Empty(TextureDictionary.Load(new TextureDictionary().Save()).Textures);

    [Fact]
    public void RejectsDuplicateNames()
    {
        var dict = new TextureDictionary();
        dict.Textures.Add(Make("a", TextureFormat.DXT1, 4, 4, 1));
        dict.Textures.Add(Make("A", TextureFormat.DXT1, 4, 4, 1));
        Assert.Throws<InvalidDataException>(() => dict.Save());
    }

    [Theory]
    [InlineData(TextureFormat.DXT1)]
    [InlineData(TextureFormat.DXT3)]
    [InlineData(TextureFormat.DXT5)]
    [InlineData(TextureFormat.ATI1)]
    [InlineData(TextureFormat.ATI2)]
    [InlineData(TextureFormat.BC7)]
    [InlineData(TextureFormat.A8R8G8B8)]
    [InlineData(TextureFormat.A8B8G8R8)]
    [InlineData(TextureFormat.A8)]
    [InlineData(TextureFormat.L8)]
    [InlineData(TextureFormat.L16)]
    public void DdsRoundTrip(TextureFormat format)
    {
        var texture = Make("t", format, 128, 64, 4);
        var back = DdsReader.Read(DdsWriter.Write(texture), "t");
        Assert.Equal((texture.Format, texture.Width, texture.Height, texture.Levels), (back.Format, back.Width, back.Height, back.Levels));
        Assert.Equal(texture.Data, back.Data);
    }

    [Fact]
    public void DecodesSolidDxt1Block()
    {
        // c0 = c1 = pure red (565: 0xF800), all indices 0.
        var texture = new Texture
        {
            Name = "red", Width = 4, Height = 4, Levels = 1, Format = TextureFormat.DXT1, Stride = 2,
            Data = [0x00, 0xF8, 0x00, 0xF8, 0, 0, 0, 0],
        };
        var bgra = BcDecoder.DecodeToBgra(texture);
        for (int i = 0; i < 16; i++)
            Assert.Equal(new byte[] { 0, 0, 255, 255 }, bgra[(i * 4)..(i * 4 + 4)]);
    }

    [Fact]
    public void PageLayoutFitsFlagLimits()
    {
        var builder = new Rsc7Builder();
        builder.Add(new byte[0x40]);
        for (int i = 0; i < 300; i++)
            builder.Add(new byte[1000 + i * 37], physical: true);
        var layout = builder.Arrange();
        Assert.True(Rsc7Resource.GetSegmentSize(layout.GraphicsFlags) >= 300 * 1000);
        Assert.Equal(layout.GraphicsSize, Rsc7Resource.GetSegmentSize(layout.GraphicsFlags));
        Assert.Equal(layout.SystemSize, Rsc7Resource.GetSegmentSize(layout.SystemFlags));
    }
}
