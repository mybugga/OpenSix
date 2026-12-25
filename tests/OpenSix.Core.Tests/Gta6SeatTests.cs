using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Hashing;
using static OpenSix.Core.Tests.Gta6AnimationSceneTests;

namespace OpenSix.Core.Tests;

/// <summary>Sitting as the game's own people do: which of its clips are for a seat, and what the hands of who drives hold.</summary>
public class Gta6SeatTests
{
    const string Vehicles = "gameplay@vehicles@";

    static Gta6SeatClips.Seat? Seat(string dictionary) => Gta6SeatClips.Seat.Of(Vehicles + dictionary);

    // ------------------------------------------------------------------ the clips' names

    [Theory]
    [InlineData("car@in_seat@standard@default@front_right@normal@base", "SEAT_ANIM_CAR_STANDARD_FRONT_RIGHT")]
    [InlineData("car@in_seat@standard@default@front_right@normal@base", "SEAT_ANIM_STANDARD_PASSENGER")]
    [InlineData("car@in_seat@supercar@default@front_left@normal@base", "SEAT_ANIM_SUPERCAR_DRIVER")]
    [InlineData("motorbike@in_seat@quad@default@front@normal@base", "SEAT_ANIM_BIKE_QUAD_FRONT")]
    // The words of a kind are the other way round in the records.
    [InlineData("motorbike@in_seat@sport_bike@default@rear@normal@base", "SEAT_ANIM_BIKE_SPORT_REAR")]
    [InlineData("flyers@in_seat@heli@cargobob@default@front_left@normal@pilot@base", "SEAT_ANIM_HELI_CARGOBOB_FRONT_LEFT")]
    [InlineData("flyers@in_seat@plane@jumbo@front_left@normal@pilot@steer@two_hand", "SEAT_ANIM_PLANE_JUMBO_FRONT_LEFT")]
    [InlineData("flyers@in_seat@jet_business@default@front_left@normal@pilot@base", "SEAT_ANIM_PLANE_JET_BUSINESS_FRONT_LEFT")]
    public void ItsNameSaysWhichRecordIsMeant(string dictionary, string record) => Assert.True(Seat(dictionary)!.IsRecord(GtaHash.Joaat(record)));

    [Fact]
    public void ItsNameSaysWhoAndWhatItIsFor()
    {
        var own = Seat("car@in_seat@standard@asterope2@front_left@normal@base")!;
        Assert.Equal(("car", "standard", "front_left"), (own.Family, own.Group, own.Place));
        Assert.True(own.IsFor("asterope2") && !own.IsCommon);
        Assert.False(own.IsFor("asterope") || own.IsRecord(GtaHash.Joaat("SEAT_ANIM_CAR_STANDARD_FRONT_LEFT")));
        var common = Seat("car@in_seat@standard@default@rear_left@normal@base")!;
        Assert.True(common.IsCommon && common.IsLayout(GtaHash.Joaat("LAYOUT_CAR_STANDARD")) && !common.IsLayout(GtaHash.Joaat("LAYOUT_CAR_SUV")));
        Assert.False(common.IsRecord(GtaHash.Joaat("SEAT_ANIM_CAR_STANDARD_DRIVER")));
        // By the end of a vehicle's name, but not by a few letters of it.
        Assert.True(Seat("flyers@in_seat@plane@streamer@default@front_left@normal@pilot@base")!.IsLike("216cstreamer"));
        Assert.False(Seat("car@in_seat@van@rv@front_left@normal@base")!.IsLike("journeyrv"));
        // What the drivers' of the whole group is called, which no file has to say.
        Assert.Equal(Vehicles + "motorbike@in_seat@quad@default@front@normal@base", Seat("motorbike@in_seat@quad@verus@front@normal@base")!.Usual);
        Assert.Equal(Vehicles + "car@in_seat@standard@default@front_left@normal@base", Seat("car@in_seat@standard@default@rear_right@normal@shuffles@to_rear_left")!.Usual);
        // The usual way before others: at rest, on both feet, on one, both hands on the wheel, and last what starts from there.
        string[] ways = ["base", "base@still", "base@stance_centre", "base@stance_left", "steer@two_hand", "shuffles@to_front_right"];
        Assert.Equal(ways, Enumerable.Reverse(ways).OrderBy(way => Seat($"car@in_seat@standard@default@front_left@normal@{way}")!.Rank));
    }

