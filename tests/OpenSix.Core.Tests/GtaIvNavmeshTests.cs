using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Tests;

public class GtaIvNavmeshTests
{
    [Theory]
    [InlineData(LegacyArchiveFormat.Rpf2, "common.rpf")]
    [InlineData(LegacyArchiveFormat.Img3, "navmeshes.img")]
    public void ReadsWnvSurfacesAndBoundsFromPcArchives(LegacyArchiveFormat format, string archiveName)
    {
        var temp = Directory.CreateTempSubdirectory("opensix-iv-wnv-");
        string path = Path.Combine(temp.FullName, archiveName);
        try
        {
            LegacyArchiveEditPath.Create(path, format);
            LegacyArchiveEditPath.Update(path, null, null, edit => edit.AddFile("test.wnv", Fixture()));
            using var archive = LegacyArchive.Open(path);
            var entry = Assert.Single(archive.Entries);
            Assert.True(entry.IsResource);
            Assert.Equal(1u, entry.ResourceVersion);
            var mesh = Navmesh.LoadGtaIv(archive.Extract(entry));
            Assert.Equal(93u, mesh.SectorId);
            Assert.Equal(0x42u, mesh.Flags);
            Assert.Equal(2u, mesh.PortalCount);
            Assert.Equal(new Vector3(-800, 240, 3.5f), mesh.Origin);
            Assert.Equal(new Vector3(64, 32, 16), mesh.Size);
            Assert.Equal(new Vector3(32, 16, 2), mesh.Vertices[2]);
            Assert.Equal(new ushort[] { 0, 1, 2, 3, 0, 2, 3 }, mesh.Indices);
            Assert.Equal(new[] { new NavmeshPolygon(0, 4), new NavmeshPolygon(4, 3) }, mesh.Polygons);
            Assert.Equal(new NavmeshBoundSphere(new Vector3(16, 4, 4), 0.0625f), Assert.Single(mesh.Bounds));
            Assert.Equal(new[]
            {
                new NavmeshPortal(new Vector3(8, 2, 1), new Vector3(24, 8, 3)),
                new NavmeshPortal(new Vector3(16, 4, 1), new Vector3(32, 12, 1)),
            }, mesh.Portals);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
            temp.Delete();
        }
    }

    [Fact]
    public void RejectsARepeatedSectorAndAnInvalidVertexIndex()
    {
        var repeated = Assert.Throws<InvalidDataException>(() => Navmesh.LoadGtaIv(Fixture(repeatedSector: true)));
        Assert.Contains("repeats a node", repeated.Message);
        var vertex = Assert.Throws<InvalidDataException>(() => Navmesh.LoadGtaIv(Fixture(badIndex: true)));
        Assert.Contains("past the vertex table", vertex.Message);
    }

    [Fact]
    public void ChecksTheResourceVersion()
    {
        var bytes = Fixture();
        Put32(bytes, 4, 2);
        Assert.Contains("version 2", Assert.Throws<InvalidDataException>(() => Navmesh.LoadGtaIv(bytes)).Message);
    }

    [Fact]
    public void RejectsAPortalTableBeyondTheResource()
    {
        var error = Assert.Throws<InvalidDataException>(() => Navmesh.LoadGtaIv(Fixture(truncatedPortals: true)));
        Assert.Contains("0x500002E8", error.Message);
    }

    internal static byte[] Fixture(bool repeatedSector = false, bool badIndex = false, bool truncatedPortals = false)
    {
        var data = new byte[0x300];
        PutVector(data, 0x40, new Vector3(64, 32, 16));
        Put32(data, 0x50, 0x42);
        Put32(data, 0x58, Pointer(0xA0));
        Put32(data, 0x60, Pointer(0xC0));
        Put32(data, 0x64, Pointer(0x100));
        Put32(data, 0x68, 7);
        Put32(data, 0x6C, Pointer(0x150));
        Put32(data, 0x70, Pointer(0x200));
        Put32(data, 0x74, Pointer(truncatedPortals ? 0x2E8 : 0x1B0));
        Put32(data, 0x78, 4);
        Put32(data, 0x7C, 2);
        Put32(data, 0x80, 93);
        Put32(data, 0x88, 1);
        Put32(data, 0x8C, 2);

        Put16(data, 0xA6, 32768);
        Put16(data, 0xAC, 32768);
        Put16(data, 0xAE, 32768);
        Put16(data, 0xB0, 8192);
        Put16(data, 0xB4, 32768);
        Put16(data, 0xB6, 8192);
        ushort[] indices = [0, 1, 2, 3, 0, 2, 3];
        for (int i = 0; i < indices.Length; i++)
            Put16(data, 0xC0 + i * 2, indices[i]);
        if (badIndex)
            Put16(data, 0xC0, 4);
        Put32(data, 0x100, 93u | 10u << 12 | 1u << 16);
        Put32(data, 0x104, 0x1FFFFFFF);
        Put32(data, 0x150, 4u << 21 | 0xA79u);
        Put32(data, 0x154, 3u << 29);
        Put16(data, 0x16C, 0x1234);
        Put32(data, 0x178, 3u << 21);
        Put16(data, 0x17C, 4);

        Put16(data, 0x1B0, 8192);
        Put16(data, 0x1B2, 4096);
        Put16(data, 0x1B4, 4096);
        Put16(data, 0x1B6, 3000);
        Put16(data, 0x1B8, 4000);
        Put16(data, 0x1BA, 24576);
        Put16(data, 0x1BC, 16384);
        Put16(data, 0x1BE, 12288);
        Put16(data, 0x1C6, 16384);
        Put16(data, 0x1C8, 8192);
        Put16(data, 0x1CA, 4096);
        Put16(data, 0x1D0, 32768);
        Put16(data, 0x1D2, 24576);
        Put16(data, 0x1D4, 4096);

        PutVector(data, 0x200, new Vector3(-800, 240, 3.5f));
        PutVector(data, 0x210, new Vector3(-736, 272, 19.5f));
        Put32(data, 0x230, Pointer(repeatedSector ? 0x200 : 0x240));
        PutVector(data, 0x240, new Vector3(-800, 240, 3.5f));
        PutVector(data, 0x250, new Vector3(-768, 256, 5.5f));
        Put32(data, 0x26C, Pointer(0x280));
        Put32(data, 0x284, Pointer(0x2A0));
        Put32(data, 0x288, Pointer(0x294));
        Put16(data, 0x28C, 2);
        Put16(data, 0x28E, 1);
        Put16(data, 0x294, 16384);
        Put16(data, 0x296, 8192);
        Put16(data, 0x298, 16384);
        Put16(data, 0x29A, 4096);
        Put16(data, 0x2A2, 1);

        using var output = new MemoryStream();
        output.Write("RSC\x05"u8);
        var header = new byte[8];
        Put32(header, 0, 1);
        Put32(header, 4, 0xC0000003);
        output.Write(header);
        using (var compressed = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
            compressed.Write(data);
        return output.ToArray();
    }

    static uint Pointer(int offset) => 0x50000000u + (uint)offset;
    static void Put32(byte[] data, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);
    static void Put16(byte[] data, int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), value);

    static void PutVector(byte[] data, int offset, Vector3 value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(offset), value.X);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(offset + 4), value.Y);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(offset + 8), value.Z);
    }
}
