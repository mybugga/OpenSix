using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Tests;

public class StaticDrawableTextReaderTests
{
    [Fact]
    public void ReadsMultipleModelsAndCanonicalizesBounds()
    {
        using var bundle = new Bundle();
        string path = bundle.Write("fixture.odr", Drawable("shape.mesh 3\nwide.mesh 7"));
        string geometryList = Geometry(0, 0) + "\n" + Geometry(1, 2);
        string bounds = Bounds(0) + "\n" + Bounds(2);
        bundle.Write("shape.mesh", Mesh(geometryList, bounds));
        bundle.Write("wide.mesh", Mesh(geometryList, "Aabb {\nMin 0 -1 -1\nMax 5 2 1\n}\n" + bounds));

        var drawable = StaticDrawableTextReader.Read(path);
        Assert.Equal(4, drawable.Lods.Count);
        Assert.Equal(new[] { 100f, 200f, 300f, 400f }, drawable.Lods.Select(lod => lod.Distance));
        Assert.Equal(0xFFC00000u, BitConverter.SingleToUInt32Bits(drawable.BoundsMin.W));
        Assert.Equal(42f, drawable.BoundsMax.W);
        Assert.Equal(2, drawable.Shaders.Count);
        Assert.Equal(0.5f, Assert.Single(drawable.Shaders[1].Values).Vector.X);
        Assert.Equal(new byte[] { 3, 7 }, drawable.Lods[0].Models.Select(model => model.Flags));
        var model = drawable.Lods[0].Models[0];
        Assert.Equal((byte)253, model.DrawMask);
        Assert.Equal(3, model.Bounds.Count);
        Assert.Equal(new StaticDrawableBounds(Vector3.Zero, new Vector3(3, 1, 0)), model.Bounds[0]);
        Assert.Equal(new StaticDrawableBounds(new Vector3(2, 0, 0), new Vector3(3, 1, 0)), model.Bounds[2]);
        Assert.Equal(new StaticDrawableBounds(new Vector3(0, -1, -1), new Vector3(5, 2, 1)),
            drawable.Lods[0].Models[1].Bounds[0]);
        var geometry = model.Geometries[1];
        Assert.Equal(1, geometry.ShaderIndex);
        Assert.Equal((byte)5, geometry.VertexBufferFlags);
        Assert.Equal(0x44332211u, geometry.Vertices[0].Color);
        Assert.Equal(new Vector3(2, 0, 0), geometry.Vertices[0].Position);
        Assert.Equal(new ushort[] { 0, 1, 2, 0, 1, 2, 0, 1, 2, 0, 1, 2, 0, 1, 2, 2, 1, 0 }, geometry.Indices);
    }

    [Fact]
    public void DictionaryResolvesSiblingBundlesOnlyWithAContainingRoot()
    {
        using var bundle = new Bundle();
        string descriptor = bundle.Write("dict/probe.odd", "Version 165 32 { ../models/0xDEADBEEF.odr }");
        bundle.Write("models/0xDEADBEEF.odr", Drawable("geometry\\shape.mesh 0"));
        bundle.Write("models/geometry/shape.mesh", Mesh(Geometry(0, 0), Bounds(0)));

        Assert.Throws<InvalidDataException>(() => StaticDrawableTextReader.ReadDictionary(descriptor));
        var entry = Assert.Single(StaticDrawableTextReader.ReadDictionary(descriptor, bundle.Root));
        Assert.Equal(0xDEADBEEFu, entry.Hash);
        Assert.Equal("0xDEADBEEF", entry.Drawable.Name);
    }

    [Theory]
    [InlineData("NUL.mesh")]
    [InlineData("C:/shape.mesh")]
    [InlineData("/shape.mesh")]
    [InlineData("..\\shape.mesh")]
    [InlineData("models\\COM¹.mesh")]
    public void RejectsUnsafeMeshReferences(string reference)
    {
        using var bundle = new Bundle();
        Directory.CreateDirectory(Path.Combine(bundle.Root, "models"));
        string path = bundle.Write("fixture.odr", Drawable($"{reference} 0"));
        Assert.Throws<InvalidDataException>(() => StaticDrawableTextReader.Read(path));
    }

