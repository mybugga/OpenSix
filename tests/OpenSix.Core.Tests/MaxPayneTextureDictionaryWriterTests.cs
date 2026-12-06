using System.Buffers.Binary;
using System.Text;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Formats.MaxPayne3;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public class MaxPayneTextureDictionaryWriterTests
{
    [Fact]
    public void WritesNativeDirectoryAndTextureLayouts()
    {
        var original = Assert.Single(MaxPayneDrawable.LoadTextures(MaxPayneDrawableTests.TextureFixture()).Textures);
        var rgba = original with { Name = "Couleur Bâtiment" };
        BinaryPrimitives.WriteSingleLittleEndian(rgba.RawBlock.AsSpan(0x30), 1.5f);
        var compressed = new Texture
        {
            Name = "brick_d", Format = TextureFormat.DXT1, Width = 8, Height = 8, Stride = 4, Levels = 2,
            Data = Enumerable.Range(1, 40).Select(value => (byte)value).ToArray(),
        };
        Texture[] textures = [rgba, compressed];
        byte[] written = MaxPayneTextureDictionaryWriter.Write(textures);
        Assert.Equal(written, MaxPayneTextureDictionaryWriter.Write([compressed, rgba]));
        Assert.Equal(0x05435352u, Word(written));
        Assert.Equal(11u, Word(written.AsSpan(4)));
        Assert.Equal(0xC0000000u, Word(written.AsSpan(8)) & 0xC0000000u);
        var (virtualBytes, physicalBytes) = Rsc5Resource.ReadSegments(written);
        var system = virtualBytes.Span;
        Assert.Equal(uint.MaxValue, Word(system[4..]));
        Assert.Equal(1u, Word(system[0x0C..]));
        Assert.Equal(2, Half(system[0x14..]));
        Assert.Equal(2, Half(system[0x1C..]));
        int keys = Offset(system[0x10..], 5);
        int values = Offset(system[0x18..], 5);
        var ordered = textures.OrderBy(texture => GtaHash.JoaatUtf16(texture.Name)).ToArray();
        for (int i = 0; i < ordered.Length; i++)
        {
            var expected = ordered[i];
            Assert.Equal(GtaHash.JoaatUtf16(expected.Name), Word(system[(keys + 4 * i)..]));
            var texture = system.Slice(Offset(system[(values + i * 4)..], 5), 0x5C);
            var name = system[Offset(texture[0x18..], 5)..];
            Assert.Equal($"pack:/{expected.Name}.dds", Encoding.Latin1.GetString(name[..name.IndexOf((byte)0)]));
            Assert.Equal(expected.Width, Half(texture[0x20..]));
            Assert.Equal(expected.Height, Half(texture[0x22..]));
            Assert.Equal(1, Half(texture[0x24..]));
            Assert.Equal(expected.Stride, Half(texture[0x26..]));
            Assert.Equal((uint)expected.Format, Word(texture[0x28..]));
            Assert.Equal(expected.Levels, texture[0x2D]);
            Assert.Equal(expected == rgba ? 1.5f : 1f, BinaryPrimitives.ReadSingleLittleEndian(texture[0x30..]));
            int pixels = Offset(texture[0x50..], 6);
            Assert.Equal(expected.Data, physicalBytes.Slice(pixels, expected.Data.Length).ToArray());
        }

        var reloaded = MaxPayneDrawable.LoadTextures(written, out var issues);
        Assert.Empty(issues);
        Assert.Equal(2, reloaded.Textures.Count);
        Assert.Equal(ordered.Select(texture => texture.Name), reloaded.Textures.Select(texture => texture.Name));
        Assert.Equal(rgba.Data, reloaded.Textures.Single(texture => texture.Name == rgba.Name).Data);
        Assert.Equal(compressed.Data, reloaded.Textures.Single(texture => texture.Name == compressed.Name).Data);
    }

    [Fact]
    public void ReplacesATypeElevenResourceInRpf4()
    {
        var folder = Directory.CreateTempSubdirectory("opensix-mp3-wtd-");
        string path = Path.Combine(folder.FullName, "textures.rpf");
        try
        {
            LegacyArchiveEditPath.Create(path, LegacyArchiveFormat.Rpf4);
            LegacyArchiveEditPath.Update(path, null, null, edit =>
            {
                edit.AddFile("note.txt", "separate file"u8.ToArray());
                return edit.AddFile("wall.wtd", MaxPayneDrawableTests.TextureFixture());
            });
            Texture original;
            using (var before = LegacyArchive.Open(path))
            {
                var entry = Assert.Single(before.Entries, file => file.Path == "wall.wtd");
                original = Assert.Single(MaxPayneDrawable.LoadTextures(before.Extract(entry)).Textures);
            }

            var updated = original with { Name = "brick", Data = original.Data.Select(value => (byte)(255 - value)).ToArray() };
            LegacyArchiveEditPath.Update(path, null, null,
                edit => edit.Replace("wall.wtd", MaxPayneTextureDictionaryWriter.Write([updated])));
            using var after = LegacyArchive.Open(path);
            var resource = Assert.Single(after.Entries, file => file.Path == "wall.wtd");
            Assert.True(resource.IsResource);
            Assert.Equal(11u, resource.ResourceVersion);
            var reloaded = Assert.Single(MaxPayneDrawable.LoadTextures(after.Extract(resource), out var issues).Textures);
            Assert.Empty(issues);
            Assert.Equal(updated.Name, reloaded.Name);
            Assert.Equal(updated.Data, reloaded.Data);
            Assert.Equal("separate file"u8.ToArray(), after.Extract(Assert.Single(after.Entries, file => file.Path == "note.txt")));
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
            folder.Delete();
        }
    }

    [Fact]
    public void WritesAnEmptyDictionaryAndRefusesMipDataTheNativeWriterCannotAddress()
    {
        Assert.Empty(MaxPayneDrawable.LoadTextures(MaxPayneTextureDictionaryWriter.Write([]), out var issues).Textures);
        Assert.Empty(issues);
        var texture = Assert.Single(MaxPayneDrawable.LoadTextures(MaxPayneDrawableTests.TextureFixture(blockCompressed: true)).Textures);
        Assert.False(MaxPayneTextureDictionaryWriter.CanWrite([texture]));
        Assert.Contains("native Max Payne 3 pitch", Assert.Throws<InvalidDataException>(() =>
            MaxPayneTextureDictionaryWriter.ValidateTexture(texture)).Message);
        var shorter = texture with { Levels = 2, Data = texture.Data[..40] };
        Assert.True(MaxPayneTextureDictionaryWriter.CanWrite([shorter]));
        Assert.False(MaxPayneTextureDictionaryWriter.CanWrite([shorter, shorter with { Name = shorter.Name.ToUpperInvariant() }]));
    }

    static int Offset(ReadOnlySpan<byte> bytes, uint tag)
    {
        uint pointer = Word(bytes);
        Assert.Equal(tag, pointer >> 28);
        return (int)(pointer & 0x0FFFFFFF);
    }

    static uint Word(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32LittleEndian(bytes);
    static ushort Half(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16LittleEndian(bytes);
}
