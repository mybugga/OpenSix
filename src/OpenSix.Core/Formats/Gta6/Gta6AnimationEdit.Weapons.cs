namespace OpenSix.Core.Formats.Gta6;

// Weapons and their shots.
public sealed partial record Gta6AnimationEdit
{
    // shoot: from Frame on
    /// <summary>How many shots; one without it.</summary>
    public int? Times { get; init; }

    /// <summary>The frames from one shot to the next; the weapon's own time between shots without it.</summary>
    public int? Every { get; init; }

    /// <summary>Whether the arm that has the weapon is keyed to give way to each shot; it is without it.</summary>
    public bool? Recoil { get; init; }

    /// <summary>Whether bullets fly in the game, which hurt and break what they hit. Without it there are only the flashes.</summary>
    public bool? Real { get; init; }

    // A weapon that is added on a ped is in its hand, as the game has it there, from the start to the end when nothing else is said: in the left one
    // when the right one has something already.
    Gta6EditResult AddHeld(Gta6AnimationProject project, Gta6SceneAssets assets)
    {
        string? hand = Spot == null && project.Ped(On!) is { } ped && project.Objects.Any(thing => thing.HoldAt(From ?? 0) is { Spot: RightHand } hold && hold.On == ped.Name) ? Gta6HandPose.LeftHand : Spot;
        var added = (this with { On = null, Spot = null, From = null, To = null }).ApplyAdd(project, assets);
        var held = new Gta6AnimationEdit { Op = Gta6EditKind.Hold, Who = added.Who, On = On, Spot = hand, From = From ?? 0, To = To }.Apply(project, assets);
        return held with { Text = $"{added.Text}: {held.Text}" };
    }

    // Says so when a hand is closed round a weapon's grip at a frame.
    static void CheckOffGrips(Gta6AnimationProject project, Gta6ScenePed ped, string hand, int frame, Gta6SceneAssets assets)
    {
        if (new Gta6Scene(project, assets).WeaponIn(ped, hand, frame, out int until) is { } weapon)
            throw new ArgumentException($"{ped.Name}'s {ShortName(hand)} is round {weapon.Name} until frame {until}, as the game has its fingers there: keys for them do nothing. Hold it with a shape for the hand to have another one.");
    }

    Gta6EditResult ApplyShoot(Gta6AnimationProject project, Gta6ScenePart part, Gta6SceneAssets assets)
    {
        int first = FrameOf(project, Frame, "frame"), times = Times ?? 1;
        var weapon = part switch
        {
            Gta6SceneObject { Kind: Gta6ObjectKind.Weapon } own => own,
            // A ped shoots with what it has in a hand.
            Gta6ScenePed ped => project.Objects.FirstOrDefault(thing => thing.Kind == Gta6ObjectKind.Weapon && thing.HoldAt(first)?.On == ped.Name && assets.Model(thing).Weapon!.Shoots)
                ?? throw new ArgumentException($"{ped.Name} has nothing to shoot with at frame {first}: add a weapon and hold it on {ped.Name}."),
            _ => throw new ArgumentException($"{part.Name} is no weapon to shoot with."),
        };
        var data = assets.Model(weapon).Weapon!;
        if (!data.Shoots)
            throw new ArgumentException($"{weapon.Name} doesn't shoot.");
        int every = Every ?? data.FramesBetweenShots(project.FramesPerSecond);
        if (times < 1 || every < 1)
            throw new ArgumentException("There is one shot at least, and a frame between two.");
        int[] shots = [.. Enumerable.Range(0, times).Select(shot => first + shot * every)];
        if (shots[^1] > project.LastFrame)
            throw new ArgumentException($"The last shot would be at frame {shots[^1]}, and the animation ends at {project.LastFrame}.");
        foreach (int shot in shots)
            weapon.Shoot(new Gta6Shot(shot, Real == true));
        var pushed = Recoil == false ? null : new Gta6Scene(project, assets).Recoil(weapon, shots);
        return new Gta6EditResult($"{weapon.Name} shoots {(times == 1 ? $"at frame {first}" : $"{times} times from frame {first} to {shots[^1]}")}" +
            (Real == true ? " with real bullets" : "") + (pushed == null ? "" : $"; {pushed.Name}'s arm gives way"), weapon.Name, Gta6SceneObject.Shot, first);
    }
}
