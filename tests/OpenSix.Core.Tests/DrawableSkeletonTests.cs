using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Crypto;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public class DrawableSkeletonTests
{
    static readonly DrawableSkeleton Skeleton = new(
    [
        new("SKEL_ROOT", 0, -1, 0, 0x0007, new Vector4(0, 0, 0, 1), Vector3.Zero, Vector3.One),
        new("SKEL_Spine", 0x5C01, 0, 1, 0x0077, new Vector4(0, 0, 0.70710677f, 0.70710677f), new Vector3(0, 0, 1), Vector3.One),
        new("SKEL_L_Hand", 0x49D9, 1, 3, 0x0888, new Vector4(0.5f, 0.5f, 0.5f, 0.5f), new Vector3(0.25f, 0, 0), new Vector3(1, 2, 0.5f)),
        new("SKEL_R_Hand", 0xDEAD, 1, 2, 0x0F00, new Vector4(0, 0, 0, 1), new Vector3(-0.25f, 0, 0), Vector3.One),
        new("Prop_Root", 0x1234, 0, 4, 0, new Vector4(0, 0, 0, 1), new Vector3(0, 1, 0), Vector3.One),
    ], uint.MaxValue);

    static DrawableSkeleton SkeletonWithCrc => Skeleton with { DataCrc = DrawableSkeleton.ComputeDataCrc(Skeleton.Bones) };

    [Fact]
    public void SkinnedDrawableRoundTripsThroughBinaryAndOpenFormats()
    {
        var source = SkinnedDrawable(SkeletonWithCrc);
        byte[] binary = LegacyDrawableWriter.Write(source, protectMesh: false);
        var read = LegacyDrawableReader.Read(binary, "skinned");
        Assert.True(read.Skeleton!.ContentEquals(source.Skeleton!));
        Assert.True(read.Joints!.ContentEquals(source.Joints!));
        var model = read.Lods[0].Models[0];
        Assert.True(model.Skinned);
        Assert.Equal(5, model.BoneCount);
        Assert.Equal(source.Lods[0].Models[0].Geometries[0].Vertices, model.Geometries[0].Vertices);
        Assert.Equal(new ushort[] { 2, 3 }, model.Geometries[0].BoneIds);
        Assert.Equal(4, read.Lods[0].Models[1].Flags);

        string root = Directory.CreateTempSubdirectory("opensix-skinned-odr-").FullName;
        try
        {
            string descriptor = Path.Combine(root, "skinned.odr");
            DrawableOpenFormats.Export(binary, "skinned.ydr", descriptor);
            string skel = File.ReadAllText(Path.Combine(root, "skinned_meshes", "skinned.skel"));
            Assert.StartsWith("Version 165 30\r\n{\r\n\tDataCRC ", skel);
            Assert.Contains("\tNumBones 5\r\n\tBone SKEL_ROOT 0\r\n\t{\r\n\t\tMirrorBoneId 0\r\n\t\tFlags ROT_X ROT_Y ROT_Z\r\n", skel);
            Assert.Contains("\t\tChildren 2\r\n", skel);
            Assert.Contains("\t\t\t\t\t\tMirrorBoneId 57005\r\n\t\t\t\t\t\tFlags LIMIT_ROTATION LIMIT_TRANSLATION LIMIT_SCALE\r\n", skel);
            Assert.Contains("\t\t\t\t\tScale 1 2 0.5\r\n", skel);
            string odr = File.ReadAllText(descriptor);
            Assert.Contains("\tSkeleton skinned_meshes\\skinned.skel\r\n", odr);
            Assert.Contains("\tJoints skinned_meshes\\skinned.joints\r\n", odr);
            string mesh = File.ReadAllText(Path.Combine(root, "skinned_meshes", "skinned_high_0.mesh"));
            Assert.Contains("\tSkinned True\r\n\tBoneCount 5\r\n", mesh);
            Assert.Contains("\t\t\tFlags FLAG_COMPACT_BONE_MAPPING\r\n\t\t\tVertexDeclaration S1E9F420D\r\n", mesh);
            // Weights are fractions of 255 and indices name skeleton bones rather than mapping slots.
            Assert.Contains(" / 1 0 0 0 / 2 3 2 2 / ", mesh);
            Assert.Contains(" / 0.5019608 0.49803922 0 0 / 2 3 2 2 / ", mesh);
            Assert.Contains("\tRotationLimits 1\r\n", File.ReadAllText(Path.Combine(root, "skinned_meshes", "skinned.joints")));

            Assert.Equal(binary, DrawableOpenFormats.Import(descriptor));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SkeletonDerivedDataFollowsTheNativeImporter()
    {
        byte[] binary = LegacyDrawableWriter.Write(SkinnedDrawable(Skeleton), protectMesh: false);
        var resource = Rsc7Resource.Load(binary);
        var drawable = resource.Resolve(0x50000000, 0xD0);
        ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(drawable[0x18..]);
        var header = resource.Resolve(pointer, 0x70);
        Assert.Equal(5, BinaryPrimitives.ReadUInt16LittleEndian(header[0x5E..]));
        Assert.Equal(11, BinaryPrimitives.ReadUInt16LittleEndian(header[0x18..]));
        Assert.Equal(5, BinaryPrimitives.ReadUInt16LittleEndian(header[0x1A..]));
        Assert.Equal(1, header[0x1F]);
        // An unset data CRC is recomputed from the bones.
        Assert.Equal(DrawableSkeleton.ComputeDataCrc(Skeleton.Bones), BinaryPrimitives.ReadUInt32LittleEndian(header[0x58..]));

        // Root children (1, 4) then the children of 1 (2, 3), each padded to four pairs with the last child.
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(header[0x60..]);
        var quads = resource.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(header[0x40..]), count * 2).ToArray();
        Assert.Equal(new ushort[] { 1, 0, 4, 0, 4, 0, 4, 0, 2, 1, 3, 1, 3, 1, 3, 1 },
            Enumerable.Range(0, count).Select(index => BinaryPrimitives.ReadUInt16LittleEndian(quads.AsSpan(index * 2))).ToArray());

        var bones = resource.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(header[0x20..]), 5 * 0x50);
        Assert.Equal(0x1007, BinaryPrimitives.ReadUInt16LittleEndian(bones[0x40..]));
        Assert.Equal(4, BinaryPrimitives.ReadInt16LittleEndian(bones[(0x50 + 0x30)..]));
        Assert.Equal(3, BinaryPrimitives.ReadInt16LittleEndian(bones[(0xA0 + 0x30)..]));
        Assert.Equal(-1, BinaryPrimitives.ReadInt16LittleEndian(bones[(0xF0 + 0x30)..]));
        Assert.Equal(1f, BinaryPrimitives.ReadSingleLittleEndian(bones[(0xA0 + 0x2C)..]));

        // The inverse world transform of the spine undoes its rotation and offset.
        var inverse = resource.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(header[0x28..]) + 64, 64);
        Assert.Equal(-1f, BinaryPrimitives.ReadSingleLittleEndian(inverse[0x38..]), 5);
    }

    [Fact]
    public void DictionaryMembersShareOneSkeletonOnlyWhenTheyMatch()
    {
        var first = SkinnedDrawable(SkeletonWithCrc) with { Name = "0x00000001" };
        var different = SkeletonWithCrc with { Bones = [.. Skeleton.Bones.Take(4)] };
        string root = Directory.CreateTempSubdirectory("opensix-skinned-odd-").FullName;
        try
        {
            string shared = Path.Combine(root, "shared", "peds.odd");
            byte[] same = LegacyDrawableWriter.WriteDictionary([new(1, first), new(2, first with { Name = "0x00000002" })], false);
            DrawableOpenFormats.Export(same, "peds.ydd", shared);
            Assert.Equal(["peds.skel"], Directory.GetFiles(Path.Combine(root, "shared", "peds_models"), "*.skel").Select(Path.GetFileName));
            Assert.Contains("\tSkeleton peds.skel\r\n", File.ReadAllText(Path.Combine(root, "shared", "peds_models", "0x00000001.odr")));
            Assert.Equal(same, DrawableOpenFormats.Import(shared));

            string separate = Path.Combine(root, "separate", "peds.odd");
            byte[] mixed = LegacyDrawableWriter.WriteDictionary(
                [new(1, first), new(2, RigidDrawable(different))], false);
            DrawableOpenFormats.Export(mixed, "peds.ydd", separate);
            Assert.Equal(["0x00000001.skel", "0x00000002.skel"],
                Directory.GetFiles(Path.Combine(root, "separate", "peds_models"), "*.skel").Select(Path.GetFileName).Order());
            Assert.Equal(mixed, DrawableOpenFormats.Import(separate));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("NumBones 3", "NumBones does not match")]
    [InlineData("MirrorBoneId 9", "Unknown mirror bone")]
    [InlineData("Flags ROT_W", "Unknown bone flag")]
    public void SkeletonTextReportsInvalidBones(string replacement, string message)
    {
        string root = Directory.CreateTempSubdirectory("opensix-skel-").FullName;
        try
        {
            string path = Path.Combine(root, "bad.skel");
            string text = DrawableSkeletonText.Describe(Skeleton with { Bones = [Skeleton.Bones[0], Skeleton.Bones[1] with { Mirror = 1 }] });
            text = replacement.StartsWith("NumBones") ? text.Replace("NumBones 2", replacement)
                : replacement.StartsWith("Mirror") ? text.Replace("MirrorBoneId 23553", replacement)
                : text.Replace("Flags ROT_X ROT_Y ROT_Z\r\n", replacement + "\r\n");
            File.WriteAllText(path, text);
            var error = Assert.Throws<InvalidDataException>(() => DrawableSkeletonText.Read(path));
            Assert.Contains(message, error.Message);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SkeletonOutOfHierarchyOrderIsRefusedBeforeExport()
    {
        var shuffled = Skeleton with { Bones = [Skeleton.Bones[0], Skeleton.Bones[4] with { Parent = 0 }, Skeleton.Bones[2] with { Parent = 3 }, Skeleton.Bones[1]] };
        Assert.Throws<InvalidDataException>(() => LegacyDrawableWriter.Write(RigidDrawable(shuffled), false));
    }

    /// <summary>Round-trips stock skinned peds, with and without skeletons, when the Legacy game and its keys are installed.</summary>
    [Fact]
    public void StockSkinnedDrawablesRoundTripWhenTheGameIsInstalled()
    {
        string game = Environment.GetEnvironmentVariable("OPENSIX_GTAV_LEGACY") ?? "";
        string[][] samples =
        [
            [@"models\cdimages\componentpeds_ig.rpf", "ig_abigail.ydd"],
            [@"models\cdimages\componentpeds_s_m_y.rpf", "s_m_y_cop_01.ydd"],
        ];
        if (!File.Exists(Path.Combine(game, "x64e.rpf")) || !Directory.Exists(GtaVKeys.DefaultDirectory))
            return;
        var keys = GtaVKeys.LoadFromDirectory(GtaVKeys.DefaultDirectory);
        using var archive = Rpf7Archive.Open(Path.Combine(game, "x64e.rpf"), keys);
        foreach (string[] parts in samples)
        {
            byte[] bytes = Extract(archive, parts);
            string root = Directory.CreateTempSubdirectory("opensix-stock-skinned-").FullName;
            try
            {
                string name = parts[^1];
                bool dictionary = name.EndsWith(".ydd");
                string descriptor = Path.Combine(root, Path.ChangeExtension(name, dictionary ? ".odd" : ".odr"));
                DrawableOpenFormats.Export(bytes, name, descriptor);
                byte[] rebuilt = DrawableOpenFormats.Import(descriptor);
                var before = dictionary ? LegacyDrawableReader.ReadDictionary(bytes).Select(entry => entry.Drawable).ToArray() : [LegacyDrawableReader.Read(bytes, name)];
                var after = dictionary ? LegacyDrawableReader.ReadDictionary(rebuilt).Select(entry => entry.Drawable).ToArray() : [LegacyDrawableReader.Read(rebuilt, name)];
                Assert.Equal(before.Length, after.Length);
                for (int index = 0; index < before.Length; index++)
                {
                    Assert.Equal(before[index].Skeleton == null, after[index].Skeleton == null);
                    if (before[index].Skeleton != null)
                        Assert.True(before[index].Skeleton!.ContentEquals(after[index].Skeleton!));
                    var geometriesBefore = before[index].Lods.SelectMany(lod => lod.Models).SelectMany(model => model.Geometries).ToArray();
                    var geometriesAfter = after[index].Lods.SelectMany(lod => lod.Models).SelectMany(model => model.Geometries).ToArray();
                    Assert.Equal(geometriesBefore.Length, geometriesAfter.Length);
                    for (int geometry = 0; geometry < geometriesBefore.Length; geometry++)
                    {
                        Assert.Equal(geometriesBefore[geometry].Vertices, geometriesAfter[geometry].Vertices);
                        Assert.Equal(geometriesBefore[geometry].Indices, geometriesAfter[geometry].Indices);
                        Assert.Equal(geometriesBefore[geometry].BoneIds, geometriesAfter[geometry].BoneIds);
                    }
                }
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        static byte[] Extract(Rpf7Archive archive, string[] path)
        {
            if (path.Length == 1)
                return archive.Extract((Rpf7ResourceFile)archive.Find(path[0])!);
            using var nested = archive.OpenNested((Rpf7BinaryFile)archive.Find(path[0])!);
            return Extract(nested, path[1..]);
        }
    }

    static StaticDrawable SkinnedDrawable(DrawableSkeleton skeleton)
    {
        var definition = StaticDrawableFormats.Default;
        var layout = StaticDrawableFormats.FindLayout("S1E9F420D")!;
        var vertices = new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }.Select((position, index) =>
            new StaticDrawableVertex(position, Vector3.UnitZ, 0xFF8040C0)
            {
                Texcoord = new Vector2(position.X, position.Y),
                BlendWeights = index == 1 ? 0x00007F80u : 0x000000FFu,
                BlendIndices = 0x00000100,
            }).ToArray();
        var skinned = new StaticDrawableGeometry(0, vertices, [0, 1, 2]) { Layout = layout, BoneIds = [2, 3] };
        var bounds = new StaticDrawableBounds(Vector3.Zero, new Vector3(1, 1, 0));
        var rigid = RigidDrawable(skeleton).Lods[0].Models[0] with { Flags = 4 };
        return new StaticDrawable("skinned", new Vector3(0.5f, 0.5f, 0), 1, new Vector4(bounds.Min, float.NaN), new Vector4(bounds.Max, float.NaN),
            [Shader(definition)],
            [
                new(100, [new StaticDrawableModel(0, 0xFF, [bounds], [skinned]) { Skinned = true, BoneCount = (byte)skeleton.Bones.Count }, rigid]),
                new(100, []), new(100, []), new(100, []),
            ])
        {
            Skeleton = skeleton,
            Joints = new DrawableJoints([new DrawableRotationLimit(0x5C01, new Vector4(0, 0, 0, 1), new Vector4(0.5f, -0.5f, 0.25f, 0))],
                null, [new DrawableLimitRange(0x49D9, new Vector3(0.5f), new Vector3(2))]),
        };
    }

    static StaticDrawable RigidDrawable(DrawableSkeleton skeleton)
    {
        var definition = StaticDrawableFormats.Default;
        var vertices = new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }.Select(position =>
            new StaticDrawableVertex(position, Vector3.UnitZ, uint.MaxValue) { Texcoord = new Vector2(position.X, position.Y) }).ToArray();
        var geometry = new StaticDrawableGeometry(0, vertices, [0, 1, 2]) { Layout = definition.Layout };
        var bounds = new StaticDrawableBounds(Vector3.Zero, new Vector3(1, 1, 0));
        return new StaticDrawable("0x00000002", new Vector3(0.5f, 0.5f, 0), 1, new Vector4(bounds.Min, float.NaN), new Vector4(bounds.Max, float.NaN),
            [Shader(definition)], [new(100, [new StaticDrawableModel(1, 0xFF, [bounds], [geometry])]), new(100, []), new(100, []), new(100, [])])
        {
            Skeleton = skeleton,
        };
    }

    static StaticDrawableShader Shader(StaticDrawableShaderDefinition definition) => new(definition, definition.Parameters.Select(parameter =>
        parameter.IsSampler ? new StaticDrawableShaderValue(default, new StaticDrawableTextureReference("diffuse"))
            : new StaticDrawableShaderValue(parameter.DefaultValue ?? Vector4.Zero)).ToArray());
}
