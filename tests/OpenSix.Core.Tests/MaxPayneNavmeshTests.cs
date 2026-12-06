using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public sealed class MaxPayneNavmeshTests
{
    [Fact]
    public void ReadsThePhysics4VertexScaleMaskedStartsAndPortals()
    {
        var mesh = Navmesh.LoadMaxPayne(Fixture());
        Assert.Equal(822u, mesh.SectorId);
        Assert.Equal(0x10u, mesh.Flags);
        Assert.Equal(new Vector3(-120, 40, 5), mesh.Origin);
        Assert.Equal(new Vector3(16, 32, 4), mesh.Size);
        Assert.Equal([new(0, 0, 0), new(4, 0, 0), new(4, 8, 0), new(0, 8, 0), new(8, 0, 2)], mesh.Vertices);
        Assert.Equal([(ushort)0, 1, 2, 3, 1, 4, 2], mesh.Indices);
        Assert.Equal([new(0, 4), new(4, 3)], mesh.Polygons);
        Assert.Equal(new NavmeshPortal(new Vector3(4, 0, 0), new Vector3(4, 8, 0)), Assert.Single(mesh.Portals));
    }

    [Fact]
    public void RejectsMalformedStartsAndKeepsTheTwoWnvTypesSeparate()
    {
        Assert.Throws<InvalidDataException>(() => Navmesh.LoadMaxPayne(Fixture(invalidStart: true)));
        Assert.Throws<InvalidDataException>(() => Navmesh.LoadGtaIv(Fixture()));
        byte[] gtaIvHeader = Fixture();
        BinaryPrimitives.WriteUInt32LittleEndian(gtaIvHeader.AsSpan(4), Navmesh.GtaIvResourceVersion);
        Assert.Throws<InvalidDataException>(() => Navmesh.LoadMaxPayne(gtaIvHeader));
    }

    [Fact]
    public void ReadsSectorTreeBoundsAndLeafReferencesInStoredChildOrder()
    {
        var mesh = Navmesh.LoadMaxPayne(Fixture());
        Assert.Null(mesh.SectorIssue);
        Assert.Equal(["Root", "Root/0", "Root/2"], mesh.Sectors.Select(sector => sector.Path));
        var root = mesh.Sectors[0];
        Assert.Equal(2, root.ChildCount);
        Assert.Equal(new Vector3(-120, 40, 5), root.BoundsMin);
        Assert.Equal(new Vector3(-104, 72, 9), root.BoundsMax);
        var branch = mesh.Sectors[2];
        Assert.Equal(new Vector3(-116, 40, 5), branch.BoundsMin);
        Assert.Equal(new Vector3(-112, 48, 7), branch.BoundsMax);
        Assert.Equal([(ushort)1], branch.PolygonIndices);
        Assert.Equal(2, branch.FirstQuantizedBound);
        Assert.Equal(1, branch.QuantizedBoundCount);
    }

    [Theory]
    [InlineData(true, false, "cyclic")]
    [InlineData(false, true, "missing polygon")]
    public void KeepsTheSurfaceWhenTheOptionalSectorTreeIsMalformed(bool cyclicTree, bool invalidPolygon, string warning)
    {
        var mesh = Navmesh.LoadMaxPayne(Fixture(cyclicTree: cyclicTree, invalidSectorPolygon: invalidPolygon));
        Assert.Empty(mesh.Sectors);
        Assert.Contains(warning, mesh.SectorIssue);
        Assert.Equal(2, mesh.Polygons.Count);
        Assert.Single(mesh.Portals);
    }

    internal static byte[] Fixture(bool invalidStart = false, bool cyclicTree = false, bool invalidSectorPolygon = false)
    {
        const int vertices = 0x100, indices = 0x120, polygons = 0x140, sector = 0x1A0, portal = 0x1E0;
        const int left = 0x200, right = 0x240, leftLeaf = 0x280, rightLeaf = 0x290;
        var system = new byte[0x300];
        Put32(0x08, 0x10);
        Put32(0x0C, 65541);
        PutVector(0x50, new Vector3(16, 32, 4));
        Put32(0x60, Pointer(vertices));
        Put32(0x68, Pointer(indices));
        Put32(0x70, 7);
        Put32(0x74, Pointer(polygons));
        Put32(0x78, Pointer(sector));
        Put32(0x7C, Pointer(portal));
        Put32(0x84, 5);
        Put32(0x88, 2);
        Put32(0x8C, 822);
        Put32(0x94, 3);
        Put32(0x98, 1);

        PutPoint(vertices + 6, 0x4000, 0, 0);
        PutPoint(vertices + 12, 0x4000, 0x4000, 0);
        PutPoint(vertices + 18, 0, 0x4000, 0);
        PutPoint(vertices + 24, 0x8000, 0, 0x8000);
        ushort[] values = [0, 1, 2, 3, 1, 4, 2];
        for (int i = 0; i < values.Length; i++)
            Put16(indices + 2 * i, values[i]);
        Put32(polygons, 3u << 21);
        Put16(polygons + 4, 0x8000);
        Put32(polygons + 0x28, 3u << 21);
        Put16(polygons + 0x2C, invalidStart ? (ushort)0x8006 : (ushort)0x8004);
        PutVector(sector, new Vector3(-120, 40, 5));
        PutVector(sector + 0x10, new Vector3(-104, 72, 9));
        Put32(sector + 0x30, Pointer(left));
        Put32(sector + 0x38, Pointer(right));
        PutPoint(portal, 0x4000, 0, 0);
        PutPoint(portal + 0x0A, 0x4000, 0x4000, 0);

        PutVector(left, new Vector3(-120, 40, 5));
        PutVector(left + 0x10, new Vector3(-116, 48, 5));
        Put32(left + 0x2C, Pointer(leftLeaf));
        if (cyclicTree)
            Put32(left + 0x30, Pointer(sector));
        Put32(leftLeaf + 4, Pointer(0x2A0));
        Put32(leftLeaf + 8, Pointer(0x2B0));
        Put16(leftLeaf + 0x0C, 1);
        Put16(leftLeaf + 0x0E, 2);
        Put16(0x2A0, invalidSectorPolygon ? (ushort)2 : (ushort)0);

        PutVector(right, new Vector3(-116, 40, 5));
        PutVector(right + 0x10, new Vector3(-112, 48, 7));
        Put32(right + 0x2C, Pointer(rightLeaf));
        Put16(rightLeaf, 2);
        Put32(rightLeaf + 4, Pointer(0x2A4));
        Put32(rightLeaf + 8, Pointer(0x2C8));
        Put16(rightLeaf + 0x0C, 1);
        Put16(rightLeaf + 0x0E, 1);
        Put16(0x2A4, 1);

        using var output = new MemoryStream();
        Span<byte> header = stackalloc byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(header, Rsc5Resource.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], 2);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..], 0xC0000000u | (uint)system.Length / 256);
        output.Write(header);
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(system);
        return output.ToArray();

        static uint Pointer(int address) => 0x50000000u + (uint)address;
        void Put16(int address, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(system.AsSpan(address), value);
        void Put32(int address, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(system.AsSpan(address), value);
        void PutPoint(int address, ushort x, ushort y, ushort z)
        {
            Put16(address, x);
            Put16(address + 2, y);
            Put16(address + 4, z);
        }
        void PutVector(int address, Vector3 value)
        {
            BinaryPrimitives.WriteSingleLittleEndian(system.AsSpan(address), value.X);
            BinaryPrimitives.WriteSingleLittleEndian(system.AsSpan(address + 4), value.Y);
            BinaryPrimitives.WriteSingleLittleEndian(system.AsSpan(address + 8), value.Z);
        }
    }
}
