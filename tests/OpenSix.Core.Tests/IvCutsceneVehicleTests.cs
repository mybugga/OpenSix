using System.Text;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using static OpenSix.Core.Formats.GtaIv.WadOpenFormats;

namespace OpenSix.Core.Tests;

public sealed class IvCutsceneVehicleTests
{
    [Fact]
    public void ResolvesVehicleTexturePairsFromTheLastRegisteredArchive()
    {
        var directory = Directory.CreateTempSubdirectory("opensix-cutscene-vehicles-");
        try
        {
            string root = directory.FullName;
            string cuts = CreateGame(root);
            using var archive = LegacyArchive.Open(cuts);
            var section = Assert.Single(IvCutscene.Load(archive.Extract(archive.Entries.Single(entry => entry.Path == "vehicle.cut"))));
            var episode = IvCutscene.Episodes[1];
            var props = section.Participants.Select(participant => IvCutscene.LoadProp(root, episode, participant, path => LegacyArchive.Open(path)))
                .ToArray();

            Assert.Equal([true, true, true, false], props.Select(prop => prop.UsesSharedVehicleTextures));
            Assert.Equal("custom.wtd", props[2].TexturePath);
            Assert.Null(props[0].TexturePath);
            string expected = Path.Combine(root, "pc/models/cdimages/vehicles.img");
            Assert.Equal(expected, IvCutscene.FindSharedVehicleTextureArchive(root, episode, path => LegacyArchive.Open(path)));

            var partial = episode with { PropArchives = [episode.PropArchives[0]] };
            Assert.Null(IvCutscene.FindSharedVehicleTextureArchive(root, partial, path => LegacyArchive.Open(path)));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    internal static string CreateGame(string root)
    {
        string cuts = IvCutsceneTests.CreateGame(root);
        string props = Path.Combine(root, "TLAD/pc/anim/cutsprops.img");
        LegacyArchiveEditPath.Update(props, null, null, edit =>
        {
            edit.AddFile("sedan.wft", WftTestFixture.Create(rootOnly: true, rootBone: "bodyshell", diffuseTexture: "sharedbody"));
            edit.AddFile("truck.wft", WftTestFixture.Create(rootOnly: true, rootBone: "chassis", diffuseTexture: "truckbody"));
            edit.AddFile("custom.wft", WftTestFixture.Create(rootOnly: true, rootBone: "chassis", diffuseTexture: "sharedbody"));
            edit.AddFile("door.wft", WftTestFixture.Create(rootOnly: true, diffuseTexture: "sharedbody"));
            edit.AddFile("custom.wtd", SolidTexture("sharedbody", 0, 255, 0));
            return edit.AddFile("vehshare.wtd", SolidTexture("sharedbody", 255, 255, 0));
        });
        VehicleArchive("TLAD/pc/models/cdimages/vehicles.img", 255, 0, 0);
        VehicleArchive("pc/models/cdimages/vehicles.img", 0, 0, 255);
        LegacyArchiveEditPath.Update(cuts, null, null, edit =>
        {
            edit.AddFile("vehicle_motion.wad", CreateMotion());
            return edit.AddFile("vehicle.cut", Encoding.ASCII.GetBytes("""
                [CUTSCENE_HEADER]
                1
                [/CUTSCENE_HEADER]
                [SECTION_START]
                [ANIM]
                vehicle_motion
                [/ANIM]
                [MODELS]
                12 sedan rolling_prop
                13 truck rolling_prop
                14 custom rolling_prop
                15 door rolling_prop
                [/MODELS]
                [CAMERA]
                vehicle_cam
                [/CAMERA]
                [SECTION_END]
                """));
        });
        return cuts;

        void VehicleArchive(string relative, byte red, byte green, byte blue)
        {
            string path = Path.Combine(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            LegacyArchiveEditPath.Create(path, LegacyArchiveFormat.Img3);
            LegacyArchiveEditPath.Update(path, null, null, edit =>
            {
                edit.AddFile("vehshare.wtd", SolidTexture("sharedbody", red, green, blue));
                return edit.AddFile("vehshare_truck.wtd", SolidTexture("truckbody", 255, 0, 255));
            });
        }
    }

    static byte[] SolidTexture(string name, byte red, byte green, byte blue) => WtdTextureDictionaryWriter.Write(
        [new Texture { Name = name, Width = 2, Height = 2, Levels = 1, Stride = 8, Format = TextureFormat.A8R8G8B8,
            Data = [blue, green, red, 255, blue, green, red, 255, blue, green, red, 255, blue, green, red, 255] }]);

    static byte[] CreateMotion() => WadResourceWriter.Write(
    [
        new("rolling_prop", GtaHash.JoaatUtf16("rolling_prop"), 2, 2, 1.25f, 0, 0, 0, [2],
            [new(5, 0, 0, [Raw(0, 3, 0, 0, 0, 3, 0, 0)])]),
        new("vehicle_cam", GtaHash.JoaatUtf16("vehicle_cam"), 2, 2, 1.25f, 0, 0, 0, [2],
        [
            new(7, 0, 0, [Raw(0, 3, 0, -10, 3, 0, -10, 3)]),
            new(8, 1, 0, [Raw(1, 4, 0, 0, 0, 1, 0, 0, 0, 1)]),
            new(136, 2, 0, [Raw(2, 1, 40, 40)]),
        ]),
    ]);

    static ImportedFrames Raw(byte type, byte components, params float[] samples) =>
        new(0, [new(type, false, components, samples.Select(BitConverter.SingleToUInt32Bits).ToArray())]);
}
