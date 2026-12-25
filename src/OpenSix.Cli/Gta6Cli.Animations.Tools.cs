using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;

// Commands of the Scene Builder that work on a whole ped at a time.
static partial class Gta6Cli
{
    static Gta6AnimationEdit MirrorEdit(Dictionary<string, string> options) => new()
    {
        Op = Gta6EditKind.Mirror, Who = options.GetValueOrDefault("who"), Frame = CliOptions.IntOrNull(options, "frame"),
        From = CliOptions.IntOrNull(options, "from"), To = CliOptions.IntOrNull(options, "to"),
    };

    static Gta6AnimationEdit LookEdit(string at, Dictionary<string, string> options) => new()
    {
        Op = Gta6EditKind.Look, Who = options.GetValueOrDefault("who"), LookAt = at, From = CliOptions.IntOrNull(options, "from"), To = CliOptions.IntOrNull(options, "to"),
    };

    static int PrintPoses() => PrintJson(new
    {
        Ready = Gta6ReadyPose.All.Select(pose => new { pose.Name, pose.Title }),
        Own = Gta6OwnPoses.All.Select(pose => pose.Name),
    });

    static int SavePose(string target, string name, int frame, Dictionary<string, string> options, Lazy<Rpf9Keys> keys)
    {
        var project = FindAnimation(target).Project;
        var ped = options.GetValueOrDefault("who") is not { } who ? project.Peds[0] : project.Ped(who) ?? throw new ArgumentException($"The scene has no ped \"{who}\".");
        bool replace = options.ContainsKey("yes");
        if (!replace && Gta6OwnPoses.Has(name))
            throw new ArgumentException($"There is a pose \"{name}\" already: --yes has this one take its place.");
        var pose = Gta6OwnPoses.Save(project, ped, frame, name, replace, SceneAssets(options, keys));
        return PrintJson(new { Saved = pose.Name, Of = ped.Name, Frame = frame });
    }
}
