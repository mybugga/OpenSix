using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public class GtaIvCollisionOpenFormatsTests
{
    [Theory]
    [InlineData(false, ".obn")]
    [InlineData(true, ".obd")]
    public void RoundTripsCurvedGeometryRecordsAndNativeBoxInertia(bool dictionary, string extension)
    {
        var directory = Directory.CreateTempSubdirectory("opensix-iv-curved-");
        try
        {
            var source = GtaIvCollisionTestFixture.CreateCurved(dictionary);
            var descriptor = Path.Combine(directory.FullName, "curved" + extension);
            GtaIvCollisionOpenFormats.Export(descriptor, source);
            string text = File.ReadAllText(descriptor);
            Assert.Contains("Type BoundCurvedGeometry", text);
            Assert.Contains("CurvedEdges 2", text);
            Assert.Contains("unk_V 1 2 3", text);
            Assert.Contains("unk_V2 -1 0.5 2", text);
            Assert.DoesNotContain("Shrunk", text);
            string edited = text.Replace("unk_F 0.75", "unk_F 0.625");
            Assert.NotEqual(text, edited);
            File.WriteAllText(descriptor, edited);

            byte[] output = GtaIvCollisionOpenFormats.Import(descriptor);
            var old = ReadCurved(source);
            var result = ReadCurved(output);
            Assert.Equal(CollisionBoundType.CurvedGeometry, result.Type);
            Assert.Equal(old.Vertices, result.Vertices);
            Assert.Equal(old.Polygons, result.Polygons);
            Assert.Equal(new Vector3(1, 2, 3), new Vector3(result.CurvedEdges[0].FirstVector.X, result.CurvedEdges[0].FirstVector.Y, result.CurvedEdges[0].FirstVector.Z));
            Assert.True(float.IsNaN(result.CurvedEdges[0].FirstVector.W));
            Assert.Equal(0.625f, result.CurvedEdges[0].Value);
            Assert.Equal(0, result.CurvedEdges[0].Vertex0);
            Assert.Equal(1, result.CurvedEdges[0].Vertex1);
            Assert.Equal(old.CurvedEdges[1], result.CurvedEdges[1]);

            var system = Rsc5Resource.ReadSegments(output).Virtual.Span;
            int bound = dictionary ? Offset(Pointer(system, Offset(Pointer(system, 0x18)))) : Offset(Pointer(system, 8));
            int edges = Offset(Pointer(system, bound + 0xE4));
            Assert.Equal(2u, Pointer(system, bound + 0xEC));
            Assert.Equal(0xCDCDCDCDu, Pointer(system, edges + 0x2C));
            Assert.Equal(8, BinaryPrimitives.ReadSingleLittleEndian(system[(bound + 0x6C)..]));
            Assert.Equal(2f / 3, BinaryPrimitives.ReadSingleLittleEndian(system[(bound + 0x60)..]), precision: 5);

            string exportedAgain = Path.Combine(directory.FullName, "roundtrip" + extension);
            GtaIvCollisionOpenFormats.Export(exportedAgain, output);
            Assert.Equal(edited, File.ReadAllText(exportedAgain));
            File.WriteAllText(descriptor, edited.Replace("Vertices 2 3\r\n", "Vertices 2 4\r\n"));
            Assert.Contains("missing vertex", Assert.Throws<InvalidDataException>(() => GtaIvCollisionOpenFormats.Import(descriptor)).Message);
            Assert.Throws<InvalidDataException>(() => ReadCurved(GtaIvCollisionTestFixture.CreateCurved(dictionary, invalidVertex: true)));
        }
        finally
        {
            directory.Delete(recursive: true);
        }

        CollisionBound ReadCurved(byte[] data) => dictionary
            ? Assert.Single(CollisionBound.LoadGtaIvDictionary(data)).Bound
            : CollisionBound.LoadGtaIv(data);
    }

    [Theory]
    [InlineData(LegacyArchiveFormat.Rpf2, "rpf")]
    [InlineData(LegacyArchiveFormat.Img3, "img")]
    public void RoundTripsNativeCollisionOpenFormatsThroughALegacyArchive(LegacyArchiveFormat format, string extension)
    {
        var directory = Directory.CreateTempSubdirectory("opensix-iv-open-collision-");
        try
        {
            string path = Path.Combine(directory.FullName, "map." + extension);
            byte[] wbn = GtaIvCollisionTestFixture.Create(boxMesh: true, shrunkGeometry: true);
            byte[] wbd = GtaIvCollisionTestFixture.Create(dictionary: true, boxMesh: true, includeBvh: false, shrunkGeometry: true);
            LegacyArchiveEditPath.Create(path, format);
            LegacyArchiveEditPath.Update(path, null, null, edit =>
            {
                edit.AddFile("map.wbn", wbn);
                return edit.AddFile("objects.wbd", wbd);
            });

            string obn = Path.Combine(directory.FullName, "map.obn");
            string obd = Path.Combine(directory.FullName, "objects.obd");
            using (var archive = LegacyArchive.Open(path))
            {
                GtaIvCollisionOpenFormats.Export(obn, Read(archive, "map.wbn"));
                GtaIvCollisionOpenFormats.Export(obd, Read(archive, "objects.wbd"));
            }
            string staticText = File.ReadAllText(obn);
            Assert.StartsWith("Version 32 11\r\n{\r\n\tphBound\r\n", staticText);
            Assert.Contains("Children 5", staticText);
            Assert.Contains("phBound 2", staticText);
            Assert.DoesNotContain("phBound 1\r\n", staticText);
            Assert.Contains("ChildTransforms 5", staticText);
            Assert.Contains("Material 13 4 19", staticText);
            Assert.Contains("CapsuleHeight 4", staticText);
            Assert.Contains("Polygon 0", staticText);
            Assert.Contains("Vertices 0 1 2 3", staticText);
            Assert.Contains("-2 0 4", staticText);
            Assert.Contains("Shrunk 4", staticText);
            Assert.Contains("-1 1 4", staticText);

            const string objectName = "city_props";
            uint objectHash = GtaHash.Joaat(objectName);
            string dictionaryText = File.ReadAllText(obd).Replace("phBound 0x01234567", "phBound " + objectName);
            Assert.StartsWith("Version 32 11\r\n{\r\n\tphBound " + objectName, dictionaryText);
            Assert.Contains("phBound 0x456789AB", dictionaryText);
            File.WriteAllText(obd, dictionaryText);

            byte[] importedWbn = GtaIvCollisionOpenFormats.Import(obn);
            byte[] importedWbd = GtaIvCollisionOpenFormats.Import(obd);
            LegacyArchiveEditPath.Update(path, null, null, edit =>
            {
                edit.Replace("map.wbn", importedWbn);
                return edit.Replace("objects.wbd", importedWbd);
            });

            using var updated = LegacyArchive.Open(path);
            var staticResource = Read(updated, "map.wbn");
            Compare(CollisionBound.LoadGtaIv(wbn), CollisionBound.LoadGtaIv(staticResource));
            var (segment, _) = Rsc5Resource.ReadSegments(staticResource);
            var system = segment.Span;
            int composite = Offset(Pointer(system, 8));
            int children = Offset(Pointer(system, composite + 0x80));
            int box = Offset(Pointer(system, children + 16));
            Assert.Equal(48, BinaryPrimitives.ReadSingleLittleEndian(system[(box + 0x6C)..]), precision: 3);
            float spatialInertia = BinaryPrimitives.ReadSingleLittleEndian(system[(box + 0x60)..]);
            Assert.Equal(52f / 12, spatialInertia, precision: 4);

            byte[] dictionaryResource = Read(updated, "objects.wbd");
            var members = CollisionBound.LoadGtaIvDictionary(dictionaryResource);
            Assert.Equal(new[] { objectHash, 0x456789ABu }.Order(), members.Select(member => member.Hash));
            Compare(CollisionBound.LoadGtaIvDictionary(wbd)[0].Bound, members.Single(member => member.Hash == objectHash).Bound);
            string roundTrip = Path.Combine(directory.FullName, "roundtrip.obn");
            GtaIvCollisionOpenFormats.Export(roundTrip, staticResource);
            Assert.Equal(staticText, File.ReadAllText(roundTrip));
            string roundTripDictionary = Path.Combine(directory.FullName, "roundtrip.obd");
            GtaIvCollisionOpenFormats.Export(roundTripDictionary, dictionaryResource, hash => hash == objectHash ? objectName : "wrong_alias");
            string roundTripText = File.ReadAllText(roundTripDictionary);
            Assert.Contains("phBound " + objectName, roundTripText);
            Assert.Contains("phBound 0x456789AB", roundTripText);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void RebuildsTheAccelerationTreeForAnExportedBvh()
    {
        var directory = Directory.CreateTempSubdirectory("opensix-iv-open-collision-bvh-");
        try
        {
            string path = Path.Combine(directory.FullName, "store.obd");
            GtaIvCollisionOpenFormats.Export(path, GtaIvCollisionTestFixture.Create(dictionary: true));
            Assert.Contains("Type BoundBVH", File.ReadAllText(path));
            var members = CollisionBound.LoadGtaIvDictionary(GtaIvCollisionOpenFormats.Import(path));
            var bvh = members.Single(member => member.Hash == 0x6789ABCD).Bound;
            Assert.Equal(CollisionBoundType.Bvh, bvh.Type);
            Assert.Equal(3, bvh.Polygons.Count);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    static void Compare(CollisionBound expected, CollisionBound actual)
    {
        Assert.Equal(expected.Type, actual.Type);
        Assert.Equal(expected.BoundsMin, actual.BoundsMin);
        Assert.Equal(expected.BoundsMax, actual.BoundsMax);
        Assert.Equal(expected.MaterialId, actual.MaterialId);
        Assert.Equal(expected.Vertices, actual.Vertices);
        Assert.Equal(expected.Polygons, actual.Polygons);
        Assert.Equal(expected.Children.Select(child => child.SourceIndex), actual.Children.Select(child => child.SourceIndex));
        for (int i = 0; i < expected.Children.Count; i++)
        {
            Assert.Equal(expected.Children[i].Transform, actual.Children[i].Transform);
            Compare(expected.Children[i].Bound, actual.Children[i].Bound);
        }
    }

    static byte[] Read(LegacyArchive archive, string name) => archive.Extract(archive.Entries.Single(entry => entry.Path == name));
    static uint Pointer(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    static int Offset(uint pointer) => (int)(pointer & 0x0FFFFFFF);
}
