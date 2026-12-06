using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Imaging;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public sealed class GtaIvDrawableImportTests : IDisposable
{
    readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("opensix-iv-drawable-import-");

    [Theory]
    [InlineData(false, LegacyArchiveFormat.Img3)]
    [InlineData(true, LegacyArchiveFormat.Rpf2)]
    public void ImportsNativeDescriptorsAndKeepsMeshAndMaterialDataThroughAnArchive(bool dictionary, LegacyArchiveFormat format)
    {
        string nativeDrawable = DrawableText(@"gta_alpha.sps assets\tiles.dds");
        const uint numericHash = 0x01230456;
        uint namedHash = GtaHash.Joaat("known_mesh");
        string descriptor = Write(dictionary ? "fixture.odd" : "fixture.odr", dictionary
            ? Descriptor($$"""
                gtaDrawable known_mesh
                {
                    {{nativeDrawable}}
                }
                gtaDrawable 0x01230456
                {
                    {{DrawableText("null.sps external_brick 0.75 0.25")}}
                }
                """)
            : Descriptor(nativeDrawable));
        Write("assets/triangle.mesh", Mesh);
        var tiles = new Texture
        {
            Name = "tiles", Width = 4, Height = 4, Format = TextureFormat.DXT1, Levels = 1, Stride = 2,
            Data = [0x12, 0x34, 0x56, 0x78, 0x00, 0xAA, 0x00, 0xAA],
        };
        File.WriteAllBytes(Path.Combine(directory.FullName, "assets", "tiles.dds"), DdsWriter.Write(tiles));

        byte[] resource = GtaIvDrawableOpenFormats.Import(descriptor);
        if (dictionary)
            Assert.Equal(new[] { numericHash, namedHash }.Order(), GtaIvDrawableDictionary.ReadModelHashes(resource));

        string archivePath = Path.Combine(directory.FullName, dictionary ? "local.rpf" : "local.img");
        string resourceName = dictionary ? "fixture.wdd" : "fixture.wdr";
        LegacyArchiveEditPath.Create(archivePath, format);
        LegacyArchiveEditPath.Update(archivePath, null, null, edit => edit.AddFile(resourceName, resource));
        using var archive = LegacyArchive.Open(archivePath);
        var entry = Assert.Single(archive.Entries, item => !item.IsDirectory);
        Assert.True(entry.IsResource);
        byte[] extracted = archive.Extract(entry);
        Assert.Equal(resource, extracted);

        string name = dictionary ? "known_mesh" : "fixture";
        string? ResolveName(uint hash) => hash == namedHash ? name : null;
        var drawables = WftFragment.LoadDrawables(extracted, resourceName, ResolveName);
        var drawable = Assert.Single(drawables, item => item.Name == name);
        var geometry = Assert.Single(drawable.Lods[0]);
        Assert.Equal(new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }, geometry.Positions());
        Assert.All(geometry.Normals()!, normal => Assert.Equal(Vector3.UnitZ, normal));
        Assert.Equal(new[] { Vector2.Zero, Vector2.UnitX, Vector2.UnitY }, geometry.TexCoords());
        Assert.Equal(new ushort[] { 0, 1, 2 }, geometry.Indices);
        Assert.Equal("tiles", Assert.Single(drawable.Shaders).DiffuseTexture);
        var image = Assert.Single(drawable.EmbeddedTextures!.Textures);
        Assert.Equal(tiles.Format, image.Format);
        Assert.Equal(tiles.Data, image.Data);

        // Verify the PC declaration and the physical stream placement before reopening with the model loader.
        var (system, graphics) = Rsc5Resource.ReadSegments(extracted);
        Assert.True(system.Span.IndexOf(new byte[] { 0x59, 0, 0, 0, 0x24, 0, 0, 4,
            0x96, 0x69, 0x99, 0x55, 0x55, 0x55, 0x55, 0x67 }) >= 0);
        Assert.True(graphics.Span.IndexOf(new byte[] { 0x33, 0x22, 0x11, 0xFF }) >= 0);
        Assert.Equal(110u, BinaryPrimitives.ReadUInt32LittleEndian(extracted.AsSpan(4)));

        string exported = Path.Combine(directory.FullName, dictionary ? "export.odd" : "export.odr");
        GtaIvDrawableOpenFormats.Export(exported, extracted, resolveName: ResolveName);
        string exportedText = File.ReadAllText(exported);
        Assert.Contains(@"gta_alpha.sps export\tiles.dds", exportedText);
        Assert.Contains(" 42 65.5", exportedText);
        if (dictionary)
            Assert.Contains("null.sps external_brick 0.75 0.25", exportedText);
        var exportedImage = DdsReader.Read(File.ReadAllBytes(Path.Combine(directory.FullName, "export", "tiles.dds")), "tiles");
        Assert.Equal(tiles.Data, exportedImage.Data);
        Assert.Equal(resource, GtaIvDrawableOpenFormats.Import(exported));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RoundTripsNativeSkeletonHierarchyAndMatrices(bool dictionary)
    {
        string body = DrawableText("gta_default.sps null") + "\nskel assets\\rig.skel";
        string descriptor = Write(dictionary ? "fixture.odd" : "fixture.odr",
            Descriptor(dictionary ? $"gtaDrawable A\n{{\n{body}\n}}\ngtaDrawable B\n{{\n{body}\n}}" : body));
        Write("assets/triangle.mesh", Mesh);
        Write("assets/rig.skel", SkeletonDescriptor);

        byte[] resource = GtaIvDrawableOpenFormats.Import(descriptor);
        string resourceName = dictionary ? "rig.wdd" : "rig.wdr";
        var drawables = WftFragment.LoadDrawables(resource, resourceName);
        Assert.Equal(dictionary ? 2 : 1, drawables.Count);
        foreach (var drawable in drawables)
        {
            var bones = Assert.IsType<Skeleton>(drawable.Skeleton).Bones;
            Assert.Equal(new[] { "base", "hinge", "tip" }, bones.Select(bone => bone.Name));
            Assert.Equal(new[] { -1, 0, 0 }, bones.Select(bone => bone.Parent));
            Assert.Equal(new[] { 20, 5, 14 }, bones.Select(bone => (int)bone.Tag));
            Assert.Equal(new Vector3(2, 1, 0), bones[1].Global.Translation);
            Assert.Equal(new Vector3(4, 1, 0), bones[2].Global.Translation);
        }

        var (system, _) = Rsc5Resource.ReadSegments(resource);
        int root = dictionary ? Offset(system, Offset(system, 0x18)) : 0;
        int header = Offset(system, root + 0x0C);
        if (dictionary)
            Assert.Equal(header, Offset(system, Offset(system, Offset(system, 0x18) + 4) + 0x0C));
        int boneData = Offset(system, header);
        Assert.Equal(3u, Word(system, boneData - 16));
        Assert.Equal(boneData + 0xE0, Offset(system, boneData + 0x0C));
        Assert.Equal(boneData + 0x1C0, Offset(system, boneData + 0xE0 + 8));
        Assert.Equal(boneData, Offset(system, boneData + 0xE0 + 0x10));
        Assert.Equal(GtaHash.Joaat("rig.skel"), Word(system, header + 0x2C));
        int mapping = Offset(system, header + 0x20);
        Assert.Equal(new[] { 0x10005u, 0x2000Eu, 20u }, Enumerable.Range(0, 3).Select(i => Word(system, mapping + i * 4)));
        Assert.Equal(2f, BitConverter.UInt32BitsToSingle(Word(system, Offset(system, header + 0x10) + 64 + 0x30)));
        Assert.Equal(0x7F800001u, Word(system, Offset(system, header + 8) + 0x3C));
        Assert.Equal(0x7F800001u, Word(system, Offset(system, header + 0x0C) + 0x3C));
        Assert.Equal(0, Offset(system, header + 0x30));

        string exported = Path.Combine(directory.FullName, dictionary ? "roundtrip.odd" : "roundtrip.odr");
        GtaIvDrawableOpenFormats.Export(exported, resource);
        string exportedSkeleton = Assert.Single(Directory.EnumerateFiles(Path.Combine(directory.FullName, "roundtrip"), "*.skel"));
        string text = File.ReadAllText(exportedSkeleton);
        Assert.Contains("Flags HaveBoneMappings HaveBoneWorldOrient", text);
        Assert.Contains("Flags LimitRotX Invisible", text);
        Assert.Contains("TransMax 1 2 3", text);
        resource = GtaIvDrawableOpenFormats.Import(exported);
        Assert.All(WftFragment.LoadDrawables(resource, resourceName),
            drawable => Assert.Equal(new Vector3(4, 1, 0), drawable.Skeleton!.Bones[2].Global.Translation));
    }

    [Fact]
    public void RejectsUnknownSkeletonFlags()
    {
        string descriptor = Write("fixture.odr", Descriptor(DrawableText("gta_default.sps null") + "\nskel assets\\rig.skel"));
        Write("assets/rig.skel", SkeletonDescriptor.Replace("HaveBoneMappings", "UnsupportedFlag", StringComparison.Ordinal));
        Assert.Throws<NotSupportedException>(() => GtaIvDrawableOpenFormats.Import(descriptor));
    }

    [Fact]
    public void RoundTripsNativeWeightedMeshAndResolvesItsBonePalette()
    {
        string descriptor = Write("weighted.odr", Descriptor(DrawableText("gta_default.sps null") + "\nskel assets\\rig.skel"));
        Write("assets/rig.skel", SkeletonDescriptor);
        Write("assets/triangle.mesh", WeightedMesh);
        byte[] source = GtaIvDrawableOpenFormats.Import(descriptor);
        var (system, _) = Rsc5Resource.ReadSegments(source);
        Assert.True(system.Span.IndexOf(new byte[] { 0x5F, 0, 0, 0, 0x2C, 0, 0, 6,
            0x96, 0x69, 0x99, 0x55, 0x55, 0x55, 0x55, 0x67 }) >= 0);

        var mesh = Assert.Single(Assert.Single(WftFragment.LoadDrawables(source, "weighted.wdr")).Lods[0]);
        Assert.True(mesh.HasPackedBoneWeights);
        Assert.Equal(new ushort[] { 2, 0, 1 }, mesh.BonePalette.ToArray());
        Assert.Equal(new byte[] { 0, 1, 2, 1 }, mesh.Vertices.AsSpan(mesh.OffsetOf(2), 4).ToArray());
        Assert.Equal(new byte[] { 128, 128, 0, 0 }, mesh.Vertices.AsSpan(mesh.Stride + mesh.OffsetOf(1), 4).ToArray());
        Vector3[] positions = mesh.Positions();
        Assert.True(mesh.ApplyBoneVisibility(positions, [true, false, false]));
        Assert.Equal(new Vector3(0.5f, 0, 0), positions[1]);
        Assert.Equal(Vector3.Zero, positions[2]);

        string exported = Path.Combine(directory.FullName, "roundtrip.odr");
        GtaIvDrawableOpenFormats.Export(exported, source);
        string meshText = File.ReadAllText(Path.Combine(directory.FullName, "roundtrip", "roundtrip_high.mesh"));
        Assert.Contains("Skinned 1", meshText);
        Assert.DoesNotContain("Bounds", meshText);
        Assert.Contains(" / 1 0 0 0 / 2 0 1 0 / 17 34 51 255 / ", meshText);
        byte[] rebuilt = GtaIvDrawableOpenFormats.Import(exported);
        var rebuiltMesh = Assert.Single(Assert.Single(WftFragment.LoadDrawables(rebuilt, "weighted.wdr")).Lods[0]);
        Assert.Equal(mesh.Vertices, rebuiltMesh.Vertices);
        Assert.Equal(mesh.Indices, rebuiltMesh.Indices);
        Assert.Equal(mesh.BonePalette.ToArray(), rebuiltMesh.BonePalette.ToArray());
    }

    [Theory]
    [InlineData("1 0 0 0 / 3 0 1 0")]
    [InlineData("1.01 0 0 0 / 2 0 1 0")]
    public void RefusesSkinnedVertexWithInvalidBoneIndexOrWeight(string invalidInfluences)
    {
        string descriptor = Write("weighted.odr", Descriptor(DrawableText("gta_default.sps null") + "\nskel assets\\rig.skel"));
        Write("assets/rig.skel", SkeletonDescriptor);
        Write("assets/triangle.mesh", WeightedMesh.Replace("1 0 0 0 / 2 0 1 0", invalidInfluences, StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => GtaIvDrawableOpenFormats.Import(descriptor));
    }

    static int Offset(ReadOnlyMemory<byte> bytes, int offset) => (int)(Word(bytes, offset) & 0x0FFFFFFF);
    static uint Word(ReadOnlyMemory<byte> bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.Span[offset..]);

    string Write(string name, string contents)
    {
        string path = Path.Combine(directory.FullName, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
        return path;
    }

    static string Descriptor(string body) => $"Version 110 12\n{{\n{body}\n}}\n";

    static string DrawableText(string shader) => $$"""
        shadinggroup
        {
            Shaders 1
            {
                {{shader}}
            }
        }
        lodgroup
        {
            high 1 assets\triangle.mesh 42 65.5
            med none 100
            low none 200
            vlow none 400
            center 0.5 0.5 0 1
            AABBMin 0 0 0 0
            AABBMax 1 1 0 0
            radius 0.75
        }
        """;

    const string Mesh = """
        Version 11 13
        {
            Skinned 0
            Bounds 1
            {
                0 0 0
            }
            Mtl 0
            {
                Prim 0
                {
                    Idx 3
                    {
                        0 1 2
                    }
                    Verts 3
                    {
                        0 0 0 / 0 0 1 / 17 34 51 255 / 0 0 0 0 / 0 0 / 0 0 / 0 0 / 0 0 / 0 0 / 0 0
                        1 0 0 / 0 0 1 / 17 34 51 255 / 0 0 0 0 / 1 0 / 0 0 / 0 0 / 0 0 / 0 0 / 0 0
                        0 1 0 / 0 0 1 / 17 34 51 255 / 0 0 0 0 / 0 1 / 0 0 / 0 0 / 0 0 / 0 0 / 0 0
                    }
                }
            }
        }
        """;

    const string WeightedMesh = """
        Version 11 13
        {
            Skinned 1
            Mtl 0
            {
                Prim 0
                {
                    Idx 3
                    {
                        0 1 2
                    }
                    Verts 3
                    {
                        0 0 0 / 0 0 1 / 1 0 0 0 / 2 0 1 0 / 17 34 51 255 / 0 0 0 0 / 0 0 / 0 0
                        1 0 0 / 0 0 1 / 0.5 0.5 0 0 / 2 0 1 0 / 17 34 51 255 / 0 0 0 0 / 1 0 / 0 0
                        0 1 0 / 0 0 1 / 1 0 0 0 / 1 0 0 0 / 17 34 51 255 / 0 0 0 0 / 0 1 / 0 0
                    }
                }
            }
        }
        """;

    static string SkeletonBone(string name, int index, int id, int mirror, string position, string flags, string children = "") => $$"""
        bone {{name}}
        {
            Flags {{flags}}
            Index {{index}}
            Id {{id}}
            Mirror {{mirror}}
            LocalOffset {{position}}
            RotationEuler 0 0 0
            RotationQuaternion 0 0 0 1
            Scale 1 1 1
            WorldOffset {{position}}
            Orient 0 0 0
            Sorient 0 0 0
            TransMin -1 -2 -3
            TransMax 1 2 3
            RotMin 0 0 0
            RotMax 1 1 1
            {{children}}
        }
        """;

    static readonly string SkeletonDescriptor = $$"""
        Version 107 11
        {
            NumBones 3
            Flags HaveBoneMappings HaveBoneWorldOrient
            {{SkeletonBone("base", 0, 20, 0, "0 1 0", "", "Children\n{\n" +
                SkeletonBone("hinge", 1, 5, 2, "2 0 0", "LimitRotX Invisible") + "\n" +
                SkeletonBone("tip", 2, 14, 1, "4 0 0", "") + "\n}")}}
        }
        """;

    public void Dispose() => directory.Delete(recursive: true);
}
