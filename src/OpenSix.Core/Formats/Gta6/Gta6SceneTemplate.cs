using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>A small animation to start from: who and what is in it, and keys that already do something.</summary>
public sealed partial class Gta6SceneTemplate
{
    readonly Action<Gta6AnimationProject, Gta6SceneAssets> make;

    Gta6SceneTemplate(string name, string title, string description, Action<Gta6AnimationProject, Gta6SceneAssets> make) =>
        (Name, Title, Description, this.make) = (name, title, description, make);

    public string Name { get; }
    public string Title { get; }
    public string Description { get; }

    // A sedan: other cars get parts such as bumpers from what they are modded with.
    const string Car = "asterope2";
    const string Plane = "mammatus", Helicopter = "maverick";
    const string Driver = "seat_dside_f", Passenger = "seat_pside_f", Wheel = "steeringwheel";
    const float Degree = MathF.PI / 180;
    const string LeftHand = "SKEL_L_Hand", RightHand = "SKEL_R_Hand", LeftFoot = "SKEL_L_Foot", RightFoot = "SKEL_R_Foot";

    public static readonly IReadOnlyList<Gta6SceneTemplate> All =
    [
        new("walk", "A walk", "Two steps of Jason's own walk, to change: they loop, and the console's animwalk walks with them", (project, assets) => Go(project, Gta6ClipLibrary.Walk(false), assets)),
        new("run", "A run", "Two steps of Jason's own run, to change", (project, assets) => Go(project, Gta6ClipLibrary.Run(false), assets)),
        new("handshake", "Two peds: handshake", "Jason and Lucia face each other and shake hands", Handshake),
        new("drive", "Driving a car", "Both hands on the steering wheel, a look to the side", Drive),
        new("car-talk", "Two peds in a car", "Jason drives, Lucia sits beside and turns to talk", CarTalk),
        new("shoot-pistol", "Shooting a pistol", "Jason raises a pistol with both hands and shoots three times", ShootPistol),
        new("shoot-rifle", "Shooting a rifle", "Jason brings a rifle to the shoulder and shoots two bursts", ShootRifle),
        new("fly-plane", "Flying a plane", "A small plane in the air rolls into a turn and out of it; its yoke, rudder and ailerons move along, and two cameras fly with it", FlyPlane),
        new("fly-heli", "Flying a helicopter", "Hovers, dips its nose and flies off into a turn, the pilot's hands on both sticks", FlyHelicopter),
        new("wall-climb", "Climbing a wall", "Hand over hand up a wall, as Spider-Man does", WallClimb),
        new("car-lift", "Lifting a car", "Grabs a car by its front and lifts it off the ground", CarLift),
        new("open-chest", "Opening a chest", "Lifts the lid of a tool chest and looks in; the lid has keys of its own, and the hands hold on to it", OpenChest),
    ];

