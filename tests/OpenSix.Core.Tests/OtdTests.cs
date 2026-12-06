using System.Buffers.Binary;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Tests;

public class OtdTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExportAndImportWithDdsSidecars(bool adjacent)
    {
        using var folder = new ScratchFolder();
        var original = new TextureDictionary();
        original.Textures.Add(Sample("example", 2));
        string path = folder.File("probe.otd");

        OtdFile.Save(path, original, adjacent);

        string reference = adjacent ? "example.otx" : "probe\\example.otx";
        Assert.Equal($"Version 13 30\r\n{{\r\n\t{reference}\r\n}}\r\n", File.ReadAllText(path));
        var texture = Assert.Single(TextureDictionary.Load(OtdFile.Load(path).Save()).Textures);
        Assert.Equal("example", texture.Name);
        Assert.Equal(2, texture.Levels);
        Assert.Equal(original.Textures[0].Data, texture.Data);
    }

    [Fact]
    public void ImportUsesOtxNameAndDdsLayoutAndPreservesUsage()
    {
        using var folder = new ScratchFolder();
        Directory.CreateDirectory(folder.File("sidecars"));
        File.WriteAllText(folder.File("probe.otd"), "Version 13 30\n{\nsidecars\\material.otx\n}\n");
        File.WriteAllText(folder.File("sidecars/material.otx"), """
            Version 13 30
            {
                Image edited.dds
                Type Regular
                PixelFormat DXT5
                Levels 3
                Usage DIFFUSE
                UsageFlags HD_SPLIT MAPS_HALF
                ExtraFlags -2147483648
            }
            """);
        var source = Sample("unrelated", 1);
        File.WriteAllBytes(folder.File("sidecars/edited.dds"), DdsWriter.Write(source));

        var texture = Assert.Single(TextureDictionary.Load(OtdFile.Load(folder.File("probe.otd")).Save()).Textures);
        Assert.Equal(("material", TextureFormat.DXT1, 1), (texture.Name, texture.Format, texture.Levels));
        Assert.Equal(source.Data, texture.Data);
        Assert.Equal(0x30000054u, BinaryPrimitives.ReadUInt32LittleEndian(texture.RawBlock!.AsSpan(0x44)));
        Assert.Equal(0x80000000u, BinaryPrimitives.ReadUInt32LittleEndian(texture.RawBlock.AsSpan(0x4C)));
    }

    [Fact]
    public void RasterSidecarUsesTheOtxPixelFormatAndMipCount()
    {
        using var folder = new ScratchFolder();
        var dictionary = new TextureDictionary();
        dictionary.Textures.Add(Sample("example", 2));
        string descriptor = folder.File("probe.otd");

        OtdFile.Save(descriptor, dictionary, imageFormat: TextureImageFormat.Png, writeImage: (output, texture, format) =>
        {
            Assert.Equal(TextureImageFormat.Png, format);
            Assert.Equal("example", texture.Name);
            output.WriteByte(0x5A);
        });

        string textureDescriptor = folder.File("probe/example.otx");
        string contents = File.ReadAllText(textureDescriptor);
        Assert.Contains("Image example.png", contents);
        File.WriteAllText(textureDescriptor, contents.Replace("DXT1", "A8R8G8B8").Replace("Levels 2", "Levels 3"));
        var pixels = Enumerable.Repeat((byte)0xFF, 8 * 8 * 4).ToArray();
        var imported = OtdFile.Load(descriptor, (input, format) =>
        {
            Assert.Equal(TextureImageFormat.Png, format);
            Assert.Equal(0x5A, input.ReadByte());
            return new TexturePixels(8, 8, pixels);
        });

        var texture = Assert.Single(TextureDictionary.Load(imported.Save()).Textures);
        Assert.Equal(("example", TextureFormat.A8R8G8B8, 3), (texture.Name, texture.Format, texture.Levels));
        Assert.Equal(8 * 8 * 4 + 4 * 4 * 4 + 2 * 2 * 4, texture.Data.Length);
        Assert.All(texture.Data, value => Assert.Equal(0xFF, value));
    }

    [Theory]
    [InlineData("../material.otx")]
    [InlineData("/material.otx")]
    [InlineData("C:\\material.otx")]
    [InlineData("NUL.otx")]
    public void RefusesOutOfBundleOrDeviceReferences(string reference)
    {
        using var folder = new ScratchFolder();
        string path = folder.File("probe.otd");
        File.WriteAllText(path, $"Version 13 30\n{{\n{reference}\n}}\n");

        Assert.Throws<InvalidDataException>(() => OtdFile.Load(path));
    }

    [Fact]
    public void ExportDoesNotReplaceExistingSidecar()
    {
        using var folder = new ScratchFolder();
        string dds = folder.File("example.dds");
        File.WriteAllBytes(dds, [0xA5]);
        var dictionary = new TextureDictionary();
        dictionary.Textures.Add(Sample("example", 1));
        string path = folder.File("probe.otd");

        Assert.Throws<IOException>(() => OtdFile.Save(path, dictionary, texturesBesideDescriptor: true));

        Assert.Equal(new byte[] { 0xA5 }, File.ReadAllBytes(dds));
        Assert.False(File.Exists(path));
        Assert.False(File.Exists(folder.File("example.otx")));
    }

    [Fact]
    public void DdsReaderRefusesMalformedMipCountAndArrays()
    {
        byte[] excessiveMips = DdsWriter.Write(Sample("probe", 2));
        BinaryPrimitives.WriteInt32LittleEndian(excessiveMips.AsSpan(28), int.MaxValue);
        Assert.Throws<InvalidDataException>(() => DdsReader.Read(excessiveMips, "probe"));

        byte[] array = DdsWriter.Write(Sample("probe", 1) with { Format = TextureFormat.BC7, Data = new byte[64] });
        BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(140), 2);
        Assert.Throws<InvalidDataException>(() => DdsReader.Read(array, "probe"));
    }

    static Texture Sample(string name, int levels) => new()
    {
        Name = name, Width = 8, Height = 8, Levels = levels, Stride = 4, Format = TextureFormat.DXT1,
        Data = Enumerable.Range(0, levels == 1 ? 32 : 40).Select(i => (byte)i).ToArray(),
    };

    sealed class ScratchFolder : IDisposable
    {
        readonly string path = Directory.CreateTempSubdirectory("opensix-otd-").FullName;
        public string File(string relative) => Path.Combine(path, relative);
        public void Dispose() => Directory.Delete(path, recursive: true);
    }
}
