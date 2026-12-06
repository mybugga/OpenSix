using System.Numerics;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Tests;

public class WftFragmentTests
{
    [Theory]
    [InlineData(LegacyArchiveFormat.Img3, "img")]
    [InlineData(LegacyArchiveFormat.Rpf2, "rpf")]
    public void ReadsFragmentGeometryAndMaterialsThroughAnEditableArchive(LegacyArchiveFormat format, string extension)
    {
        var folder = Directory.CreateTempSubdirectory("opensix-wft-test-");
        try
        {
            string archivePath = Path.Combine(folder.FullName, "models." + extension);
            byte[] source = WftTestFixture.Create();
            LegacyArchiveEditPath.Create(archivePath, format);
            LegacyArchiveEditPath.Update(archivePath, null, null, edit => edit.AddFile("fixture.wft", source));
            using var archive = LegacyArchive.Open(archivePath);
            var entry = Assert.Single(archive.Entries, entry => !entry.IsDirectory);
            byte[] bytes = archive.Extract(entry);
            Assert.Equal(source, bytes);
            var model = WftFragment.Load(bytes, "fixture.wft");
            Assert.Equal("fragment_fixture", model.Name);
            var mesh = Assert.Single(model.Lods[0]);
            Assert.Single(model.Lods[2]);
            Assert.True(mesh.LayoutMatchesStride());
            Assert.Equal(new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }, mesh.Positions());
            Assert.All(mesh.Normals()!, value => Assert.Equal(Vector3.UnitZ, value));
            Assert.Equal(new[] { Vector2.Zero, Vector2.UnitX, Vector2.UnitY }, mesh.TexCoords());
            Assert.Equal(new ushort[] { 0, 1, 2 }, mesh.Indices);
            Assert.Equal(new ushort[] { 0, 1 }, mesh.BonePalette.ToArray());
            Assert.True(mesh.HasPackedBoneWeights);
            Assert.Equal("tiles", Assert.Single(model.Shaders).DiffuseTexture);
            Assert.Equal(2, model.Skeleton!.Bones.Count);
            var hinge = model.Skeleton.Bones[1];
            Assert.Equal(0, hinge.Parent);
            Assert.Equal(10, hinge.Tag);
            Assert.Equal("hinge_bone", hinge.Name);
            Assert.Equal(new Vector3(2, 0, 0), hinge.Global.Translation);
            Assert.Equal("hinge", Assert.Single(model.FragmentGroups).Name);
            var part = Assert.Single(model.Parts);
            Assert.Equal(0, part.GroupIndex);
            Assert.Equal(hinge.Global, part.Transform);
            Assert.Equal(part.SourceIndex, Assert.Single(model.DamagedParts).SourceIndex);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void ReadsEmbeddedTexturesFromTheFragmentSegments()
    {
        var model = WftFragment.Load(WftTestFixture.Create(embeddedTexture: true), "fixture.wft");
        var texture = Assert.Single(model.EmbeddedTextures!.Textures);
        Assert.Equal("tiles", texture.Name);
        Assert.Equal(TextureFormat.DXT1, texture.Format);
        Assert.Equal(new byte[] { 0, 0xF8, 0, 0, 0, 0, 0, 0 }, texture.Data);
    }

    [Fact]
    public void ReadsTheChildCountIndependentlyFromTheGroupCount()
    {
        var model = WftFragment.Load(WftTestFixture.Create(leadingEmptyChild: true), "fixture.wft");
        Assert.Single(model.FragmentGroups);
        Assert.Equal(1, Assert.Single(model.Parts).SourceIndex);
        Assert.Equal(1, Assert.Single(model.DamagedParts).SourceIndex);
    }

    [Fact]
    public void ReportsTriangleIndicesThatExceedTheVertexBuffer()
    {
        var error = Assert.Throws<InvalidDataException>(() => WftFragment.Load(WftTestFixture.Create(invalidIndex: true), "fixture.wft"));
        Assert.Contains("triangle index", error.Message);
    }
}
