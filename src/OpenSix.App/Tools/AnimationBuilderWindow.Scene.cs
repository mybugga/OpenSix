using System.Globalization;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenSix.App.Viewers;
using OpenSix.Core.Formats.Gta6;
using Quaternion = System.Numerics.Quaternion;

namespace OpenSix.App.Tools;

/// <summary>
/// The window's scene: the peds and objects of the animation, of which one is picked to work on, where each stands or sits,
/// and the hands and feet that are held on something.
/// </summary>
public partial class AnimationBuilderWindow
{
    const string PlaceFormat = "0.###";
    // An object's smaller parts are picked from the list: a car has some 200 of them.
    const int MostPartDots = 30;

    sealed record PartRow(string Name, string Label);
    sealed record SeatRow(string Seat, string Label);
    sealed record HoldRow(Gta6Hold Hold, string Label);
    sealed record OnRow(string? On, string Label);
    sealed record SpotRow(string? Spot, string Label);

    // The ped or object worked on, by its name: undo and edits make new ones of the same name.
    string who = "ped1";
    Gta6Hold? pickedHold;

    Gta6ScenePart Part => project.Part(who) ?? project.Peds[0];
    Gta6Scene Scene => new(project, assets, Meanwhile);
    bool IsLimbPicked => bone != null && Part is Gta6ScenePed && Gta6LimbReach.Limbs.Contains(bone);

    void InitializeScene()
    {
        InitializeTools();
        Fill(NewMenu, [("Empty animation", null, () => StartNew(null)),
            .. Gta6SceneTemplate.All.Select(template => (template.Title, (string?)template.Description, (Action)(() => StartNew(template))))]);
        Fill(AddMenu,
        [
            ("Jason", null, () => Do(new Gta6AnimationEdit { Op = Gta6EditKind.Add, What = Gta6SceneThing.Ped, Ped = Gta6PlayerPed.Jason })),
            ("Lucia", null, () => Do(new Gta6AnimationEdit { Op = Gta6EditKind.Add, What = Gta6SceneThing.Ped, Ped = Gta6PlayerPed.Lucia })),
            ("Vehicle...", "One of the game's vehicles, to sit in, to lift or to open", () => AddModel(Gta6SceneThing.Vehicle)),
            ("Prop...", "One of the game's props, to carry, to use or to open", () => AddModel(Gta6SceneThing.Prop)),
            ("Weapon...", "One of the game's guns or other weapons, into the hand of the ped that is picked", AddWeapon),
            ("Wall", "A box to climb on. In the game it is the wall you face", () => Do(new Gta6AnimationEdit { Op = Gta6EditKind.Add, What = Gta6SceneThing.Box, Name = FreeName("wall"),
                Size = [4, 0.3f, 6], At = [0, -Gta6ReadyPose.WallAt - 0.15f, 0] })),
            ("Box", "A box of any size", () => Do(new Gta6AnimationEdit { Op = Gta6EditKind.Add, What = Gta6SceneThing.Box, Size = [0.5f, 0.5f, 0.5f] })),
            ("Effect...", "One of the game's particle effects, such as smoke or sparks: at a place, or on the hand or part that is picked", AddEffect),
            ("Effect of your own...", "One made in the Particle Builder and saved there", AddOwnEffect),
            ("Camera", "The game shows the scene through it while it plays. It starts with what you see now", AddCamera),
        ]);
    }

    static void Fill(ContextMenu menu, IEnumerable<(string Title, string? Hint, Action Action)> entries)
    {
        foreach (var (title, hint, action) in entries)
        {
            var entry = new MenuItem { Header = title, ToolTip = hint };
            entry.Click += (_, _) => action();
            menu.Items.Add(entry);
        }
    }

    void Menu_Click(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        button.ContextMenu.PlacementTarget = button;
        button.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        button.ContextMenu.IsOpen = true;
    }

