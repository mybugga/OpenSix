using System.Buffers.Binary;
using System.IO.Compression;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Hashing;
using OpenSix.Core.Imaging;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public sealed class GtaIvDrawableOpenFormatsTests : IDisposable
{
    readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("opensix-iv-drawable-");
    static readonly uint KnownHash = GtaHash.JoaatUtf16("known_mesh");
    const uint UnknownHash = 0x01230456;

    [Theory]
    [InlineData(false, LegacyArchiveFormat.Img3, "img")]
    [InlineData(true, LegacyArchiveFormat.Rpf2, "rpf")]
    public void ExportsNativeOdrAndInlineOddRecordsFromAnArchive(bool dictionary, LegacyArchiveFormat format, string extension)
    {
        string sourceName = dictionary ? "fixture.wdd" : "fixture.wdr";
        string archivePath = Path.Combine(directory.FullName, "models." + extension);
        LegacyArchiveEditPath.Create(archivePath, format);
        LegacyArchiveEditPath.Update(archivePath, null, null, edit => edit.AddFile(sourceName, CreateDrawable(dictionary)));
        using var archive = LegacyArchive.Open(archivePath);
        byte[] source = archive.Extract(Assert.Single(archive.Entries, entry => !entry.IsDirectory));
        string descriptor = Path.Combine(directory.FullName, dictionary ? "export.odd" : "export.odr");

        GtaIvDrawableOpenFormats.Export(descriptor, source,
            resolveName: hash => hash == KnownHash ? "known_mesh.wdr" : "mismatched_name");

        string text = File.ReadAllText(descriptor);
        Assert.StartsWith("Version 110 12\r\n{\r\n", text);
        Assert.Contains("gta_default.sps export\\tiles.dds", text);
        Assert.Contains("skel export\\export.skel", text);
        if (dictionary)
        {
            Assert.Contains("\tgtaDrawable known_mesh\r\n\t{", text);
            Assert.Contains("\tgtaDrawable 0x01230456\r\n\t{", text);
            Assert.Contains("high 1 export\\known_mesh_high.mesh 0 50", text);
            Assert.Contains("low 1 export\\0x01230456_low.mesh 0 100", text);
            Assert.Empty(directory.EnumerateFiles("*.odr", SearchOption.AllDirectories));
        }
        else
        {
            Assert.Contains("\tshadinggroup\r\n\t{", text);
            Assert.Contains("\tlodgroup\r\n\t{", text);
            Assert.Contains("high 1 export\\export_high.mesh 0 50", text);
        }

        string sidecars = Path.Combine(directory.FullName, "export");
        string mesh = File.ReadAllText(Path.Combine(sidecars, dictionary ? "known_mesh_high.mesh" : "export_high.mesh"));
        Assert.StartsWith("Version 11 13\r\n", mesh);
        Assert.Contains("Idx 3\r\n\t\t\t{\r\n\t\t\t\t0 1 2", mesh);
        Assert.Contains("Verts 3", mesh);
        Assert.Single(Directory.EnumerateFiles(sidecars, "*.skel"));
        Assert.StartsWith("Version 107 11\r\n", File.ReadAllText(Path.Combine(sidecars, "export.skel")));
        var expected = Assert.Single(WftFragment.LoadDrawables(source, sourceName)[0].EmbeddedTextures!.Textures);
        Assert.Equal(expected.Data, DdsReader.Read(File.ReadAllBytes(Path.Combine(sidecars, "tiles.dds")), "tiles").Data);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectsUnsupportedDataBeforeWritingAnyFiles(bool lights)
    {
        string descriptor = Path.Combine(directory.FullName, "unsupported.odr");
        byte[] source = CreateDrawable(dictionary: false, protectedMesh: !lights, lights: lights);
        if (lights)
            Assert.Throws<NotSupportedException>(() => GtaIvDrawableOpenFormats.Export(descriptor, source));
        else
            Assert.Throws<InvalidDataException>(() => GtaIvDrawableOpenFormats.Export(descriptor, source));
        Assert.Empty(directory.EnumerateFileSystemInfos());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectsSkeletonFlagsThatHaveNoDescriptorRepresentation(bool boneFlag)
    {
        string descriptor = Path.Combine(directory.FullName, "unsupported.odr");
        byte[] source = CreateDrawable(dictionary: false, unknownFlagAt: boneFlag ? 0x640 + 4 : 0x600 + 0x1C);
        var error = Assert.Throws<NotSupportedException>(() => GtaIvDrawableOpenFormats.Export(descriptor, source));
        Assert.Contains(boneFlag ? "bone flags" : "skeleton flags", error.Message);
        Assert.Empty(directory.EnumerateFileSystemInfos());
    }

    static byte[] CreateDrawable(bool dictionary, bool protectedMesh = false, bool lights = false, int? unknownFlagAt = null)
    {
        byte[] fragment = WftTestFixture.Create(embeddedTexture: true, openFormatsData: true, protectedMesh: protectedMesh);
        var (system, graphics) = Rsc5Resource.ReadSegments(fragment);
        Span<byte> header = stackalloc byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(header, Rsc5Resource.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], 110);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..], 0xC0000000 | (uint)(graphics.Length / 256 << 15) | (uint)(system.Length / 256));
        Span<byte> data = system.ToArray();
        if (unknownFlagAt is int offset)
            BinaryPrimitives.WriteUInt32LittleEndian(data[offset..], 0x80000000);
        const int drawableOffset = 0x240;
        if (dictionary)
        {
            data[..0x50].Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(data[0x10..], 0x50000040);
            BinaryPrimitives.WriteUInt16LittleEndian(data[0x14..], 2);
            BinaryPrimitives.WriteUInt16LittleEndian(data[0x16..], 2);
            BinaryPrimitives.WriteUInt32LittleEndian(data[0x18..], 0x50000048);
            BinaryPrimitives.WriteUInt16LittleEndian(data[0x1C..], 2);
            BinaryPrimitives.WriteUInt16LittleEndian(data[0x1E..], 2);
            BinaryPrimitives.WriteUInt32LittleEndian(data[0x40..], KnownHash);
            BinaryPrimitives.WriteUInt32LittleEndian(data[0x44..], UnknownHash);
            BinaryPrimitives.WriteUInt32LittleEndian(data[0x48..], 0x50000000 + drawableOffset);
            BinaryPrimitives.WriteUInt32LittleEndian(data[0x4C..], 0x50000000 + drawableOffset);
        }
        else
        {
            data.Slice(drawableOffset, 0x90).CopyTo(data);
            if (lights)
            {
                byte[] records = WftLightOpenFormatsTests.ReadLights(WftLightOpenFormatsTests.CreateWithLights(firstFlags: 0x10));
                records.AsSpan(0, 0x6C).CopyTo(data[0x1300..]);
                BinaryPrimitives.WriteUInt32LittleEndian(data[0x80..], 0x50001300);
                BinaryPrimitives.WriteUInt16LittleEndian(data[0x84..], 1);
                BinaryPrimitives.WriteUInt16LittleEndian(data[0x86..], 1);
            }
        }

        using var output = new MemoryStream();
        output.Write(header);
        using (var payload = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            payload.Write(data);
            payload.Write(graphics.Span);
        }
        return output.ToArray();
    }

    public void Dispose() => directory.Delete(recursive: true);
}
