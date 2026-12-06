using System.Buffers.Binary;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Formats.MaxPayne3;
using OpenSix.Core.Imaging;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public sealed class MaxPayneWtdOpenFormatsTests : IDisposable
{
    readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("opensix-mp3-otd-");

    [Fact]
    public void RoundTripsTheNativeMipMajorVolumeLayoutThroughClassicDds()
    {
        byte[] wtd = MaxPayneDrawableTests.VolumeTextureFixture();
        var original = Assert.Single(MaxPayneDrawable.LoadTextures(wtd, out var issues).Textures);
        Assert.Empty(issues);
        Assert.True(original.IsVolume);
        Assert.False(original.IsCubeMap);
        Assert.Equal((4, 2, 4, 2), (original.Width, original.Height, original.VolumeDepth, original.Levels));
        Assert.Equal(144, original.Data.Length);
        Assert.Equal(4, original.GetSurfaceCount(0));
        Assert.Equal(2, original.GetSurfaceCount(1));
        Assert.All(BcDecoder.DecodeToBgra(original, 0, 3), value => Assert.Equal((byte)4, value));
        Assert.All(BcDecoder.DecodeToBgra(original, 1, 1), value => Assert.Equal((byte)12, value));
        Assert.Throws<ArgumentOutOfRangeException>(() => BcDecoder.DecodeToBgra(original, 1, 2));

        string descriptor = Path.Combine(directory.FullName, "fog.otd");
        MaxPayneWtdOpenFormats.Export(descriptor, wtd, texturesBesideDescriptor: true, imageFormat: TextureImageFormat.Png);
        string sidecar = Path.Combine(directory.FullName, "panel_d.otx");
        Assert.Contains("\tFileName panel_d.dds\r\n\tType Volume\r\n", File.ReadAllText(sidecar));
        byte[] dds = File.ReadAllBytes(Path.Combine(directory.FullName, "panel_d.dds"));
        Assert.Equal(4u, BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(24)));
        Assert.Equal(0x200000u, BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(112)));
        Assert.Equal(original.Data, dds[128..]);
        Assert.Throws<InvalidDataException>(() => DdsReader.ReadLegacyPc(dds, original.Name, allowCubemaps: true));
        var direct = DdsReader.ReadLegacyPc(dds, original.Name, allowCubemaps: true, allowVolumes: true);
        Assert.Equal(original.VolumeDepth, direct.VolumeDepth);
        Assert.Equal(original.Data, direct.Data);
        Assert.Throws<InvalidDataException>(() => DdsReader.ReadLegacyPcVolume(dds[..^1], original.Name));
        Assert.False(MaxPayneTextureDictionaryWriter.CanWrite([direct with { VolumeDepth = 1 }]));

        var rebuilt = MaxPayneWtdOpenFormats.Import(descriptor);
        var (system, _) = Rsc5Resource.ReadSegments(rebuilt);
        int pointerTable = (int)(BinaryPrimitives.ReadUInt32LittleEndian(system.Span[0x18..]) & 0xFFFFFFF);
        int record = (int)(BinaryPrimitives.ReadUInt32LittleEndian(system.Span[pointerTable..]) & 0xFFFFFFF);
        Assert.Equal((byte)3, system.Span[record + 0x2C]);
        Assert.Equal((ushort)4, BinaryPrimitives.ReadUInt16LittleEndian(system.Span[(record + 0x24)..]));
        var restored = Assert.Single(MaxPayneDrawable.LoadTextures(rebuilt).Textures);
        Assert.Equal((original.Name, original.Levels, original.VolumeDepth), (restored.Name, restored.Levels, restored.VolumeDepth));
        Assert.Equal(original.Data, restored.Data);

        File.WriteAllText(sidecar, File.ReadAllText(sidecar).Replace("panel_d.dds", "panel_d.png", StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => MaxPayneWtdOpenFormats.Import(descriptor));
    }

    [Fact]
    public void DirectDdsImportSelectsTheTextureTypeOnlyWhenEnabled()
    {
        Texture regular = Assert.Single(MaxPayneDrawable.LoadTextures(MaxPayneDrawableTests.TextureFixture()).Textures);
        var ordinaryImport = DdsReader.ReadLegacyPc(DdsWriter.Write(regular), regular.Name, allowCubemaps: true);
        Assert.False(ordinaryImport.IsCubeMap);
        Assert.Equal(regular.Data, ordinaryImport.Data);

        Texture cube = Assert.Single(MaxPayneDrawable.LoadTextures(MaxPayneDrawableTests.TextureFixture(cubemap: true)).Textures);
        byte[] dds = DdsWriter.Write(cube);
        Assert.Throws<InvalidDataException>(() => DdsReader.ReadLegacyPc(dds, cube.Name));
        var importedCube = DdsReader.ReadLegacyPc(dds, cube.Name, allowCubemaps: true);
        Assert.True(importedCube.IsCubeMap);
        Assert.Equal(6, importedCube.SurfaceCount);
        Assert.Equal(cube.Data, importedCube.Data);
        Assert.Throws<InvalidDataException>(() => DdsReader.ReadLegacyPc(dds[..^1], cube.Name, allowCubemaps: true));
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(112), 0x7E00);
        Assert.Throws<InvalidDataException>(() => DdsReader.ReadLegacyPc(dds, cube.Name, allowCubemaps: true));
    }

    [Theory]
    [InlineData(false, 16, 4)]
    [InlineData(true, 32, 8)]
    public void RoundTripsNativeCubemapThroughNestedRpf4AndClassicDds(bool blockCompressed, int baseMipBytes, int nextMipBytes)
    {
        string outer = Path.Combine(directory.FullName, "game.rpf");
        string inner = Path.Combine(directory.FullName, "pack.rpf");
        LegacyArchiveEditPath.Create(inner, LegacyArchiveFormat.Rpf4);
        LegacyArchiveEditPath.Update(inner, null, null,
            archive => archive.AddFile("panel.wtd", MaxPayneDrawableTests.TextureFixture(blockCompressed: blockCompressed, cubemap: true)));
        LegacyArchiveEditPath.Create(outer, LegacyArchiveFormat.Rpf4);
        LegacyArchiveEditPath.Update(outer, null, null, archive => archive.AddFile("pack.rpf", File.ReadAllBytes(inner)));
        string entry = Path.Combine(outer, "pack.rpf", "panel.wtd");
        byte[] original = LegacyPath.Extract(entry, path => LegacyArchive.Open(path));
        Texture cubemap = Assert.Single(MaxPayneDrawable.LoadTextures(original, out var issues).Textures);
        Assert.Empty(issues);
        Assert.True(cubemap.IsCubeMap);
        Assert.Equal((6, 2), (cubemap.SurfaceCount, cubemap.Levels));
        for (int face = 0; face < 6; face++)
        {
            int offset = face * (baseMipBytes + nextMipBytes);
            Assert.All(cubemap.Data.AsSpan(offset, baseMipBytes).ToArray(), value => Assert.Equal((byte)(face + 1), value));
            Assert.All(cubemap.Data.AsSpan(offset + baseMipBytes, nextMipBytes).ToArray(), value => Assert.Equal((byte)(face + 11), value));
        }

        string descriptor = Path.Combine(directory.FullName, "sky.otd");
        MaxPayneWtdOpenFormats.Export(descriptor, original, imageFormat: TextureImageFormat.Png);
        string sidecars = Path.Combine(directory.FullName, "sky");
        string otx = Path.Combine(sidecars, "panel_d.otx");
        Assert.Contains("\tFileName panel_d.dds\r\n\tType Cube\r\n", File.ReadAllText(otx));
        string image = Path.Combine(sidecars, "panel_d.dds");
        byte[] dds = File.ReadAllBytes(image);
        Assert.Equal(0xFE00u, BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(112)));
        Assert.Equal(cubemap.Data, dds[128..]);

        byte[] replacement = MaxPayneWtdOpenFormats.Import(descriptor);
        var (system, _) = Rsc5Resource.ReadSegments(replacement);
        int pointerTable = (int)(BinaryPrimitives.ReadUInt32LittleEndian(system.Span[0x18..]) & 0xFFFFFFF);
        int textureRecord = (int)(BinaryPrimitives.ReadUInt32LittleEndian(system.Span[pointerTable..]) & 0xFFFFFFF);
        Assert.Equal((ushort)5, BinaryPrimitives.ReadUInt16LittleEndian(system.Span[(textureRecord + 0x0E)..]));
        Assert.Equal((byte)1, system.Span[textureRecord + 0x2C]);
        LegacyArchiveEditPath.Update(Path.Combine(outer, "pack.rpf"), null, null,
            archive => archive.Replace("panel.wtd", replacement));
        var rebuilt = Assert.Single(MaxPayneDrawable.LoadTextures(LegacyPath.Extract(entry, path => LegacyArchive.Open(path))).Textures);
        Assert.Equal((cubemap.Name, cubemap.Format, cubemap.Levels, 6, true),
            (rebuilt.Name, rebuilt.Format, rebuilt.Levels, rebuilt.SurfaceCount, rebuilt.IsCubeMap));
        Assert.Equal(cubemap.Data, rebuilt.Data);

        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(112), 0x7E00);
        File.WriteAllBytes(image, dds);
        Assert.Throws<InvalidDataException>(() => MaxPayneWtdOpenFormats.Import(descriptor));
        File.WriteAllText(otx, File.ReadAllText(otx).Replace("panel_d.dds", "panel_d.png", StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => MaxPayneWtdOpenFormats.Import(descriptor));
    }

    [Theory]
    [InlineData(false, false, "A8R8G8B8", 2)]
    [InlineData(true, true, "DXT1", 4)]
    public void WritesNativeOtdAndOtxWithLosslessDdsSidecars(bool besideDescriptor, bool dxt1, string pixelFormat, int levels)
    {
        string descriptor = Path.Combine(directory.FullName, "map.otd");
        byte[] wtd = MaxPayneDrawableTests.TextureFixture(blockCompressed: dxt1);

        MaxPayneWtdOpenFormats.Export(descriptor, wtd, besideDescriptor);

        string reference = besideDescriptor ? "panel_d.otx" : "map\\panel_d.otx";
        string sidecarDirectory = besideDescriptor ? directory.FullName : Path.Combine(directory.FullName, "map");
        Assert.Equal($"Version 11 20\r\n{{\r\n\t{reference}\r\n}}\r\n", File.ReadAllText(descriptor));
        Assert.Equal($"Version 11 20\r\n{{\r\n\tFileName panel_d.dds\r\n\tType Regular\r\n\tPixelFormat {pixelFormat}\r\n\tLevels {levels}\r\n}}\r\n",
            File.ReadAllText(Path.Combine(sidecarDirectory, "panel_d.otx")));

        Texture expected = Assert.Single(MaxPayneDrawable.LoadTextures(wtd).Textures);
        Texture exported = DdsReader.Read(File.ReadAllBytes(Path.Combine(sidecarDirectory, "panel_d.dds")), "panel_d");
        Assert.Equal((expected.Name, expected.Format, expected.Width, expected.Height, expected.Levels),
            (exported.Name, exported.Format, exported.Width, exported.Height, exported.Levels));
        Assert.Equal(expected.Data, exported.Data);
    }

    [Fact]
    public void FailingImageWriterAndUnreadableTextureLeaveNoPartialBundle()
    {
        string descriptor = Path.Combine(directory.FullName, "test.otd");
        Assert.Throws<InvalidDataException>(() => MaxPayneWtdOpenFormats.Export(descriptor,
            MaxPayneDrawableTests.TextureFixture(includeUnreadable: true)));
        Assert.Empty(directory.EnumerateFiles("*", SearchOption.AllDirectories));

        byte[] valid = MaxPayneDrawableTests.TextureFixture();
        Assert.Throws<IOException>(() => MaxPayneWtdOpenFormats.Export(descriptor, valid, imageFormat: TextureImageFormat.Png,
            writeImage: (output, _, _) =>
            {
                output.WriteByte(17);
                throw new IOException("Generated writer failure");
            }));
        Assert.Empty(directory.EnumerateFiles("*", SearchOption.AllDirectories));

        MaxPayneWtdOpenFormats.Export(descriptor, valid, texturesBesideDescriptor: true, imageFormat: TextureImageFormat.Png,
            writeImage: (output, texture, imageFormat) =>
            {
                Assert.Equal("panel_d", texture.Name);
                Assert.Equal(TextureImageFormat.Png, imageFormat);
                output.WriteByte(17);
            });
        string image = Path.Combine(directory.FullName, "panel_d.png");
        Assert.Equal(new byte[] { 17 }, File.ReadAllBytes(image));
        Assert.Contains("\tFileName panel_d.png\r\n", File.ReadAllText(Path.ChangeExtension(image, ".otx")));
        Assert.Throws<IOException>(() => MaxPayneWtdOpenFormats.Export(descriptor, valid));
        Assert.Equal(new byte[] { 17 }, File.ReadAllBytes(image));
    }

    [Fact]
    public void ReadsNativeDdsPropertiesFromTheImageAndTheTextureNameFromTheOtx()
    {
        string descriptor = Path.Combine(directory.FullName, "test.otd");
        byte[] wtd = MaxPayneDrawableTests.TextureFixture();
        MaxPayneWtdOpenFormats.Export(descriptor, wtd);
        string sidecars = Path.Combine(directory.FullName, "test");
        string otx = Path.Combine(sidecars, "panel_d.otx");
        string renamedImage = Path.Combine(sidecars, "source.dds");
        File.Move(Path.Combine(sidecars, "panel_d.dds"), renamedImage);
        string text = File.ReadAllText(otx).Replace("panel_d.dds", "source.dds", StringComparison.Ordinal)
            .Replace("PixelFormat A8R8G8B8", "PixelFormat DXT5", StringComparison.Ordinal)
            .Replace("Levels 2", "Levels 1", StringComparison.Ordinal);
        File.WriteAllText(otx, text);

        byte[] rebuilt = MaxPayneWtdOpenFormats.Import(descriptor);
        var texture = Assert.Single(MaxPayneDrawable.LoadTextures(rebuilt).Textures);
        var original = Assert.Single(MaxPayneDrawable.LoadTextures(wtd).Textures);
        Assert.Equal((original.Name, original.Format, original.Levels), (texture.Name, texture.Format, texture.Levels));
        Assert.Equal(original.Data, texture.Data);

        File.WriteAllText(otx, text.Replace("PixelFormat DXT5", "PixelFormat ATI2", StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => MaxPayneWtdOpenFormats.Import(descriptor));
    }

    [Fact]
    public void ReadsAlternateImagesUsingTheDeclaredFormatAndLevelsAndRejectsEscapingPaths()
    {
        string descriptor = Path.Combine(directory.FullName, "structure.otd");
        string otx = Path.Combine(directory.FullName, "test.otx");
        string image = Path.Combine(directory.FullName, "source.png");
        File.WriteAllText(descriptor, "Version 11 20\r\n{\r\n\ttest.otx\r\n}\r\n");
        const string text = "Version 11 20\r\n{\r\n\tFileName source.png\r\n\tType Regular\r\n\tPixelFormat DXT1\r\n\tLevels 2\r\n}\r\n";
        File.WriteAllText(otx, text);
        File.WriteAllBytes(image, [17]);

        byte[] rebuilt = MaxPayneWtdOpenFormats.Import(descriptor, (content, format) =>
        {
            Assert.Equal(TextureImageFormat.Png, format);
            Assert.Equal(17, content.ReadByte());
            return new TexturePixels(8, 8, Enumerable.Repeat((byte)255, 8 * 8 * 4).ToArray());
        });
        var texture = Assert.Single(MaxPayneDrawable.LoadTextures(rebuilt).Textures);
        Assert.Equal(("test", TextureFormat.DXT1, 2), (texture.Name, texture.Format, texture.Levels));
        Assert.Equal(40, texture.Data.Length);

        File.WriteAllText(otx, text.Replace("PixelFormat DXT1", "PixelFormat A8R8G8B8", StringComparison.Ordinal)
            .Replace("Levels 2", "Levels 0", StringComparison.Ordinal));
        rebuilt = MaxPayneWtdOpenFormats.Import(descriptor, (_, _) => new TexturePixels(4, 4, new byte[64]));
        texture = Assert.Single(MaxPayneDrawable.LoadTextures(rebuilt).Textures);
        Assert.Equal((TextureFormat.A8R8G8B8, 3), (texture.Format, texture.Levels));

        File.WriteAllText(otx, text.Replace("source.png", "..\\source.png", StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => MaxPayneWtdOpenFormats.Import(descriptor));
    }

    public void Dispose() => directory.Delete(recursive: true);
}