    public static Gta6SceneTemplate Find(string name) => All.FirstOrDefault(template => template.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase))
        ?? throw new ArgumentException($"There is no template \"{name}\". There are {string.Join(", ", All.Select(template => template.Name))}.");

    public Gta6AnimationProject Create(Gta6SceneAssets assets)
    {
        var project = new Gta6AnimationProject { Name = Name.Replace('-', '_') };
        make(project, assets);
        return project;
    }

    static void Pose(Gta6AnimationProject project, Gta6ScenePed ped, string pose, int frame, Gta6SceneAssets assets) => Gta6ReadyPose.Find(pose).Apply(project, ped, frame, assets);

    static void Turn(Gta6ScenePed ped, string bone, params (int Frame, Vector3 Degrees)[] turns)
    {
        foreach (var (frame, degrees) in turns)
            ped.SetKey(new Gta6KeyPlace(bone, frame), new Gta6PoseKey(Gta6AnimationProject.FromAngles(degrees)));
    }

    static void Go(Gta6AnimationProject project, string clips, Gta6SceneAssets assets) =>
        new Gta6AnimationEdit { Op = Gta6EditKind.Take, Clips = clips, Clip = Gta6ClipLibrary.Ahead, Cycle = true, Accuracy = 2 }.Apply(project, assets);

    // ------------------------------------------------------------------ two peds

    static void Handshake(Gta6AnimationProject project, Gta6SceneAssets assets)
    {
        const int Reach = 18, Leave = 54, Opens = 4;
        const float Between = 0.82f;
        project.LastFrame = 75;
        var jason = project.Peds[0];
        var lucia = project.AddPed(female: true);
        (lucia.At, lucia.Heading) = (new Vector3(0, -Between, 0), 180);
        foreach (var ped in project.Peds)
        {
            Pose(project, ped, "stand", 0, assets);
            Pose(project, ped, "stand", project.LastFrame, assets);
        }
        // His hand goes to the middle and up and down; hers holds on it. The palms are against each other, thumbs up, and the fingers go round the other's hand from below.
        var scene = new Gta6Scene(project, assets);
        Gta6Placement Hand(int ahead)
        {
            const float PalmLength = 0.075f, PalmThick = 0.022f;
            var fingers = Vector3.Normalize(new Vector3(0, ahead, -0.55f));
            return HandAt(new Vector3(0, -Between / 2, 0.14f), new Vector3(PalmLength, 0, -PalmThick), fingers, Vector3.UnitZ);
        }
        var his = Hand(-1);
        foreach (var (frame, up) in new[] { (Reach, 0f), (25, 0.05f), (32, -0.05f), (39, 0.05f), (46, -0.02f), (Leave, 0) })
            scene.Reach(jason, RightHand, frame, his.Position + new Vector3(0, 0, up), turn: his.Turn);
        foreach (var (frame, shape) in new[] { (Reach - Opens, "flat"), (Reach, "clasp"), (Leave, "clasp"), (Leave + Opens, "flat") })
            Gta6HandPose.Find(shape).Apply(jason, assets.Skeleton(jason.Female), RightHand, frame);
        var hers = scene.Spot(jason.Name, RightHand, Reach).Undo(Hand(1));
        lucia.Holds.Add(new Gta6LimbHold(RightHand, Reach, Leave, jason.Name, RightHand, hers.Position, hers.Turn) { HandPose = Gta6HandPose.Find("clasp") });
    }

    // ------------------------------------------------------------------ cars

    // As the game's own people sit there, a driver's hands on the controls.
    static void Seat(Gta6AnimationProject project, Gta6ScenePed ped, Gta6SceneObject vehicle, string seat, Gta6SceneAssets assets)
    {
        (ped.SeatOf, ped.Seat) = (vehicle.Name, seat);
        Gta6ReadyPose.InSeat.Apply(project, ped, 0, assets);
    }

    // Keeps the hands of one who is seated where they are on what the vehicle is steered with, while that and the body move.
    static void HoldOnTo(Gta6AnimationProject project, Gta6ScenePed ped, Gta6SceneAssets assets, params (string Hand, string Control)[] controls)
    {
        var scene = new Gta6Scene(project, assets);
        foreach (var (hand, control) in controls)
            ped.Holds.Add(scene.HoldHere(ped, hand, 0, project.LastFrame, ped.SeatOf, control));
    }

    static (Gta6SceneObject Car, Gta6ScenePed Driver) SeatedDriver(Gta6AnimationProject project, Gta6SceneAssets assets)
    {
        project.LastFrame = 90;
        var car = project.AddObject(Gta6ObjectKind.Vehicle, Car, "car");
        var driver = project.Peds[0];
        Seat(project, driver, car, Driver, assets);
        HoldOnTo(project, driver, assets, (LeftHand, Wheel), (RightHand, Wheel));
        return (car, driver);
    }

    static void Drive(Gta6AnimationProject project, Gta6SceneAssets assets)
    {
        var (_, driver) = SeatedDriver(project, assets);
        LookAside(project, driver, assets, 1);
    }

    static void CarTalk(Gta6AnimationProject project, Gta6SceneAssets assets)
    {
        var (car, driver) = SeatedDriver(project, assets);
        var passenger = project.AddPed(female: true);
        Seat(project, passenger, car, Passenger, assets);
        // Each looks at the other: he to his right, she to her left.
        LookAside(project, driver, assets, -1);
        LookAside(project, passenger, assets, 1);
    }

    // Turns the head to the ped's left (1) or right (-1) from how it is at the start, and back.
    static void LookAside(Gta6AnimationProject project, Gta6ScenePed ped, Gta6SceneAssets assets, int side)
    {
        var scene = new Gta6Scene(project, assets);
        var turns = new[] { "SKEL_Neck1", "SKEL_Head" }.Where(assets.Skeleton(ped.Female).Bones.Contains)
            .Select(bone => (Bone: bone, Start: ped.Sample(bone, 0).Rotation, Axes: scene.Axes(ped, bone, 0))).ToArray();
        foreach (var (bone, start, axes) in turns)
            foreach (var (frame, degrees) in new[] { (0, 0f), (20, 0), (32, 26), (62, 26), (76, 0) })
                ped.SetKey(new Gta6KeyPlace(bone, frame), new Gta6PoseKey(start * Quaternion.Conjugate(axes) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, side * degrees * Degree) * axes));
    }

    // ------------------------------------------------------------------ in the air

    // What a craft does at a frame: how far it leans to its left and has its nose up, in degrees; how fast it goes ahead and up, in metres a
    // second; and how fast it turns to its left, in degrees a second.
    readonly record struct Flight(float Bank, float NoseUp, float Speed, float Climb, float Turning);

    // The frames between the keys of what flies.
    const int FlightStep = 10;

    const float Gravity = 9.81f;

    // From 0 to 1 between two frames, gently.
    static float Eased(float frame, int from, int to)
    {
        float t = Math.Clamp((frame - from) / (to - from), 0, 1);
        return t * t * (3 - 2 * t);
    }

    // Jason at the controls of a craft that is in the air.
    static (Gta6SceneObject Craft, Gta6ScenePed Pilot) SeatedPilot(Gta6AnimationProject project, string model, float height, Gta6SceneAssets assets)
    {
        project.LastFrame = 180;
        var craft = project.AddObject(Gta6ObjectKind.Vehicle, model, model == Plane ? "plane" : "heli");
        (craft.At, craft.EngineOn) = (new Vector3(0, 0, height), true);
        var pilot = project.Peds[0];
        Seat(project, pilot, craft, Driver, assets);
        return (craft, pilot);
    }

    static void Fly(Gta6AnimationProject project, Gta6SceneObject craft, Func<int, Flight> flies)
    {
        var (way, heading) = (Vector3.Zero, 0f);
        for (int frame = 0; frame <= project.LastFrame; frame++)
        {
            var now = flies(frame);
            var headed = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, heading * Degree);
            if (frame % FlightStep == 0)
                craft.SetKey(new Gta6KeyPlace(Gta6SceneObject.Track, frame), new Gta6PoseKey(headed * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -now.NoseUp * Degree) *
                    Quaternion.CreateFromAxisAngle(Vector3.UnitY, now.Bank * Degree), way, Gta6KeyEase.Flow));
            way += (Vector3.Transform(-Vector3.UnitY, headed) * now.Speed + Vector3.UnitZ * now.Climb) / project.FramesPerSecond;
            heading += now.Turning / project.FramesPerSecond;
        }
    }

    // Moves a part of a craft all the way: about its own axes, X to its right, Y ahead and Z up, and along the craft's sides.
    static void Steer(Gta6AnimationProject project, Gta6SceneObject craft, Gta6SceneAssets assets, string part, Func<int, Vector3> degrees, Func<int, Vector3>? moved = null)
    {
        if (assets.Model(craft).Parts.Find(part) is not { } found)
            return;
        for (int frame = 0; frame <= project.LastFrame; frame += FlightStep)
            craft.SetKey(new Gta6KeyPlace(found.Bone, frame), new Gta6PoseKey(Gta6AnimationProject.FromAngles(degrees(frame)), moved?.Invoke(frame) ?? Vector3.Zero, Gta6KeyEase.Flow));
    }

    // One camera flies along outside, another one is fixed in the cockpit and looks at the pilot.
    static void Film(Gta6AnimationProject project, Gta6SceneObject craft, Gta6SceneAssets assets, Vector3 outside, Vector3 inside)
    {
        const int Inside = 70, Again = 120;
        void Add(string name, string? spot, Vector3 at, string lookAt, float degrees, int frame) => new Gta6AnimationEdit
        {
            Op = Gta6EditKind.Add, What = Gta6SceneThing.Camera, Name = name, On = craft.Name, Spot = spot, At = [at.X, at.Y, at.Z], LookAt = lookAt, Fov = degrees, Frame = frame,
        }.Apply(project, assets);
        Add("outside", null, outside, craft.Name, 45, 0);
        Add("cockpit", "chassis", inside, $"{project.Peds[0].Name}/SKEL_Spine4", 65, Inside);
        project.Cut(Again, project.Camera("outside"));
    }

    static void FlyPlane(Gta6AnimationProject project, Gta6SceneAssets assets)
    {
        const float Bank = 38, Speed = 45, Height = 60;
        var (plane, pilot) = SeatedPilot(project, Plane, Height, assets);
        float Banked(int frame) => Bank * (Eased(frame, 20, 60) - Eased(frame, 115, 155));
        // How hard it rolls to its left, -1 to 1: the yoke is turned only while it does.
        float Rolls(int frame) => (Banked(frame + 1) - Banked(frame - 1)) / 2 / (Bank * 1.5f / 40);
        float Pulls(int frame) => Banked(frame) / Bank;
        Fly(project, plane, frame => new Flight(Banked(frame), 4 * Pulls(frame), Speed, 3 * Pulls(frame), Gravity * MathF.Tan(Banked(frame) * Degree) / Speed / Degree));
        foreach (string yoke in new[] { "yoke_dside", "yoke_pside" })
            Steer(project, plane, assets, yoke, frame => new Vector3(0, -20 * Rolls(frame), 0), frame => new Vector3(0, 0.04f * Pulls(frame), 0));
        // The right aileron's bone is turned over.
        foreach (var (aileron, side) in new[] { ("aileron_l", -1), ("aileron_r", 1) })
            Steer(project, plane, assets, aileron, frame => new Vector3(side * 18 * Rolls(frame), 0, 0));
        foreach (string elevator in new[] { "elevator_l", "elevator_r" })
            Steer(project, plane, assets, elevator, frame => new Vector3(-7 * Pulls(frame), 0, 0));
        Steer(project, plane, assets, "rudder", frame => new Vector3(0, 0, -6 * Rolls(frame)));
        HoldOnTo(project, pilot, assets, (LeftHand, "yoke_dside"), (RightHand, "yoke_dside"));
        LookAside(project, pilot, assets, 1);
        Film(project, plane, assets, new Vector3(10, 7, 2.5f), new Vector3(-0.2f, -1.3f, 1));
    }

    static void FlyHelicopter(Gta6AnimationProject project, Gta6SceneAssets assets)
    {
        const float Height = 12;
        var (heli, pilot) = SeatedPilot(project, Helicopter, Height, assets);
        // Its nose goes down to pick up speed, and nearly up again.
        float Dips(int frame) => Eased(frame, 25, 60) - 0.7f * Eased(frame, 120, 160);
        float Leans(int frame) => Eased(frame, 60, 95) - 0.6f * Eased(frame, 135, 170);
        float Speed(int frame) => Enumerable.Range(0, frame).Sum(past => Gravity * MathF.Tan(14 * Dips(past) * Degree)) / project.FramesPerSecond;
        Fly(project, heli, frame => new Flight(16 * Leans(frame), -14 * Dips(frame), Speed(frame), 2 * Dips(frame), 18 * Leans(frame)));
        Steer(project, heli, assets, "cyclic_dside_mover", frame => new Vector3(-9 * Dips(frame), -7 * Leans(frame), 0));
        Steer(project, heli, assets, "collective_dside_mover", frame => new Vector3(8 * Dips(frame), 0, 0));
        HoldOnTo(project, pilot, assets, (LeftHand, "collective_dside_mover"), (RightHand, "cyclic_dside_mover"));
        LookAside(project, pilot, assets, 1);
        Film(project, heli, assets, new Vector3(9, -9, 1), new Vector3(-0.25f, -1.95f, 1));
    }

    // ------------------------------------------------------------------ walls and weights

    static void WallClimb(Gta6AnimationProject project, Gta6SceneAssets assets)
    {
        const int Steps = 6, StepFrames = 12, MoveFrames = 8;
        const float StepHeight = 0.36f, Thick = 0.3f;
        project.LastFrame = Steps * StepFrames;
        var wall = project.AddObject(Gta6ObjectKind.Box, null, "wall");
        wall.Size = new Vector3(4, Thick, 6);
        wall.At = new Vector3(0, -Gta6ReadyPose.WallAt - Thick / 2, 0);
        var ped = project.Peds[0];
        ped.Climbs = true;
        string[] poses = ["climb-left", "climb-right"];
        for (int step = 0; step <= Steps; step++)
        {
            int frame = step * StepFrames;
            Pose(project, ped, poses[step % 2], frame, assets);
            var root = new Gta6KeyPlace(Gta6ScenePed.RootBone, frame);
            var key = ped.KeyAt(root)!;
            ped.SetKey(root, key with { Offset = key.Offset + new Vector3(0, 0, step * StepHeight) });
        }
        // A hand or foot stays on the wall while the body goes past it, then moves up to its next place.
        var scene = new Gta6Scene(project, assets);
        for (int step = 0; step <= Steps; step++)
        {
            bool left = step % 2 == 0;
            int frame = step * StepFrames, until = Math.Min(project.LastFrame, frame + 2 * StepFrames - MoveFrames);
            foreach (string limb in left ? new[] { LeftHand, RightFoot } : [RightHand, LeftFoot])
                ped.Holds.Add(scene.HoldHere(ped, limb, frame, until, wall.Name, null));
            if (step == 0)
                foreach (string limb in new[] { RightHand, LeftFoot })
                    ped.Holds.Add(scene.HoldHere(ped, limb, 0, StepFrames - MoveFrames, wall.Name, null));
        }
    }

    static void CarLift(Gta6AnimationProject project, Gta6SceneAssets assets)
    {
        const int Grab = 20, Raise = 26, Lift = 60, Shake = 80;
        const float HandsUp = 1.7f, Apart = 0.3f;
        project.LastFrame = 100;
        var ped = project.Peds[0];
        var car = project.AddObject(Gta6ObjectKind.Vehicle, Car, "car");
        var model = assets.Model(car);
        // Its front faces the ped, near enough to be grabbed from below.
        car.Heading = 180;
        car.At = new Vector3(0, model.Low.Y - 0.24f, 0);
        // It turns about where its rear wheels stand, until what the hands hold is as high as they reach.
        var rear = new Vector3(0, model.Spots.TryGetValue("wheel_lr", out var wheel) ? wheel.Position.Y : model.High.Y, model.Low.Z);
        var grip = new Vector3(0, model.Low.Y + 0.02f, model.Low.Z + 0.21f);
        float forward = rear.Y - grip.Y, high = grip.Z - rear.Z, reach = MathF.Sqrt(forward * forward + high * high);
        float raised = MathF.Asin(Math.Min(0.6f, HandsUp / reach)) - MathF.Atan2(high, forward);
        var heading = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI);
        foreach (var (frame, part) in new[] { (0, 0f), (Raise, 0), (Lift, 1), (Shake, 0.96f), (project.LastFrame, 1) })
        {
            // About +X, its front (-Y) goes down: up is the other way.
            var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -raised * part);
            car.SetKey(new Gta6KeyPlace(Gta6SceneObject.Track, frame), new Gta6PoseKey(turn, Vector3.Transform(rear - Vector3.Transform(rear, turn), heading)));
        }

        Pose(project, ped, "stand", 0, assets);
        foreach (int frame in new[] { Grab, Raise })
            (Gta6ReadyPose.Find("lift-low") with { Lean = 78 }).Apply(project, ped, frame, assets);
        // As its front rises it also moves away: the ped steps under it.
        var scene = new Gta6Scene(project, assets);
        float under = scene.Place(car, Lift).Apply(grip).Y + 0.12f;
        foreach (int frame in new[] { Lift, project.LastFrame })
        {
            Pose(project, ped, "lift-high", frame, assets);
            var root = new Gta6KeyPlace(Gta6ScenePed.RootBone, frame);
            var key = ped.KeyAt(root)!;
            ped.SetKey(root, key with { Offset = key.Offset + new Vector3(0, under, 0) });
        }
        // Palms up under its edge, the fingers to the car. His left is the car's right.
        foreach (var (hand, side) in new[] { (LeftHand, 1), (RightHand, -1) })
            ped.Holds.Add(new Gta6LimbHold(hand, Grab, project.LastFrame, car.Name, null, grip with { X = -side * Apart }, Quaternion.Conjugate(scene.Place(car, 0).Turn) * Gta6Scene.HandTurn(-Vector3.UnitY, side * Vector3.UnitX)) { HandPose = Gta6HandPose.Find("flat") });
        foreach (var (foot, step) in new[] { (LeftFoot, 34), (RightFoot, 44) })
        {
            ped.Holds.Add(scene.HoldHere(ped, foot, Grab, step, null, null));
            // Where the foot is in the pose it has at the end.
            ped.Holds.Add(scene.HoldHere(ped, foot, Lift, project.LastFrame, null, null) with { From = step + 10 });
        }
    }

    // ------------------------------------------------------------------ things that open

    // Its lid is a part of its own, which hangs on the side away from the ped.
    const string Chest = "prop_am_con_chest_lockup_01a", Lid = "lid";

    static void OpenChest(Gta6AnimationProject project, Gta6SceneAssets assets)
    {
        const int Grab = 20, LetGo = 44, Opened = 54, LookIn = 66, Rise = 92, Approach = 5;
        const float Before = 0.3f, Lifted = 48, Open = 80;
        project.LastFrame = 112;
        var ped = project.Peds[0];
        var chest = project.AddObject(Gta6ObjectKind.Prop, Chest, "chest");
        var model = assets.Model(chest);
        chest.At = new Vector3(0, -Before - model.High.Y, 0);
        var scene = new Gta6Scene(project, assets);
        // The ped lifts the lid as far as the arms reach. From there it goes on by itself.
        string bone = model.Parts.Find(Lid)!.Bone;
        var axes = scene.Axes(chest, bone, 0);
        foreach (var (frame, degrees) in new[] { (0, 0f), (Grab, 0), (LetGo, Lifted), (Opened, Open), (project.LastFrame, Open) })
            chest.SetKey(new Gta6KeyPlace(bone, frame), new Gta6PoseKey(Quaternion.Conjugate(axes) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, degrees * MathF.PI / 180) * axes, Ease: Gta6KeyEase.Flow));

        var stand = Gta6ReadyPose.Find("stand");
        var bent = Gta6ReadyPose.Find("lift-low") with { Lean = 64, Hips = new Vector3(0, 0.23f, -0.32f), Reaches = [] };
        var lifting = stand with { Lean = 22, Hips = new Vector3(0, 0.03f, 0) };
        var looking = stand with { Lean = 62, Hips = new Vector3(0, 0.15f, -0.15f) };
        foreach (var (frame, pose) in new[] { (0, stand), (Grab, bent), (LetGo, lifting), (LookIn, looking), (Rise, looking), (project.LastFrame, stand) })
            pose.Apply(project, ped, frame, assets);
        foreach (string foot in new[] { LeftFoot, RightFoot })
            ped.Holds.Add(scene.HoldHere(ped, foot, 0, project.LastFrame, null, null));

        // The hands take the handle in the middle of the lid's front from below, palms up, and leave it that way. Then they lean on the rim.
        var lid = scene.Spot(chest.Name, Lid, Grab);
        var below = new Vector3(0, 0.1f, -0.06f);
        foreach (var (hand, side) in new[] { (LeftHand, 1), (RightHand, -1) })
        {
            var handle = new Vector3(side * 0.052f, -Before - 0.003f, lid.Position.Z - 0.041f);
            var held = lid.Undo(HandAt(handle, new Vector3(0.085f, 0, side * 0.033f), -Vector3.UnitY, side * Vector3.UnitX));
            ped.Holds.Add(new Gta6LimbHold(hand, Grab, LetGo, chest.Name, Lid, held.Position, held.Turn) { HandPose = Gta6HandPose.Find("grip") });
            foreach (var (frame, on, away) in new[] { (Grab - Approach, Grab, below), (Grab, Grab, Vector3.Zero), (LetGo, LetGo, Vector3.Zero), (LetGo + Approach, LetGo, below) })
            {
                var at = scene.Spot(chest.Name, Lid, on).Apply(held);
                scene.Reach(ped, hand, frame, at.Position + away, turn: at.Turn);
            }
            var rim = HandAt(new Vector3(side * 0.28f, -Before - 0.078f, Gta6Scene.Ground + 0.646f), new Vector3(0.075f, 0, side * 0.025f),
                Vector3.Normalize(new Vector3(0, -1, -0.2f)), -side * Vector3.UnitX);
            foreach (int frame in new[] { LookIn, Rise })
                scene.Reach(ped, hand, frame, rim.Position, turn: rim.Turn);
        }
        ped.Look(new Gta6Look(12, Rise, chest.Name, null, Vector3.Zero));
    }

    // Where a hand's bone is when a place of its own space, in its palm, is at a point: out of the palm is -Z in the right hand and Z in the left one.
    static Gta6Placement HandAt(Vector3 point, Vector3 inPalm, Vector3 fingers, Vector3 thumb)
    {
        var turn = Gta6Scene.HandTurn(fingers, thumb);
        return new Gta6Placement(point - Vector3.Transform(inPalm, turn), turn);
    }
}
