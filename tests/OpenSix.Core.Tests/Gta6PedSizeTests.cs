using System.Globalization;
using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Hashing;
using static OpenSix.Core.Tests.Gta6AnimationSceneTests;

namespace OpenSix.Core.Tests;

/// <summary>Peds that are bigger or smaller than the standard body, which clips are made for: the scene shows them as the game does.</summary>
public class Gta6PedSizeTests
{
    const float Big = 1.027f, Small = 0.942f;

    static readonly Gta6TargetSkeleton Jason = Skeleton.Sized(Big), Lucia = Skeleton.Sized(Small);
    static readonly Gta6SceneAssets People = Assets with { Skeleton = female => female ? Lucia : Jason };

    static Gta6AnimationProject Made(string json, int lastFrame = 20) =>
        Gta6AnimationEdit.ApplyAll(new Gta6AnimationProject { Name = "meet", LastFrame = lastFrame }, Gta6AnimationEdit.Read(json), People);

    // Where the game has a ped's bones in a frame, with its left at -X, ahead at +Y and up at +Z of the first ped's place. As measured in the
    // game: the clip is played from the place that the scene file gives, wherever its mover starts; a standing ped is put as much higher as it
    // is bigger than the standard body, in metres; and what the clip has for the standard body is made as big as the ped, but not its way.
    static Vector3[] InGame(Gta6AnimationProject project, Gta6ScenePed ped, int frame)
    {
        var skeleton = People.Skeleton(ped.Female);
        var clip = ClipOf(project, ped);
        var entity = Itself(project, ped, frame);
        var places = new Gta6Placement[skeleton.Bones.Length];
        for (int bone = 0; bone < places.Length; bone++)
        {
            uint id = GtaHash.Joaat(skeleton.Bones[bone]);
            bool root = bone == skeleton.Root;
            var local = new Gta6Placement(root ? Xyz(Track(clip, id, Gta6ClipMatch.BoneTranslation)[frame]) : Skeleton.RestTranslation[bone], Turn(Track(clip, id, Gta6ClipMatch.BoneRotation)[frame]));
            places[bone] = root ? local : places[skeleton.Parents[bone]].Apply(local);
        }
        return [.. places.Select(place => entity.Apply(place.Position * skeleton.Size))];
    }

