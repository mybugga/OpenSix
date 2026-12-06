using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Tests;

public class Gta6CollisionTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6DataFactAttribute : FactAttribute
    {
        public Gta6DataFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "levels.rpf")) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    static readonly Lazy<Rpf9Keys> Keys = new(() => Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!);

    static Rpf9Archive OpenLevels() => Rpf9Archive.Open(Path.Combine(Gta6Folder, "levels.rpf"), Keys.Value);

    // Entries are found by the hash of their path without its extension, so the tests don't need the user's name list.
    static Rpf9Entry Find(Rpf9Archive archive, string path) =>
        archive.Entries.Where(entry => entry.NameHash == Rpf9Names.Hash(path)).OrderByDescending(entry => entry.IsArchive || entry.IsResource).First();

    static CollisionBound Load(Rpf9Archive archive, Rpf9Entry entry)
    {
        Assert.True(entry.IsResource && entry.Flags == CollisionBound.Gta6ResourceKind, $"#{entry.Index} kind {entry.Flags}");
        return CollisionBound.LoadGta6(archive.Extract(entry), entry.ResourceFlags!.Value);
    }

    static CollisionBound OnlyChild(CollisionBound root)
    {
        Assert.Equal(CollisionBoundType.Composite, root.Type);
        var child = Assert.Single(root.Children);
        Assert.Equal(Matrix4x4.Identity, child.Transform);
        Assert.Equal(CollisionBoundType.Bvh, child.Bound.Type);
        return child.Bound;
    }

    [Gta6DataFact]
    public void ReadsTerrainAndMapCollisions()
    {
        using var levels = OpenLevels();

        // A terrain tile's bound: a composite holding one BVH, in world coordinates, here a single triangle.
        using (var tile = levels.OpenNested(Find(levels, "levels/americas/map/terrain/s05_w09_s08_w12/s07_w12")))
        {
            var bvh = OnlyChild(Load(tile, Find(tile, "hi@s07_w12_1")));
            Assert.Equal(3, bvh.Vertices.Count);
            var triangle = Assert.Single(bvh.Polygons);
            Assert.Equal(CollisionPolygonType.Triangle, triangle.Type);
            Assert.Equal(new[] { 0, 1, 2 }, new[] { triangle.Vertex0, triangle.Vertex1, triangle.Vertex2 }.Order());
            Assert.InRange(bvh.BoundsMin.X, -6103.4f, -6103.38f);
            Assert.InRange(bvh.BoundsMax.Z, -14.14f, -14.13f);
            foreach (var vertex in bvh.Vertices)
                Assert.True(Vector3.Clamp(vertex, bvh.BoundsMin - new Vector3(0.01f), bvh.BoundsMax + new Vector3(0.01f)) == vertex);
        }

        // A merged map block: thousands of quantised vertices and triangles, each polygon with one of its materials.
        using var fisher = levels.OpenNested(Find(levels, "levels/americas/map/environment/island_01/city/fisher_island/fi_merged"));
        var merged = OnlyChild(Load(fisher, Find(fisher, "fi_01_1")));
        Assert.Equal(10843, merged.Vertices.Count);
        Assert.Equal(19408, merged.Polygons.Count);
        Assert.All(merged.Polygons, polygon => Assert.NotNull(polygon.MaterialId));
        Assert.Contains(merged.Polygons, polygon => polygon.Type == CollisionPolygonType.Triangle);
    }

    [Gta6DataFact]
    public void ReadsPrimitivePolygons()
    {
        using var levels = OpenLevels();

        // Placed instances (vegetation, poles) are cylinder and capsule polygons: two vertex ends and a radius.
        using (var placement = levels.OpenNested(Find(levels, "levels/americas/map/terrain/s09_w09_s12_w12/s09_w09_s12_w12_instance_placement")))
        {
            var bvh = OnlyChild(Load(placement, Find(placement, "s09_w10_placement_instances_0")));
            Assert.Equal(6, bvh.Vertices.Count);
            Assert.Equal(3, bvh.Polygons.Count);
            Assert.All(bvh.Polygons, polygon =>
            {
                Assert.Equal(CollisionPolygonType.Cylinder, polygon.Type);
                Assert.InRange(polygon.Radius, 0.5f, 1);
                Assert.NotEqual(polygon.Vertex0, polygon.Vertex1);
            });
        }

        // An interior's bound: box polygons, four alternating corners each.
        using var interiors = levels.OpenNested(Find(levels, "levels/americas/interiors/instanced/int_del_interiors"));
        var boxes = OnlyChild(Load(interiors, interiors.Entries[8]));
        Assert.Equal(8, boxes.Vertices.Count);
        Assert.Equal(2, boxes.Polygons.Count);
        Assert.All(boxes.Polygons, polygon => Assert.Equal(CollisionPolygonType.Box, polygon.Type));
    }

    [Gta6DataFact]
    public void ReadsDrawableEmbeddedBounds()
    {
        using var levels = OpenLevels();
        using var elevator = levels.OpenNested(Find(levels, "levels/americas/props/building/am_elevator"));
        var entry = Find(elevator, "mint_elevator_door_dated_01a");
        var file = Gta6DrawableFile.Load(elevator.Extract(entry), entry.ResourceFlags!.Value, entry.Flags);

        // A prop's drawable carries its collision at +C8: a composite of primitive bounds placed by their transforms.
        var bound = Assert.Single(file.CollisionBounds).Value;
        Assert.Equal(CollisionBoundType.Composite, bound.Type);
        Assert.Equal(14, bound.Children.Count);
        Assert.Contains(bound.Children, child => child.Transform.Translation.Z > 1);
        var types = bound.Children.Select(child => child.Bound.Type).ToHashSet();
        Assert.Equal(new[] { CollisionBoundType.Box, CollisionBoundType.Cylinder }, types.Order());

        // Cylinders stand along local Y: radius from the X/Z extents, height from Y.
        var cylinder = bound.Children.First(child => child.Bound.Type == CollisionBoundType.Cylinder).Bound;
        var shape = Assert.IsType<CollisionAxialShape>(cylinder.AxialShape);
        Assert.Equal(Vector3.UnitY, shape.Axis);
        Assert.InRange(shape.Radius, 0.024f, 0.026f);
        Assert.InRange(shape.Height, 0.009f, 0.011f);
    }
}
