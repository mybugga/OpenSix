using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public class LegacyDrawableReaderTests
{
    [Fact]
    public void TexturedMeshKeepsUvTangentAndEachSamplerKind()
    {
        var texture = new Texture
        {
            Name = "sample",
            Width = 4,
            Height = 4,
            Levels = 1,
            Stride = 2,
            Format = TextureFormat.DXT1,
            Data = [1, 2, 3, 4, 5, 6, 7, 8],
        };
        var definition = StaticDrawableFormats.NormalSpec;
        var values = definition.Parameters.Select(parameter =>
            new StaticDrawableShaderValue(parameter.DefaultValue ?? Vector4.Zero)).ToArray();
        values[0] = new StaticDrawableShaderValue(Vector4.Zero, new StaticDrawableTextureReference(texture.Name, texture));
        values[1] = new StaticDrawableShaderValue(Vector4.Zero, new StaticDrawableTextureReference(texture.Name));
        values[7] = new StaticDrawableShaderValue(new Vector4(1, 0.5f, 0.25f, 0));

        var vertices = new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }.Select(position =>
            new StaticDrawableVertex(position, Vector3.UnitZ, 0x80604020)
            {
                Texcoord = new Vector2(position.X, position.Y),
                Tangent = new Vector4(1, 0, 0, -1),
            }).ToArray();
        var geometry = new StaticDrawableGeometry(0, vertices, [0, 1, 2]) { Layout = definition.Layout };
        var model = new StaticDrawableModel(0, 0xFF, [new(Vector3.Zero, Vector3.One)], [geometry]);
        var source = new StaticDrawable("textured", new Vector3(0.5f), 1, Vector4.Zero, Vector4.One,
            [new(definition, values)], [new(100, [model]), new(200, []), new(300, []), new(400, [])]);

        var drawable = LegacyDrawableReader.Read(LegacyDrawableWriter.Write(source, protectMesh: false), "textured");
        var shader = Assert.Single(drawable.Shaders);
        Assert.Same(definition, shader.Definition);
        Assert.Equal(texture.Name, shader.Values[0].Texture!.Name);
        Assert.Equal(texture.Data, shader.Values[0].Texture!.Embedded!.Data);
        Assert.Equal(texture.Name, shader.Values[1].Texture!.Name);
        Assert.Null(shader.Values[1].Texture!.Embedded);
        Assert.Null(shader.Values[2].Texture);
        Assert.Equal(values[7].Vector, shader.Values[7].Vector);
        var readGeometry = Assert.Single(Assert.Single(drawable.Lods[0].Models).Geometries);
        Assert.Same(definition.Layout, readGeometry.Layout);
        Assert.Equal(vertices, readGeometry.Vertices);
    }

    [Fact]
    public void EmptyDictionaryCanBeReadWithoutEntryPointers()
    {
        var builder = new Rsc7Builder();
        builder.Add(new byte[0x40]);
        Assert.Empty(LegacyDrawableReader.ReadDictionary(builder.Build(165, builder.Arrange())));
    }

    [Fact]
    public void ProtectedGeometryInAnotherBufferSlotIsCheckedBeforeShaderSupport()
    {
        var builder = new Rsc7Builder();
        var drawable = builder.Add(new byte[0xD0]);
        var lod = builder.Add(new byte[0x10]);
        var modelPointer = builder.Add(new byte[8]);
        var model = builder.Add(new byte[0x30]);
        var geometryPointer = builder.Add(new byte[8]);
        var geometry = builder.Add(new byte[0x98]);
        var vertices = builder.Add(new byte[0x38]);
        var indices = builder.Add(new byte[0x18]);
        var declaration = builder.Add(new byte[0x10]);
        var vertexData = builder.Add(new byte[3 * 28]);
        var indexData = builder.Add(new byte[] { 0, 0, 1, 0, 2, 0 });

        builder.Pointer(drawable, 0x50, lod);
        builder.Pointer(lod, 0, modelPointer);
        builder.Pointer(modelPointer, 0, model);
        builder.Pointer(model, 0x08, geometryPointer);
        builder.Pointer(geometryPointer, 0, geometry);
        builder.Pointer(geometry, 0x18 + 3 * 8, vertices);
        builder.Pointer(geometry, 0x38 + 3 * 8, indices);
        builder.Pointer(vertices, 0x10, vertexData);
        builder.Pointer(vertices, 0x30, declaration);
        builder.Pointer(indices, 0x10, indexData);
        BinaryPrimitives.WriteUInt16LittleEndian(lod.Data.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(model.Data.AsSpan(0x10), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(geometry.Data.AsSpan(0x58), 3);
        BinaryPrimitives.WriteUInt16LittleEndian(vertices.Data.AsSpan(0x08), 28);
        BinaryPrimitives.WriteUInt32LittleEndian(vertices.Data.AsSpan(0x18), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(indices.Data.AsSpan(0x08), 3);

        byte[] protectedData = builder.Build(165, builder.Arrange());
        Assert.Equal("Protected model, geometry is locked.",
            Assert.Throws<InvalidDataException>(() => LegacyDrawableReader.Read(protectedData, "probe")).Message);

        BinaryPrimitives.WriteUInt32LittleEndian(geometry.Data.AsSpan(0x5C), 1);
        byte[] regularData = builder.Build(165, builder.Arrange());
        Assert.Contains("cpv_only.sps",
            Assert.Throws<InvalidDataException>(() => LegacyDrawableReader.Read(regularData, "probe")).Message);
    }
}
