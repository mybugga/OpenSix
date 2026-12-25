using System.Numerics;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;
using static OpenSix.Core.Tests.Gta6AnimationPlayTests;
using static OpenSix.Core.Tests.Gta6AnimationSceneTests;

namespace OpenSix.Core.Tests;

/// <summary>Pictures that follow something of a scene, and of peds that walk meanwhile, by the lines of a made-up ped's bones.</summary>
public class Gta6PosePictureTests
{
    const int Size = 320, Gap = 4;

    // The lines of the left side's bones, of the right side's and of those in the middle, and an effect's cross.
    const uint Left = 0x3C78FF, Right = 0xE63C3C, Middle = 0xE6AA00, Cross = 0xFF7A00;

    // It is nothing but bones.
    static readonly Gta6Ped Ped = MakePed();

    static Gta6Ped MakePed()
    {
        var (names, parents, turns, places) = Gta6AnimationSceneTests.Skeleton;
        var skeleton = new Skeleton();
        for (int i = 0; i < names.Length; i++)
        {
            var local = Matrix4x4.CreateFromQuaternion(turns[i]) * Matrix4x4.CreateTranslation(places[i]);
            skeleton.Bones.Add(new Bone(names[i], 0, parents[i], local) { Global = parents[i] < 0 ? local : local * skeleton.Bones[parents[i]].Global });
        }
        return new Gta6Ped("bones", null!, skeleton, [], [], 0, 0, [], []);
    }

    // The pixels of the pictures of some frames, seen from the ped's left: +Y is on the right.
    static uint[][] Draw(Gta6AnimationProject project, string? near, bool walking, params int[] frames)
    {
        var (bgra, width, height) = PngCodec.Read(Gta6PosePicture.Draw(_ => Ped, new Gta6SceneModels("", null!), project,
            new Gta6PosePictureOptions(frames, [Gta6PoseView.Left], Size, near, walking), Walks.Clips, Gta6SceneEffectsTests.Assets.Effects));
        Assert.Equal((frames.Length * (Size + Gap) - Gap, Size), (width, height));
        return [.. frames.Select((_, column) => Enumerable.Range(0, Size * Size).Select(i => BitConverter.ToUInt32(bgra, (i / Size * width + column * (Size + Gap) + i % Size) * 4) & 0xFFFFFF).ToArray())];
    }

    // Where a pixel is, in pixels from the picture's middle to the right and up.
    static Vector2 At(int pixel) => new(pixel % Size + 0.5f - Size / 2f, Size / 2f - pixel / Size - 0.5f);

    // The space that some colours take; null when there are none.
    static (Vector2 Middle, Vector2 Size)? Space(uint[] picture, params uint[] colours)
    {
        var found = Enumerable.Range(0, picture.Length).Where(i => colours.Contains(picture[i])).Select(At).ToArray();
        if (found.Length == 0)
            return null;
        var (low, high) = (found.Aggregate(Vector2.Min), found.Aggregate(Vector2.Max));
        return ((low + high) / 2, high - low);
    }

    static (Vector2 Middle, Vector2 Size)? OfPed(uint[] picture) => Space(picture, Left, Right, Middle);

    static Gta6AnimationProject Scene(string edits, int last = 60) => Gta6AnimationEdit.ApplyAll(new Gta6AnimationProject { LastFrame = last }, Gta6AnimationEdit.Read(edits), Gta6SceneEffectsTests.Assets);

    // A ped that goes four metres, past a box, with smoke at its hand.
    static readonly Gta6AnimationProject Passing = Scene("""
        [{"op":"key","bone":"ROOT","frame":0},{"op":"key","bone":"ROOT","frame":60,"place":[0,-4,0]},{"op":"key","bone":"R_UpperArm","frame":0},{"op":"key","bone":"R_UpperArm","frame":60,"aim":"up"},
         {"op":"add","what":"box","size":[0.2,0.2,0.2],"at":[1,-2,0.6]},{"op":"add","what":"effect","effect":"fx/fx_smoke","name":"smoke","on":"ped1","spot":"R_Hand","at":[0.1,0.1,0]},
         {"op":"add","what":"camera","name":"film"}]
        """);

