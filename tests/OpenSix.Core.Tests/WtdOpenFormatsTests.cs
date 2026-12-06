using System.IO;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public class WtdOpenFormatsTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RoundTripsNativeIvDescriptorAndDdsImages(bool beside)
    {
        var root = Directory.CreateTempSubdirectory("opensix-iv-otd-test-");
        try
        {
            byte[] original = WtdTestFixture.Create(compressed: true);
            string path = Path.Combine(root.FullName, "bundle.otd");
            WtdOpenFormats.Export(path, original, texturesBesideDescriptor: beside);

            string description = File.ReadAllText(path);
            Assert.StartsWith("Version 8 10\r\n{\r\n", description);
            Assert.Contains($"\tgrcTexture\r\n\t{{\r\n\t\tType regular\r\n\t\tName " +
                (beside ? "tiles.dds" : "bundle\\tiles.dds") + "\r\n\t\tMipMaps 3\r\n\t\tPixelFormat DXT1", description);
            string images = beside ? root.FullName : Path.Combine(root.FullName, "bundle");
            Assert.Equal(3, Directory.GetFiles(images, "*.dds").Length);
            Assert.Empty(Directory.GetFiles(images, "*.otx"));

            byte[] output = WtdOpenFormats.Import(path);
            Assert.Equal(Rsc5Resource.Magic, BitConverter.ToUInt32(output));
            Assert.Equal(8u, BitConverter.ToUInt32(output, 4));
            var reloaded = WtdTextureDictionary.Load(output);
            Assert.Empty(reloaded.Issues);
            var expected = WtdTextureDictionary.Load(original).Dictionary.Textures;
            Assert.Equal(expected.Count, reloaded.Dictionary.Textures.Count);
            foreach (var texture in expected)
            {
                var imported = Assert.Single(reloaded.Dictionary.Textures, entry => entry.Name == texture.Name);
                Assert.Equal(texture.Format, imported.Format);
                Assert.Equal(texture.Levels, imported.Levels);
                Assert.Equal(texture.Width, imported.Width);
                Assert.Equal(texture.Height, imported.Height);
                Assert.Equal(texture.Data, imported.Data);
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void RoundTripsNativeEmptyDescriptorWithoutBraces()
    {
        var root = Directory.CreateTempSubdirectory("opensix-iv-otd-empty-");
        try
        {
            const string empty = "Version 8 10\r\n";
            string input = Path.Combine(root.FullName, "input.otd");
            File.WriteAllText(input, empty);
            byte[] wtd = WtdOpenFormats.Import(input);
            var file = WtdTextureDictionary.Load(wtd);
            Assert.Empty(file.Issues);
            Assert.Empty(file.Dictionary.Textures);

            string output = Path.Combine(root.FullName, "output.otd");
            WtdOpenFormats.Export(output, wtd, texturesBesideDescriptor: true);
            Assert.Equal(empty, File.ReadAllText(output));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void ReadsRasterImagesWithTheDeclaredPixelFormatAndMips()
    {
        var root = Directory.CreateTempSubdirectory("opensix-iv-otd-raster-");
        try
        {
            string path = Path.Combine(root.FullName, "bundle.otd");
            var formats = new List<TextureImageFormat>();
            WtdOpenFormats.Export(path, WtdTestFixture.Create(compressed: true), imageFormat: TextureImageFormat.Png,
                writeImage: (output, _, format) => { formats.Add(format); output.WriteByte(1); });
            Assert.Equal(3, formats.Count);
            Assert.All(formats, format => Assert.Equal(TextureImageFormat.Png, format));
            byte[] pixels = new byte[8 * 8 * 4];
            for (int i = 0; i < pixels.Length; i += 4)
            {
                pixels[i + 1] = 255;
                pixels[i + 3] = 255;
            }
            var file = WtdTextureDictionary.Load(WtdOpenFormats.Import(path, (stream, format) =>
            {
                Assert.Equal(TextureImageFormat.Png, format);
                Assert.Equal(1, stream.ReadByte());
                return new TexturePixels(8, 8, pixels);
            }));
            Assert.Empty(file.Issues);
            var rgb = Assert.Single(file.Dictionary.Textures, texture => texture.Name == "palette");
            Assert.Equal(TextureFormat.R5G6B5, rgb.Format);
            Assert.Equal(new byte[] { 0, 255, 0, 255 }, BcDecoder.DecodeToBgra(rgb)[..4]);
            var dxt = Assert.Single(file.Dictionary.Textures, texture => texture.Name == "tiles");
            Assert.Equal(3, dxt.Levels);
            var xrgb = Assert.Single(file.Dictionary.Textures, texture => texture.Name == "gradient");
            Assert.Equal(TextureFormat.X8R8G8B8, xrgb.Format);
            Assert.Equal(2, xrgb.Levels);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("cube", "texture.dds", "regular 2D")]
    [InlineData("regular", "..\\texture.dds", "Invalid relative")]
    public void RejectsUnsupportedTypesAndEscapingImageReferences(string type, string imagePath, string message)
    {
        var root = Directory.CreateTempSubdirectory("opensix-iv-otd-invalid-");
        try
        {
            string path = Path.Combine(root.FullName, "texture.otd");
            File.WriteAllText(path, $$"""
                Version 8 10
                {
                    grcTexture
                    {
                        Type {{type}}
                        Name {{imagePath}}
                        MipMaps 1
                        PixelFormat DXT1
                    }
                }
                """);
            var error = Assert.Throws<InvalidDataException>(() => WtdOpenFormats.Import(path));
            Assert.Contains(message, error.Message);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void ReportsUnreadableTexturesBeforeCreatingAnIncompleteBundle()
    {
        var root = Directory.CreateTempSubdirectory("opensix-iv-otd-export-invalid-");
        try
        {
            string path = Path.Combine(root.FullName, "bundle.otd");
            var error = Assert.Throws<InvalidDataException>(() =>
                WtdOpenFormats.Export(path, WtdTestFixture.Create(compressed: true, includeBrokenTexture: true)));
            Assert.Contains("could not be exported in full", error.Message);
            Assert.Empty(Directory.GetFileSystemEntries(root.FullName));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
