using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Formats.MaxPayne3;
using OpenSix.Core.Hashing;
using OpenSix.Core.Imaging;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public sealed class MaxPayneDrawableOpenFormatsTests : IDisposable
{
    readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("opensix-mp3-odr-");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EmbeddedShaderSamplersRoundTripNativeOtxAndReopenInNestedRpf4(bool dictionary)
    {
        string source = WriteEmbeddedSource(directory.FullName, out var pixels);
        string extension = dictionary ? ".wdd" : ".wdr";
        string modelName = dictionary ? "props" : "sign";
        if (dictionary)
        {
            source = Path.Combine(directory.FullName, modelName + ".odd");
            File.WriteAllText(source, "Version 11 20\r\n{\r\n\tsign.odr\r\n}\r\n");
        }
        byte[] resource = MaxPayneDrawableOpenFormats.Import(source);
        AssertDrawable(resource, modelName + extension);

        string outer = Path.Combine(directory.FullName, "base.rpf");
        string nested = Path.Combine(directory.FullName, "props.rpf");
        LegacyArchiveEditPath.Create(nested, LegacyArchiveFormat.Rpf4);
        LegacyArchiveEditPath.Update(nested, null, null, archive => archive.AddFile(modelName + extension, resource));
        LegacyArchiveEditPath.Create(outer, LegacyArchiveFormat.Rpf4);
        LegacyArchiveEditPath.Update(outer, null, null, archive => archive.AddFile("props.rpf", File.ReadAllBytes(nested)));
        string export = Path.Combine(directory.FullName, "export", Path.GetFileName(source));
        MaxPayneDrawableOpenFormats.Export(export, Extract(Path.Combine(outer, "props.rpf", modelName + extension)), _ => "sign");

        string exportFolder = Path.GetDirectoryName(export)!;
        string odr = dictionary ? Path.Combine(exportFolder, "props", "sign.odr") : export;
        string[] shaderLines = File.ReadAllLines(odr).Select(line => line.Trim()).Where(line => line.StartsWith("DiffuseSampler")).ToArray();
        Assert.Equal([@"DiffuseSampler sign\panel_d.otx", @"DiffuseSampler sign\panel_d.otx", "DiffuseSampler sign_external"], shaderLines);
        string sidecar = Path.Combine(Path.GetDirectoryName(odr)!, "sign", "panel_d.otx");
        Assert.Equal("Version 11 20\r\n{\r\n\tFileName panel_d.dds\r\n\tType Regular\r\n\tPixelFormat A8R8G8B8\r\n\tLevels 1\r\n}\r\n",
            File.ReadAllText(sidecar));
        byte[] rebuilt = MaxPayneDrawableOpenFormats.Import(export);
        Assert.Equal(resource, rebuilt);
        LegacyArchiveEditPath.Update(Path.Combine(outer, "props.rpf"), null, null, archive => archive.AddFile("reimport" + extension, rebuilt));
        AssertDrawable(Extract(Path.Combine(outer, "props.rpf", "reimport" + extension)), "reimport" + extension);

        File.Delete(Path.ChangeExtension(sidecar, ".dds"));
        Assert.Throws<FileNotFoundException>(() => MaxPayneDrawableOpenFormats.Import(export));

        void AssertDrawable(byte[] file, string name)
        {
            var model = Assert.Single(MaxPayneDrawable.LoadAll(file, name));
            var texture = Assert.Single(Assert.IsType<TextureDictionary>(model.EmbeddedTextures).Textures);
            Assert.Equal("panel_d", texture.Name);
            Assert.Equal(pixels, texture.Data);
            Assert.Equal(["panel_d", "panel_d", "sign_external"], model.Shaders.Select(shader => shader.DiffuseTexture));

            var (system, _) = Rsc5Resource.ReadSegments(file);
            uint Word(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(system.Span[offset..]);
            int Pointer(int offset) => (int)(Word(offset) & 0xFFFFFFF);
            int drawable = dictionary ? Pointer(Pointer(0x18)) : 0;
            int group = Pointer(drawable + 8);
            int table = Pointer(Pointer(group + 4) + 0x18);
            int shaders = Pointer(group + 8);
            Assert.Equal(Word(table), Word(Pointer(Pointer(shaders)) + 8));
            Assert.Equal(Word(table), Word(Pointer(Pointer(shaders + 4)) + 8));
            Assert.NotEqual(Word(table), Word(Pointer(Pointer(shaders + 8)) + 8));
        }
    }

    internal static string WriteEmbeddedSource(string path, out byte[] pixels)
    {
        string odr = WriteSource(path);
        // Normalize line ends first: the raw strings take the checkout's line ends (CRLF on a Windows clone, LF elsewhere).
        string descriptor = File.ReadAllText(odr).ReplaceLineEndings("\n")
            .Replace("DiffuseSampler sign_d", @"DiffuseSampler images\panel_d.otx", StringComparison.Ordinal)
            .Replace("    }\n    Skeleton null", """
                        default.sps
                        {
                            DiffuseSampler images\panel_d.otx
                        }
                        gta_default.sps
                        {
                            DiffuseSampler sign_external
                        }
                    }
                    Skeleton null
                """.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        File.WriteAllText(odr, descriptor);
        string images = Path.Combine(path, "images");
        Directory.CreateDirectory(images);
        pixels = Enumerable.Range(0, 64).Select(i => (byte)(i | 128)).ToArray();
        var texture = new Texture { Name = "panel_d", Width = 4, Height = 4, Levels = 1, Stride = 16, Format = TextureFormat.A8R8G8B8, Data = pixels };
        File.WriteAllBytes(Path.Combine(images, "panel_d.dds"), DdsWriter.Write(texture));
        File.WriteAllText(Path.Combine(images, "panel_d.otx"), "Version 11 20\n{\nFileName panel_d.dds\nType Regular\nPixelFormat A8R8G8B8\nLevels 1\n}\n");
        return odr;
    }

    [Fact]
    public void RoundTripsPackedSkinWithNativeSkeletonSidecarsInDrawablesAndDictionaries()
    {
        string source = WriteSkinnedSource(directory.FullName);
        byte[] resource = MaxPayneDrawableOpenFormats.Import(source);
        var drawable = Assert.Single(MaxPayneDrawable.LoadAll(resource, "sign.wdr"));
        var geometry = Assert.Single(drawable.Lods[0]);
        Assert.InRange(Vector3.Distance(new Vector3(192f / 255, 382f / 255, 0), geometry.Positions()[0]), 0, 0.00001f);
        Assert.InRange(Vector3.Distance(new Vector3(4, 0, 0), geometry.Positions()[1]), 0, 0.00001f);
        Assert.Equal(Vector3.UnitY, geometry.Positions()[2]);

        string descriptor = Path.Combine(directory.FullName, "export", "sign.odr");
        MaxPayneDrawableOpenFormats.Export(descriptor, resource);
        string sidecars = Path.Combine(Path.GetDirectoryName(descriptor)!, "sign");
        Assert.Contains(@"Skeleton sign\sign.skel", File.ReadAllText(descriptor));
        string skeleton = File.ReadAllText(Path.Combine(sidecars, "sign.skel"));
        Assert.Contains("Version 11 21", skeleton);
        Assert.Contains("Bone root 10", skeleton);
        Assert.Contains("Children 1", skeleton);
        Assert.Contains("Bone tip 20", skeleton);
        Assert.Contains("MirrorBoneId 10", skeleton);
        Assert.Contains("Flags LIMIT_ROT_Y", skeleton);
        string mesh = File.ReadAllText(Path.Combine(sidecars, "sign_High.mesh"));
        Assert.Contains("Skinned True", mesh);
        Assert.Contains("/ 1 0 1 0 /", mesh);
        Assert.Contains("/ 255 255 255 255 /", mesh);
        Assert.Equal(resource, MaxPayneDrawableOpenFormats.Import(descriptor));

        string odd = Path.Combine(directory.FullName, "characters.odd");
        File.WriteAllText(odd, "Version 11 20\r\n{\r\n\tsign.odr\r\n}\r\n");
        byte[] dictionary = MaxPayneDrawableOpenFormats.Import(odd);
        string exportedOdd = Path.Combine(directory.FullName, "export", "characters.odd");
        MaxPayneDrawableOpenFormats.Export(exportedOdd, dictionary, _ => "sign");
        Assert.Equal(dictionary, MaxPayneDrawableOpenFormats.Import(exportedOdd));
    }

    [Fact]
    public void ExportRejectsBindPosesThatCannotBeRepresentedByTheNativeSkeletonSidecar()
    {
        byte[] resource = MaxPayneDrawableOpenFormats.Import(WriteSkinnedSource(directory.FullName));
        var (system, graphics) = Rsc5Resource.ReadSegments(resource);
        byte[] changed = system.ToArray();
        int skeleton = (int)(BinaryPrimitives.ReadUInt32LittleEndian(changed.AsSpan(0x0C)) & 0x0FFFFFFF);
        int inverse = (int)(BinaryPrimitives.ReadUInt32LittleEndian(changed.AsSpan(skeleton + 0x0C)) & 0x0FFFFFFF);
        BinaryPrimitives.WriteSingleLittleEndian(changed.AsSpan(inverse + 0x30), 8);
        using var output = new MemoryStream();
        output.Write(resource.AsSpan(0, 12));
        using (var compressed = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            compressed.Write(changed);
            compressed.Write(graphics.Span);
        }
        string descriptor = Path.Combine(directory.FullName, "unrepresentable.odr");
        var error = Assert.Throws<NotSupportedException>(() => MaxPayneDrawableOpenFormats.Export(descriptor, output.ToArray()));
        Assert.Contains("sidecar cannot reproduce", error.Message);
        Assert.False(File.Exists(descriptor));
    }

    [Fact]
    public void PreservesEveryAlignedVertexComponentAndKeepsThePackedLod()
    {
        string alignedFolder = Directory.CreateDirectory(Path.Combine(directory.FullName, "aligned")).FullName;
        string source = WriteSource(alignedFolder, aligned: true);
        WriteSource(directory.FullName);
        File.Copy(Path.Combine(directory.FullName, "board.mesh"), Path.Combine(alignedFolder, "packed.mesh"));
        File.WriteAllText(source, File.ReadAllText(source).Replace("board.mesh 19", "packed.mesh 19", StringComparison.Ordinal));

        byte[] resource = MaxPayneDrawableOpenFormats.Import(source);
        var (system, pixels) = Rsc5Resource.ReadSegments(resource);
        int Pointer(int offset) => (int)(BinaryPrimitives.ReadUInt32LittleEndian(system.Span[offset..]) & 0xFFFFFFF);
        int model = Pointer(Pointer(Pointer(0x40)));
        int geometry = Pointer(Pointer(model + 4));
        int vertexBuffer = Pointer(geometry + 0x0C);
        int declaration = Pointer(vertexBuffer + 0x18);
        Assert.Equal((byte)0x40, system.Span[declaration + 4]);
        Assert.Equal((byte)1, system.Span[declaration + 6]);
        Assert.Equal(0x07097007UL, BinaryPrimitives.ReadUInt64LittleEndian(system.Span[(declaration + 8)..]));
        Assert.Equal(0.25f, BinaryPrimitives.ReadSingleLittleEndian(pixels.Span[12..]));
        Assert.Equal(-0.5f, BinaryPrimitives.ReadSingleLittleEndian(pixels.Span[28..]));
        Assert.Equal(0.75f, BinaryPrimitives.ReadSingleLittleEndian(pixels.Span[40..]));
        Assert.Equal(0.125f, BinaryPrimitives.ReadSingleLittleEndian(pixels.Span[44..]));
        Assert.Equal(0xFF402010u, BinaryPrimitives.ReadUInt32LittleEndian(pixels.Span[48..]));
        Assert.All(pixels.Span[52..64].ToArray(), value => Assert.Equal((byte)0, value));

        var modelView = Assert.Single(MaxPayneDrawable.LoadAll(resource, "sign.wdr"));
        Assert.Equal(Vector3.UnitX, Assert.Single(modelView.Lods[0]).Positions()[1]);
        Assert.Equal(Vector2.UnitY, Assert.Single(modelView.Lods[0]).TexCoords()![2]);
        Assert.Equal(Vector3.UnitX, Assert.Single(modelView.Lods[1]).Positions()[1]);

        string descriptor = Path.Combine(directory.FullName, "export", "sign.odr");
        MaxPayneDrawableOpenFormats.Export(descriptor, resource);
        string meshes = Path.Combine(Path.GetDirectoryName(descriptor)!, "sign");
        string high = File.ReadAllText(Path.Combine(meshes, "sign_High.mesh"));
        Assert.Contains("AlignedVertexFormat True", high);
        Assert.Contains("0 0 0 0.25 / 0 0 1 -0.5 / 0 0 0.75 0.125 / 16 32 64 255", high);
        Assert.Contains("AlignedVertexFormat False", File.ReadAllText(Path.Combine(meshes, "sign_Med.mesh")));
        Assert.Equal(resource, MaxPayneDrawableOpenFormats.Import(descriptor));
    }

    [Fact]
    public void RoundTripsNamedAndNumericDictionaryKeysWithSeparateOdrAndMeshSidecars()
    {
        string first = Directory.CreateDirectory(Path.Combine(directory.FullName, "first")).FullName;
        string second = Directory.CreateDirectory(Path.Combine(directory.FullName, "second")).FullName;
        WriteSource(first);
        string secondModel = WriteSource(second);
        const uint numericKey = 0xF3BAD711;
        string numericName = $"0x{numericKey:X8}";
        File.Move(secondModel, Path.Combine(second, numericName + ".odr"));
        string secondMesh = Path.Combine(second, "board.mesh");
        File.WriteAllText(secondMesh, File.ReadAllText(secondMesh).Replace("1 0 0 / 0 0 1", "0.5 0 0 / 0 0 1", StringComparison.Ordinal));
        string source = Path.Combine(directory.FullName, "objects.odd");
        File.WriteAllText(source, $"Version 11 20\r\n{{\r\n\tsecond\\{numericName}.odr\r\n\tfirst\\sign.odr\r\n}}\r\n");

        byte[] dictionary = MaxPayneDrawableOpenFormats.Import(source);
        uint namedKey = GtaHash.Joaat("sign");
        var (system, _) = Rsc5Resource.ReadSegments(dictionary);
        int keys = (int)(BinaryPrimitives.ReadUInt32LittleEndian(system.Span[0x10..]) & 0xFFFFFFF);
        Assert.Equal(new[] { namedKey, numericKey }.Order(), new[]
        {
            BinaryPrimitives.ReadUInt32LittleEndian(system.Span[keys..]),
            BinaryPrimitives.ReadUInt32LittleEndian(system.Span[(keys + 4)..]),
        });
        var models = MaxPayneDrawable.LoadAll(dictionary, "objects.wdd");
        Assert.Equal(2, models.Count);
        Assert.Equal(Vector3.UnitX, models.Single(model => model.Name == $"0x{namedKey:X8}").Lods[0].Single().Positions()[1]);
        Assert.Equal(new Vector3(0.5f, 0, 0), models.Single(model => model.Name == numericName).Lods[0].Single().Positions()[1]);

        string outer = Path.Combine(directory.FullName, "objects.rpf");
        string nested = Path.Combine(directory.FullName, "props.rpf");
        LegacyArchiveEditPath.Create(nested, LegacyArchiveFormat.Rpf4);
        LegacyArchiveEditPath.Update(nested, null, null, archive => archive.AddFile("props.wdd", dictionary));
        LegacyArchiveEditPath.Create(outer, LegacyArchiveFormat.Rpf4);
        LegacyArchiveEditPath.Update(outer, null, null, archive => archive.AddFile("props.rpf", File.ReadAllBytes(nested)));
        string original = Path.Combine(outer, "props.rpf", "props.wdd");
        string output = Path.Combine(directory.FullName, "export", "props.odd");
        MaxPayneDrawableOpenFormats.Export(output, Extract(original), hash => hash == namedKey ? "levels/sign.wdr" : "unrelated");
        string descriptor = File.ReadAllText(output);
        Assert.Contains("props\\sign.odr", descriptor);
        Assert.Contains($"props\\{numericName}.odr", descriptor);
        string exported = Path.GetDirectoryName(output)!;
        Assert.True(File.Exists(Path.Combine(exported, "props", "sign", "sign_High.mesh")));
        Assert.True(File.Exists(Path.Combine(exported, "props", numericName, $"{numericName}_Med.mesh")));
        Assert.Equal(dictionary, MaxPayneDrawableOpenFormats.Import(output));

        File.Copy(Path.Combine(second, numericName + ".odr"), Path.Combine(second, $"0x{namedKey:X8}.odr"));
        File.WriteAllText(source, $"Version 11 20\r\n{{\r\n\tfirst\\sign.odr\r\n\tsecond\\0x{namedKey:X8}.odr\r\n}}\r\n");
        Assert.Contains("repeats drawable key", Assert.Throws<InvalidDataException>(() => MaxPayneDrawableOpenFormats.Import(source)).Message);
        File.WriteAllText(source, "Version 11 20\r\n");
        byte[] empty = MaxPayneDrawableOpenFormats.Import(source);
        string emptyPath = Path.Combine(directory.FullName, "empty.odd");
        MaxPayneDrawableOpenFormats.Export(emptyPath, empty);
        Assert.Equal("Version 11 20\r\n", File.ReadAllText(emptyPath));
    }

    [Fact]
    public void RoundTripsAStaticNativeProfileWithColorsMaterialAndTwoLodsThroughNestedRpf4()
    {
        string source = WriteSource(directory.FullName);
        byte[] original = MaxPayneDrawableOpenFormats.Import(source);
        var (system, graphics) = Rsc5Resource.ReadSegments(original);
        Assert.Equal(0x90u, BinaryPrimitives.ReadUInt32LittleEndian(original.AsSpan(4)));
        Assert.Equal(100f, BinaryPrimitives.ReadSingleLittleEndian(system.Span[0x50..]));
        Assert.Equal(250f, BinaryPrimitives.ReadSingleLittleEndian(system.Span[0x54..]));
        Assert.Equal(0xFF402010u, BinaryPrimitives.ReadUInt32LittleEndian(graphics.Span[24..]));

        string outer = Path.Combine(directory.FullName, "game.rpf");
        string nested = Path.Combine(directory.FullName, "level.rpf");
        LegacyArchiveEditPath.Create(nested, LegacyArchiveFormat.Rpf4);
        LegacyArchiveEditPath.Update(nested, null, null, archive => archive.AddFile("sign.wdr", original));
        LegacyArchiveEditPath.Create(outer, LegacyArchiveFormat.Rpf4);
        LegacyArchiveEditPath.Update(outer, null, null, archive => archive.AddFile("level.rpf", File.ReadAllBytes(nested)));
        string stored = Path.Combine(outer, "level.rpf", "sign.wdr");
        byte[] bytes = Extract(stored);
        var model = Assert.Single(MaxPayneDrawable.LoadAll(bytes, "sign.wdr"));
        Assert.Equal("sign_d", Assert.Single(model.Shaders).DiffuseTexture);
        Assert.Equal(Vector3.UnitX, Assert.Single(model.Lods[0]).Positions()[1]);
        Assert.Equal(Vector2.UnitY, Assert.Single(model.Lods[1]).TexCoords()![2]);

        string exported = Path.Combine(directory.FullName, "export", "restored.odr");
        MaxPayneDrawableOpenFormats.Export(exported, bytes);
        string odr = File.ReadAllText(exported);
        Assert.Contains("Version 11 20\r\n", odr);
        Assert.Contains("DiffuseSampler sign_d", odr);
        Assert.Contains("AmbientLightingParams 0.25 0.5 0.75", odr);
        Assert.Contains("restored\\restored_High.mesh 17", odr);
        string mesh = File.ReadAllText(Path.Combine(Path.GetDirectoryName(exported)!, "restored", "restored_High.mesh"));
        Assert.Contains("Version 11 21\r\n", mesh);
        Assert.Contains("AlignedVertexFormat False", mesh);
        Assert.Contains("16 32 64 255", mesh);
        byte[] reimported = MaxPayneDrawableOpenFormats.Import(exported);
        Assert.Equal(original, reimported);

        LegacyArchiveEditPath.Update(Path.Combine(outer, "level.rpf"), null, null,
            archive => archive.AddFile("new.wdr", reimported));
        Assert.Equal(original, Extract(Path.Combine(outer, "level.rpf", "new.wdr")));
        Assert.Equal(original, Extract(stored));
    }

    [Fact]
    public void RejectsUnsupportedOrBrokenBundlesBeforeProducingResourceBytes()
    {
        string source = WriteSource(directory.FullName);
        byte[] supported = MaxPayneDrawableOpenFormats.Import(source);
        string mesh = Path.Combine(directory.FullName, "board.mesh");
        string meshText = File.ReadAllText(mesh);
        File.WriteAllText(mesh, meshText.Replace("AlignedVertexFormat False", "AlignedVertexFormat True", StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => MaxPayneDrawableOpenFormats.Import(source));
        File.WriteAllText(mesh, meshText.Replace("0 1 2", "0 1 3", StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => MaxPayneDrawableOpenFormats.Import(source));
        File.Delete(mesh);
        Assert.Throws<FileNotFoundException>(() => MaxPayneDrawableOpenFormats.Import(source));

        var (system, graphics) = Rsc5Resource.ReadSegments(supported);
        byte[] locked = system.ToArray();
        int Pointer(int offset) => (int)(BinaryPrimitives.ReadUInt32LittleEndian(locked.AsSpan(offset)) & 0xFFFFFFF);
        int model = Pointer(Pointer(Pointer(0x40)));
        int geometry = Pointer(Pointer(model + 4));
        BinaryPrimitives.WriteUInt32LittleEndian(locked.AsSpan(geometry + 0x30), 0);
        using var file = new MemoryStream();
        file.Write(supported.AsSpan(0, 12));
        using (var compressed = new ZLibStream(file, CompressionLevel.Optimal, leaveOpen: true))
        {
            compressed.Write(locked);
            compressed.Write(graphics.Span);
        }
        var error = Assert.Throws<NotSupportedException>(() => MaxPayneDrawableOpenFormats.Export(
            Path.Combine(directory.FullName, "unsupported.odr"), file.ToArray()));
        Assert.Contains("protected geometry", error.Message);
        Assert.False(File.Exists(Path.Combine(directory.FullName, "unsupported.odr")));
    }

    static byte[] Extract(string path) => LegacyPath.Extract(path, file => LegacyArchive.Open(file));

    internal static string WriteSource(string path, bool aligned = false)
    {
        string descriptor = Path.Combine(path, "sign.odr");
        File.WriteAllText(descriptor, """
            Version 11 20
            {
                Shaders
                {
                    custom_default.sps
                    {
                        DiffuseSampler sign_d
                        AmbientLightingParams 0.25 0.5 0.75
                    }
                }
                Skeleton null
                LodGroup
                {
                    Center 0.5 0.5 0 0
                    AABBMin 0 0 0 0
                    AABBMax 1 1 0 0
                    Radius 0.70710677
                    High 100
                    {
                        board.mesh 17
                    }
                    Med 250
                    {
                        board.mesh 19
                    }
                    Low 350
                    Vlow 400
                }
                Light null
            }
            """);
        string mesh = """
            Version 11 21
            {
                Locked False
                Skinned False
                Bounds
                {
                    Aabb
                    {
                        Min 0 0 0
                        Max 1 1 0
                    }
                    Aabb
                    {
                        Min 0 0 0
                        Max 1 1 0
                    }
                }
                Geometries
                {
                    Geometry
                    {
                        ShaderIndex 0
                        AlignedVertexFormat False
                        Indices 3
                        {
                            0 1 2
                        }
                        Vertices 3
                        {
                            0 0 0 / 0 0 1 / 16 32 64 255 / 0 0
                            1 0 0 / 0 0 1 / 32 64 128 255 / 1 0
                            0 1 0 / 0 0 1 / 64 128 255 255 / 0 1
                        }
                    }
                }
            }
            """;
        if (aligned)
            mesh = mesh.Replace("AlignedVertexFormat False", "AlignedVertexFormat True", StringComparison.Ordinal)
                .Replace("0 0 0 / 0 0 1 / 16 32 64 255 / 0 0", "0 0 0 0.25 / 0 0 1 -0.5 / 0 0 0.75 0.125 / 16 32 64 255", StringComparison.Ordinal)
                .Replace("1 0 0 / 0 0 1 / 32 64 128 255 / 1 0", "1 0 0 1 / 0 0 1 0 / 1 0 0 1 / 32 64 128 255", StringComparison.Ordinal)
                .Replace("0 1 0 / 0 0 1 / 64 128 255 255 / 0 1", "0 1 0 1 / 0 0 1 0 / 0 1 0 1 / 64 128 255 255", StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(path, "board.mesh"), mesh);
        return descriptor;
    }

    internal static string WriteSkinnedSource(string path)
    {
        string descriptor = WriteSource(path);
        File.WriteAllText(descriptor, File.ReadAllText(descriptor).Replace("Skeleton null", "Skeleton rig.skel", StringComparison.Ordinal));
        string mesh = Path.Combine(path, "board.mesh");
        string text = File.ReadAllText(mesh).Replace("Skinned False", "Skinned True", StringComparison.Ordinal)
            .Replace("0 0 0 / 0 0 1 / 16 32 64 255", "0 0 0 / 0.75 0.25 0 0 / 1 0 1 0 / 0 0 1 / 16 32 64 255", StringComparison.Ordinal)
            .Replace("1 0 0 / 0 0 1 / 32 64 128 255", "1 0 0 / 0 0 1 0 / 1 1 0 1 / 0 0 1 / 32 64 128 255", StringComparison.Ordinal)
            .Replace("0 1 0 / 0 0 1 / 64 128 255 255", "0 1 0 / 1 0 0 0 / 255 255 255 255 / 0 0 1 / 64 128 255 255", StringComparison.Ordinal);
        File.WriteAllText(mesh, text);
        File.WriteAllText(Path.Combine(path, "rig.skel"), """
            Version 11 21
            {
                NumBones 2
                AuthoredOrientation True
                Bone root 10
                {
                    MirrorBoneId 20
                    Flags LOCK_TRANS_X
                    LocalOffset 4 0 0
                    RotationEuler 0 0 0
                    RotationQuaternion 0 0 0 1
                    Scale 1 1 1
                    WorldOffset 1 0 0
                    Orient 0 0 0.1
                    Sorient 0 0 -0.1
                    TransMin 0 0 0
                    TransMax 0 0 0
                    RotMin 0 0 0
                    RotMax 0 0 0
                    Children 1
                    {
                        Bone tip 20
                        {
                            MirrorBoneId 10
                            Flags LIMIT_ROT_Y
                            LocalOffset 0 2 0
                            RotationEuler 0 0 0
                            RotationQuaternion 0 0 0 1
                            Scale 1 1 1
                            WorldOffset 4 0 0
                            Orient 0 0 0
                            Sorient 0 0 0
                            TransMin 0 0 0
                            TransMax 0 0 0
                            RotMin 0 0 0
                            RotMax 0 0 0
                        }
                    }
                }
            }
            """);
        return descriptor;
    }

    public void Dispose() => directory.Delete(recursive: true);
}