    [Theory]
    [InlineData("car@in_seat@standard@default@front_left@dog@base")]
    [InlineData("car@in_seat@standard@default@front_left@female@base")]
    [InlineData("flyers@in_seat@heli@cargobob@default@rear_left_combat@normal@base")]
    [InlineData("bicycle@in_seat@bmx@default@front@normal@base@stance_left@slope@down")]
    [InlineData("car@in_seat@standard@default@front_left@normal@base_variations@elbow_rest_arm")]
    [InlineData("flyers@in_seat@plane@jumbo@front_left@normal@pilot@steer@l_hand")]
    [InlineData("car@enter_exit@standard@default@front_left@normal@base")]
    [InlineData("flyers@in_seat@heli@cargobob@default@rappel_rear@normal@base")]
    public void WhatIsntHowOneSitsIsLeftOut(string dictionary) => Assert.Null(Seat(dictionary));

    // ------------------------------------------------------------------ controls

    static Gta6SceneModel With(params (string Spot, Vector3 At)[] spots) =>
        Gta6SceneModel.Box(Vector3.One) with { Spots = spots.ToDictionary(spot => spot.Spot, spot => new Gta6Placement(spot.At, Quaternion.Identity)) };

    static void Near(Vector3? expected, Gta6SceneModel model, string seat, int side, Vector3 palm)
    {
        var near = Gta6SeatControls.Near(model, seat, side, palm);
        Assert.Equal(expected == null, near == null);
        Same(expected ?? default, near ?? default);
    }

