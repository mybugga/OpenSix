using System.Numerics;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Hashing;
using static OpenSix.Core.Formats.GtaIv.WadOpenFormats;

namespace OpenSix.Core.Tests;

public sealed class IvMapMaterialAnimationTests
{
    [Fact]
    public void LoadsOnlyTheMatchingMaterialClipAndStepsItsAffineUvRows()
    {
        var directory = Directory.CreateTempSubdirectory("opensix-map-uv-animation-");
        try
        {
            CreateGame(directory.FullName);
            var item = Assert.Single(IvMapAnimation.LoadCatalog(directory.FullName, IvMapAnimation.Episodes[1]));
            using var archive = LegacyArchive.Open(item.ArchivePath);
            var preview = IvMapAnimation.LoadPreview(archive, item);
            Assert.Null(preview.ObjectAnimation);
            Assert.Equal("poster_uv_0001", preview.Animation.Name);
            Assert.Equal(2, preview.Model.Shaders.Count);
            var material = Assert.Single(preview.MaterialAnimations);
            Assert.Equal(1, material.ShaderIndex);
            Assert.Equal(Matrix3x2.Identity, material.Sample(0.19f));
            var changed = material.Sample((double)preview.Animation.Duration / preview.Animation.FrameCount);
            Assert.Equal(new Vector2(0.25f, 0.75f), Vector2.Transform(Vector2.Zero, changed));
            Assert.Equal(new Vector2(0.25f, -0.25f), Vector2.Transform(Vector2.UnitX, changed));
            Assert.Equal(new Vector2(1.25f, 0.75f), Vector2.Transform(Vector2.UnitY, changed));
            Assert.Equal(changed, material.Sample(preview.Animation.Duration));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    internal static void CreateGame(string root)
    {
        string ide = Path.Combine(root, "TLAD", "pc", "data", "maps", "animated_material.ide");
        Directory.CreateDirectory(Path.GetDirectoryName(ide)!);
        File.WriteAllText(Path.Combine(root, "TLAD", "content.dat"), "IDE TLAD/pc/data/maps/animated_material.ide\n");
        File.WriteAllText(ide, "anim\nposter, own, posterior, 100, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 2, null\nend\n");

        string archivePath = Path.ChangeExtension(ide, ".img");
        LegacyArchiveEditPath.Create(archivePath, LegacyArchiveFormat.Img3);
        LegacyArchiveEditPath.Update(archivePath, null, null, archive =>
        {
            archive.AddFile("poster.wdr", CreateMaterialDrawable());
            archive.AddFile("posterior.wad", WadResourceWriter.Write(
                [CreateMaterialClip("poster", 1), CreateMaterialClip("different", 0), CreateMaterialClip("poster", 9)]));
            return archive.AddFile("own.wtd", WtdTestFixture.Create(compressed: true));
        });
    }

    internal static byte[] CreateMaterialDrawable(float x = 0)
    {
        var drawable = WadActorAnimationTests.CreateActorDefinition("tiles", x, includeSkeleton: false);
        var lod = drawable.Lods[0];
        var model = lod.Models[0];
        var geometry = model.Geometries[0] with { BonePalette = [] };
        var other = geometry with
        {
            Material = 1,
            Vertices = geometry.Vertices.Select(vertex => vertex with { Position = vertex.Position + new Vector3(2, 0, 0) }).ToArray(),
        };
        drawable = drawable with
        {
            Max = drawable.Max + new Vector4(2, 0, 0, 0),
            Radius = 3,
            Shaders = [drawable.Shaders[0], drawable.Shaders[0]],
        };
        drawable.Lods[0] = lod with { Models = [model with { SkinBoneCount = 0, Geometries = [geometry, other] }] };
        return GtaIvDrawableResourceWriter.Write([drawable], dictionary: false);
    }

    internal static ImportedAnimation CreateMaterialClip(string modelName, int index, float offset = 0.25f)
    {
        return new(FormattableString.Invariant($"{modelName}_uv_{index:D4}"), GtaHash.JoaatUtf16(modelName) + (uint)index + 1,
            3, 2, 0.6f, 0, 0, 0, [3],
            [
                new(130, 0, 0, [Raw(1, 0, 0, 0, 1, offset, 0, 1, offset)]),
                new(131, 0, 0, [Raw(0, 1, 0, -1, 0, 0.75f, -1, 0, 0.75f)]),
            ]);

        static ImportedFrames Raw(params float[] values) => new(0, [new(0, false, 3, values.Select(BitConverter.SingleToUInt32Bits).ToArray())]);
    }
}
