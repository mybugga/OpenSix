using System.Globalization;
using System.Windows;
using OpenSix.App.Services;
using OpenSix.Core.Animation;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App.Viewers;

public partial class ModelViewerWindow
{
    /// <summary>
    /// Lists every clip of a GTA VI clip dictionary in the transport and selects the given one, or else the first that fits
    /// the model. Returns how well that clip fits, or null when no clip drives any of the model's bones.
    /// </summary>
    internal Gta6ClipFit? ConfigureGta6Clips(string dictionaryName, Gta6ClipDictionary dictionary, bool autoPlay, Skeleton? skeleton = null,
        string? modelName = null, Gta6Clip? select = null)
    {
        if (skeleton != null)
            animationSkeleton = skeleton;
        if (modelName != null)
            animationModelName = modelName;
        animationDictionaryName = dictionaryName;
        if (PoseSkeleton is not { } poseSkeleton)
            return null;
        var ordered = dictionary.Clips.Where(clip => clip.Duration > 0).OrderBy(clip => clip.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        Gta6ClipFit? fit = select != null && ordered.Contains(select) ? Gta6ClipMatch.Fit(select, poseSkeleton) : Gta6ClipMatch.BestClip(ordered, poseSkeleton);
        if (fit is not { MatchedBones: > 0 } chosen)
            return null;
        var clips = ordered.Select(clip => new AnimationClip(clip.Name, AnimationTimeline.FromKeyFrames(clip.Duration, Math.Max(2, clip.FrameCount)),
            bones => CreateGta6Sampler(bones, clip), clip)).ToArray();
        currentWadAnimation = null;
        Transport.SetClips(clips, null);
        Transport.Visibility = Visibility.Visible;
        SelectAnimationClip(clips.First(clip => ReferenceEquals(clip.Source, chosen.Clip)), autoPlay);
        return chosen;
    }

    /// <summary>Samples a GTA VI clip's bone tracks onto the skeleton; null when it drives none of its bones.</summary>
    static VehiclePose.ReadLocalPose? CreateGta6Sampler(Skeleton skeleton, Gta6Clip clip)
    {
        var motion = clip.DecodeMotion();
        var tracks = Gta6ClipMatch.Bind(motion, skeleton);
        if (tracks.Count == 0)
            return null;
        return (elapsed, pose) => Gta6ClipMatch.Sample(motion, tracks, Math.Clamp(elapsed, 0, clip.Duration), pose);
    }

    /// <summary>Plays a clip chosen in the GTA VI clip dictionary window. Returns its label, or null when it is not listed.</summary>
    internal string? PlayGta6Clip(Gta6Clip clip)
    {
        if (Transport.ClipItems?.OfType<AnimationClip>().FirstOrDefault(item => ReferenceEquals(item.Source, clip)) is not { } listed)
            return null;
        SelectAnimationClip(listed, play: true);
        Activate();
        return listed.Label;
    }

    /// <summary>The status line for a GTA VI clip that plays: the clip, the model and how many of its animated bones it has.</summary>
    internal string PlayingSummary(Gta6ClipFit fit) =>
        string.Format(CultureInfo.CurrentCulture, InterfaceLocalization.Text("Ui.Animation.Playing"), currentClip?.Label ?? fit.Clip.Name,
            ModelLabel, fit.MatchedBones, fit.AnimatedBones);
}
