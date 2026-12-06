using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public class LegacyDrawableWriterTests
{
    const ulong Root = 0x50000000;

    [Fact]
    public void DrawableWritesLegacyLayoutsAndReopensInTheModelReader()
    {
        var model = MakeDrawable("triangle");
        byte[] file = LegacyDrawableWriter.Write(model, protectMesh: false);
        var resource = Rsc7Resource.Load(file);
        Assert.Equal(165, resource.Version);
        Assert.Empty(resource.Physical);
        Assert.NotEqual(0UL, ReadPointer(resource, Root + 8));

        var reopened = Assert.Single(Drawable.LoadAll(file, "triangle.ydr"));
        Assert.Equal("triangle", reopened.Name);
        Assert.Equal(new Vector3(0, 0, -0.1f), reopened.BoundsMin);
        Assert.Equal(new Vector3(1, 1, 0.1f), reopened.BoundsMax);
        Assert.Equal(2, reopened.Shaders.Count);
        Assert.All(reopened.Shaders, shader =>
        {
            Assert.Equal(0xE5D7AF85u, shader.NameHash);
            Assert.Equal(0x04FC19D9u, shader.PresetHash);
            Assert.Empty(shader.Textures);
        });
        Assert.Equal(new[] { 3, 1, 0, 1 }, reopened.Lods.Select(level => level.Count));
        var geometry = reopened.Lods[0][1];
        Assert.Equal(1, geometry.ShaderIndex);
        Assert.True(geometry.LayoutMatchesStride());
        Assert.Equal(new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }, geometry.Positions());
        Assert.Equal(new[] { Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ }, geometry.Normals());
        Assert.Equal(new ushort[] { 2, 1, 0 }, geometry.Indices);
        Assert.Equal(0x44332211u, BinaryPrimitives.ReadUInt32LittleEndian(geometry.Vertices.AsSpan(24)));

        ulong modelData = ReadPointer(resource, Root + 0xA0);
        int modelDataSize = ReadUInt16(resource, Root + 0x9A) * 16;
        Assert.Equal(ReadPointer(resource, Root + 0x50), modelData);
        Assert.Equal(0xA301u, ReadUInt32(resource, Root + 0x80));
        Assert.Equal(0u, ReadUInt32(resource, Root + 0x88));
        Assert.All(Geometries(resource, Root), pointer =>
        {
            Assert.InRange(pointer, modelData, modelData + (ulong)modelDataSize - 0x98);
            Assert.Equal(3u, ReadUInt32(resource, pointer + 0x58));
            Assert.Equal(1u, ReadUInt32(resource, pointer + 0x5C));
        });
        ulong highLevel = ReadPointer(resource, Root + 0x50);
        ulong modelTable = ReadPointer(resource, highLevel);
        ulong modelAddress = ReadPointer(resource, modelTable);
        Assert.Equal(2, resource.Resolve(modelAddress + 0x2B, 1)[0]);
        Assert.Equal(0xA3, resource.Resolve(modelAddress + 0x2C, 1)[0]);
        Assert.Equal(modelAddress + 0x40, ReadPointer(resource, modelAddress + 8));
        ulong singleGeometryModel = ReadPointer(resource, modelTable + 8);
        Assert.Equal(singleGeometryModel + 0x38, ReadPointer(resource, singleGeometryModel + 8));
        ulong geometryAddress = ReadPointer(resource, ReadPointer(resource, modelAddress + 8) + 8);
        ulong vertexBuffer = ReadPointer(resource, geometryAddress + 0x18);
        Assert.Equal(0x04, resource.Resolve(vertexBuffer + 0x0B, 1)[0]);
        Assert.Equal(ReadPointer(resource, vertexBuffer + 0x10), ReadPointer(resource, geometryAddress + 0x78));

        ulong shaderGroup = ReadPointer(resource, Root + 0x10);
        ulong shader = ReadPointer(resource, ReadPointer(resource, shaderGroup + 0x10) + 8);
        ulong parameters = ReadPointer(resource, shader);
        Assert.Equal(0xB, ReadUInt16(resource, shaderGroup + 0x30));
        Assert.Equal(new byte[] { 1, 160 }, resource.Resolve(parameters, 2).ToArray());
        Assert.Equal(0x4620A35Du, ReadUInt32(resource, parameters + 0x20));
        Assert.Equal(0.25f, BinaryPrimitives.ReadSingleLittleEndian(resource.Resolve(ReadPointer(resource, parameters + 8), 4)));
    }

    [Fact]
    public void MeshProtectionOnlyZerosStoredFaceCounts()
    {
        var model = MakeDrawable("triangle");
        var ordinary = Rsc7Resource.Load(LegacyDrawableWriter.Write(model, protectMesh: false));
        byte[] protectedBytes = LegacyDrawableWriter.Write(model, protectMesh: true);
        var protectedResource = Rsc7Resource.Load(protectedBytes);
        Assert.Equal(5, Geometries(ordinary, Root).Count);
        foreach (var geometry in Geometries(protectedResource, Root))
        {
            ulong count = geometry + 0x5C;
            Assert.Equal(0u, ReadUInt32(protectedResource, count));
            Assert.Equal(1u, ReadUInt32(ordinary, count));
            BinaryPrimitives.WriteUInt32LittleEndian(protectedResource.Virtual.AsSpan((int)(count - Root)), 1);
        }
        Assert.Equal(ordinary.Virtual, protectedResource.Virtual);
        Assert.Equal(new ushort[] { 0, 1, 2 }, Drawable.LoadAll(protectedBytes, "triangle.ydr")[0].Lods[0][0].Indices);
    }

    [Fact]
    public void DictionarySortsKeysAndReopensProtectedChildren()
    {
        StaticDrawableEntry[] entries = [new(0xF0000000, MakeDrawable("second")), new(5, MakeDrawable("first"))];
        byte[] file = LegacyDrawableWriter.WriteDictionary(entries, protectMesh: true);
        var dictionary = Rsc7Resource.Load(file);
        Assert.Equal(165, dictionary.Version);
        ulong keys = ReadPointer(dictionary, Root + 0x20);
        Assert.Equal(5u, ReadUInt32(dictionary, keys));
        Assert.Equal(0xF0000000u, ReadUInt32(dictionary, keys + 4));
        Assert.Equal(new[] { "first", "second" }, Drawable.LoadAll(file, "triangles.ydd").Select(entry => entry.Name));
        ulong children = ReadPointer(dictionary, Root + 0x30);
        for (int index = 0; index < 2; index++)
        {
            ulong child = ReadPointer(dictionary, children + (ulong)index * 8);
            Assert.Equal(0UL, ReadPointer(dictionary, child + 8));
            Assert.All(Geometries(dictionary, child), geometry => Assert.Equal(0u, ReadUInt32(dictionary, geometry + 0x5C)));
        }
    }

    [Fact]
    public void RejectsConflictingKeysAndOutOfRangeIndices()
    {
        var drawable = MakeDrawable("triangle");
        Assert.Throws<InvalidDataException>(() =>
            LegacyDrawableWriter.WriteDictionary([new(1, drawable), new(1, drawable)], protectMesh: false));
        drawable.Lods[0].Models[0].Geometries[0].Indices[0] = ushort.MaxValue;
        Assert.Throws<InvalidDataException>(() => LegacyDrawableWriter.Write(drawable, protectMesh: false));
    }

    [Fact]
    public void TexturedShadersWriteExternalEmbeddedAndNullSamplers()
    {
        var texture = MakeTexture([1, 2, 3, 4]);
        byte[] file = LegacyDrawableWriter.Write(MakeTexturedDrawable(texture, MakeTexture([1, 2, 3, 4])), protectMesh: false);
        var resource = Rsc7Resource.Load(file);
        var drawable = Assert.Single(Drawable.LoadAll(file, "textured.ydr"));
        var forExport = LegacyDrawableReader.Read(file, "textured");
        Assert.Equal(file, LegacyDrawableWriter.Write(forExport, protectMesh: false));
        Assert.Equal(3, drawable.Shaders.Count);
        Assert.Equal("diffuse_from_game", drawable.Shaders[0].DiffuseTexture);
        Assert.Equal("bump_embedded", drawable.Shaders[1].Textures[StaticDrawableFormats.Normal.Parameters[1].Hash]);
        Assert.Equal("specular_from_game", drawable.Shaders[2].Textures[StaticDrawableFormats.NormalSpec.Parameters[2].Hash]);
        Assert.Equal(new[] { 36, 52, 52 }, drawable.Lods[0].Select(geometry => geometry.Stride));
        Assert.Equal(new Vector2(0.25f, 0.75f), drawable.Lods[0][0].TexCoords()![0]);
        Assert.Equal(-1f, BinaryPrimitives.ReadSingleLittleEndian(drawable.Lods[0][1].Vertices.AsSpan(48)));
        var reopenedTexture = Assert.Single(drawable.EmbeddedTextures!.Textures);
        Assert.Equal(texture.Name, reopenedTexture.Name);
        Assert.Equal(texture.Format, reopenedTexture.Format);
        Assert.Equal(texture.Data, reopenedTexture.Data);

        ulong group = ReadPointer(resource, Root + 0x10);
        ulong shaders = ReadPointer(resource, group + 0x10);
        ulong dictionary = ReadPointer(resource, group + 0x08);
        ulong embeddedPointer = ReadPointer(resource, ReadPointer(resource, dictionary + 0x30));
        ulong defaultShader = ReadPointer(resource, shaders);
        ulong defaultParameters = ReadPointer(resource, defaultShader);
        ulong externalPointer = ReadPointer(resource, defaultParameters + 8);
        Assert.Equal(0x1406187F8UL, ReadPointer(resource, externalPointer));
        Assert.Equal("diffuse_from_game", resource.ReadString(ReadPointer(resource, externalPointer + 0x28)));
        Assert.Equal(new byte[] { 1, 0, 2, 0 }, resource.Resolve(externalPointer + 0x30, 4).ToArray());
        Assert.Equal(0xD0, ReadUInt16(resource, defaultShader + 0x14));
        Assert.Equal(0x110, ReadUInt16(resource, defaultShader + 0x16));
        Assert.Equal(1, resource.Resolve(defaultShader + 0x27, 1)[0]);
        Assert.Equal(new byte[] { 1, 165 }, resource.Resolve(defaultParameters + 0x10, 2).ToArray());
        ulong material = ReadPointer(resource, defaultParameters + 0x18);
        Assert.Equal(new Vector4(1, 0.25f, 0.5f, 1), ReadVector4(resource, material));
        ulong normalParameters = ReadPointer(resource, ReadPointer(resource, shaders + 8));
        ulong specularParameters = ReadPointer(resource, ReadPointer(resource, shaders + 16));
        Assert.Equal(0UL, ReadPointer(resource, normalParameters + 8));
        Assert.Equal(embeddedPointer, ReadPointer(resource, normalParameters + 0x18));
        Assert.Equal(embeddedPointer, ReadPointer(resource, specularParameters + 0x18));
    }

    [Fact]
    public void RenderBucketMasksUseTheGeometryInEachLod()
    {
        var texture = MakeTexture([1, 2, 3, 4]);
        var drawable = MakeTexturedDrawable(texture, texture);
        string[] presets = ["alpha.sps", "water_decal.sps", "normal_spec_cutout.sps"];
        var shaders = drawable.Shaders.Select((shader, index) => shader with
        {
            Definition = StaticDrawableFormats.Shaders.Single(definition => definition.Preset == presets[index]),
        }).Append(drawable.Shaders[0]).ToArray();
        var high = drawable.Lods[0];
        var model = Assert.Single(high.Models);
        var medium = new StaticDrawableLod(400, [new(0, 0x12, [model.Bounds[0]], [model.Geometries[0]])]);
        byte[] binary = LegacyDrawableWriter.Write(drawable with
        {
            Shaders = shaders,
            Lods = [high, medium, .. drawable.Lods.Skip(2)],
        }, protectMesh: false);

        var resource = Rsc7Resource.Load(binary);
        ulong shaderGroup = ReadPointer(resource, Root + 0x10);
        ulong shaderTable = ReadPointer(resource, shaderGroup + 0x10);
        uint[] masks = [0xFF02, 0xFF04, 0xFF08, 0xFF01];
        byte[] buckets = [1, 2, 3, 0];
        for (int index = 0; index < masks.Length; index++)
        {
            ulong shader = ReadPointer(resource, shaderTable + (ulong)index * 8);
            Assert.Equal(buckets[index], resource.Resolve(shader + 0x11, 1)[0]);
            Assert.Equal(masks[index], ReadUInt32(resource, shader + 0x20));
        }
        Assert.Equal(0xFF0Eu, ReadUInt32(resource, Root + 0x80));
        Assert.Equal(0x9202u, ReadUInt32(resource, Root + 0x84));
        Assert.Equal(0u, ReadUInt32(resource, Root + 0x88));
        var reopened = LegacyDrawableReader.Read(binary, drawable.Name);
        Assert.Equal(presets, reopened.Shaders.Take(3).Select(shader => shader.Definition.Preset));
        Assert.Equal(binary, LegacyDrawableWriter.Write(reopened, protectMesh: false));
    }

    [Fact]
    public void RejectsConflictingEmbeddedTexturesAndMismatchedLayouts()
    {
        var conflicting = MakeTexturedDrawable(MakeTexture([1, 2, 3, 4]), MakeTexture([1, 2, 3, 5]));
        Assert.Throws<InvalidDataException>(() => LegacyDrawableWriter.Write(conflicting, protectMesh: false));

        var drawable = MakeDrawable("wrong_layout");
        var geometry = drawable.Lods[0].Models[0].Geometries[0] with { Layout = StaticDrawableFormats.Textured };
        var model = drawable.Lods[0].Models[0] with { Geometries = [geometry, geometry] };
        var lod = drawable.Lods[0] with { Models = [model] };
        Assert.Throws<InvalidDataException>(() => LegacyDrawableWriter.Write(
            drawable with { Lods = [lod, .. drawable.Lods.Skip(1)] }, protectMesh: false));
    }

    static StaticDrawable MakeTexturedDrawable(Texture normal, Texture specular)
    {
        var drawable = MakeDrawable("textured");
        var template = drawable.Lods[0].Models[0].Geometries[0];
        var bounds = drawable.Lods[0].Models[0].Bounds[0];
        StaticDrawableShader[] shaders =
        [
            MakeShader(StaticDrawableFormats.Default, new("diffuse_from_game"), null, null),
            MakeShader(StaticDrawableFormats.Normal, null, new(normal.Name, normal), null),
            MakeShader(StaticDrawableFormats.NormalSpec, null, new(specular.Name, specular), new("specular_from_game")),
        ];
        var vertices = template.Vertices.Select(vertex => vertex with
        {
            Texcoord = new(0.25f, 0.75f),
            Tangent = new(1, 0, 0, -1),
        }).ToArray();
        var geometries = shaders.Select((shader, index) => new StaticDrawableGeometry(index, vertices, template.Indices)
        {
            Layout = shader.Definition.Layout,
        }).ToArray();
        return drawable with
        {
            Shaders = shaders,
            Lods = [new(200, [new(0, 255, [bounds, bounds, bounds, bounds], geometries)]), new(400, []), new(600, []), new(800, [])],
        };
    }

    static StaticDrawableShader MakeShader(StaticDrawableShaderDefinition definition, StaticDrawableTextureReference? diffuse,
        StaticDrawableTextureReference? bump, StaticDrawableTextureReference? specular) =>
        new(definition, definition.Parameters.Select(parameter => parameter.Name switch
        {
            "DiffuseSampler" => new StaticDrawableShaderValue(default, diffuse),
            "BumpSampler" => new StaticDrawableShaderValue(default, bump),
            "SpecSampler" => new StaticDrawableShaderValue(default, specular),
            "matMaterialColorScale" => new StaticDrawableShaderValue(new Vector4(1, 0.25f, 0.5f, 1)),
            _ => new StaticDrawableShaderValue(parameter.DefaultValue ?? Vector4.Zero),
        }).ToArray());

    static Texture MakeTexture(byte[] data) => new()
    {
        Name = "bump_embedded",
        Width = 1,
        Height = 1,
        Levels = 1,
        Stride = 4,
        Format = TextureFormat.A8R8G8B8,
        Data = data,
    };

    static StaticDrawable MakeDrawable(string name)
    {
        StaticDrawableVertex[] vertices =
        [
            new(Vector3.Zero, Vector3.UnitZ, 0x44332211),
            new(Vector3.UnitX, Vector3.UnitZ, 0x88776655),
            new(Vector3.UnitY, Vector3.UnitZ, 0xCCBBAA99),
        ];
        var forward = new StaticDrawableGeometry(0, vertices, [0, 1, 2]);
        var reverse = new StaticDrawableGeometry(1, vertices, [2, 1, 0]) { VertexBufferFlags = 0x04 };
        var bounds = new StaticDrawableBounds(Vector3.Zero, new Vector3(1, 1, 0));
        var oneGeometry = new StaticDrawableModel(2, 0x23, [bounds], [forward]);
        var twoGeometries = new StaticDrawableModel(2, 0x23, [bounds, bounds, bounds], [forward, reverse]);
        return new StaticDrawable(name, new Vector3(0.5f, 0.5f, 0), 1, new(0, 0, -0.1f, float.NaN),
            new(1, 1, 0.1f, float.NaN), [new(0), new(0.25f)],
            [new(200, [twoGeometries, oneGeometry]), new(400, [oneGeometry]), new(600, []), new(800, [oneGeometry])]);
    }

    static List<ulong> Geometries(Rsc7Resource resource, ulong drawable)
    {
        var result = new List<ulong>();
        for (ulong level = 0; level < 4; level++)
        {
            ulong lod = ReadPointer(resource, drawable + 0x50 + level * 8);
            if (lod == 0)
                continue;
            ulong models = ReadPointer(resource, lod);
            for (ulong index = 0; index < ReadUInt16(resource, lod + 8); index++)
            {
                ulong model = ReadPointer(resource, models + index * 8);
                ulong geometries = ReadPointer(resource, model + 8);
                for (ulong geometry = 0; geometry < ReadUInt16(resource, model + 0x10); geometry++)
                    result.Add(ReadPointer(resource, geometries + geometry * 8));
            }
        }
        return result;
    }

    static ushort ReadUInt16(Rsc7Resource resource, ulong address) => BinaryPrimitives.ReadUInt16LittleEndian(resource.Resolve(address, 2));

    static uint ReadUInt32(Rsc7Resource resource, ulong address) => BinaryPrimitives.ReadUInt32LittleEndian(resource.Resolve(address, 4));

    static ulong ReadPointer(Rsc7Resource resource, ulong address) => BinaryPrimitives.ReadUInt64LittleEndian(resource.Resolve(address, 8));

    static Vector4 ReadVector4(Rsc7Resource resource, ulong address)
    {
        var span = resource.Resolve(address, 16);
        return new Vector4(BinaryPrimitives.ReadSingleLittleEndian(span), BinaryPrimitives.ReadSingleLittleEndian(span[4..]),
            BinaryPrimitives.ReadSingleLittleEndian(span[8..]), BinaryPrimitives.ReadSingleLittleEndian(span[12..]));
    }
}
