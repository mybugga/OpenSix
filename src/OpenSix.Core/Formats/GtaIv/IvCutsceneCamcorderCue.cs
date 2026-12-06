using System.Globalization;

namespace OpenSix.Core.Formats.GtaIv;

public readonly record struct IvCutsceneCamcorderCue(int StartMilliseconds, int EndMilliseconds)
{
    public bool Contains(double elapsedMilliseconds) =>
        elapsedMilliseconds >= StartMilliseconds && elapsedMilliseconds <= EndMilliseconds;

    internal static IvCutsceneCamcorderCue Parse(string line, int lineNumber)
    {
        var columns = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (columns.Length < 2 || !int.TryParse(columns[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int start) ||
            !int.TryParse(columns[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int end))
            throw new InvalidDataException($"Cutscene camcorder cue at line {lineNumber} requires two millisecond values.");
        return new IvCutsceneCamcorderCue(start, end);
    }
}
