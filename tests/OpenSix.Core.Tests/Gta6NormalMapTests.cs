using OpenSix.Core.Formats.Gta6;

namespace OpenSix.Core.Tests;

/// <summary>Which way green points in a normal map (<see cref="Gta6NormalMap"/>).</summary>
public class Gta6NormalMapTests
{
    // A normal map of round bumps of several sizes, green down the picture.
    static byte[] Bumps(int size)
    {
        double Height(double x, double y) => 3 * Math.Sin(x / 11) * Math.Cos(y / 17) + 4 * Math.Sin((x + 2 * y) / 37) + 2 * Math.Cos((3 * x - y) / 29);
        var map = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                double across = Height(x - 1, y) - Height(x + 1, y), down = Height(x, y - 1) - Height(x, y + 1), length = Math.Sqrt(across * across + down * down + 4);
                int at = (y * size + x) * 4;
                (map[at], map[at + 1], map[at + 2], map[at + 3]) = (255, (byte)Math.Round((down / length + 1) * 127.5), (byte)Math.Round((across / length + 1) * 127.5), 255);
            }
        return map;
    }

    [Theory]
    [InlineData(128)]
    [InlineData(1024)]
    public void GreenThatPointsUpIsFoundAndTurned(int size)
    {
        var down = Bumps(size);
        Assert.Equal(Gta6NormalMap.Green.Down, Gta6NormalMap.GreenOf(down, size, size));
        var up = (byte[])down.Clone();
        Gta6NormalMap.TurnGreen(up);
        Assert.Equal(Gta6NormalMap.Green.Up, Gta6NormalMap.GreenOf(up, size, size));
        Gta6NormalMap.TurnGreen(up);
        Assert.Equal(down, up);
    }

    // Nothing to go by: a flat map, noise, and one too small.
    [Fact]
    public void AMapThatDoesNotSayIsUnclear()
    {
        var flat = new byte[256 * 256 * 4];
        Array.Fill(flat, (byte)128);
        Assert.Equal(Gta6NormalMap.Green.Unclear, Gta6NormalMap.GreenOf(flat, 256, 256));
        var noise = new byte[256 * 256 * 4];
        new Random(6).NextBytes(noise);
        Assert.Equal(Gta6NormalMap.Green.Unclear, Gta6NormalMap.GreenOf(noise, 256, 256));
        Assert.Equal(Gta6NormalMap.Green.Unclear, Gta6NormalMap.GreenOf(Bumps(32), 32, 32));
    }
}
