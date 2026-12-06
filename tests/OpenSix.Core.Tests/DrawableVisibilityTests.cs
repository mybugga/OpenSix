using System.Numerics;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Tests;

public class DrawableVisibilityTests
{
    [Fact]
    public void BoneVisibilityUsesThePaletteAndPreservesVisibleWeights()
    {
        var geometry = new DrawableGeometry
        {
            ShaderIndex = 0,
            VertexCount = 3,
            Stride = 8,
            ComponentFlags = 6,
            ComponentTypes = 0x980,
            Vertices = [255, 0, 0, 0, 0, 0, 0, 0, 64, 64, 128, 0, 0, 1, 2, 0, 255, 0, 0, 0, 2, 0, 0, 0],
            Indices = [0, 1, 2],
            BonePalette = new ushort[] { 3, 1, 0 },
        };
        Vector3[] positions = [new(4, 0, 0), new(0, 4, 0), new(0, 0, 4)];

        Assert.True(geometry.ApplyBoneVisibility(positions, [true, true, false, false]));
        Assert.Equal(new[] { Vector3.Zero, new Vector3(0, 3, 0), new Vector3(0, 0, 4) }, positions);
        Assert.False(geometry.ApplyBoneVisibility(positions, [false, false, false, false]));
        Assert.All(positions, point => Assert.Equal(Vector3.Zero, point));
    }
}
