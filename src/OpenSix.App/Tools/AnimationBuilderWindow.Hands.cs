using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Media3D;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App.Tools;

/// <summary>The window's hands: the shapes their fingers are keyed in or have while they hold something, and a close look at them.</summary>
public partial class AnimationBuilderWindow
{
    // The hold that gives the picked finger's hand its shape at this frame: the finger's keys don't show there.
    Gta6Hold? Shaping => bone != null && Part is Gta6ScenePed ped && Gta6HandPose.HandOf(bone) is { } hand ? project.ShapedBy(ped, hand, CurrentFrame) : null;

    void InitializeHands()
    {
        HoldHand.Items.Add(new ComboBoxItem { Content = "As it is keyed" });
        foreach (var pose in Gta6HandPose.All)
        {
            HandPoses.Items.Add(new ComboBoxItem { Content = pose.Title, Tag = pose });
            HoldHand.Items.Add(new ComboBoxItem { Content = pose.Title, Tag = pose });
        }
        HandPoses.SelectedIndex = HoldHand.SelectedIndex = 0;
    }

    static Gta6HandPose? PoseIn(ComboBox list) => (Gta6HandPose?)(list.SelectedItem as ComboBoxItem)?.Tag;

    // Keys a shape for the hand a button is for, or for both.
    void HandPose_Click(object sender, RoutedEventArgs e)
    {
        var hand = (string?)((Button)sender).Tag;
        // The hand is picked with it, to go on with, unless one of its fingers is.
        if (hand != null && (bone == null || Gta6HandPose.HandOf(bone) != hand))
            bone = hand;
        Do(new Gta6AnimationEdit { Op = Gta6EditKind.Pose, Who = Part.Name, Pose = PoseIn(HandPoses)!.Name, Bone = hand, Frame = CurrentFrame });
    }

    void ShowHoldHand(Gta6Hold? hold)
    {
        HoldHand.IsEnabled = Gta6HandPose.IsHand(hold?.Holding);
        HoldHand.SelectedItem = HoldHand.Items.OfType<ComboBoxItem>().First(item => item.Tag == hold?.HandPose);
    }

    void HoldHand_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!updating && Holds.SelectedItem is HoldRow { Hold: var hold })
            ChangeHold(hold, hold with { HandPose = PoseIn(HoldHand) });
    }

    // Looks at the picked bone or part from nearby, or at the whole of what is picked.
    void GoCloser_Click(object sender, RoutedEventArgs e)
    {
        if (!IsReady)
            return;
        if (seen != OwnView)
            LookBy(OwnView);
        var (spot, radius) = CloseUp();
        var middle = Scene.Middle(Part, spot, CurrentFrame);
        Preview.GoCloser(new Point3D(middle.X, middle.Y, middle.Z), radius);
    }

    // What a close look is at, and how far around that it shows, in metres.
    (string? Spot, float Radius) CloseUp()
    {
        const float OfLimb = 0.3f, OfPed = 1.05f, Least = 0.15f, Other = 0.6f;
        var part = Part;
        bool whole = bone == null || bone == part.MovingBone || IsShotPicked;
        switch (part)
        {
            case Gta6ScenePed:
                return whole ? ("SKEL_Pelvis", OfPed) : Gta6HandPose.CloseUp(bone!) ?? (bone!, OfLimb);
            case Gta6SceneObject thing:
                var model = assets.Model(thing);
                return whole ? (null, Math.Max(Least, (model.High - model.Low).Length() / 2)) : (bone, Math.Max(Least, model.Parts.Find(bone!)!.Size / 2));
            default:
                return (null, Other);
        }
    }
}
