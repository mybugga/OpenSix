using System.Numerics;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Tests;

public class GtaIvCollisionTests
{
    [Theory]
    [InlineData(LegacyArchiveFormat.Rpf2, "rpf")]
    [InlineData(LegacyArchiveFormat.Img3, "img")]
    public void OpensStaticAndDictionaryBoundsFromLegacyGameArchives(LegacyArchiveFormat format, string extension)
    {
        var temp = Directory.CreateTempSubdirectory("opensix-iv-collision-");
        try
        {
            string path = Path.Combine(temp.FullName, "collision." + extension);
            LegacyArchiveEditPath.Create(path, format);
            LegacyArchiveEditPath.Update(path, null, null, edit =>
            {
                edit.AddFile("map.wbn", GtaIvCollisionTestFixture.Create());
                return edit.AddFile("map.wbd", GtaIvCollisionTestFixture.Create(dictionary: true));
            });
            using var archive = LegacyArchive.Open(path);
            var st = archive.Entries.Single(entry => entry.Path == "map.wbn");
            var dict = archive.Entries.Single(entry => entry.Path == "map.wbd");
            Assert.True(st.IsResource);
            Assert.True(dict.IsResource);

            var bounds = CollisionBound.LoadGtaIv(archive.Extract(st));
            Assert.Equal(CollisionBoundType.Composite, bounds.Type);
            Assert.Equal(new[] { 0, 2, 3, 4 }, bounds.Children.Select(child => child.SourceIndex));
            var mesh = bounds.Children[0];
            Assert.Equal(CollisionBoundType.Geometry, mesh.Bound.Type);
            Assert.Equal(new Vector3(5, 6, 7), mesh.Transform.Translation);
            Assert.Equal(new Vector3(-15, 15, 38), Vector3.Transform(mesh.Bound.Vertices[0], mesh.Transform));
            Assert.Equal(new Vector3(9, 20, 31), mesh.Bound.Vertices[0]);
            Assert.Equal(new Vector3(9, 22, 31), mesh.Bound.Vertices[3]);
            Assert.Collection(mesh.Bound.Polygons,
                triangle => Assert.Equal(new CollisionPolygon(CollisionPolygonType.Triangle, 0, 1, 2, -1, 0, 57), triangle),
                triangle => Assert.Equal(new CollisionPolygon(CollisionPolygonType.Triangle, 2, 3, 0, -1, 0, 57), triangle),
                triangle => Assert.Null(triangle.MaterialId));

            var sphere = bounds.Children[1].Bound;
            Assert.Equal(CollisionBoundType.Sphere, sphere.Type);
            Assert.Equal(13, sphere.MaterialId);
            Assert.Equal(2, sphere.SphereRadius);
            var capsule = bounds.Children[2].Bound;
            Assert.Equal(CollisionBoundType.Capsule, capsule.Type);
            Assert.Equal(new Vector3(0, -2, 0), capsule.Vertices[0]);
            Assert.Equal(new Vector3(0, 2, 0), capsule.Vertices[1]);
            Assert.Equal(new CollisionPolygon(CollisionPolygonType.Capsule, 0, 1, -1, -1, 0.5f, 7), Assert.Single(capsule.Polygons));
            var box = bounds.Children[3].Bound;
            Assert.Equal(new Vector3(-1, -2, -3), box.BoundsMin);
            Assert.Equal(new Vector3(1, 2, 3), box.BoundsMax);
            Assert.Equal(9, box.MaterialId);

            var members = CollisionBound.LoadGtaIvDictionary(archive.Extract(dict));
            Assert.Equal(new uint[] { 0x01234567, 0x456789AB, 0x6789ABCD }, members.Select(entry => entry.Hash));
            Assert.Same(members[0].Bound.Children[0].Bound, members[1].Bound);
            Assert.Equal(CollisionBoundType.Bvh, members[2].Bound.Type);
            Assert.Equal(mesh.Bound.Polygons, members[2].Bound.Polygons);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public void RetainsTheQuantizedBoxFacesAndBoxMaterial()
    {
        var root = CollisionBound.LoadGtaIv(GtaIvCollisionTestFixture.Create(boxMesh: true));
        var box = root.Children[3].Bound;
        Assert.Equal(CollisionBoundType.Box, box.Type);
        Assert.Equal(8, box.Vertices.Count);
        Assert.True(Vector3.Distance(new Vector3(1, 2, 3), box.Vertices[0]) < 0.00001f);
        Assert.Equal(12, box.Polygons.Count);
        Assert.All(box.Polygons, face => Assert.Equal((byte)9, face.MaterialId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadsStoredGridChildBoundsAndNamesExtentOnlyTypes(bool dictionary)
    {
        var resource = GtaIvCollisionTestFixture.CreateGrid(dictionary);
        var grid = dictionary ? CollisionBound.LoadGtaIvDictionary(resource)[0].Bound : CollisionBound.LoadGtaIv(resource);
        Assert.Equal(CollisionBoundType.Grid, grid.Type);
        Assert.Equal(new Vector3(32, 40, 35), grid.BoundsMax);
        Assert.Equal(new[] { CollisionBoundType.Geometry, CollisionBoundType.Sphere, CollisionBoundType.Ribbon, CollisionBoundType.Surface },
            grid.Children.Select(child => child.Bound.Type));
        Assert.All(grid.Children, child => Assert.Equal(Matrix4x4.Identity, child.Transform));
        var mesh = grid.Children[0].Bound;
        Assert.Equal(new Vector3(9, 20, 31), mesh.Vertices[0]);
        Assert.Equal(3, mesh.Polygons.Count);
        Assert.Equal((byte?)57, mesh.Polygons[0].MaterialId);
        Assert.Equal(13, grid.Children[1].Bound.MaterialId);
    }

    [Fact]
    public void RejectsCyclicGridPointersAndInconsistentCollectionCounts()
    {
        Assert.Contains("cycle", Assert.Throws<InvalidDataException>(() => CollisionBound.LoadGtaIv(
            GtaIvCollisionTestFixture.CreateGrid(dictionary: false, cycle: true))).Message);
        Assert.Contains("capacity", Assert.Throws<InvalidDataException>(() => CollisionBound.LoadGtaIv(
            GtaIvCollisionTestFixture.CreateGrid(dictionary: false, invalidCapacity: true))).Message);
    }

    [Fact]
    public void RejectsInvalidPointersRecursiveBoundsAndPaletteIndexes()
    {
        Assert.Contains("cycle", Assert.Throws<InvalidDataException>(() => CollisionBound.LoadGtaIv(
            GtaIvCollisionTestFixture.Create(cycle: true))).Message);
        Assert.Contains("index", Assert.Throws<InvalidDataException>(() => CollisionBound.LoadGtaIv(
            GtaIvCollisionTestFixture.Create(badMaterial: true))).Message);
        Assert.Contains("resource segment", Assert.Throws<InvalidDataException>(() => CollisionBound.LoadGtaIv(
            GtaIvCollisionTestFixture.Create(badVertexPointer: true))).Message);
        Assert.Contains("counts", Assert.Throws<InvalidDataException>(() => CollisionBound.LoadGtaIvDictionary(
            GtaIvCollisionTestFixture.Create(dictionary: true, invalidDictionaryCapacity: true))).Message);
    }
}
