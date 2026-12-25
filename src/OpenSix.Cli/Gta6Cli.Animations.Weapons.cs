using System.Globalization;
using OpenSix.Core.Formats.Gta6;

// Weapons in scenes, and their shots.
static partial class Gta6Cli
{
    static Gta6AnimationEdit ShootEdit(string who, string frame, Dictionary<string, string> options) => new()
    {
        Op = Gta6EditKind.Shoot,
        Who = who,
        Frame = int.Parse(frame, CultureInfo.InvariantCulture),
        Times = options.ContainsKey("times") ? CliOptions.Int(options, "times", 1) : null,
        Every = options.ContainsKey("every") ? CliOptions.Int(options, "every", 1) : null,
        Recoil = OnOff(options.GetValueOrDefault("recoil"), "recoil"),
        Real = OnOff(options.GetValueOrDefault("real"), "real"),
    };

    static object? ShotsOf(Gta6SceneObject thing) => thing.Shots.Count == 0 ? null : thing.Shots.Select(shot => new { shot.Frame, Real = shot.IsReal ? true : (bool?)null });
}
