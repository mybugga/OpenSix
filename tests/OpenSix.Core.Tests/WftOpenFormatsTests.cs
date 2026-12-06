using System.IO;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Tests;

public class WftOpenFormatsTests
{
    [Theory]
    [InlineData(LegacyArchiveFormat.Img3, "img", false)]
    [InlineData(LegacyArchiveFormat.Rpf2, "rpf", true)]
    public void SavesIvOpenFormatsSidecarsFromAnArchive(LegacyArchiveFormat format, string extension, bool embeddedTexture)
    {
        var root = Directory.CreateTempSubdirectory("opensix-oft-");
        try
        {
            string archivePath = Path.Combine(root.FullName, "models." + extension);
            LegacyArchiveEditPath.Create(archivePath, format);
            LegacyArchiveEditPath.Update(archivePath, null, null, edit =>
                edit.AddFile("fixture.wft", WftTestFixture.Create(embeddedTexture: embeddedTexture, openFormatsData: true)));
            using var archive = LegacyArchive.Open(archivePath);
            byte[] source = archive.Extract(Assert.Single(archive.Entries, entry => !entry.IsDirectory));
            string path = Path.Combine(root.FullName, "export.oft");
            WftOpenFormats.Export(path, source);

            string descriptor = File.ReadAllText(path);
            Assert.StartsWith("Version 112 2\r\n{\r\n", descriptor);
            Assert.Contains("CenterOfMass 0.5 0 0 0", descriptor);
            Assert.Contains("gravityFactor 1", descriptor);
            Assert.Contains("buoyancyFactor 0.25", descriptor);
            Assert.Contains("group hinge", descriptor);
            Assert.Contains("child export\\hinge_0.child export\\hinge_Damaged_0.child", descriptor);
            Assert.Contains("gta_default.sps " + (embeddedTexture ? "export\\tiles.dds" : "tiles"), descriptor);
            Assert.Contains("high 1 export\\export_high.mesh 0 50", descriptor);
            Assert.Contains("med none 0", descriptor);
            Assert.Contains("low 1 export\\export_low.mesh 0 100", descriptor);
            Assert.Contains("f8 [Temporarily|Unknown]", descriptor);

            string sidecars = Path.Combine(root.FullName, "export");
            string skeleton = File.ReadAllText(Path.Combine(sidecars, "export.skel"));
            Assert.StartsWith("Version 107 11\r\n", skeleton);
            Assert.Contains("bone base", skeleton);
            Assert.Contains("bone hinge_bone\r\n", skeleton);
            Assert.Contains("LocalOffset 2 0 0 0", skeleton);
            string mesh = File.ReadAllText(Path.Combine(sidecars, "export_high.mesh"));
            Assert.StartsWith("Version 11 13\r\n", mesh);
            Assert.Contains("Bounds 1", mesh);
            Assert.Contains("Mtl 0", mesh);
            Assert.Contains("Prim 0", mesh);
            Assert.Contains("Idx 3\r\n\t\t\t{\r\n\t\t\t\t0 1 2", mesh);
            Assert.Contains("Verts 3", mesh);
            var vertex = mesh.Split("\r\n").Where(line => line.Contains(" / ")).Select(line => line.Trim()).ToArray();
            Assert.Equal(3, vertex.Length);
            Assert.All(vertex, line => Assert.Equal(10, line.Split(" / ").Length));
            Assert.Equal("17 34 51 255", vertex[0].Split(" / ")[2]);
            Assert.Equal("1 0", vertex[1].Split(" / ")[4]);
            Assert.Equal("0 1", vertex[2].Split(" / ")[4]);
            string child = File.ReadAllText(Path.Combine(sidecars, "hinge_0.child"));
            Assert.StartsWith("Version 112 2\r\n", child);
            Assert.Contains("hinge_0\\hinge_0_high.mesh", child);
            Assert.Contains("boundTransform", child);
            Assert.Contains("Type BoundSphere", child);
            Assert.Contains("Radius 0.25", child);
            Assert.Contains("Material 1 2 3", child);
            Assert.Contains("empty", File.ReadAllText(Path.Combine(sidecars, "hinge_Damaged_0.child")));
            Assert.True(File.Exists(Path.Combine(sidecars, "hinge_Damaged_0", "hinge_Damaged_0_high.mesh")));
            if (embeddedTexture)
            {
                var expected = Assert.Single(WftFragment.Load(source, "fixture.wft").EmbeddedTextures!.Textures);
                var actual = DdsReader.Read(File.ReadAllBytes(Path.Combine(sidecars, "tiles.dds")), "tiles");
                Assert.Equal(expected.Data, actual.Data);
            }
            else
                Assert.Empty(Directory.GetFiles(sidecars, "*.dds"));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void RejectsProtectedMeshesWithoutWritingAnIncompleteBundle()
    {
        var root = Directory.CreateTempSubdirectory("opensix-oft-protected-");
        try
        {
            var error = Assert.Throws<InvalidDataException>(() => WftOpenFormats.Export(Path.Combine(root.FullName, "export.oft"),
                WftTestFixture.Create(openFormatsData: true, protectedMesh: true)));
            Assert.Contains("Protected IV mesh", error.Message);
            Assert.Empty(Directory.GetFileSystemEntries(root.FullName));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
