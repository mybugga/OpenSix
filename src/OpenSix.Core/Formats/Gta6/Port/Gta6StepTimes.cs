using System.Diagnostics;
using System.Globalization;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>How long the steps of an install take, for its log.</summary>
internal sealed class Gta6StepTimes
{
    readonly Stopwatch watch = Stopwatch.StartNew();
    readonly List<(string Step, TimeSpan Took)> steps = [];
    TimeSpan told;

    /// <summary>The time since the last step ended was this one's; one done several times is listed once.</summary>
    public void Done(string step)
    {
        var now = watch.Elapsed;
        int at = steps.FindIndex(s => s.Step == step);
        if (at < 0)
            steps.Add((step, now - told));
        else
            steps[at] = (step, steps[at].Took + now - told);
        told = now;
    }

    /// <summary>All steps in the order they were first done, with their seconds.</summary>
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"Took {told.TotalSeconds:0.0} s: ") +
        string.Join(", ", steps.Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.Step} {s.Took.TotalSeconds:0.0}"))) + ".";
}