    [Fact]
    public void AHandGoesToTheNearestOfTheWheelsRim()
    {
        var wheel = new Vector3(0.4f, -0.5f, 0.4f);
        var car = With(("seat_dside_f", default), ("seat_pside_f", default), ("steeringwheel", wheel));
        Near(wheel + new Vector3(0.18f, 0, 0), car, "seat_dside_f", 1, wheel + new Vector3(0.3f, 0.2f, 0));
        Near(wheel + new Vector3(0, 0, -0.18f), car, "seat_dside_f", -1, wheel + new Vector3(0, -0.1f, -0.05f));
        Near(wheel, car, "seat_dside_f", 1, wheel);
        // One that is tilted has its rim so too.
        var tilted = car with { Spots = new Dictionary<string, Gta6Placement>(car.Spots) { ["steeringwheel"] = new(wheel, Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 6)) } };
        Near(wheel + new Vector3(0, -0.18f * 0.5f, 0.18f * MathF.Sqrt(0.75f)), tilted, "seat_dside_f", 1, wheel + new Vector3(0, -0.05f, 0.5f));
        Assert.True(Gta6SeatControls.IsFor(car, "seat_dside_f"));
        Assert.False(Gta6SeatControls.IsFor(car, "seat_pside_f") || Gta6SeatControls.Flies(car));
    }

    [Fact]
    public void GripsMadeForAHandComeFirst()
    {
        var (left, right) = (new Vector3(0.45f, -0.9f, 0.5f), new Vector3(0.2f, -0.9f, 0.5f));
        var plane = With(("seat_dside_f", default), ("seat_pside_f", default), ("yoke_dside", new(0.3f, -1.1f, 0.4f)), ("ik_yoke_dside_hand_l", left), ("ik_yoke_dside_hand_r", right),
            ("ik_yoke_pside_hand_l", -right), ("ik_yoke_pside_hand_r", -left), ("steeringwheel", default));
        Near(left, plane, "seat_dside_f", 1, default);
        Near(right, plane, "seat_dside_f", -1, default);
        Near(-left, plane, "seat_pside_f", -1, default);
        // Both pilots have something to fly it with.
        Assert.True(Gta6SeatControls.IsFor(plane, "seat_dside_f") && Gta6SeatControls.IsFor(plane, "seat_pside_f") && Gta6SeatControls.Flies(plane));
        // A stick between the knees, and the throttle in the left hand.
        var jet = With(("seat_dside_f", default), ("ik_yoke_dside_hand", right), ("ik_throttle_plane", left));
        Near(right, jet, "seat_dside_f", -1, default);
        Near(left, jet, "seat_dside_f", 1, default);
        // Handlebars of which only the right grip has a bone, as it turns.
        var bike = With(("seat_f", default), ("handlebars", new(0, -0.5f, 0.9f)), ("throttle_mover", new(-0.35f, -0.45f, 0.95f)));
        Near(new(0.35f, -0.45f, 0.95f), bike, "seat_f", 1, default);
        Near(new(-0.35f, -0.45f, 0.95f), bike, "seat_f", -1, default);
        Assert.Equal("seat_f", Gta6SeatControls.Driver(bike));
        // What is in the middle is no grip.
        Near(null, With(("seat_f", default), ("throttle_mover", new(-0.02f, -0.45f, 0.95f))), "seat_f", 1, default);
        // Nobody drives a trailer.
        Assert.Null(Gta6SeatControls.Driver(With(("seat_dside_r", default))));
    }

    // ------------------------------------------------------------------ the pose

    const string Drives = """{"op":"add","what":"vehicle","model":"bison","name":"car"},{"op":"set","who":"ped1","seat":"car"}""";

    // One who sits up straight at a wheel like the bison's, the left hand some centimetres off it and the right one beside the seat.
    static readonly Gta6AnimationProject Sitting = MakeSitting();

    static Gta6AnimationProject MakeSitting()
    {
        var project = Edited(new Gta6AnimationProject { Name = "sit", LastFrame = 10 }, $$"""
            [{{Drives}},{"op":"key","bone":"L_Thigh","frame":0,"aim":"0.1,-1,0.1"},{"op":"key","bone":"R_Thigh","frame":0,"aim":"-0.1,-1,0.1"},{"op":"key","bone":"Head","frame":0,"turnBy":[0,0,12]}]
            """);
        var (scene, ped) = (new Gta6Scene(project, Assets), project.Peds[0]);
        foreach (var (hand, palm) in new[] { ("SKEL_L_Hand", new Vector3(0.26f, -0.3f, 0.4f)), ("SKEL_R_Hand", new Vector3(-0.2f, -0.02f, 0.05f)) })
        {
            var turn = scene.Spot(ped.Name, hand, 0).Turn;
            scene.Reach(ped, hand, 0, scene.Place(ped, 0).Apply(palm) - Vector3.Transform(Gta6Scene.Palm, turn), turn: turn);
        }
        return project;
    }

    static readonly Gta6SceneAssets Seated = MakeSeated();

    static Gta6SceneAssets MakeSeated()
    {
        var (data, flags) = Gta6ClipDictionaryWriter.Write("sits", [Assert.Single(new Gta6Scene(Sitting, Assets).ToClips()).Clip]);
        var clips = Gta6ClipDictionary.Load(data, flags);
        return Assets with
        {
            Clips = (dictionary, _) => dictionary == "sits" ? clips : throw new ArgumentException($"no {dictionary}"),
            Sits = (vehicle, seat) => vehicle.Model == "bison" ? ("sits", "sit") : throw new ArgumentException($"The game has no clips of sitting in {seat} of {vehicle.Model}."),
        };
    }

    static Gta6AnimationProject InSeat(string scene) => Gta6AnimationEdit.ApplyAll(new Gta6AnimationProject(), Gta6AnimationEdit.Read($$"""[{{scene}},{"op":"pose","pose":"in-seat","frame":5}]"""), Seated);

    // Where a bone of the first ped is from the seat, or the palm on it.
    static Vector3 FromSeat(Gta6AnimationProject project, int frame, string bone, Vector3 on = default)
    {
        var scene = new Gta6Scene(project, Seated);
        return scene.Place(project.Peds[0], frame).Undo(scene.Spot("ped1", "SKEL_" + bone, frame).Apply(on));
    }

    [Fact]
    public void APedSitsAsTheGamesPeopleDo()
    {
        var project = InSeat(Drives + """,{"op":"set","who":"car","at":[3,1,0],"heading":90}""");
        foreach (string bone in new[] { "ROOT", "Head", "L_Calf", "R_Foot", "R_Hand", "L_UpperArm" })
            Same(FromSeat(Sitting, 0, bone), FromSeat(project, 5, bone), 0.01f);
        // The hand that is near the wheel is on its rim, turned as in the clip; the other one rests.
        var scene = new Gta6Scene(project, Seated);
        var palm = scene.Spot("car", "steeringwheel", 5).Undo(scene.Spot("ped1", "SKEL_L_Hand", 5).Apply(Gta6Scene.Palm));
        Same(Vector3.Normalize(palm with { Y = 0 }) * 0.18f, palm, 5e-3f);
        Assert.InRange(Vector3.Distance(FromSeat(Sitting, 0, "L_Hand", Gta6Scene.Palm), FromSeat(project, 5, "L_Hand", Gta6Scene.Palm)), 0.04f, 0.12f);
        // Beside the driver nobody holds a wheel.
        project = InSeat(Drives.Replace("\"seat\":\"car\"", "\"seat\":\"car/seat_pside_f\""));
        Same(FromSeat(Sitting, 0, "L_Hand"), FromSeat(project, 5, "L_Hand"), 0.01f);
    }

    [Fact]
    public void ThePoseSaysWhatItNeeds()
    {
        string Refused(string scene, Gta6SceneAssets assets) => Assert.Throws<ArgumentException>(() =>
            Gta6AnimationEdit.ApplyAll(new Gta6AnimationProject(), Gta6AnimationEdit.Read($$"""[{{scene}},{"op":"pose","pose":"in-seat","frame":0}]"""), assets)).Message;
        Assert.Contains("ped1 sits in nothing", Refused("""{"op":"set","fps":30}""", Seated));
        Assert.Contains("no game here", Refused(Drives, Assets));
        Assert.Contains("no clips of sitting in seat_dside_f of asterope2", Refused(Drives.Replace("bison", "asterope2"), Seated));
    }

    // ------------------------------------------------------------------ the game

    [Gta6GameFact]
    public void TheGameSaysHowOneSitsInItsVehicles()
    {
        string game = Gta6GameFactAttribute.Folder;
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(game, Rpf9Keys.ExecutableName))!;
        var skeletons = new Dictionary<bool, Gta6TargetSkeleton>();
        Gta6TargetSkeleton Body(bool female) => skeletons.TryGetValue(female, out var body) ? body : skeletons[female] = Gta6TargetSkeleton.From(
            Gta6PedAssembly.LoadBodySkeleton(game, keys, female ? Gta6ClipMatch.DefaultFemaleBody : Gta6ClipMatch.DefaultMaleBody).ToSkeleton());
        string mods = Gta6SceneModelsTests.WithPorts();
        var (models, clips) = (new Gta6SceneModels(game, keys, mods), new Gta6ClipLibrary(game, keys));
        var seats = new Gta6SeatClips(models, clips, new Gta6VehicleLayouts(game, keys), Body);
        (string, string) Sits(string vehicle, string seat) => seats.Find(new Gta6SceneObject { Name = "it", Kind = Gta6ObjectKind.Vehicle, Model = vehicle }, seat) is var (dictionary, clip) ? (dictionary[Vehicles.Length..], clip) : default;
        // Made for the very vehicle.
        Assert.Equal(("flyers@in_seat@plane@mammatus@front_left@normal@pilot@base", "sit"), Sits("mammatus", "seat_dside_f"));
        // A ported one is sat in like the one it is built on.
        Assert.Equal(Sits("mammatus", "seat_dside_f"), Sits("my_plane", "seat_dside_f"));
        // By the records of its layout: a car's seats, and a quad's, whose clips no file of the game names.
        Assert.Equal(("car@in_seat@standard@default@front_right@normal@base", "sit"), Sits("asterope2", "seat_pside_f"));
        Assert.Equal(("motorbike@in_seat@quad@default@front@normal@base", "no_lean"), Sits("blazer4", "seat_dside_f"));
        Assert.Contains("no clips of sitting in seat_pside_f of blast", Assert.Throws<ArgumentException>(() => Sits("blast", "seat_pside_f")).Message);
        // In the pose for it, the palms of who flies are on the yoke.
        var assets = new Gta6SceneAssets(Body, models.Load, (source, female) => clips.Read(source, female, Body(female)), null, seats.Find);
        var project = Gta6AnimationEdit.ApplyAll(new Gta6AnimationProject(), Gta6AnimationEdit.Read("""[{"op":"add","what":"vehicle","model":"mammatus","name":"plane"},{"op":"set","who":"ped1","seat":"plane"},{"op":"pose","pose":"in-seat","frame":0}]"""), assets);
        var scene = new Gta6Scene(project, assets);
        foreach (string side in new[] { "L", "R" })
            Same(scene.Spot("plane", $"ik_yoke_dside_hand_{side.ToLowerInvariant()}", 0).Position, scene.Spot("ped1", $"SKEL_{side}_Hand", 0).Apply(Gta6Scene.Palm), 0.01f);
        Directory.Delete(mods, recursive: true);
    }
}
