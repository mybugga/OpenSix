using System.Globalization;
using System.Windows;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App.Tools;

/// <summary>The scene's weapons: one of the game's into a ped's hand, whose fingers are round it then, and its shots.</summary>
public partial class AnimationBuilderWindow
{
    // The row of a weapon that has a key for each shot.
    bool IsShotPicked => bone == Gta6SceneObject.Shot;

    // The weapon that the picked finger's hand is round, as the game has its fingers there, and the last frame it is.
    (string Weapon, int Until)? Gripping => bone != null && Part is Gta6ScenePed ped && Gta6HandPose.HandOf(bone) is { } hand &&
        Scene.WeaponIn(ped, hand, CurrentFrame, out int until) is { } weapon ? (weapon.Name, until) : null;

    // What the picked finger does at this frame whatever its keys are; null when they show.
    string? FingerIs => Shaping is { } hold ? hold.HandPose!.Title : Gripping is var (weapon, _) ? $"round {weapon}" : null;

    void AddWeapon()
    {
        var (holder, since) = ((Part as Gta6ScenePed ?? project.Peds[0]).Name, revision);
        if (PickModel(Gta6ObjectKind.Weapon, "") is { } model)
            Do(new Gta6AnimationEdit { Op = Gta6EditKind.Add, What = Gta6SceneThing.Weapon, Model = model, On = holder }, since);
    }

    // The shots of the picked weapon, when it is one that shoots.
    void ShowWeapon(Gta6SceneObject? thing)
    {
        var weapon = thing == null ? null : assets.Model(thing).Weapon;
        WeaponPanel.Visibility = weapon?.Shoots == true ? Visibility.Visible : Visibility.Collapsed;
        if (weapon?.Shoots != true)
            return;
        const int MostNamed = 6;
        FieldHint.SetText(ShotEvery, weapon.FramesBetweenShots(project.FramesPerSecond).ToString(CultureInfo.CurrentCulture));
        int[] frames = [.. thing!.Shots.Select(shot => shot.Frame)];
        int real = thing.Shots.Count(shot => shot.IsReal);
        ShotsHint.Text = frames.Length switch
        {
            0 => "It doesn't shoot yet.",
            1 => $"One shot, at frame {frames[0]}",
            <= MostNamed => $"{frames.Length} shots, at frames {string.Join(", ", frames[..^1])} and {frames[^1]}",
            _ => $"{frames.Length} shots, from frame {frames[0]} to {frames[^1]}",
        } + (frames.Length == 0 ? "" : real == 0 ? "." : real == frames.Length ? ", with real bullets." : $", {real} of them with a real bullet.");
    }

    void Shoot_Click(object sender, RoutedEventArgs e)
    {
        string every = ShotEvery.Text.Trim();
        int apart = 0;
        if (!int.TryParse(ShotTimes.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int times) || every.Length > 0 && !int.TryParse(every, NumberStyles.Integer, CultureInfo.CurrentCulture, out apart))
            Status.Text = "How many shots, and one every how many frames, are whole numbers.";
        else
            Shoot(times, every.Length > 0 ? apart : null);
    }

    void Shoot(int times, int? every) => Do(new Gta6AnimationEdit
    {
        Op = Gta6EditKind.Shoot, Who = Part.Name, Frame = CurrentFrame, Times = times, Every = every, Recoil = RecoilBox.IsChecked == true, Real = RealBox.IsChecked == true,
    });
}