    [Fact]
    public void ThePicturesOfASceneHaveOnePlaceAndThoseOfAPedFollowIt()
    {
        // All of it: the ped goes through the pictures.
        var whole = Draw(Passing, null, false, 0, 30, 60).Select(picture => OfPed(picture)!.Value).ToArray();
        Assert.True(whole[0].Middle.X > 80 && MathF.Abs(whole[1].Middle.X) < 30 && whole[2].Middle.X < -80, string.Join(", ", whole));
        // The ped alone is larger and always in the middle, and as large in one as in the other: with its arm up it is higher.
        var alone = Draw(Passing, "ped1", false, 0, 30, 60).Select(picture => OfPed(picture)!.Value).ToArray();
        Assert.All(alone, seen => Assert.True(seen.Middle.Length() < 3, string.Join(", ", alone)));
        Assert.All(alone.Zip(whole), pair => Assert.True(pair.First.Size.Y > 1.5f * pair.Second.Size.Y));
        Assert.True(alone[2].Size.Y > alone[0].Size.Y + 10);
        Assert.Equal(whole[2].Size.Y / whole[0].Size.Y, alone[2].Size.Y / alone[0].Size.Y, 0.05f);
    }

    [Fact]
    public void WhatStandsStillIsPassedAndWhatIsCarriedIsFollowed()
    {
        // The ped comes into the box's picture only when it is there.
        Assert.Equal([false, true, false], Draw(Passing, "box", false, 0, 30, 60).Select(picture => OfPed(picture) != null));
        // The smoke goes with the hand; its cross may be half covered.
        Assert.All(Draw(Passing, "smoke", false, 0, 30, 60), picture => Assert.True(Space(picture, Cross)!.Value.Middle.Length() < 5));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABoneIsInTheMiddleAndThePedWalksWhenAskedTo(bool walking)
    {
        // Only the upper body plays the animation. A round of the walk is 20 frames.
        var project = Scene("""[{"op":"set","part":"upper"},{"op":"key","bone":"R_UpperArm","frame":0,"aim":"up"}]""", 80);
        int[] frames = [0, 5, 15, 25, 38];
        int knee = Array.IndexOf(Gta6AnimationSceneTests.Skeleton.Bones, "SKEL_R_Calf");
        // 20 cm down from the knee: 64 cm fill a picture.
        Vector2 Shin(int frame, bool walking)
        {
            var bones = new Gta6Scene(project, Walks, walking ? Gta6Scene.Walking(Walks, project.FramesPerSecond) : null).Bones(project.Peds[0], frame).Position;
            var down = Vector3.Normalize(bones[knee + 1] - bones[knee]) * 0.2f / 0.64f * Size;
            return new Vector2(down.Y, down.Z);
        }
        static bool IsRight(uint[] picture, Vector2 at) => Enumerable.Range(0, picture.Length).Any(i => picture[i] == Right && Vector2.Distance(at, At(i)) < 2.5f);
        foreach (var (frame, picture) in frames.Zip(Draw(project, "ped1/R_Calf", walking, frames)))
        {
            Assert.True(IsRight(picture, default), $"no knee at {frame}");
            Assert.True(IsRight(picture, Shin(frame, walking)), $"no shin at {frame}");
            // It swings by half a radian when the ped walks and hangs when it doesn't.
            if (frame % 10 == 5)
                Assert.False(IsRight(picture, Shin(frame, !walking)), $"both at {frame}");
        }
    }

    [Theory]
    [InlineData("film", "film is a camera: look through it instead.")]
    [InlineData("nobody", "The scene has no \"nobody\" to look at. It has ped1, box, smoke, film.")]
    [InlineData("smoke/top", "smoke has no spots.")]
    [InlineData("ped1/R_Tail", "R_Tail")]
    public void WhatCannotBeFollowedIsSaid(string near, string why) =>
        Assert.Contains(why, Assert.Throws<ArgumentException>(() => Draw(Passing, near, false, 0)).Message);
}
