using System.IO;
using System.Windows;
using System.Windows.Controls;
using OpenSix.App.Viewers;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App.Tools;

/// <summary>The window's commands that work on a whole ped or scene at a time.</summary>
public partial class AnimationBuilderWindow
{
    void InitializeTools()
    {
        ShowPoses(Gta6ReadyPose.All[0].Name);
        Fill(MirrorMenu,
        [
            ("The pose at this frame", "The pose the ped has now, as a key for each bone would change it", () => Mirror(frame: CurrentFrame)),
            ("The picked keys' frames", "All that the ped does from the first of the picked keys to the last", MirrorPicked),
            ("The whole animation", "All that the ped does", () => Mirror()),
        ]);
        Fill(LoopMenu,
        [
            ("Everyone and everything", "Over the last frames each comes back to how it is at frame 0. How far a ped has walked stays, and what was moved away", () => Loop(null)),
            ("Only the one picked", "The ped or object that is picked. One that was moved away comes back too", () => Loop(who)),
        ]);
    }

    // ------------------------------------------------------------------ poses

    string PickedPose => (string)((ComboBoxItem)ReadyPoses.SelectedItem).Tag;

    // The poses to choose from, the user's own last, with one of them picked. An AI may have saved another meanwhile.
    void ShowPoses(string picked)
    {
        ReadyPoses.Items.Clear();
        foreach (var pose in Gta6ReadyPose.All.Concat(Gta6OwnPoses.All))
            ReadyPoses.Items.Add(new ComboBoxItem { Content = pose.IsOwn ? $"{pose.Title} (yours)" : pose.Title, Tag = pose.Name });
        ReadyPoses.SelectedItem = ReadyPoses.Items.Cast<ComboBoxItem>().FirstOrDefault(item => picked.Equals(item.Tag)) ?? ReadyPoses.Items[0];
    }

    void ReadyPoses_DropDownOpened(object? sender, EventArgs e) => ShowPoses(PickedPose);

    void ReadyPoses_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        DeletePoseButton.Visibility = ReadyPoses.SelectedItem != null && Gta6ReadyPose.All.All(pose => pose.Name != PickedPose) ? Visibility.Visible : Visibility.Collapsed;

    void SavePose_Click(object sender, RoutedEventArgs e)
    {
        if (!IsReady || Part is not Gta6ScenePed { Name: var of })
            return;
        // The animation may play on, and an AI may change it, while the name is typed.
        var (frame, since) = (CurrentFrame, revision);
        if (Prompt.Show(this, "Save a pose", "What is the pose to be called?", "")?.Trim() is not { Length: > 0 } name)
            return;
        ChangePoses(() =>
        {
            bool replace = Gta6OwnPoses.Has(name);
            if (replace && AppMessageBox.Show(this, $"Have it take the place of your pose \"{name}\"?", "Scene Builder", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            var ped = project.Ped(NameNow(of, since)!) ?? throw new ArgumentException($"{of} is no longer in the scene.");
            var pose = Gta6OwnPoses.Save(project, ped, frame, name, replace, assets);
            ShowPoses(pose.Name);
            Status.Text = $"Saved the pose \"{pose.Name}\". It is in the list for every animation and every ped.";
        });
    }

    void DeletePose_Click(object sender, RoutedEventArgs e)
    {
        string name = PickedPose;
        if (AppMessageBox.Show(this, $"Throw your pose \"{name}\" away? Animations that use it keep it.", "Scene Builder", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        ChangePoses(() =>
        {
            Gta6OwnPoses.Delete(name);
            ShowPoses(Gta6ReadyPose.All[0].Name);
            Status.Text = $"Threw the pose \"{name}\" away.";
        });
    }

    void ChangePoses(Action change)
    {
        try
        {
            change();
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException)
        {
            Status.Text = error.Message;
        }
    }

    // ------------------------------------------------------------------ left and right, over and over

    void Mirror(int? frame = null, int? from = null, int? to = null) => Do(new Gta6AnimationEdit { Op = Gta6EditKind.Mirror, Who = who, Frame = frame, From = from, To = to });

    void MirrorPicked()
    {
        int[] picked = [.. Timeline.Selection.Select(key => key.Frame)], keyed = [.. Part.Keys.Values.SelectMany(track => track.Keys)];
        if (picked.Length == 0)
        {
            Status.Text = "Pick keys on the time line first: what is between the first and the last of them is swapped.";
            return;
        }
        // After its last key the ped stays in that pose, and before its first one it is in that.
        int first = picked.Min(), last = Math.Min(picked.Max(), project.LastFrame);
        Mirror(from: first == keyed.Min() ? null : first, to: last >= Math.Min(keyed.Max(), project.LastFrame) ? null : last);
    }

    void Loop(string? only) => Do(new Gta6AnimationEdit { Op = Gta6EditKind.Loop, Who = only });

    // ------------------------------------------------------------------ looks

    // What the head follows while its keys don't show.
    string LookLabel => Part is Gta6ScenePed ped && Gta6HeadLook.Bones.Contains(bone) && ped.Looks.Find(look => look.From <= CurrentFrame && CurrentFrame <= look.To) is { } look
        ? $", looks at {look.At}" : "";

    void ShowLooks(Gta6ScenePart part)
    {
        LookPanel.Visibility = part is Gta6ScenePed ? Visibility.Visible : Visibility.Collapsed;
        string[] spots =
        [
            .. project.Parts.Where(other => other != part).Select(other => other.Name),
            .. project.Peds.SelectMany(ped => new[] { $"{ped.Name}/R_Hand", $"{ped.Name}/L_Hand" }),
            .. IsReady ? project.Objects.SelectMany(thing => assets.Model(thing).Parts.All.Take(LookParts).Select(moving => $"{thing.Name}/{moving.Bone}")) : [],
        ];
        // Another list takes away what was written, and where in it the user is.
        var listed = LookBox.ItemsSource as string[] ?? [];
        if (listed.SequenceEqual(spots) || LookBox.IsKeyboardFocusWithin && inUse is { IsTyped: true })
            return;
        // What was picked may not be in this scene any more; what was written by hand is left.
        string wanted = listed.Contains(LookBox.Text) && !spots.Contains(LookBox.Text) ? "" : LookBox.Text;
        LookBox.ItemsSource = spots;
        LookBox.Text = wanted;
    }

    // The biggest parts of each thing that are listed to look at; any other can be written.
    const int LookParts = 6;

    void Look_Click(object sender, RoutedEventArgs e)
    {
        if (LookBox.Text.Trim() is not { Length: > 0 } at)
        {
            Status.Text = "Say what the head is to follow: pick someone or something, or write a point such as 0,-2,1.5.";
            return;
        }
        int from = CurrentFrame;
        Do(new Gta6AnimationEdit { Op = Gta6EditKind.Look, Who = who, LookAt = at, From = from });
        pickedHold = (Part as Gta6ScenePed)?.Looks.Find(look => look.From == from);
        ShowProject();
    }
}
