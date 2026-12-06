using System.Numerics;
using System.Xml.Linq;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.Core.Tests;

public class Gta6NavmeshTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6DataFactAttribute : FactAttribute
    {
        public Gta6DataFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "navmeshes.rpf")) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    static readonly Lazy<Rpf9Keys> Keys = new(() => Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!);

    // Entries are found by the hash of their path without its extension, so the tests don't need the user's name list.
    static Rpf9Entry Find(Rpf9Archive archive, string path) =>
        archive.Entries.Where(entry => entry.NameHash == Rpf9Names.Hash(path)).OrderByDescending(entry => entry.IsArchive || entry.IsResource).First();

    static T Load<T>(string group, string tile, uint kind, Func<byte[], ulong, T> load)
    {
        using var navmeshes = Rpf9Archive.Open(Path.Combine(Gta6Folder, "navmeshes.rpf"), Keys.Value);
        using var nested = navmeshes.OpenNested(Find(navmeshes, $"levels/americas/navmeshes/{group}"));
        var entry = Find(nested, tile);
        Assert.True(entry.IsResource && entry.Flags == kind, $"kind {entry.Flags}");
        return load(nested.Extract(entry), entry.ResourceFlags!.Value);
    }

    // A dense tile: GTA V's navmesh layout (split arrays of quantized vertices, u16 indices and 12-byte edges, a sector
    // quadtree) with 44-byte polygons whose bounds hold every vertex, edges naming the polygon across them, and links.
    [Gta6DataFact]
    public void ReadsADenseTile()
    {
        var tile = Load("navmeshes5", "navmesh[232][297]", Gta6Navmesh.ResourceKind, Gta6Navmesh.Load);
        var mesh = tile.Mesh;
        Assert.Equal((232, 297), (tile.GridX, tile.GridY));
        Assert.Equal(232u + 297 * 512, tile.AreaId);
        Assert.Equal(42453, mesh.Vertices.Count);
        Assert.Equal(60326, mesh.Polygons.Count);
        Assert.Equal(204818, mesh.Indices.Count);
        Assert.Equal(29181, tile.Links.Count);
        Assert.Equal(85, mesh.Sectors.Count);
        Assert.Equal(new Vector3(-3072, 5248, 0), mesh.Origin with { Z = 0 });
        Assert.Equal(Gta6Navmesh.TileCorner(232, 297), new Vector2(mesh.Origin.X, mesh.Origin.Y));
        Assert.Equal(new Vector2(128, 128), new Vector2(mesh.Size.X, mesh.Size.Y));

        // Each polygon's whole-metre bounds contain its vertices.
        foreach (var polygon in tile.Polygons)
            for (int i = 0; i < polygon.IndexCount; i++)
            {
                var point = mesh.Origin + mesh.Vertices[mesh.Indices[polygon.FirstIndex + i]];
                Assert.InRange(point.X, polygon.Minimum.X - 0.01f, polygon.Maximum.X + 0.01f);
                Assert.InRange(point.Y, polygon.Minimum.Y - 0.01f, polygon.Maximum.Y + 0.01f);
                Assert.InRange(point.Z, polygon.Minimum.Z - 0.01f, polygon.Maximum.Z + 0.01f);
            }

        // An edge inside the tile names the polygon that shares its two vertices.
        int shared = 0;
        foreach (var polygon in tile.Polygons.Take(2000))
            for (int i = 0; i < polygon.IndexCount; i++)
            {
                var edge = tile.Edges[polygon.FirstIndex + i];
                if (edge.IsOpen || edge.AreaId != tile.AreaId)
                    continue;
                var other = tile.Polygons[edge.Polygon];
                var corners = Enumerable.Range(other.FirstIndex, other.IndexCount).Select(index => mesh.Indices[index]).ToHashSet();
                Assert.Contains(mesh.Indices[polygon.FirstIndex + i], corners);
                Assert.Contains(mesh.Indices[polygon.FirstIndex + (i + 1) % polygon.IndexCount], corners);
                shared++;
            }
        Assert.True(shared > 5000, $"{shared} shared edges");

        // Every polygon but the border strip (flag 0x800 in the word at +0x18, listed last) sits in a leaf of the sector
        // tree; the links within the tile are drawn as portals.
        var border = Enumerable.Range(0, tile.Polygons.Count).Where(index => (tile.Polygons[index].Flags18 & 0x800) != 0).ToList();
        Assert.Equal(129, border.Count);
        Assert.Equal(Enumerable.Range(0, mesh.Polygons.Count).Except(border),
            mesh.Sectors.SelectMany(sector => sector.PolygonIndices).Select(index => (int)index).Distinct().Order());
        Assert.Equal(tile.Links.Count(link => link.FromArea == tile.AreaId && link.ToArea == tile.AreaId), mesh.Portals.Count);
        Assert.All(mesh.Portals, portal => Assert.True(Vector3.Distance(portal.Start, portal.End) < 30));
        // A polygon's link run lists the links that start or end on it.
        for (int index = 0; index < tile.Polygons.Count; index++)
        {
            var polygon = tile.Polygons[index];
            for (int i = 0; i < polygon.LinkCount; i++)
            {
                var link = tile.Links[tile.LinkIndices[polygon.FirstLink + i]];
                Assert.True(link.FromPolygon == index || link.ToPolygon == index);
            }
        }
        Assert.Equal(tile.LinkIndices.Count, tile.Polygons.Sum(polygon => polygon.LinkCount));
    }

    // An open-sea tile: a flat grid of quads at sea level, closed by two-point polygons along the tile's border.
    [Gta6DataFact]
    public void ReadsASeaTile()
    {
        var tile = Load("navmeshes1", "navmesh[173][287]", Gta6Navmesh.ResourceKind, Gta6Navmesh.Load);
        Assert.Equal(173u + 287 * 512, tile.AreaId);
        Assert.Equal(1089, tile.Mesh.Vertices.Count);
        Assert.Equal(1152, tile.Mesh.Polygons.Count);
        Assert.Equal(1024, tile.Polygons.Count(polygon => polygon.IndexCount == 4));
        Assert.Equal(128, tile.Polygons.Count(polygon => polygon.IndexCount == 2));
        Assert.All(tile.Mesh.Vertices, vertex => Assert.Equal(0, vertex.Z));
        Assert.Empty(tile.Links);
    }

    // The tile's spatial octree: a 128 m cube from the tile's corner whose surface leaves meet the navmesh polygons and
    // whose open leaves above band 0 keep clear of them.
    [Gta6DataFact]
    public void ReadsTheSpatialOctreeOfATile()
    {
        var spatial = Load("spatial5", "navmesh[232][297]", Gta6NavmeshSpatial.ResourceKind, Gta6NavmeshSpatial.Load);
        var tile = Load("navmeshes5", "navmesh[232][297]", Gta6Navmesh.ResourceKind, Gta6Navmesh.Load);
        Assert.Equal(tile.AreaId, spatial.AreaId);
        Assert.Equal(2932, spatial.Nodes.Count);
        Assert.Equal(new Vector3(-3072, 5248, 0), spatial.Origin);
        Assert.Equal(new Vector3(128), spatial.Extent);
        Assert.Equal(1ul, spatial.Nodes[0].Code);
        Assert.All(spatial.Nodes.Where(node => node.Code != 1), node => Assert.Contains(spatial.Nodes, parent => parent.Code == node.Code >> 3));

        bool Touches(Gta6SpatialNode node)
        {
            var (minimum, size) = spatial.Bounds(node);
            var maximum = minimum + size;
            return tile.Polygons.Any(polygon => polygon.Minimum.X <= maximum.X && polygon.Maximum.X >= minimum.X &&
                polygon.Minimum.Y <= maximum.Y && polygon.Maximum.Y >= minimum.Y && polygon.Minimum.Z <= maximum.Z && polygon.Maximum.Z >= minimum.Z);
        }
        var surface = spatial.Nodes.Where(node => node.IsLeaf && node.TouchesSurface && node.SurfaceMask != 0xF).ToList();
        Assert.True(surface.Count(Touches) > surface.Count * 0.95, $"{surface.Count(Touches)} of {surface.Count}");
        Assert.DoesNotContain(spatial.Nodes.Where(node => node.IsLeaf && !node.TouchesSurface && node.Band >= 4), Touches);

        var xml = XDocument.Parse(System.Text.Encoding.UTF8.GetString(spatial.ToXml()).TrimStart('﻿')).Root!;
        Assert.Equal(2932, xml.Descendants().Count(element => element.Name == "Node" || element.Name == "Leaf"));
    }

    // Over the open sea only the cube's lower half (octants 4..7, where bit 2 marks the lower z half) holds nodes.
    [Gta6DataFact]
    public void PlacesOctantsLikeTheGame()
    {
        var spatial = Load("spatial1", "navmesh[173][287]", Gta6NavmeshSpatial.ResourceKind, Gta6NavmeshSpatial.Load);
        Assert.Equal(85, spatial.Nodes.Count);
        Assert.Equal(new ulong[] { 12, 13, 14, 15 }, spatial.Nodes.Where(node => node.Depth == 1).Select(node => node.Code).Order());
        var (minimum, size) = spatial.Bounds(spatial.Nodes.First(node => node.Code == 15));
        Assert.Equal(new Vector3(-10624, 3968, 0), minimum);
        Assert.Equal(new Vector3(64), size);
        Assert.Equal(new Vector3(-10560, 4032, 0), spatial.Bounds(spatial.Nodes.First(node => node.Code == 12)).Minimum);
    }

    [Fact]
    public void ParsesTileNames()
    {
        Assert.Equal((173, 287), Gta6Navmesh.ParseCell("navmesh[173][287].znv"));
        Assert.Equal((0, 511), Gta6Navmesh.ParseCell("navmesh[0][511].zsp"));
        Assert.Null(Gta6Navmesh.ParseCell("fortune.znv"));
        Assert.Null(Gta6Navmesh.ParseCell("navmesh[512][0].znv"));
        Assert.Equal(new Vector2(-10624, 3968), Gta6Navmesh.TileCorner(173, 287));
    }
}
