using System.Numerics;
using OpenSix.Core.Formats.Gta6.Port;

namespace OpenSix.Core.Tests;

public class Gta6VehicleRimsTests
{
    // A flat face in the plane x = 0 (axle along x): a disc between two radii, or spokes (sectors) between them.
    static (Vector3[] Positions, int[] Indices) Face(float inner, float outer, int spokes, float spokeShare = 0.4f, int steps = 360)
    {
        var positions = new List<Vector3>();
        var indices = new List<int>();
        for (int s = 0; s < steps; s++)
        {
            float a0 = 2 * MathF.PI * s / steps, a1 = 2 * MathF.PI * (s + 1) / steps;
            if (spokes > 0 && (s * spokes % steps) / (float)steps > spokeShare)
                continue;
            int at = positions.Count;
            positions.Add(new(0, inner * MathF.Cos(a0), inner * MathF.Sin(a0)));
            positions.Add(new(0, outer * MathF.Cos(a0), outer * MathF.Sin(a0)));
            positions.Add(new(0, outer * MathF.Cos(a1), outer * MathF.Sin(a1)));
            positions.Add(new(0, inner * MathF.Cos(a1), inner * MathF.Sin(a1)));
            indices.AddRange([at, at + 1, at + 2, at, at + 2, at + 3]);
        }
        return ([.. positions], [.. indices]);
    }

    [Fact]
    public void ADiscHasNoSpokesAndIsSolid()
    {
        var shape = Gta6VehicleRims.Measure([Face(0, 0.5f, 0)], Vector3.Zero, 0.5f, -1);
        Assert.Equal(0, shape.Spokes);
        Assert.True(shape.Cover > 0.97f);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(10)]
    public void SpokesAreCounted(int spokes)
    {
        // A hub, the spokes, a lip: the spokes take 40% of the way round.
        var shape = Gta6VehicleRims.Measure([Face(0, 0.12f, 0), Face(0.12f, 0.45f, spokes), Face(0.45f, 0.5f, 0)], Vector3.Zero, 0.5f, -1);
        Assert.Equal(spokes, shape.Spokes);
        Assert.InRange(shape.Cover, 0.35f, 0.7f);
    }

    [Fact]
    public void ABackPlateDoesNotHideTheSpokes()
    {
        // GTA VI rims close their back (inner half, +x for a face looking down x) with a plate.
        var (plate, plateIndices) = Face(0, 0.5f, 0);
        var back = (plate.Select(p => p with { X = 0.25f }).ToArray(), plateIndices);
        var spokes = Face(0.12f, 0.45f, 5);
        var front = (spokes.Positions.Select(p => p with { X = -0.25f }).ToArray(), spokes.Indices);
        var shape = Gta6VehicleRims.Measure([front, back], Vector3.Zero, 0.5f, -1);
        Assert.Equal(5, shape.Spokes);
    }

    // A face whose surface lies at depth(r) below its outermost point (the face looks down x).
    static (Vector3[] Positions, int[] Indices) Relief(Func<float, float> depth, float radius = 0.5f, int rings = 40, int steps = 72)
    {
        var positions = new List<Vector3>();
        var indices = new List<int>();
        for (int i = 0; i <= rings; i++)
            for (int s = 0; s < steps; s++)
            {
                float r = radius * i / rings, a = 2 * MathF.PI * s / steps;
                positions.Add(new(-0.25f + depth(r / radius) * radius, r * MathF.Cos(a), r * MathF.Sin(a)));
            }
        for (int i = 0; i < rings; i++)
            for (int s = 0; s < steps; s++)
            {
                int a = i * steps + s, b = i * steps + (s + 1) % steps, c = a + steps, d = b + steps;
                indices.AddRange([a, c, d, a, d, b]);
            }
        return ([.. positions], [.. indices]);
    }

    [Fact]
    public void ADomedHubcapIsNearerADomeThanASteelWheelWithASmallCap()
    {
        // (Each face with its back half: the barrel, here a ring at +x.)
        var back = Face(0.45f, 0.5f, 0);
        back = (back.Positions.Select(p => p with { X = 0.25f }).ToArray(), back.Indices);
        Gta6RimShape Shape(Func<float, float> depth) => Gta6VehicleRims.Measure([Relief(depth), back], Vector3.Zero, 0.5f, -1);
        var dome = Shape(r => 0.3f * r * r);
        var otherDome = Shape(r => 0.28f * r * r);
        var steel = Shape(r => r < 0.2f ? 0 : 0.12f);
        Assert.True(dome.Distance(otherDome) < dome.Distance(steel));
        Assert.True(dome.Depth[^1] < dome.Depth[0]);
    }

    [Fact]
    public void ClassicsTakeClassicRimsAndBikesKeepTheDonors()
    {
        Assert.Equal("hotrod", Gta6VehicleRims.Families("VC_SPORT_CLASSIC")![0]);
        Assert.Null(Gta6VehicleRims.Families("VC_MOTORCYCLE"));
        Assert.Null(Gta6VehicleRims.Families(null));
        Assert.Equal("uni_10_sports", Gta6VehicleRims.FamilyOf("rim_uni_10_sports_003"));
        Assert.Equal("retro", Gta6VehicleRims.FamilyOf("rim_retro_019"));
        Assert.Null(Gta6VehicleRims.FamilyOf("rim_retro_019_hi"));
    }
}
