using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public class NavmeshOpenFormatsTests
{
    [Fact]
    public void ExportsTheNativeRowsAndRecursiveSectorTree()
    {
        string text = NavmeshOpenFormats.ToText(GtaIvNavmeshTests.Fixture());
        Assert.StartsWith("Version 1 1\r\n{\r\n", text);
        Assert.Contains("\tSizes 64 32 16 0\r\n", text);
        Assert.Contains("\tFlags 66\r\n", text);
        Assert.Contains("\t\t93 10 1 -1 -1 1\r\n", text);
        Assert.Contains("\t\t0 4 2681 3 4660\r\n", text);
        Assert.Contains("\t\t8192 4096 4096 3000 4000 24576 16384 12288 0 0 0 0\r\n", text);
        Assert.Contains("\t\tSectorData null\r\n\t\tSubTree0\r\n", text);
        Assert.Contains("\t\t\t\tPolyIndices 2\r\n\t\t\t\t{\r\n\t\t\t\t\t0 1\r\n", text);
        Assert.Contains("\t\t\t\t\t16384 8192 16384 4096\r\n", text);
    }

    [Fact]
    public void RebuildsTheWnvAndNativePolygonBoundsFromOnv()
    {
        string descriptor = NavmeshOpenFormats.ToText(GtaIvNavmeshTests.Fixture());
        byte[] rebuilt = NavmeshOpenFormats.FromText(descriptor);
        Assert.Equal(descriptor, NavmeshOpenFormats.ToText(rebuilt));
        var mesh = Navmesh.LoadGtaIv(rebuilt);
        Assert.Equal(2, mesh.Polygons.Count);
        Assert.Equal(2, mesh.Portals.Count);
        Assert.Single(mesh.Bounds);
        Assert.Equal(new Vector3(-800, 240, 3.5f), mesh.Origin);

        var (system, graphics) = Rsc5Resource.ReadSegments(rebuilt);
        Assert.True(graphics.IsEmpty);
        var header = system.Span;
        Assert.Equal(494u, BinaryPrimitives.ReadUInt32LittleEndian(header[0x84..]));
        Assert.Equal(0xCDu, (uint)header[0x94]);
        int polygonAddress = (int)(BinaryPrimitives.ReadUInt32LittleEndian(header[0x6C..]) & 0x0FFFFFFF);
        var polygon = header[polygonAddress..];
        Assert.Equal(0x66u, BinaryPrimitives.ReadUInt32LittleEndian(polygon) >> 25);
        Assert.Equal((3u << 29) | (93u << 17), BinaryPrimitives.ReadUInt32LittleEndian(polygon[4..]));
        Assert.Equal(-6400, BinaryPrimitives.ReadInt16LittleEndian(polygon[0x10..]));
        Assert.Equal(-6144, BinaryPrimitives.ReadInt16LittleEndian(polygon[0x12..]));
        Assert.Equal(16384, BinaryPrimitives.ReadUInt16LittleEndian(polygon[0x1E..]));
        Assert.Equal(16384, BinaryPrimitives.ReadUInt16LittleEndian(polygon[0x20..]));
        int edgeAddress = (int)(BinaryPrimitives.ReadUInt32LittleEndian(header[0x64..]) & 0x0FFFFFFF);
        Assert.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(header[(edgeAddress + 4)..]) >> 29);
    }

    [Fact]
    public void AcceptsNativeThreeComponentVectors()
    {
        string text = NavmeshOpenFormats.ToText(GtaIvNavmeshTests.Fixture())
            .Replace("Sizes 64 32 16 0", "Sizes 64 32 16", StringComparison.Ordinal)
            .Replace("AABBMin -800 240 3.5 0", "AABBMin -800 240 3.5", StringComparison.Ordinal);
        var rebuilt = NavmeshOpenFormats.FromText(text);
        Assert.Equal(text, NavmeshOpenFormats.ToText(rebuilt));
    }

    [Theory]
    [InlineData("Vertices 4", "Vertices 3")]
    [InlineData("0 1 2 3 0 2 3", "0 1 2 4 0 2 3")]
    [InlineData("0 4 2681 3 4660", "6 4 2681 3 4660")]
    [InlineData("Portals 2", "Portals 3")]
    public void RejectsInconsistentTablesAndReferences(string original, string invalid)
    {
        string text = NavmeshOpenFormats.ToText(GtaIvNavmeshTests.Fixture()).Replace(original, invalid, StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => NavmeshOpenFormats.FromText(text));
    }

    [Fact]
    public void ImportsOnvAsAResourceInAnEditableIvArchive()
    {
        var folder = Directory.CreateTempSubdirectory("opensix-onv-");
        string path = Path.Combine(folder.FullName, "sector.rpf");
        try
        {
            LegacyArchiveEditPath.Create(path, LegacyArchiveFormat.Rpf2);
            string text = NavmeshOpenFormats.ToText(GtaIvNavmeshTests.Fixture());
            LegacyArchiveEditPath.Update(path, null, null,
                edit => edit.AddFile("sector.wnv", NavmeshOpenFormats.FromText(text)));
            using var archive = LegacyArchive.Open(path);
            var entry = Assert.Single(archive.Entries);
            Assert.True(entry.IsResource);
            Assert.Equal(1u, entry.ResourceVersion);
            Assert.Equal(text, NavmeshOpenFormats.ToText(archive.Extract(entry)));
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
            folder.Delete();
        }
    }
}