    // Where the game has the ped itself then, which it leaves there when the clip is over.
    static Gta6Placement Itself(Gta6AnimationProject project, Gta6ScenePed ped, int frame)
    {
        var clip = ClipOf(project, ped);
        var words = Gta6SceneFile.Write(project, People).Split('\n').Select(line => line.Split(' ')).Single(line => line[0] == "ped" && line[1] == ped.Name);
        float[] at = [.. words[5..9].Select(word => float.Parse(word, CultureInfo.InvariantCulture))];
        var start = new Gta6Placement(new(at[0], at[1], at[2] + People.Skeleton(ped.Female).Size - 1), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, at[3] * MathF.PI / 180));
        Gta6Placement Mover(int time) => new(Xyz(Track(clip, 0, Gta6ClipDictionaryWriter.MoverTranslation)[time]), Turn(Track(clip, 0, Gta6ClipDictionaryWriter.MoverRotation)[time]));
        return start.Apply(Mover(0).Undo(Mover(frame)));
    }

    static Gta6ClipSource ClipOf(Gta6AnimationProject project, Gta6ScenePed ped) => new Gta6Scene(project, People).ToClips().Single(made => made.Part == ped).Clip;

    static Vector3 Xyz(Vector4 value) => new(value.X, value.Y, value.Z);

    static Quaternion Turn(Vector4 value) => Quaternion.Normalize(new(value.X, value.Y, value.Z, value.W));

    static void IsAsInTheGame(Gta6AnimationProject project, params int[] frames)
    {
        var scene = new Gta6Scene(project, People);
        foreach (var ped in project.Peds)
            foreach (int frame in frames)
            {
                var shown = scene.Bones(ped, frame).Position;
                var played = InGame(project, ped, frame);
                for (int bone = 0; bone < shown.Length; bone++)
                    Same(new Gta6Placement(project.Peds[0].Standing.Undo(shown[bone]), Quaternion.Identity).InGame.Position, played[bone]);
            }
    }

    [Fact]
    public void ASkeletonIsMadeAsBigAsItsPed()
    {
        Assert.Equal((Big, 1f, 0.942f, 0.915f), (Jason.Size, MathF.Round(Jason.Stands, 4), Lucia.Size, MathF.Round(Lucia.Stands, 4)));
        Assert.Equal((1f, 1f), (Skeleton.Size, Skeleton.Stands));
        Assert.All(Lucia.RestTranslation.Zip(Skeleton.RestTranslation), pair => Same(pair.Second * Small, pair.First, 1e-6f));
    }

    [Fact]
    public void EverybodyStandsOnTheGround()
    {
        var project = Made("""[{"op":"add","what":"ped","ped":"lucia","at":[0,-1,0],"heading":180},{"op":"add","what":"ped","ped":"lucia","at":[2,0,0.5]}]""");
        var scene = new Gta6Scene(project, People);
        Assert.Equal([0f, -0.085f, 0.415f], project.Peds.Select(ped => MathF.Round(scene.Place(ped, 0).Position.Z, 4)));
        // Her head is lower than his by what she is smaller, wherever her feet are.
        Assert.True(scene.Bones(project.Peds[1], 0).Position[6].Z < scene.Bones(project.Peds[0], 0).Position[6].Z - 0.1f);
    }

    [Fact]
    public void TheGameShowsWhatTheSceneShows()
    {
        // They walk up to each other and shake hands, lower than they stand; she is turned a little.
        var project = Made("""
            [{"op":"set","who":"ped1","at":[1,2,0],"heading":15},{"op":"add","what":"ped","ped":"lucia","at":[1.5,0.2,0.2],"heading":195},
             {"op":"key","who":"ped1","bone":"ROOT","frame":0},{"op":"key","who":"ped1","bone":"ROOT","frame":20,"place":[0,-0.6,-0.1],"turnBy":[0,0,15]},
             {"op":"key","who":"ped2","bone":"ROOT","frame":0,"place":[0,0,-0.05]},{"op":"key","who":"ped2","bone":"ROOT","frame":20,"place":[0.1,-0.5,0]},
             {"op":"key","who":"ped1","bone":"R_UpperArm","frame":0,"aim":"down"},{"op":"key","who":"ped2","bone":"R_Forearm","frame":10,"turnBy":[0,40,10]}]
            """);
        IsAsInTheGame(project, 0, 7, 20);
        // What a hand takes hold of is where it is, for both.
        var shaking = Gta6AnimationEdit.ApplyAll(project, Gta6AnimationEdit.Read("""
            [{"op":"key","who":"ped1","bone":"R_Hand","frame":20,"reach":[1.2,1.04,0.3]},{"op":"key","who":"ped2","bone":"R_Hand","frame":20,"reach":[1.2,1.04,0.3]}]
            """), People);
        var scene = new Gta6Scene(shaking, People);
        Same(scene.Spot("ped1", "SKEL_R_Hand", 20).Position, scene.Spot("ped2", "SKEL_R_Hand", 20).Position);
        IsAsInTheGame(shaking, 0, 13, 20);
    }

    [Fact]
    public void WhatIsDrawnHasItsBonesWhereTheyAre()
    {
        var project = Made("""
            [{"op":"add","what":"ped","ped":"lucia","at":[1.5,0.2,0.2],"heading":195},{"op":"key","who":"ped1","bone":"ROOT","frame":0,"place":[0.1,-0.6,-0.1],"turnBy":[0,0,15]},
             {"op":"key","who":"ped1","bone":"R_Hand","frame":0,"reach":[0.2,-0.9,0.4]},{"op":"key","who":"ped2","bone":"L_Forearm","frame":0,"turnBy":[0,40,10]}]
            """);
        var scene = new Gta6Scene(project, People);
        foreach (var ped in project.Peds)
        {
            // Who draws it begins with how the standard body rests.
            var local = Gta6Scene.RestPose(Skeleton);
            scene.Pose(ped, 0, local);
            Gta6Scene.Stand(scene.Place(ped, 0), People.Skeleton(ped.Female), local);
            var drawn = new Matrix4x4[local.Length];
            for (int bone = 0; bone < local.Length; bone++)
            {
                var (translation, rotation, scale) = local[bone];
                var matrix = Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation);
                drawn[bone] = Skeleton.Parents[bone] is >= 0 and var parent ? matrix * drawn[parent] : matrix;
                Same(scene.Bones(ped, 0).Position[bone], drawn[bone].Translation);
                Assert.Equal(People.Skeleton(ped.Female).Size, Vector3.TransformNormal(Vector3.UnitX, drawn[bone]).Length(), 4);
            }
        }
    }

    [Fact]
    public void OneWhoClimbsGoesAsHighAsShown() => IsAsInTheGame(Made("""
        [{"op":"add","what":"ped","ped":"lucia","at":[2,0,0]},{"op":"set","who":"ped2","climbs":true},
         {"op":"key","who":"ped2","bone":"ROOT","frame":0},{"op":"key","who":"ped2","bone":"ROOT","frame":20,"place":[0,-0.1,2.5]},
         {"op":"key","who":"ped1","bone":"Head","frame":0,"turnBy":[0,0,10]}]
        """), 0, 10, 20);

    [Fact]
    public void OneWhoClimbsIsAMetreOverTheirFeet()
    {
        // He comes down from the air and ends on bent knees; she is on hers and jumps on something; one only goes down on them, and one hangs in the air.
        (float Hips, float Feet)[][] ways =
        [
            [(3.6f, 3.6f), (-0.4f, 0)],
            [(-0.4f, 0), (0.5f, 0.5f)],
            [(0, 0), (-0.4f, 0)],
            [(2, 2), (2, 2)],
        ];
        var project = Made("""[{"op":"add","what":"ped","ped":"lucia","at":[2,0,0]},{"op":"add","what":"ped","ped":"jason","at":[-2,0,0]},{"op":"add","what":"ped","ped":"jason","at":[-4,0,0]}]""");
        var scene = new Gta6Scene(project, People);
        foreach (var (ped, way) in project.Peds.Zip(ways))
        {
            var still = scene.Bones(ped, 0).Position;
            ped.Climbs = true;
            foreach (var (frame, (hips, feet)) in new[] { 0, 20 }.Zip(way))
            {
                ped.SetKey(new(Gta6ScenePed.RootBone, frame), Gta6PoseKey.Rest with { Offset = new(0, 0, hips) });
                foreach (string foot in new[] { "SKEL_L_Foot", "SKEL_R_Foot" })
                    scene.Reach(ped, foot, frame, still[Array.IndexOf(Skeleton.Bones, foot)] + new Vector3(0, 0, feet), turn: scene.Bones(ped, 0).Rotation[Array.IndexOf(Skeleton.Bones, foot)]);
            }
        }
        IsAsInTheGame(project, 0, 10, 20);
        // Left by its clip, each is as high as somebody who stands there. Deeper in the ground it would be pushed out, or fall through.
        foreach (var (ped, way) in project.Peds.Zip(ways))
            foreach (var (frame, (_, feet)) in new[] { 0, 20 }.Zip(way))
                Assert.Equal(Gta6Scene.Ground + People.Skeleton(ped.Female).Stands + feet, Itself(project, ped, frame).Position.Z, 2e-3f);
    }

    [Theory]
    [InlineData(false, "0,0,0", "0.3,-1.5,-0.2", 0)]
    // One who comes down from the air, and one who goes on up from there.
    [InlineData(true, "0,0,3.6", "0.3,-1.5,-0.2", 0)]
    [InlineData(true, "0.1,0,0.5", "0.3,-1.5,2", 0)]
    // One who sits down, as the game has it: given from the seat, which is 40 cm over the ground they begin on.
    [InlineData(true, "0,0,0", "0.3,-1.5,-0.5", 0.4f)]
    public void AClipIsTakenBackAsItWasMade(bool climbs, string begins, string ends, float origin)
    {
        var project = Made($$"""
            [{"op":"set","who":"ped1","climbs":{{(climbs ? "true" : "false")}}},{"op":"key","bone":"ROOT","frame":0,"place":[{{begins}}]},
             {"op":"key","bone":"ROOT","frame":20,"place":[{{ends}}],"turnBy":[10,0,30]},{"op":"key","bone":"L_Calf","frame":10,"turnBy":[30,0,0]}]
            """);
        var clip = Assert.Single(new Gta6Scene(project, People).ToClips()).Clip;
        foreach (ref var place in Track(clip, 0, Gta6ClipDictionaryWriter.MoverTranslation).AsSpan())
            place.Z -= origin;
        var (data, flags) = Gta6ClipDictionaryWriter.Write("meet", [clip]);
        var clips = Gta6ClipDictionary.Load(data, flags);
        var taken = Gta6AnimationEdit.ApplyAll(new Gta6AnimationProject(), Gta6AnimationEdit.Read("""[{"op":"take","clips":"meet","accuracy":0.1}]"""), People with { Clips = (_, _) => clips });
        var (made, read) = (new Gta6Scene(project, People), new Gta6Scene(taken, People));
        foreach (int frame in new[] { 0, 10, 20 })
            foreach (var (was, now) in made.Bones(project.Peds[0], frame).Position.Zip(read.Bones(taken.Peds[0], frame).Position))
                Same(was, now, 5e-3f);
        Assert.Equal(climbs, taken.Peds[0].Climbs);
    }

    [Gta6GameFact]
    public void TheGameSaysHowBigJasonAndLuciaAre()
    {
        string game = Gta6GameFactAttribute.Folder;
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(game, Rpf9Keys.ExecutableName))!;
        Assert.Equal((Big, Small), (Gta6PedAssembly.LoadPlayerSkeleton(game, keys, female: false).Size, Gta6PedAssembly.LoadPlayerSkeleton(game, keys, female: true).Size));

        using var packs = Rpf9Archive.Open(Path.Combine(game, "packs.rpf"), keys);
        byte[] metapeds = packs.Extract(packs.Entries.First(entry => !entry.IsArchive && entry.NameHash == Rpf9Names.Hash(Gta6AddonPeds.MetapedsPath)));
        Assert.Equal(1, Gta6AddonPeds.SizeOf(metapeds, "nobody"));
        // Of a build that has something else there, nothing is taken.
        int row = metapeds.AsSpan().IndexOf(BitConverter.GetBytes(Rpf9Names.Hash(Gta6PedAssembly.LuciaModel)));
        foreach (float other in new[] { 0, 300, float.NaN })
        {
            BitConverter.TryWriteBytes(metapeds.AsSpan(row + 0x13C), other);
            Assert.Equal(1, Gta6AddonPeds.SizeOf(metapeds, Gta6PedAssembly.LuciaModel));
        }
    }
}