    string FreeName(string name) => project.Part(name) == null ? name : Enumerable.Range(2, Gta6AnimationProject.MostObjects + 1).Select(n => $"{name}{n}").First(free => project.Part(free) == null);

    void AddModel(Gta6SceneThing what)
    {
        if (PickModel(what == Gta6SceneThing.Vehicle ? Gta6ObjectKind.Vehicle : Gta6ObjectKind.Prop, "") is { } model)
            Do(new Gta6AnimationEdit { Op = Gta6EditKind.Add, What = what, Model = model });
    }

    string? PickModel(Gta6ObjectKind kind, string words) => IsReady ? ModelPickerWindow.Pick(this, models, kind, assets, looks, settings, words) : null;

    void Do(Gta6AnimationEdit edit) => Do(edit, revision);

    // One that was started after an earlier change, as by a dialog.
    async void Do(Gta6AnimationEdit edit, int since) => await (making = Make(edit, since));

    // Makes an edit as the command line would, as one step of undo. One that can't be made says why and changes nothing.
    async Task<bool> Make(Gta6AnimationEdit wanted, int since)
    {
        Gta6AnimationEdit edit;
        Gta6AnimationProject edited;
        Gta6EditResult? result = null;
        int known;
        try
        {
            do
            {
                known = revision;
                edited = project.Clone();
                edit = wanted with { Who = NameNow(wanted.Who, since), On = NameNow(wanted.On, since) };
                if ((edit.Model ?? edit.Clips ?? edit.Effect ?? (edit.Pose == Gta6ReadyPose.InSeat.Name ? "how one sits there" : Gta6ReadyPose.IsTaken(edit.Pose) ? "the game's pose" : null)) is not { } loads)
                    result = edit.Apply(edited, assets);
                else if (!await job.Load($"Loading {loads}", async (_, cancellation) => await Task.Run(() =>
                    {
                        result = edit.Apply(edited, assets);
                        new Gta6Scene(edited, assets).ReadWeapons();
                    }, cancellation)))
                {
                    ShowProject();
                    return false;
                }
            }
            // What an AI changed while something was loaded stays: the edit is made once more, to that.
            while (known != revision);
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException)
        {
            // A pose of the user's own is read from its file.
            ShowProject();
            Status.Text = error.Message;
            return false;
        }
        Edit(() =>
        {
            project = edited;
            if (edit.Op == Gta6EditKind.Add)
                PickPart(result!.Who!);
            else if (edit.Name != null)
                Renamed(edit.Who!, result!.Who!);
        });
        string text = result!.Text;
        Status.Text = $"{char.ToUpperInvariant(text[0])}{text[1..]}.";
        return true;
    }

    // What is picked by one dot: an effect or a camera.
    static readonly Gta6TargetSkeleton OneDot = new([Gta6SceneObject.Track], [-1], [Quaternion.Identity], [Vector3.Zero]);

