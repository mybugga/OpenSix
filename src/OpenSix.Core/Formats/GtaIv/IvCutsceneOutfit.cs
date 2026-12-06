using System.Globalization;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.GtaIv;

public sealed record IvCutsceneVariation(int ParticipantId, int Slot, int DrawableIndex, int TextureIndex, int Milliseconds)
{
    internal static readonly string[] Slots = ["head", "uppr", "lowr", "suse", "hand", "feet", "jack", "hair", "sus2", "teef", "face"];

    internal static IvCutsceneVariation Parse(string line, int lineNumber)
    {
        var columns = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (columns.Length is < 4 or > 5)
            throw new InvalidDataException($"Cutscene variation at line {lineNumber} requires four or five integers.");
        Span<int> values = stackalloc int[5];
        values[4] = 0;
        for (int i = 0; i < columns.Length; i++)
            if (!int.TryParse(columns[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out values[i]))
                throw new InvalidDataException($"Cutscene variation at line {lineNumber} has an invalid integer.");
        return new IvCutsceneVariation(values[0], values[1], values[2], values[3], values[4]);
    }
}

public sealed class IvCutsceneOutfit
{
    readonly (int Milliseconds, IReadOnlySet<Drawable> Visible)[] frames;

    internal IvCutsceneOutfit(IReadOnlyList<IvCutsceneVariation> variations,
        IReadOnlyList<(Drawable Model, int Slot, int Index)> components)
    {
        // OpenIV sorts each actor's rows by signed milliseconds before applying the due cues.
        var selected = new int[IvCutsceneVariation.Slots.Length];
        var schedule = new List<(int, IReadOnlySet<Drawable>)> { (int.MinValue, Visible()) };
        foreach (var changes in variations.GroupBy(variation => variation.Milliseconds).OrderBy(group => group.Key))
        {
            foreach (var variation in changes)
                selected[variation.Slot] = variation.DrawableIndex;
            schedule.Add((changes.Key, Visible()));
        }
        frames = schedule.ToArray();

        IReadOnlySet<Drawable> Visible() => components.Where(component => selected[component.Slot] == component.Index)
            .Select(component => component.Model).ToHashSet();
    }

    public IReadOnlySet<Drawable> VisibleAt(float elapsedSeconds)
    {
        int index = frames.Length - 1;
        while (index > 0 && elapsedSeconds < frames[index].Milliseconds / 1000f)
            index--;
        return frames[index].Visible;
    }
}
