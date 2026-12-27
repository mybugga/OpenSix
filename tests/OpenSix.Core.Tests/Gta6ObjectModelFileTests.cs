using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Tools;

namespace OpenSix.Core.Tests;

/// <summary>Model files of other programs as objects (<see cref="Gta6ObjectModelFile"/>).</summary>
public sealed class Gta6ObjectModelFileTests : IDisposable
{
    readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("opensix-test-");

    public void Dispose() => folder.Delete(recursive: true);

    sealed class BlenderFactAttribute : FactAttribute
    {
        public BlenderFactAttribute()
        {
            if (BlenderRunner.Resolve(null) == null)
                Skip = "Blender is not installed.";
        }
    }

    string Write(string name, string text = "")
    {
        string file = Path.Combine(folder.FullName, name);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        return file;
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("1.5", 1.5f)]
    [InlineData("1,5", 1.5f)]
    [InlineData("12", 12f)]
    public void SizesAreMetres(string? text, float? metres) => Assert.Equal(metres, Gta6ObjectPort.Size(text));

    [Theory]
    [InlineData("0")]
    [InlineData("-2")]
    [InlineData("5000")]
    [InlineData("NaN")]
    [InlineData("big")]
    public void OtherSizesAreRefused(string text) => Assert.Contains("--size", Assert.Throws<ArgumentException>(() => Gta6ObjectPort.Size(text)).Message);

    [Fact]
    public void AModelSavedInSeveralFormatsIsOneObject()
    {
        Write("axe.obj");
        Write(@"source\axe.blend");
        Write(@"source\axe.blend1");
        Write("lamp.fbx");
        Write(@"textures\axe.png");
        var expected = new Dictionary<string, string> { ["axe"] = "axe.blend", ["lamp"] = "lamp.fbx" };
        Assert.Equal(expected, Gta6ObjectModelFile.Find(folder.FullName).ToDictionary(found => found.Key, found => Path.GetFileName(found.Value)));

        string zip = Path.Combine(Path.GetTempPath(), $"opensix-test-{Guid.NewGuid():N}.zip");
        try
        {
            ZipFile.CreateFromDirectory(folder.FullName, zip);
            Assert.Equal(expected, Gta6ObjectModelFile.Find(zip).ToDictionary(found => found.Key, found => Path.GetFileName(found.Value)));
            Assert.Equal(["axe", "lamp"], new Gta6ObjectSource(zip, null, []).Models);
        }
        finally
        {
            File.Delete(zip);
        }
    }

    [Fact]
    public void AGtavModelComesFirstAndKeepsItsSize()
    {
        Write("axe.blend");
        Write("axe.ydr");
        var source = new Gta6ObjectSource(folder.FullName, null, []);
        Assert.False(source.FromModelFiles);
        Assert.Throws<InvalidOperationException>(() => new Gta6ObjectSource(folder.FullName, null, [], size: 2));
    }

    [Fact]
    public void MoreVerticesThanAGeometryCanNumberBecomeSeveral()
    {
        const int Triangles = 50000;
        var vertices = new float[Triangles * 3 * 8];
        for (int v = 0; v < Triangles * 3; v++)
            (vertices[v * 8], vertices[v * 8 + 5], vertices[v * 8 + 6]) = (v, 1, v % 3);
        byte[] picture = [.. Enumerable.Repeat(new byte[] { 200, 100, 50, 255 }, 16 * 16).SelectMany(pixel => pixel)];
        byte[] data = [.. picture, .. MemoryMarshal.AsBytes(vertices.AsSpan()), .. MemoryMarshal.AsBytes(Enumerable.Range(0, Triangles * 3).ToArray().AsSpan())];
        var map = new Dictionary<string, Gta6ObjectModelFile.ExportMap> { ["colour"] = new(0, 16, 16), ["surface"] = new(0, 16, 16) };
        var drawable = Gta6ObjectModelFile.Build(new([new("wood", "cutout", false, map)], [new(0, picture.Length, Triangles * 3, Triangles)], [], [1, 1, 1], ["axe"], false), data);

        Assert.All(drawable.Lods[0], geometry => Assert.InRange(geometry.VertexCount, 3, ushort.MaxValue));
        Assert.All(drawable.Lods[0], geometry => Assert.True(geometry.LayoutMatchesStride()));
        Assert.Equal(Enumerable.Range(0, Triangles * 3).Select(v => (float)v),
            drawable.Lods[0].SelectMany(geometry =>
            {
                var positions = geometry.Positions();
                return geometry.Indices.Select(index => positions[index].X);
            }));
        var first = drawable.Lods[0][0];
        Assert.Equal((Vector3.UnitZ, new Vector2(2, 0)), (first.Normals()![2], first.TexCoords()![2]));

        var shader = Assert.Single(drawable.Shaders);
        Assert.Equal(3, shader.DrawBucket);
        var colour = drawable.EmbeddedTextures!.Textures.Single(texture => texture.Name == shader.DiffuseTexture);
        Assert.Equal((TextureFormat.DXT5, 5), (colour.Format, colour.Levels));
        Assert.InRange(OpenSix.Core.Imaging.BcDecoder.DecodeToBgra(colour, 0)[2], 195, 205);
    }