    // The picked ped's bones, or the place of what else is picked and an object's parts, to drag.
    void ShowHandles(float frame)
    {
        var scene = Scene;
        if (Part is Gta6ScenePed ped)
        {
            var (rotation, position) = scene.Bones(ped, frame);
            Skeleton.SetPose(assets.Skeleton(ped.Female), rotation, position, FingerIs == null ? bone : null, Gta6ScenePed.IsPosable, name => name == ped.MovingBone || Gta6LimbReach.Limbs.Contains(name),
                bone == ped.MovingBone ? scene.Place(ped, frame).Turn : Quaternion.Identity);
            return;
        }
        if (Part is Gta6SceneEffect effect)
        {
            var at = scene.Place(effect, frame);
            Skeleton.SetPose(OneDot, [at.Turn], [at.Position], Gta6SceneObject.Track, _ => true, _ => true, Quaternion.Identity);
            return;
        }
        if (Part is Gta6SceneCamera camera)
        {
            // Its rings tilt, lean and pan it, and its arrows move it the way it is panned.
            var place = scene.View(camera, frame).Place;
            var panned = Panned(place.Turn);
            Skeleton.SetPose(OneDot, [panned], [place.Position], bone == camera.MovingBone ? bone : null, _ => true, _ => true, panned);
            return;
        }
        var thing = (Gta6SceneObject)Part;
        var parts = assets.Model(thing).Parts;
        var stands = scene.Place(thing, frame);
        bool partPicked = bone != null && bone != Gta6SceneObject.Track && !IsShotPicked;
        string[] shown = [Gta6SceneObject.Track, .. parts.All.Take(MostPartDots).Select(part => part.Bone).Union(partPicked ? [bone!] : [])];
        var dots = new Gta6TargetSkeleton(shown, Array.ConvertAll(shown, name => parts.Find(name)?.On is { } carrier ? Array.IndexOf(shown, carrier) : -1),
            Array.ConvertAll(shown, _ => Quaternion.Identity), Array.ConvertAll(shown, _ => Vector3.Zero));
        // Only the picked one's turn shows, by its rings.
        Skeleton.SetPose(dots, Array.ConvertAll(shown, name => partPicked && name == bone ? stands.Turn * scene.Axes(thing, name, frame) : stands.Turn),
            Array.ConvertAll(shown, name => name == Gta6SceneObject.Track ? stands.Position : scene.Spot(thing.Name, name, frame).Position), bone, _ => true, _ => true,
            partPicked ? stands.Turn * parts.Way(thing, bone!, frame) : Quaternion.Identity);
    }

    // ------------------------------------------------------------------ picked part

    void PickPart(string name)
    {
        who = name;
        bone = WholeOfPart;
    }

    // What is picked of a ped or thing at first.
    string? WholeOfPart => Part is Gta6SceneObject or Gta6SceneCamera ? Gta6SceneObject.Track : null;