    [Fact]
    public void RejectsLockedAndOutOfRangeGeometry()
    {
        using var bundle = new Bundle();
        string path = bundle.Write("fixture.odr", Drawable("shape.mesh 0"));
        string valid = Mesh(Geometry(0, 0), Bounds(0));
        bundle.Write("shape.mesh", valid.Replace("Locked False", "Locked True"));
        Assert.Contains("locked", Assert.Throws<NotSupportedException>(() => StaticDrawableTextReader.Read(path)).Message);
        bundle.Write("shape.mesh", valid.Replace("2 1 0", "3 1 0"));
        Assert.Throws<InvalidDataException>(() => StaticDrawableTextReader.Read(path));
    }

    [Fact]
    public void ReadsShaderDefaultsSamplerKindsAndTheSelectedVertexLayouts()
    {
        using var bundle = new Bundle();
        string path = bundle.Write("textured.odd", "Version 165 32 { textured.odr }");
        bundle.Write("textured.odr", Drawable("shape.mesh 0", """
            default.sps {
                DiffuseSampler textures\paint.otx
                HardAlphaBlend 1
                UseTessellation 0.25
            }
            normal_spec.sps {
                DiffuseSampler textures/./paint.otx
                BumpSampler concrete_normal
                SpecSampler *NULL*
                HardAlphaBlend 1
                UseTessellation 0
                Bumpiness 1
                SpecMapIntMask 0.125 0.25 0.5
                SpecularIntensityMult 1
                SpecularFalloffMult 2
                SpecularFresnel 0.2
            }
            """));
        bundle.Write("shape.mesh", Mesh(
            Geometry(0, 0, "N209731BE", " / 0.75 -0.25") + "\n" +
            Geometry(1, 2, "N51263BB5", " / 0.5 0.625 / 1 0 0 -1"),
            Bounds(0) + "\n" + Bounds(2)));
        bundle.Write("textures/paint.otx", """
            Version 13 30
            {
                Image colors.png
                Type Regular
                PixelFormat A8R8G8B8
                Levels 1
                Usage DIFFUSE
                UsageFlags -
                ExtraFlags 0
            }
            """);
        bundle.Write("textures/colors.png", "image bytes for callback");
        int textureReads = 0;
        var entries = StaticDrawableTextReader.ReadDictionary(path, readImage: (stream, format) =>
        {
            Assert.Equal(TextureImageFormat.Png, format);
            Assert.Equal('i', stream.ReadByte());
            textureReads++;
            return new TexturePixels(1, 1, [10, 20, 30, 255]);
        });

        var result = Assert.Single(entries).Drawable;
        var diffuse = result.Shaders[0].Values[0].Texture!;
        Assert.Equal("paint", diffuse.Name);
        Assert.Equal(new byte[] { 10, 20, 30, 255 }, diffuse.Embedded!.Data);
        Assert.Same(diffuse, result.Shaders[1].Values[0].Texture);
        Assert.Equal(1, textureReads);
        Assert.Equal(new StaticDrawableTextureReference("concrete_normal"), result.Shaders[1].Values[1].Texture);
        Assert.Null(result.Shaders[1].Values[2].Texture);
        Assert.Equal(new Vector4(1, 0, 0, 1), result.Shaders[0].Values[1].Vector);
        Assert.Equal(new Vector4(0.25f, 0, 0, 0), result.Shaders[0].Values[3].Vector);
        Assert.Equal(new Vector4(0.125f, 0.25f, 0.5f, 0), result.Shaders[1].Values[7].Vector);
        var geometries = Assert.Single(result.Lods[0].Models).Geometries;
        Assert.Same(StaticDrawableFormats.Textured, geometries[0].Layout);
        Assert.Equal(new Vector2(0.75f, -0.25f), geometries[0].Vertices[0].Texcoord);
        Assert.Same(StaticDrawableFormats.NormalMapped, geometries[1].Layout);
        Assert.Equal(new Vector4(1, 0, 0, -1), geometries[1].Vertices[0].Tangent);
    }