    // A box of 2 x 1 x 4 units with a red and a see-through green side, standing 100 units away.
    [BlenderFact]
    public void BlenderReadsAModelFile()
    {
        Write("box.mtl", "newmtl red\nKd 1 0 0\nnewmtl glass\nKd 0 1 0\nd 0.4\n");
        string box = Write("box.obj", """
            mtllib box.mtl
            v 100 0 0
            v 102 0 0
            v 102 4 0
            v 100 4 0
            v 100 0 1
            v 102 0 1
            v 102 4 1
            v 100 4 1
            usemtl red
            f 4 3 2 1
            f 5 6 7 8
            f 1 2 6 5
            f 3 4 8 7
            usemtl glass
            f 2 3 7 6
            f 4 1 5 8

            """);
        var log = new List<string>();
        var source = new Gta6ObjectSource(box, null, log, size: 2);
        var (drawable, bound) = source.Load(Assert.Single(source.Models));

        Assert.Null(bound);
        Assert.Equal([0, 1], drawable.Shaders.Select(shader => (int)shader.DrawBucket).Order());
        Assert.Equal(12, drawable.Lods[0].Sum(geometry => geometry.Indices.Length) / 3);
        var points = drawable.Lods[0].SelectMany(geometry => geometry.Positions()).ToList();
        // Its longest side made 2 m, and stood on its origin. (OBJ's up is Y.)
        Assert.True(Vector3.Distance(new(-0.5f, -0.25f, 0), points.Aggregate(Vector3.Min)) < 0.001f, $"{points.Aggregate(Vector3.Min)}");
        Assert.True(Vector3.Distance(new(0.5f, 0.25f, 2), points.Aggregate(Vector3.Max)) < 0.001f, $"{points.Aggregate(Vector3.Max)}");
        foreach (var geometry in drawable.Lods[0])
        {
            var (at, normals) = (geometry.Positions(), geometry.Normals()!);
            foreach (var t in geometry.Indices.Chunk(3))
                Assert.True(Vector3.Dot(Vector3.Cross(at[t[1]] - at[t[0]], at[t[2]] - at[t[0]]), normals[t[0]]) > 0);
        }
        var opaque = drawable.Shaders.Single(shader => shader.DrawBucket == 0);
        var pixels = OpenSix.Core.Imaging.BcDecoder.DecodeToBgra(drawable.EmbeddedTextures!.Textures.Single(texture => texture.Name == opaque.DiffuseTexture), 0);
        Assert.True(pixels[2] > 240 && pixels[0] < 10 && pixels[1] < 10, $"{pixels[2]} {pixels[1]} {pixels[0]}");
        Assert.Contains(log, line => line.Contains("away from its file's origin"));
        Assert.Contains(log, line => line.Contains("0.50") || line.Contains("2.0"));
    }

    [BlenderFact]
    public void AFileWithNothingInItIsRefused()
    {
        string file = Write("empty.obj", "v 0 0 0\n");
        Assert.Contains("Nothing to import", Assert.Throws<InvalidDataException>(() => Gta6ObjectModelFile.Load(file, "empty.obj", null, null, [])).Message);
    }
}
