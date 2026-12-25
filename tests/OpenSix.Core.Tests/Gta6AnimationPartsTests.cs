using System.Numerics;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using static OpenSix.Core.Tests.Gta6AnimationSceneTests;

namespace OpenSix.Core.Tests;

/// <summary>Objects whose parts move by themselves: lids, doors, blades.</summary>
public class Gta6AnimationPartsTests
{
    const float Degree = MathF.PI / 180;

    // A chest in the game's model space, its front at +Y: 1 m wide, 0.6 m deep and high, the lid hinged at its back and turned
    // on its side at rest, with a handle at the lid's front.
    static readonly Gta6SceneModel Chest = Jointed([
        ("Root_chest", -1, default, Quaternion.Identity, null),
        ("Main_chest", 0, new(0, 0, 0.1f), Quaternion.Identity, null),
        ("Body", 1, default, Quaternion.Identity, (new(-0.5f, -0.3f, 0.1f), new(0.5f, 0.3f, 0.5f))),
        ("Lid_holder", 1, new(0, -0.3f, 0.4f), Quaternion.Identity, null),
        ("Lid", 3, default, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 90 * Degree), (new(-0.5f, -0.3f, 0.5f), new(0.5f, 0.3f, 0.6f))),
        ("Handle", 4, new(0.6f, 0, 0), Quaternion.Identity, (new(-0.1f, 0.3f, 0.5f), new(0.1f, 0.35f, 0.55f))),
    ]);

    // As the game's prop_am_con_chest_lockup_01a is measured: its front at -Y in its model's space, its lid hinged at the other side.
    internal static readonly Gta6SceneModel Lockup = Jointed([
        ("Root", -1, default, Quaternion.Identity, (new(-0.675f, -0.36f, 0), new(0.675f, 0.345f, 0.6f))),
        ("Lid", 0, new(0, 0.335f, 0.611f), Quaternion.Identity, (new(-0.64f, -0.377f, 0.58f), new(0.64f, 0.335f, 0.662f))),
    ]);

    // Blades on a post, before it and turning about the way it faces.
    static readonly Gta6SceneModel Mill = Jointed([
        ("Skel_Root", -1, default, Quaternion.Identity, (new(-0.1f, -0.1f, 0), new(0.1f, 0.1f, 2))),
        ("Blades", 0, new(0, 0.2f, 2), Quaternion.Identity, (new(-1, 0.15f, 1.9f), new(1, 0.25f, 2.1f))),
    ]);

    /// <summary>A model of bones, each from the one before it that carries it, with a box drawn on some of them.</summary>
    internal static Gta6SceneModel Jointed(params (string Name, int Parent, Vector3 At, Quaternion Turn, (Vector3 Low, Vector3 High)? Drawn)[] bones)
    {
        var skeleton = new Skeleton();
        var drawable = new Drawable { Name = "jointed", BoundsMin = bones.Select(bone => bone.Drawn).OfType<(Vector3 Low, Vector3 High)>().Select(box => box.Low).Aggregate(Vector3.Min), BoundsMax = bones.Select(bone => bone.Drawn).OfType<(Vector3 Low, Vector3 High)>().Select(box => box.High).Aggregate(Vector3.Max) };
        foreach (var (name, parent, at, turn, drawn) in bones)
        {
            var local = Matrix4x4.CreateFromQuaternion(turn) * Matrix4x4.CreateTranslation(at);
            skeleton.Bones.Add(new Bone(name, 0, parent, local) { Global = parent < 0 ? local : local * skeleton.Bones[parent].Global });
            if (drawn is not { } box)
                continue;
            Vector3[] corners = [.. Enumerable.Range(0, 8).Select(i => new Vector3((i & 1) == 0 ? box.Low.X : box.High.X, (i & 2) == 0 ? box.Low.Y : box.High.Y, (i & 4) == 0 ? box.Low.Z : box.High.Z))];
            var geometry = Gta6PortWatch.Geometry(0, corners, [], [], [0, 1, 2, 5, 6, 7]);
            geometry.RigidBoneIndex = skeleton.Bones.Count - 1;
            drawable.Lods[0].Add(geometry);
        }
        Vector3 Faced(Vector3 point) => Vector3.Transform(point, Gta6SceneModel.Facing);
        return new Gta6SceneModel(Vector3.Min(Faced(drawable.BoundsMin), Faced(drawable.BoundsMax)), Vector3.Max(Faced(drawable.BoundsMin), Faced(drawable.BoundsMax)),
            skeleton.Bones.ToDictionary(bone => bone.Name.ToLowerInvariant(), bone => new Gta6Placement(Faced(bone.Global.Translation),
                Quaternion.Normalize(Gta6SceneModel.Facing * Quaternion.CreateFromRotationMatrix(bone.Global) * Quaternion.Conjugate(Gta6SceneModel.Facing)))), [drawable], skeleton, []);
    }

    internal static readonly Gta6SceneAssets Things = Assets with { Model = thing => thing.Model switch { "chest" => Chest, "mill" => Mill, _ => Assets.Model(thing) } };

    static Gta6AnimationProject Edit(string json, Gta6AnimationProject? project = null) => Gta6AnimationEdit.ApplyAll(project ?? new Gta6AnimationProject { Name = "open", LastFrame = 60 }, Gta6AnimationEdit.Read(json), Things);

    static string Refused(string json, Gta6AnimationProject? project = null) => Assert.Throws<ArgumentException>(() => Edit(json, project)).Message;

    static readonly Gta6AnimationProject WithChest = Edit("""[{"op":"add","what":"prop","model":"chest","at":[0,-0.8,0],"heading":180}]""");
    static readonly Gta6AnimationProject WithMill = Edit("""[{"op":"add","what":"prop","model":"mill","at":[2,-3,0],"heading":30}]""");

    static Vector3 Spot(Gta6AnimationProject project, string who, string spot, float frame) => new Gta6Scene(project, Things).Spot(who, spot, frame).Position;

    [Fact]
    public void PartsAreTheBonesThatMoveSomethingAndNotEverything()
    {
        Assert.Equal([new("Body", null, 1), new("Lid", null, 1), new("Handle", "Lid", 0.2f)], Chest.Parts.All.Select(part => part with { Size = MathF.Round(part.Size, 3) }));
        Assert.Equal("Handle", Chest.Parts.Find(" handle")!.Bone);
        Assert.Null(Chest.Parts.Find("Lid_holder"));
        Assert.Empty(Gta6SceneModel.Box(Vector3.One).Parts.All);
        Assert.Equal(["PLACE", "Body", "Lid", "Handle"], Things.Bones(WithChest.Objects[0]));
        Assert.Contains("SKEL_L_Hand", Things.Bones(WithChest.Peds[0]));
    }

    [Fact]
    public void AKeyTurnsAPartWithWhatHangsOnIt()
    {
        var project = Edit("""[{"op":"key","who":"chest","bone":"lid","frame":0},{"op":"key","who":"chest","bone":"lid","frame":20,"turnBy":[0,-90,0]}]""", WithChest);
        // The chest is turned to the ped, who is at its front: its back is at -Y. The handle goes from the front to over the hinge.
        var hinge = new Vector3(0, -0.8f - 0.3f, -1 + 0.4f);
        Same(hinge, Spot(project, "chest", "lid", 0));
        Same(hinge + new Vector3(0, 0.6f, 0), Spot(project, "chest", "handle", 0));
        Same(hinge, Spot(project, "chest", "lid", 20));
        Same(hinge + new Vector3(0, 0, 0.6f), Spot(project, "chest", "handle", 20));
        Same(new(0, -0.8f, -0.9f), Spot(project, "chest", "body", 20) + new Vector3(0, 0, 0.1f));
        // Between its keys it is on its way.
        Assert.InRange(Spot(project, "chest", "handle", 10).Z, hinge.Z + 0.4f, hinge.Z + 0.45f);
    }

    [Fact]
    public void APartIsMovedAlongTheObjectsSidesAndGoesWithWhatCarriesIt()
    {
        var pulled = Edit("""[{"op":"key","who":"chest","bone":"Handle","frame":0,"place":[0,-0.1,0.02]}]""", WithChest);
        // To the chest's front, which is to the ped at +Y, and up.
        Same(Spot(WithChest, "chest", "handle", 0) + new Vector3(0, 0.1f, 0.02f), Spot(pulled, "chest", "handle", 0));
        var open = Edit("""[{"op":"key","who":"chest","bone":"Lid","frame":0,"turn":[0,-90,0]}]""", pulled);
        var way = new Gta6Scene(open, Things).Place(open.Objects[0], 0).Turn * Chest.Parts.Way(open.Objects[0], "Handle", 0);
        var still = Edit("""[{"op":"delete","who":"chest","bones":["Handle"]}]""", open);
        Same(Spot(still, "chest", "handle", 0) + Vector3.Transform(new(0, -0.1f, 0.02f), way), Spot(open, "chest", "handle", 0));
    }

    [Fact]
    public void AHandOnAPartGoesWithIt()
    {
        var project = Edit("""
            [{"op":"key","who":"chest","bone":"Lid","frame":10},{"op":"key","who":"chest","bone":"Lid","frame":30,"turnBy":[0,-50,0]},
             {"op":"set","who":"chest","at":[0,-0.5,0]},{"op":"key","bone":"ROOT","frame":0,"place":[0,0,-0.7]},
             {"op":"hold","bone":"R_Hand","from":5,"to":40,"on":"chest","spot":"handle","point":[0,0,0.05]}]
            """, WithChest);
        Vector3 Hand(int frame) => Spot(project, "ped1", "SKEL_R_Hand", frame);
        Assert.All([10, 20, 30, 40], frame => Assert.InRange(Vector3.Distance(Spot(project, "chest", "handle", frame), Hand(frame)), 0.045f, 0.055f));
        Assert.True(Hand(30).Z > Hand(10).Z + 0.3f);
    }

    [Fact]
    public void TheHandsOpenTheChestByItsLid()
    {
        var project = Gta6SceneTemplate.Find("open-chest").Create(Things);
        var scene = new Gta6Scene(project, Things);
        Gta6Placement Lid(float frame) => scene.Spot("chest", "lid", frame);
        Vector3 Bone(string name, float frame) => scene.Spot("ped1", "SKEL_" + name, frame).Position;
        // Its edge before the ped goes up, first with the hands on its handle and then by itself.
        Vector3 Edge(float frame) => Lid(frame).Apply(new Vector3(0, 0.712f, -0.031f));
        Same(new(0, -0.3f, -0.42f), Edge(20));
        Assert.InRange(Edge(44).Z, 0.1f, 0.15f);
        Assert.InRange(Edge(112).Z, 0.28f, 0.33f);
        Assert.Equal(Edge(54).Z, Edge(112).Z, 1e-4f);
        foreach (string hand in new[] { "L_Hand", "R_Hand" })
        {
            var held = Lid(20).Undo(Bone(hand, 20));
            Assert.InRange(Vector3.Distance(Edge(20), Bone(hand, 20) with { X = 0 }), 0.05f, 0.15f);
            Assert.All([24f, 30.5f, 36, 44], frame => Same(held, Lid(frame).Undo(Bone(hand, frame)), 0.01f));
            // They come to it from the ped's side and leave it so, and then stay on the rim while the ped looks in.
            Assert.All([(15, 20), (49, 44)], way => Assert.True(Bone(hand, way.Item1).Y > Bone(hand, way.Item2).Y + 0.05f));
            Assert.InRange(Bone(hand, 66).Z, -0.34f, -0.25f);
            Assert.InRange(MathF.Abs(Bone(hand, 66).X), 0.26f, 0.29f);
            Assert.All([70f, 80, 92], frame => Same(Bone(hand, 66), Bone(hand, frame), 0.001f));
        }
        // The feet stay where they are, and the knees before the chest.
        foreach (string side in new[] { "L_", "R_" })
        {
            Assert.All([10f, 20, 32, 44, 66, 100, 112], frame => Same(Bone(side + "Foot", 0), Bone(side + "Foot", frame), 0.01f));
            Assert.All(Enumerable.Range(0, 113), frame => Assert.True(Bone(side + "Calf", frame).Y > -0.3f + 0.08f, $"{side}Calf at {frame}: {Bone(side + "Calf", frame)}"));
        }
        // The eyes are on what is in it.
        Assert.Equal((12, 92, "chest"), project.Peds[0].Looks.Select(look => (look.From, look.To, look.At)).Single());
    }

    // ------------------------------------------------------------------ clips

    [Fact]
    public void AnObjectThatMovesHasAClipThatOnlyItPlays()
    {
        var project = Edit("""[{"op":"key","who":"chest","bone":"Lid","frame":0},{"op":"key","who":"chest","bone":"Lid","frame":60,"turnBy":[0,-90,0],"place":[0,0,0.1]},{"op":"key","bone":"Head","frame":0,"turnBy":[0,0,10]}]""", WithChest);
        var clips = new Gta6Scene(project, Things).ToClips();
        Assert.Equal(["open", "open_chest"], clips.Select(made => made.Clip.Name));
        var clip = clips[1].Clip;
        // Every bone as it is from the one that carries it, as in the game's own clips of objects.
        Assert.Equal(6, clip.Tracks.Count(track => track.Type == Gta6ClipMatch.BoneRotation));
        var turn = Track(clip, GtaHash.Joaat("Lid"), Gta6ClipMatch.BoneRotation);
        float sine = MathF.Sin(45 * Degree);
        Assert.True(MathF.Abs(Vector4.Dot(turn[0], new(0, 0, sine, sine))) > 0.9999f);
        // Half open by the middle of the way.
        Assert.Equal(45, 2 * MathF.Acos(MathF.Abs(Vector4.Dot(turn[0], turn[30]))) / Degree, 1);
        var place = Track(clip, GtaHash.Joaat("Lid"), Gta6ClipMatch.BoneTranslation);
        Same(new(0, 0, 0.1f), new(place[60].X, place[60].Y, place[60].Z));
        // Where it stands is given from the same point as the ped's place: ahead of him and turned to him, its lowest point on the ground.
        Assert.All(Track(clip, 0, Gta6ClipDictionaryWriter.MoverTranslation), value => Same(new(0, 0.8f, -0.1f), new(value.X, value.Y, value.Z)));
        Assert.All(Track(clip, 0, Gta6ClipDictionaryWriter.MoverRotation), value => Assert.Equal(1, MathF.Abs(value.Z), 3));

        var (data, flags, built) = Gta6AnimationImporter.Build(project.DictionaryName, project, Things);
        Assert.Equal(["open", "open_chest"], Gta6ClipDictionary.Load(data, flags).Clips.Select(read => read.Name).Order());
        Assert.Equal([("open", "Open")], Gta6AnimationImporter.Catalog(built, "", ""));
    }

    [Fact]
    public void APedWithoutKeysIsLeftFree()
    {
        var project = Edit("""[{"op":"spin","who":"mill","bone":"Blades","axis":"back","turns":2}]""", WithMill);
        Assert.True(project.HasKeys);
        Assert.Equal("open_mill", Assert.Single(new Gta6Scene(project, Things).ToClips()).Clip.Name);
        Assert.Empty(Gta6AnimationImporter.Catalog(Gta6AnimationImporter.Build(project.DictionaryName, project, Things).Clips, "", ""));
        // One that is only moved about has a clip too, with its way.
        var moved = Edit("""[{"op":"key","who":"mill","frame":0},{"op":"key","who":"mill","frame":10,"place":[0,0,1]}]""", WithMill);
        var clip = Assert.Single(new Gta6Scene(moved, Things).ToClips()).Clip;
        Assert.Equal("open_mill", clip.Name);
        var way = Track(clip, 0, Gta6ClipDictionaryWriter.MoverTranslation);
        Same(new(-2, 3, 0), new(way[0].X, way[0].Y, way[0].Z));
        Same(new(-2, 3, 1), new(way[10].X, way[10].Y, way[10].Z));
        Assert.False(WithMill.HasKeys);
    }

    // ------------------------------------------------------------------ round and round

    [Fact]
    public void SpinTurnsAPartAtOneSpeed()
    {
        var project = Edit("""[{"op":"spin","who":"mill","bone":"Blades","axis":"back","turns":3}]""", WithMill);
        var mill = project.Objects[0];
        // Back is the model's -Y: against the clock from behind it, so from its right to up.
        Vector3 Tip(float frame) => Vector3.Transform(Vector3.UnitX, Mill.Parts.Axes(mill, "Blades", frame));
        for (int frame = 0; frame <= 60; frame++)
        {
            var (sine, cosine) = MathF.SinCos(3 * 360 * Degree * frame / 60);
            Same(new(-cosine, 0, sine), Tip(frame) with { Y = 0 }, 0.01f);
        }
        Assert.Equal(13, mill.Keys["Blades"].Count);
        // About its own axis the same way round: the bone's Y is the model's, to the front.
        var own = Edit("""[{"op":"spin","who":"mill","bone":"Blades","axis":"y","turns":-3}]""", WithMill);
        Same(Tip(7), Vector3.Transform(Vector3.UnitX, Mill.Parts.Axes(own.Objects[0], "Blades", 7)));
        Assert.Contains("up to 20 turns", Refused("""[{"op":"spin","who":"mill","bone":"Blades","axis":"y","turns":21}]""", WithMill));
        Assert.Contains("turn about", Refused("""[{"op":"spin","who":"mill","bone":"Blades"}]""", WithMill));
    }

    [Fact]
    public void ASomersaultGoesOnWithTheJump()
    {
        var jump = Edit("""[{"op":"set","lastFrame":30},{"op":"key","bone":"ROOT","frame":0},{"op":"key","bone":"ROOT","frame":15,"place":[0,0,1]},{"op":"key","bone":"ROOT","frame":30,"place":[0,0,0]}]""");
        var flip = Edit("""[{"op":"spin","bone":"ROOT","axis":"left","from":5,"to":25}]""", jump);
        // Head first to the front, the way it faces: after a quarter the head is before the hips.
        Vector3 Bone(string name, float frame) => Spot(flip, "ped1", "SKEL_" + name, frame);
        Assert.True(Bone("Head", 10).Y < Bone("ROOT", 10).Y - 0.4f);
        Assert.True(Bone("Head", 15).Z < Bone("ROOT", 15).Z - 0.4f);
        foreach (int frame in new[] { 0, 5, 10, 15, 20, 25, 30 })
            Assert.Equal(jump.Peds[0].Sample("SKEL_ROOT", frame).Offset.Z, flip.Peds[0].Sample("SKEL_ROOT", frame).Offset.Z, 3);
        Assert.Contains("which bone", Refused("""[{"op":"spin","axis":"left"}]"""));
    }

    // ------------------------------------------------------------------ files and refusals

    [Fact]
    public void PartsAndObjectsOfTheWorldAreSaved()
    {
        var project = Edit("""[{"op":"key","who":"chest","bone":"Lid","frame":5,"turnBy":[0,-90,0],"place":[0,0,0.1],"ease":"flow"},{"op":"key","who":"chest","frame":9,"place":[1,0,0]},{"op":"set","who":"chest","inWorld":true}]""", WithChest);
        string saved = project.Save();
        var loaded = Gta6AnimationProject.Load(saved);
        Assert.Equal(saved, loaded.Save());
        Assert.True(loaded.Objects[0].InWorld);
        Assert.Equal(project.Objects[0].Sample("Lid", 5), loaded.Objects[0].Sample("Lid", 5));
        Assert.Equal(["Lid", "PLACE"], loaded.Objects[0].Keys.Keys);
        Assert.DoesNotContain("Parts", WithChest.Save());
        Assert.DoesNotContain("InWorld", WithChest.Save());
        Assert.True(project.Clone().Objects[0].InWorld);
    }

    [Fact]
    public void WhatAnObjectHasNotIsSaid()
    {
        Assert.Contains("Body, Lid, Handle", Refused("""[{"op":"key","who":"chest","bone":"drawer","frame":0}]""", WithChest));
        Assert.Contains("one piece", Refused("""[{"op":"key","who":"box","bone":"lid","frame":0}]""", Edit("""[{"op":"add","what":"box"}]""")));
        Assert.Contains("inWorld", Refused("""[{"op":"add","what":"box","inWorld":true}]"""));
        Assert.Contains("inWorld", Refused("""[{"op":"set","who":"ped1","inWorld":true}]"""));
    }
}
