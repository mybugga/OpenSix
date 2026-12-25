using OpenSix.Core.Formats.Gta6;

namespace OpenSix.Core.Tests;

public class Gta6KeyTracksTests
{
    /// <summary>Keys that are dragged together stop where the first or the last of them is at an end of the animation.</summary>
    [Theory]
    [InlineData(new[] { 10 }, 15, 15)]
    [InlineData(new[] { 10 }, 25, 20)]
    [InlineData(new[] { 10 }, -25, -10)]
    [InlineData(new[] { 10, 28 }, 25, 2)]
    [InlineData(new[] { 10, 28 }, -25, -10)]
    [InlineData(new[] { 0, 30 }, 5, 0)]
    [InlineData(new[] { 0, 30 }, -5, 0)]
    // After the last frame: an animation that is made shorter keeps them.
    [InlineData(new[] { 40 }, 5, 0)]
    [InlineData(new[] { 40 }, -15, -15)]
    [InlineData(new int[0], 5, 0)]
    public void DraggedKeysStayInTheAnimation(int[] frames, int by, int expected) =>
        Assert.Equal(expected, Gta6KeyTracks.MoveLimit([.. frames.Select(frame => new Gta6KeyPlace("SKEL_Head", frame))], by, 30));
}
