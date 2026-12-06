using System.Numerics;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Hashing;
using static OpenSix.Core.Formats.GtaIv.WadOpenFormats;

namespace OpenSix.Core.Tests;

public sealed class WadScenePlaybackTests
{
    [Fact]
    public void CutsceneCameraUsesTheNewSequenceForTheShotAndItsCutControl()
    {
        var dictionary = WadFile.Load(CreateSeamedWad());
        var animation = dictionary.Animations.Single(clip => clip.Name == "seam_cam");
        var camera = Assert.IsType<WadCameraMotion>(WadCameraMotion.Bind(dictionary, animation));

        var before = camera.Sample(0.75f);
        Assert.Equal(15, before.Position.X);
        Assert.Equal(45, before.VerticalFieldOfView);
        var cut = camera.Sample(1.25f);
        Assert.Equal(new Vector3(100, -15, 2), cut.Position);
        Assert.Equal(70, cut.VerticalFieldOfView);
        Assert.True(Vector3.Distance(-Vector3.UnitX, cut.LookDirection) < 0.0001f);
        var after = camera.Sample(1.75f);
        Assert.Equal(130, after.Position.X);
        Assert.Equal(85, after.VerticalFieldOfView);
        Assert.Equal(140, camera.Sample(animation.Duration).Position.X);

        var position = animation.Tracks.Single(track => track.Usage == 7);
        Assert.Equal(20, dictionary.CreateSampler(animation, position)!.ReadFrame(2).X);
    }

    [Fact]
    public void RigidMotionInterpolatesBothKeysOfTheCurrentSequence()
    {
        var dictionary = WadFile.Load(CreateSeamedWad());
        var animation = dictionary.Animations.Single(clip => clip.Name == "seam_actor");
        var motion = Assert.IsType<WadModelMotion>(WadModelMotion.Bind(dictionary, animation));

        Assert.Equal(15, motion.Sample(0.75f).Translation.X);
        var boundary = motion.Sample(1);
        Assert.Equal(100, boundary.Translation.X);
        Assert.True(Vector3.Distance(Vector3.UnitY, Vector3.TransformNormal(Vector3.UnitX, boundary)) < 0.0001f);
        Assert.Equal(110, motion.Sample(1.25f).Translation.X);
        Assert.Equal(140, motion.Sample(animation.Duration).Translation.X);
    }

    internal static byte[] CreateSeamedWad(string actorName = "seam_actor")
    {
        const float halfYaw = 0.70710678f;
        var positions = new[] { Raw(0, 3, 0, -15, 2, 10, -15, 2, 20, -15, 2), Raw(0, 3, 100, -15, 2, 120, -15, 2, 140, -15, 2) };
        var rotations = new[] { Raw(1, 4, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1),
            Raw(1, 4, 0, 0, halfYaw, halfYaw, 0, 0, 0, 1, 0, 0, -halfYaw, halfYaw) };
        return WadResourceWriter.Write(
        [
            new("seam_cam", GtaHash.JoaatUtf16("seam_cam"), 5, 2, 2.5f, 0, 0, 0, [3, 3],
            [
                new(7, 0, 0, positions),
                new(8, 1, 0, rotations),
                new(136, 2, 0, [Raw(2, 1, 30, 40, 50), Raw(2, 1, 70, 80, 90)]),
                new(144, 2, 0, [Raw(2, 1, -1, -1, -1), Raw(2, 1, 0, -1, -1)]),
            ]),
            new(actorName, GtaHash.JoaatUtf16(actorName), 5, 2, 2.5f, 0, 0, 0, [3, 3],
                [new(5, 0, 0, positions), new(6, 1, 0, rotations)]),
        ]);
    }

    static ImportedFrames Raw(byte type, byte components, params float[] samples) =>
        new(0, [new(type, false, components, samples.Select(BitConverter.SingleToUInt32Bits).ToArray())]);
}
