namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Which way the green of a normal map points. GTA VI's points down the picture (367 of 500 of its ped maps say so clearly,
/// 5 the opposite); GTA V mods come with either.
/// </summary>
internal static class Gta6NormalMap
{
    internal enum Green { Down, Up, Unclear }

    // A score past this at the mean of three scales, all of one sign, is clear: 3 of 500 of the game's maps were misread.
    const double Clear = 0.25;
    const int WorkingSize = 512, SmallestSize = 64;

    /// <summary>
    /// The direction from the relief itself: slopes along and across a surface belong together (the change of one down the
    /// picture is the change of the other across it), with the opposite sign when green is the wrong way round.
    /// </summary>
    internal static Green GreenOf(byte[] bgra, int width, int height)
    {
        if (Math.Min(width, height) < SmallestSize)
            return Green.Unclear;
        int shrink = Math.Max(Math.Max(width, height) / WorkingSize, 1);
        var scores = new[] { 2, 4, 8 }.Select(block => Score(bgra, width, height, block * shrink)).ToArray();
        double mean = scores.Average();
        return mean > Clear && scores.All(score => score > 0) ? Green.Down : mean < -Clear && scores.All(score => score < 0) ? Green.Up : Green.Unclear;
    }

    internal static void TurnGreen(byte[] bgra)
    {
        for (int i = 1; i < bgra.Length; i += 4)
            bgra[i] = (byte)(255 - bgra[i]);
    }

    // How well the two changes agree over blocks of the picture, from -1 to 1; 0 for a flat map.
    static double Score(byte[] bgra, int width, int height, int block)
    {
        int columns = width / block, rows = height / block;
        var across = new double[rows, columns];
        var down = new double[rows, columns];
        for (int y = 0; y < rows * block; y++)
            for (int x = 0; x < columns * block; x++)
            {
                int at = (y * width + x) * 4;
                double red = bgra[at + 2] / 127.5 - 1, green = bgra[at + 1] / 127.5 - 1;
                double up = Math.Sqrt(Math.Max(1 - red * red - green * green, 0.05));
                across[y / block, x / block] += red / up;
                down[y / block, x / block] += green / up;
            }
        double product = 0, first = 0, second = 0;
        for (int y = 1; y < rows - 1; y++)
            for (int x = 1; x < columns - 1; x++)
            {
                double a = across[y + 1, x] - across[y - 1, x], c = down[y, x + 1] - down[y, x - 1];
                (product, first, second) = (product + a * c, first + a * a, second + c * c);
            }
        return first * second > 0 ? product / Math.Sqrt(first * second) : 0;
    }
}