    void Parts_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updating || Parts.SelectedItem is not PartRow row)
            return;
        PickPart(row.Name);
        ShowProject();
    }

    void ShowParts()
    {
        var part = Part;
        updating = true;
        PartRow[] rows = [.. project.Peds.Select(ped => new PartRow(ped.Name, $"{ped.Name}: {(ped.Female ? "Lucia" : "Jason")}")),
            .. project.Objects.Select(thing => new PartRow(thing.Name, thing.Model == null ? $"{thing.Name}: box" : $"{thing.Name}: {thing.Model}")),
            .. project.Effects.Select(effect => new PartRow(effect.Name, $"{effect.Name}: {(effect.IsOwn ? "your effect" : "effect")}")),
            .. project.Cameras.Select(camera => new PartRow(camera.Name, $"{camera.Name}: camera"))];
        if (Parts.ItemsSource is not PartRow[] shown || !shown.SequenceEqual(rows))
            Parts.ItemsSource = rows;
        Parts.SelectedItem = rows.First(row => row.Name == part.Name);
        var ped = part as Gta6ScenePed;
        var played = part as Gta6SceneEffect;
        var films = part as Gta6SceneCamera;
        RemoveButton.IsEnabled = ped == null || project.Peds.Count > 1;
        PedPanel.Visibility = PedExtras.Visibility = ped != null ? Visibility.Visible : Visibility.Collapsed;
        ObjectPanel.Visibility = ped == null ? Visibility.Visible : Visibility.Collapsed;
        EffectPanel.Visibility = EffectExtras.Visibility = played != null ? Visibility.Visible : Visibility.Collapsed;
        CameraPanel.Visibility = films != null ? Visibility.Visible : Visibility.Collapsed;
        PlacePanel.Visibility = films == null ? Visibility.Visible : Visibility.Collapsed;
        HoldPanel.Visibility = HeadingLabel.Visibility = HeadingBox.Visibility = part is Gta6TurnedPart ? Visibility.Collapsed : Visibility.Visible;
        PlaceLabel.ToolTip = played?.On == null ? "Left, back and up from the middle of the ground" : "From what it goes with, along the axes of that";
        PlacePanel.IsEnabled = ped?.SeatOf == null;
        Write([AtX, AtY, AtZ], part.At, PlaceFormat);
        Write(HeadingBox, Shown(part.Heading, TurnFormat));
        if (ped != null)
            ShowPed(ped);
        else
            ShowThing(part);
        if (played != null)
            ShowEffect(played);
        else if (films != null)
            ShowCamera(films);
        else
            ShowHolds(part);
        ShowWeapon(part as Gta6SceneObject);
        updating = false;
    }

    void ShowPed(Gta6ScenePed ped)
    {
        PedBox.SelectedIndex = ped.Female ? 1 : 0;
        ClimbsBox.IsChecked = ped.Climbs;
        ClimbsBox.IsEnabled = ped.SeatOf == null;
        SeatRow[] seats = [new("", "Not seated"), .. IsReady ? project.Objects.Where(thing => thing.Kind == Gta6ObjectKind.Vehicle)
            .SelectMany(thing => assets.Model(thing).Seats.Order(StringComparer.Ordinal).Select(seat => new SeatRow($"{thing.Name}/{seat}", $"{thing.Name}: {SeatLabel(seat)}"))) : []];
        SeatBox.ItemsSource = seats;
        SeatBox.SelectedItem = seats.FirstOrDefault(row => row.Seat == (ped.SeatOf == null ? "" : $"{ped.SeatOf}/{ped.Seat}"));
        SeatBox.IsEnabled = seats.Length > 1;
    }

    static string SeatLabel(string seat) => seat switch
    {
        "seat_dside_f" => "driver", "seat_pside_f" => "passenger", "seat_f" => "rider", "seat_r" => "behind the rider",
        "seat_dside_r" => "rear left", "seat_pside_r" => "rear right", _ => seat,
    };

    // An object, or the name of an effect or a camera.
    void ShowThing(Gta6ScenePart part)
    {
        Write(ThingName, part.Name);
        var thing = part as Gta6SceneObject;
        SizePanel.Visibility = thing?.Kind == Gta6ObjectKind.Box ? Visibility.Visible : Visibility.Collapsed;
        ModelPanel.Visibility = thing?.Model != null ? Visibility.Visible : Visibility.Collapsed;
        if (thing == null)
            return;
        Write(ModelBox, thing.Model ?? "");
        InWorldBox.Visibility = thing.Kind == Gta6ObjectKind.Weapon ? Visibility.Collapsed : Visibility.Visible;
        InWorldBox.IsChecked = thing.InWorld;
        EngineBox.Visibility = thing.Kind == Gta6ObjectKind.Vehicle ? Visibility.Visible : Visibility.Collapsed;
        EngineBox.IsChecked = thing.EngineOn;
        Write([SizeX, SizeY, SizeZ], thing.Size, PlaceFormat);
    }

    void Remove_Click(object sender, RoutedEventArgs e) => Do(new Gta6AnimationEdit { Op = Gta6EditKind.Remove, Who = Part.Name });

    Gta6AnimationEdit ChangePart => new() { Op = Gta6EditKind.Set, Who = Part.Name };
    Gta6AnimationEdit KeyPart => new() { Op = Gta6EditKind.Key, Who = Part.Name, Frame = CurrentFrame };

    void Ped_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!updating && PedBox.SelectedIndex >= 0)
            Do(ChangePart with { Ped = PedBox.SelectedIndex == 1 ? Gta6PlayerPed.Lucia : Gta6PlayerPed.Jason });
    }

    void Seat_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!updating && SeatBox.SelectedItem is SeatRow row)
            Do(ChangePart with { Seat = row.Seat });
    }

    void Climbs_Click(object sender, RoutedEventArgs e) => Do(ChangePart with { Climbs = ClimbsBox.IsChecked == true });

    void ThingName_Changed(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (updating)
            return;
        using var typed = Typed(sender);
        if (typed != null && Part is not Gta6ScenePed && ThingName.Text.Trim() is { Length: > 0 } name && name != Part.Name)
            Do(ChangePart with { Name = name });
    }

    void Model_Changed(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (updating)
            return;
        using var typed = Typed(sender);
        if (typed != null && Part is Gta6SceneObject { Model: { } model } && ModelBox.Text.Trim() is { Length: > 0 } wanted && !wanted.Equals(model, StringComparison.OrdinalIgnoreCase))
            Do(ChangePart with { Model = wanted });
    }

    void PickModel_Click(object sender, RoutedEventArgs e)
    {
        var (change, since) = (ChangePart, revision);
        if (Part is Gta6SceneObject { Model: { } model } thing && PickModel(thing.Kind, model) is { } wanted && wanted != model)
            Do(change with { Model = wanted }, since);
    }

    void InWorld_Click(object sender, RoutedEventArgs e) => Do(ChangePart with { InWorld = InWorldBox.IsChecked == true });

    void Engine_Click(object sender, RoutedEventArgs e) => Do(ChangePart with { EngineOn = EngineBox.IsChecked == true });

    void Place_Changed(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (updating)
            return;
        using var typed = Typed(sender);
        if (typed == null)
            return;
        var part = Part;
        TextBox[] at = [AtX, AtY, AtZ], size = [SizeX, SizeY, SizeZ];
        var box = (TextBox)sender;
        var (fields, now) = size.Contains(box) ? (size, ((Gta6SceneObject)part).Size) : (at, part.At);
        // Only what was typed: the fields show rounded values.
        if (box.Text == (box == HeadingBox ? Shown(part.Heading, TurnFormat) : Shown(now[Array.IndexOf(fields, box)], PlaceFormat)))
            return;
        if (!ReadNumber(box, out float number))
        {
            ShowProject();
            Status.Text = "Places and sizes are numbers in metres, the heading in degrees.";
            return;
        }
        if (box == HeadingBox)
        {
            Do(ChangePart with { Heading = number });
            return;
        }
        now[Array.IndexOf(fields, box)] = number;
        float[] value = [now.X, now.Y, now.Z];
        Do(fields == size ? ChangePart with { Size = value } : ChangePart with { At = value });
    }

    void ReadyPose_Click(object sender, RoutedEventArgs e) => Do(new Gta6AnimationEdit { Op = Gta6EditKind.Pose, Who = Part.Name, Pose = PickedPose, Frame = CurrentFrame });

    void TakeClip_Click(object sender, RoutedEventArgs e)
    {
        if (IsReady && Part is Gta6ScenePed ped && ClipPickerWindow.Pick(this, clips, assets, looks, settings, ped.Female) is { } taken)
            Do(taken with { Who = ped.Name, Frame = CurrentFrame });
    }

    // ------------------------------------------------------------------ holds

    static IReadOnlyList<Gta6Hold> HoldsOf(Gta6ScenePart part) => part is Gta6ScenePed ped ? [.. ped.Holds, .. ped.Looks] : ((Gta6SceneObject)part).Holds;

    // The holds of a ped's hands and feet and what it looks at, or the holds that have an object.
    void ShowHolds(Gta6ScenePart part)
    {
        bool carried = part is Gta6SceneObject;
        HoldTitle.Text = carried ? "Carried" : "Hands and feet that hold on";
        HoldHint.Text = carried ? "Put it into a ped's hand, or on anything else, from a frame on. While it is held, its arrows and rings move it there."
            : "Pick a hand or foot, drag it to its place by its arrows, then hold it on something: it stays there while the rest moves.";
        OnLabel.Text = carried ? "Held by" : "Hold on";
        SpotPanel.Visibility = KeepBox.Visibility = HoldExtras.Visibility = carried ? Visibility.Visible : Visibility.Collapsed;
        string? on = (OnBox.SelectedItem as OnRow)?.On;
        OnRow[] targets = [new(null, "This place"), .. project.Parts.Where(other => other != part && other is not Gta6TurnedPart).Select(other => new OnRow(other.Name, other.Name))];
        OnBox.ItemsSource = targets;
        OnBox.SelectedItem = targets.FirstOrDefault(row => row.On == on) ?? targets[0];
        ShowSpots();
        ShowLooks(part);
        HoldButton.IsEnabled = carried || IsLimbPicked;
        HoldRow[] rows = [.. HoldsOf(part).OrderBy(hold => hold.From).Select(hold => new HoldRow(hold, HoldLabel(hold)))];
        Holds.ItemsSource = rows;
        Holds.SelectedItem = rows.FirstOrDefault(row => row.Hold == pickedHold);
        ShowHold();
    }

    static string HoldLabel(Gta6Hold hold) => hold switch
    {
        Gta6LimbHold limb => $"{PoseOverlay.BoneLabel(limb.Limb)} on {limb.On ?? "the spot"}",
        Gta6Look look => $"Looks at {look.At}",
        Gta6ObjectHold { On: { } on } by => by.Spot == null ? on : $"{on}, {PoseOverlay.BoneLabel(by.Spot)}",
        _ => "a place",
    } + $", {hold.From} to {hold.To}";

    // Where on a ped things are carried; on an object or in the scene they stay as they lie there.
    static readonly SpotRow[] Carriers =
    [
        new("SKEL_R_Hand", "Right hand"), new("SKEL_L_Hand", "Left hand"), new("SKEL_Spine4", "Back"), new("SKEL_Head", "Head"),
        new("SKEL_Pelvis", "Hips"), new("SKEL_R_Foot", "Right foot"), new("SKEL_L_Foot", "Left foot"),
    ];
    static readonly SpotRow[] Lying = [new(null, "As it lies there")];

    void ShowSpots()
    {
        bool byPed = (OnBox.SelectedItem as OnRow)?.On is { } on && project.Ped(on) != null;
        var spots = byPed ? Carriers : Lying;
        if (SpotBox.ItemsSource != spots)
        {
            SpotBox.ItemsSource = spots;
            SpotBox.SelectedIndex = 0;
        }
        SpotBox.IsEnabled = KeepBox.IsEnabled = byPed;
    }

    void On_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!updating)
            ShowSpots();
    }

    void Holds_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updating || Holds.SelectedItem is not HoldRow { Hold: var hold })
            return;
        pickedHold = hold;
        ShowHold();
        if ((hold is Gta6LimbHold limb ? limb.Limb : hold is Gta6Look ? Gta6HeadLook.Head : null) is { } holds)
            PickBone(holds);
        if (CurrentFrame < hold.From || CurrentFrame > hold.To)
            GoTo(Math.Min(hold.From, project.LastFrame));
    }

    void ShowHold()
    {
        var hold = (Holds.SelectedItem as HoldRow)?.Hold;
        bool before = updating;
        updating = true;
        HoldFields.IsEnabled = HoldExtras.IsEnabled = hold != null;
        Write(HoldFrom, hold?.From.ToString(CultureInfo.CurrentCulture) ?? "");
        Write(HoldTo, hold?.To.ToString(CultureInfo.CurrentCulture) ?? "");
        ThrownBox.IsChecked = hold is Gta6ObjectHold { Thrown: true };
        FallsBox.IsChecked = hold is Gta6ObjectHold { Falls: true };
        ShowHoldHand(hold);
        updating = before;
    }

    void Hold_Click(object sender, RoutedEventArgs e)
    {
        var part = Part;
        int from = CurrentFrame;
        var hold = new Gta6AnimationEdit { Op = Gta6EditKind.Hold, Who = part.Name, From = from, On = (OnBox.SelectedItem as OnRow)?.On };
        if (part is Gta6ScenePed && !IsLimbPicked)
            return;
        Do(part is Gta6ScenePed ? hold with { Bone = bone } : hold with { Spot = (SpotBox.SelectedItem as SpotRow)?.Spot, Keep = KeepBox is { IsEnabled: true, IsChecked: true } ? true : null });
        pickedHold = HoldsOf(Part).LastOrDefault(made => made.From == from && (made is not Gta6LimbHold limb || limb.Limb == bone));
        ShowProject();
    }

    void Release_Click(object sender, RoutedEventArgs e)
    {
        if (Holds.SelectedItem is HoldRow row)
            Edit(() => ReplaceHold(row.Hold, null));
    }

    // Puts another hold in one's place, which stays the picked one.
    void ReplaceHold(Gta6Hold hold, Gta6Hold? other)
    {
        if (pickedHold == hold)
            pickedHold = other;
        if (Part is Gta6SceneObject thing)
        {
            thing.Release(held => held == hold);
            if (other is Gta6ObjectHold given)
                thing.Hold(given);
            return;
        }
        var ped = (Gta6ScenePed)Part;
        ped.Holds.RemoveAll(held => held == hold);
        ped.Looks.RemoveAll(look => look == hold);
        if (other is Gta6LimbHold limb)
            ped.Hold(limb);
        else if (other is Gta6Look look)
            ped.Look(look);
    }

    void HoldFrames_Changed(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (updating)
            return;
        var shown = inUse?.Box == sender ? inUse.Hold : (Holds.SelectedItem as HoldRow)?.Hold;
        using var typed = Typed(sender);
        if (typed == null || shown == null)
            return;
        // By what it is and when: where on a thing it is may have changed meanwhile.
        if (HoldsOf(Part).FirstOrDefault(now => HoldLabel(now) == HoldLabel(shown)) is not { } hold)
        {
            ShowProject();
            Status.Text = "That hold is no longer in the scene.";
            return;
        }
        bool read = int.TryParse(((TextBox)sender).Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int frame);
        var (from, to) = sender == HoldFrom ? (frame, hold.To) : (hold.From, frame);
        if (!read || from < 0 || to < from)
        {
            ShowHold();
            Status.Text = "A hold is from one frame to a later one.";
        }
        else if ((from, to) != (hold.From, hold.To))
            ChangeHold(hold, hold with { From = from, To = to });
    }

    void HoldExtras_Click(object sender, RoutedEventArgs e)
    {
        if (Holds.SelectedItem is not HoldRow { Hold: Gta6ObjectHold hold })
            return;
        bool thrown = ThrownBox.IsChecked == true;
        if (thrown && ((Gta6SceneObject)Part).LetGoBefore(hold.From) == null)
        {
            ShowHold();
            Status.Text = "Nobody has it before that could throw it: first give it a hold that ends earlier.";
            return;
        }
        ChangeHold(hold, hold with { Thrown = thrown, Falls = FallsBox.IsChecked == true });
    }

    // ------------------------------------------------------------------ dragging

    // What has the picked object at this frame, when the whole of it is picked: it is moved in that hand then, and not by its keys.
    Gta6ObjectHold? Held => bone == Gta6SceneObject.Track ? (Part as Gta6SceneObject)?.HoldAt(CurrentFrame) : null;

    // The picked bone's or object's pose at this frame, or the picked effect's or camera's place.
    Gta6PoseKey Now
    {
        get
        {
            if (Held is { } hold)
                return new Gta6PoseKey(hold.Turn, hold.Point);
            if (Part is Gta6SceneEffect effect)
                return new Gta6PoseKey(effect.Placed.Turn, effect.At);
            var key = assets.Sample(Part, bone!, CurrentFrame);
            return Part is Gta6SceneCamera camera && bone == camera.MovingBone && camera.View(CurrentFrame) is var view ? key with { Rotation = view.Place.Turn, Offset = view.At } : key;
        }
    }

    void SetPose(Gta6PoseKey key)
    {
        if (Part is Gta6SceneEffect effect)
            (effect.At, effect.Heading, effect.Turn) = (key.Offset, 0, Quaternion.Normalize(key.Rotation));
        else if (Part is Gta6SceneCamera camera)
            camera.Put(CurrentFrame, new Gta6Placement(key.Offset + Gta6Scene.OnGround, key.Rotation));
        else if (Held is { } hold)
            ReplaceHold(hold, hold with { Point = key.Offset, Turn = Quaternion.Normalize(key.Rotation) });
        else if (Part is Gta6SceneObject thing && bone == Gta6SceneObject.Track)
            thing.KeyPlace(CurrentFrame, key);
        else
            Part.SetKey(Here, key);
    }

    // Turns the picked bone about one of its rings from how it was when the drag started, in radians.
    void Turn(Vector3 axis, float angle)
    {
        if (Part is not Gta6SceneCamera camera)
        {
            Drag(dragFrom with { Rotation = dragFrom.Rotation * Quaternion.CreateFromAxisAngle(axis, angle) });
            return;
        }
        // It is tilted, leaned and panned as it stands in the scene, whatever it goes with.
        var carrier = Scene.Carrier(camera, CurrentFrame).Turn;
        var turned = Gta6CameraView.FromAngles(ToAngles(carrier * dragFrom.Rotation) + axis * (angle * 180 / MathF.PI));
        Drag(dragFrom with { Rotation = Quaternion.Conjugate(carrier) * turned });
    }

    // Moves the picked bone along one of its arrows from where the drag started, in metres.
    void Move(Vector3 axis, float distance)
    {
        var way = axis * distance;
        if (Held is { } hold)
            MoveOn(hold.On, hold.Spot, way);
        else if (Part is Gta6SceneEffect effect)
            MoveOn(effect.On, effect.Spot, way);
        else if (Part is Gta6SceneCamera camera)
        {
            var carrier = Scene.Carrier(camera, CurrentFrame).Turn;
            Drag(dragFrom with { Offset = dragFrom.Offset + Vector3.Transform(way, Quaternion.Conjugate(carrier) * Panned(carrier * dragFrom.Rotation)) });
        }
        else if (bone == Gta6SceneObject.Track && Part is Gta6SceneObject { Holds.Count: 0 } still && !still.Keys.ContainsKey(bone))
        {
            // Nothing moves it yet: it is put somewhere else.
            still.At = dragPoint + way;
            NoteChange("user");
            ShowProject();
        }
        else if (IsLimbPicked)
            Reach(dragPoint + way);
        else
            Drag(dragFrom with { Offset = dragFrom.Offset + way });
    }

    // Moves what is on something: its place is in the space of that.
    void MoveOn(string? on, string? spot, Vector3 way) => Drag(dragFrom with { Offset = dragFrom.Offset + Vector3.Transform(way, Quaternion.Conjugate(Scene.Spot(on, spot, CurrentFrame).Turn)) });

    void Reach(Vector3 point)
    {
        // Each step bends the arm or leg from how it was when the drag started.
        project = undo.Last!.Value.Clone();
        var ped = (Gta6ScenePed)Part;
        var scene = Scene;
        int held = ped.Holds.FindIndex(hold => hold.Limb == bone && hold.From <= CurrentFrame && CurrentFrame <= hold.To);
        if (held >= 0)
            ped.Holds[held] = ped.Holds[held] with { Point = scene.Spot(ped.Holds[held].On, ped.Holds[held].Spot, CurrentFrame).Undo(point) };
        else
            scene.Reach(ped, bone!, CurrentFrame, point);
        NoteChange("user");
        ShowProject();
    }

    Vector3 DragPoint()
    {
        if (Part is not Gta6ScenePed ped)
            return Part.At;
        return Scene.Bones(ped, CurrentFrame).Position[Array.IndexOf(assets.Skeleton(ped.Female).Bones, bone!)];
    }
}
