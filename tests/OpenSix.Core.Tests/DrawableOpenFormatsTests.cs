using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Tests;

public class DrawableOpenFormatsTests
{
    [Fact]
    public void DictionaryExportAndImportResolvesNestedRasterSidecars()
    {
        const uint key = 0x731AB00A;
        byte[] pixels = [0, 0, 255, 255, 0, 255, 0, 255, 255, 0, 0, 255, 0, 0, 0, 255];
        var texture = TextureEncoder.Encode("fabric", 2, 2, pixels, TextureFormat.A8R8G8B8, 1);
        var definition = StaticDrawableFormats.Default;
        var values = definition.Parameters.Select(parameter => parameter.IsSampler
            ? new StaticDrawableShaderValue(default, new StaticDrawableTextureReference(texture.Name, texture))
            : new StaticDrawableShaderValue(parameter.DefaultValue ?? Vector4.Zero)).ToArray();
        var geometry = new StaticDrawableGeometry(0,
            [
                new StaticDrawableVertex(Vector3.Zero, Vector3.UnitZ, uint.MaxValue),
                new StaticDrawableVertex(Vector3.UnitX, Vector3.UnitZ, uint.MaxValue) { Texcoord = Vector2.UnitX },
                new StaticDrawableVertex(Vector3.UnitY, Vector3.UnitZ, uint.MaxValue) { Texcoord = Vector2.UnitY },
            ], [0, 1, 2]) { Layout = definition.Layout };
        var bounds = new StaticDrawableBounds(Vector3.Zero, new Vector3(1, 1, 0));
        var model = new StaticDrawableModel(0, byte.MaxValue, [bounds], [geometry]);
        var drawable = new StaticDrawable($"0x{key:X8}", new Vector3(0.5f, 0.5f, 0), 1,
            new Vector4(bounds.Min, float.NaN), new Vector4(bounds.Max, float.NaN),
            [new StaticDrawableShader(definition, values)], [new(100, [model]), new(100, []), new(100, []), new(100, [])]);
        byte[] binary = LegacyDrawableWriter.WriteDictionary([new StaticDrawableEntry(key, drawable)], protectMesh: false);

        string root = Directory.CreateTempSubdirectory("opensix-textured-odd-").FullName;
        try
        {
            string descriptor = Path.Combine(root, "mesh.odd");
            DrawableOpenFormats.Export(binary, "mesh.ydd", descriptor, TextureImageFormat.Png, (output, image, format) =>
            {
                Assert.Equal(TextureImageFormat.Png, format);
                Assert.Equal(texture.Data, image.Data);
                output.WriteByte(42);
            });
            Assert.Single(Directory.EnumerateFiles(root, "*.otx", SearchOption.AllDirectories));
            Assert.Single(Directory.EnumerateFiles(root, "*.png", SearchOption.AllDirectories));

            byte[] rebuilt = DrawableOpenFormats.Import(descriptor, readImage: (input, format) =>
            {
                Assert.Equal(TextureImageFormat.Png, format);
                Assert.Equal(42, input.ReadByte());
                return new TexturePixels(2, 2, pixels);
            });
            var entry = Assert.Single(LegacyDrawableReader.ReadDictionary(rebuilt));
            var material = Assert.Single(entry.Drawable.Shaders);
            Assert.Equal(key, entry.Hash);
            Assert.Same(definition, material.Definition);
            Assert.Equal(texture.Data, material.Values[0].Texture!.Embedded!.Data);
            Assert.Equal(geometry.Vertices, Assert.Single(Assert.Single(entry.Drawable.Lods[0].Models).Geometries).Vertices);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