    [Theory]
    [InlineData("N8A1D85ED", " / 1 0", typeof(NotSupportedException))]
    [InlineData("N209731BE", "", typeof(InvalidDataException))]
    [InlineData("N209731BE", " / 1", typeof(InvalidDataException))]
    [InlineData("N209731BE", " / 1 0 0", typeof(InvalidDataException))]
    [InlineData("N209731BE", " / 1 0 / 1 0 0 -1", typeof(InvalidDataException))]
    public void RequiresVertexRowsForTheAssignedShader(string layout, string components, Type error)
    {
        using var bundle = new Bundle();
        string path = bundle.Write("fixture.odr", Drawable("shape.mesh 0", """
            default.sps {
                DiffuseSampler unlinked_texture
                HardAlphaBlend 1
                UseTessellation 0
            }
            """));
        bundle.Write("shape.mesh", Mesh(Geometry(0, 0, layout, components), Bounds(0)));
        Assert.Throws(error, () => StaticDrawableTextReader.Read(path));
    }

    [Theory]
    [InlineData("HardAlphaBlend 1 0", typeof(InvalidDataException))]
    [InlineData("HardAlphaBlend NaN", typeof(InvalidDataException))]
    [InlineData("", typeof(InvalidDataException))]
    [InlineData("UnknownParameter 1", typeof(NotSupportedException))]
    public void RejectsInvalidShaderParameters(string parameter, Type error)
    {
        using var bundle = new Bundle();
        string path = bundle.Write("fixture.odr", Drawable("shape.mesh 0", $$"""
            default.sps {
                DiffuseSampler unlinked_texture
                {{parameter}}
                UseTessellation 0
            }
            """));
        Assert.Throws(error, () => StaticDrawableTextReader.Read(path));
    }

    [Fact]
    public void RejectsEmbeddedTextureOutsideTheBundle()
    {
        using var bundle = new Bundle();
        string path = bundle.Write("subfolder/fixture.odr", Drawable("shape.mesh 0", """
            default.sps {
                DiffuseSampler ../paint.otx
                HardAlphaBlend 1
                UseTessellation 0
            }
            """));
        Assert.Throws<InvalidDataException>(() => StaticDrawableTextReader.Read(path));
    }

    const string ColorShaders = """
        cpv_only.sps { UseTessellation 0 }
        cpv_only.sps { UseTessellation 0.5 }
        """;

    static string Drawable(string references, string shaders = ColorShaders) => $$"""
        Version 165 32
        {
            Shaders {
                {{shaders}}
            }
            LodGroup {
                Vlow 400
                Med 200
                Center 1.5 0.5 0
                Radius 2
                AABBMin 0 0 0
                High 100 {
                    {{references}}
                }
                AABBMax 3 1 0 42
                Low 300 {}
            }
            Joints null
            Bound null
        }
        """;

    static string Mesh(string geometries, string bounds) => $$"""
        Version 165 32
        {
            Locked False
            Skinned False
            BoneCount 0
            Mask 253
            Bounds {
                {{bounds}}
            }
            Geometries {
                {{geometries}}
            }
        }
        """;

    static string Bounds(int x) => $$"""
        Aabb {
            Min {{x}} 0 0
            Max {{x + 1}} 1 0
        }
        """;

    static string Geometry(int shader, int x, string layout = "N8A1D85ED", string components = "") => $$"""
        Geometry {
            ShaderIndex {{shader}}
            Flags FLAG_VB_DYNAMIC FLAG_VB_READ_WRITE
            VertexDeclaration {{layout}}
            Indices 18 {
                0 1 2 0 1 2 0 1 2 0 1 2 0 1 2
                2 1 0
            }
            Vertices 3 {
                {{x}} 0 0 / 0 0 1 / 17 34 51 68{{components}}
                {{x + 1}} 0 0 / 0 0 1 / 255 255 255 255{{components}}
                {{x}} 1 0 / 0 0 1 / 255 255 255 255{{components}}
            }
        }
        """;

    sealed class Bundle : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("opensix-odr-").FullName;

        public string Write(string relative, string contents)
        {
            string path = Path.Combine(Root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, contents);
            return path;
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
