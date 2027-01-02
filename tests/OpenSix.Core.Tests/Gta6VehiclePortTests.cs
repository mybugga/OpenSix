using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public class Gta6VehiclePortTests
{
    [Fact]
    public void FitCentresAModelWhoseWheelsSitOffTheMiddle()
    {
        // The AMG One's wheels sit 2.3 cm to the right (wheel_lf -0.877, wheel_rf +0.924); the donor's are symmetric.
        var model = new Dictionary<string, Vector3>
        {
            ["wheel_lf"] = new(-0.877f, 1.349f, 0.250f), ["wheel_rf"] = new(0.924f, 1.339f, 0.249f),
            ["wheel_lr"] = new(-0.874f, -1.474f, 0.250f), ["wheel_rr"] = new(0.920f, -1.474f, 0.249f),
        };
        var donor = new Dictionary<string, Vector3>
        {
            ["wheel_lf"] = new(-0.855f, 1.45f, -0.22f), ["wheel_rf"] = new(0.855f, 1.45f, -0.22f),
            ["wheel_lr"] = new(-0.855f, -1.30f, -0.20f), ["wheel_rr"] = new(0.855f, -1.30f, -0.20f),
        };
        var fit = Gta6VehicleFit.Between(model, donor)!;
        foreach (string wheel in model.Keys)
            Assert.Equal(donor[wheel].X, fit.Apply(model[wheel]).X, 0.003f);
    }

    [Fact]
    public void FitMirrorsAMissingRightWheel()
    {
        var model = new Dictionary<string, Vector3> { ["wheel_lf"] = new(-0.8f, 1.3f, 0.3f), ["wheel_lr"] = new(-0.8f, -1.3f, 0.3f) };
        var donor = new Dictionary<string, Vector3> { ["wheel_lf"] = new(-0.9f, 1.4f, 0.1f), ["wheel_lr"] = new(-0.9f, -1.4f, 0.1f) };
        var fit = Gta6VehicleFit.Between(model, donor)!;
        Assert.Equal(0.9f / 0.8f, fit.Scale.X, 4);
        Assert.Equal(0, fit.Offset.X, 4);
    }

    [Fact]
    public void FitScalesAHelicopterByItsRotors()
    {
        var model = new Dictionary<string, Vector3> { ["rotor_main"] = new(0, 0, 2), ["rotor_rear"] = new(-0.2f, -6, 1.5f) };
        var donor = new Dictionary<string, Vector3> { ["rotor_main"] = new(0, -0.6f, 2.9f), ["rotor_rear"] = new(-0.26f, -8, 1.5f) };
        Assert.True(Gta6VehicleDonors.IsHelicopter(model));
        var fit = Gta6VehicleFit.Between(model, donor)!;
        Assert.Equal(7.4f / 6, fit.Scale.Y, 4);
        Assert.Equal(fit.Scale.Y, fit.Scale.Z, 4);
        Assert.Equal(donor["rotor_main"], fit.Apply(model["rotor_main"]));
    }

    [Fact]
    public void PlaneIsPropellersOrGearWithWingSurfacesAndNoRotors()
    {
        // The F-22 mod (jet: gear, no propellers; it has a steering wheel, its stick) and the Cessna 182 (a propeller).
        var jet = new Dictionary<string, Vector3>
        {
            ["gear_f"] = new(0, 3.83f, -0.02f), ["aileron_l"] = new(-5.27f, -3.79f, 0.59f), ["elevator_l"] = new(0, -5.76f, 0.68f),
            ["steeringwheel"] = new(0.32f, 6.19f, 1.03f), ["wheel_lf"] = new(0, 4.38f, -1.27f), ["wheel_lr"] = new(-1.92f, -1.54f, -0.98f),
        };
        var propeller = new Dictionary<string, Vector3> { ["prop_1"] = new(0, 3.06f, 0.2f), ["prop_1_slow"] = new(0, 3.31f, 0.2f), ["wing_l"] = Vector3.Zero };
        Assert.True(Gta6VehicleDonors.IsPlane(jet));
        Assert.True(Gta6VehicleDonors.IsPlane(propeller));
        Assert.Equal(Gta6VehicleDonors.PlaneMatchedBones, Gta6VehicleDonors.MatchedBonesFor(jet));
        Assert.Equal(0, Gta6VehicleDonors.Propellers(jet.Keys));
        Assert.Equal(1, Gta6VehicleDonors.Propellers(propeller.Keys));
        // A car's wings are its fenders; an airboat has a propeller and a rudder but no wings; a helicopter is no plane.
        var car = new Dictionary<string, Vector3> { ["wing_lf"] = Vector3.Zero, ["wing_rf"] = Vector3.Zero, ["gear_decals"] = Vector3.Zero, ["wheel_lf"] = Vector3.Zero };
        var airboat = new Dictionary<string, Vector3> { ["prop_1"] = Vector3.Zero, ["rudder"] = Vector3.Zero };
        var helicopter = new Dictionary<string, Vector3> { ["rotor_main"] = Vector3.Zero, ["rotor_rear"] = Vector3.Zero, ["gear_f"] = Vector3.Zero, ["elevator_l"] = Vector3.Zero };
        Assert.False(Gta6VehicleDonors.IsPlane(car));
        Assert.False(Gta6VehicleDonors.IsPlane(airboat));
        Assert.False(Gta6VehicleDonors.IsPlane(helicopter));
        // Landing gear legs, not their doors or frag parts.
        Assert.True(Gta6VehicleDonors.IsGear("gear_lm1"));
        Assert.False(Gta6VehicleDonors.IsGear("gear_door_rl1"));
        Assert.False(Gta6VehicleDonors.IsGear("gear_lf_frag"));
    }

    [Fact]
    public void FitScalesAPlaneByItsWingsAndLengthOnItsMainWheels()
    {
        // The F-22 mod's bones on lazer's: wing tips 6.77 and 4.92 m out, seat to elevators 11.83 and 9.26 m.
        var model = new Dictionary<string, Vector3>
        {
            ["aileron_l"] = new(-5.27f, -3.79f, 0.59f), ["elevator_l"] = new(0, -5.76f, 0.68f), ["seat_dside_f"] = new(0, 6.07f, 1.12f),
            ["wingtip_1"] = new(-6.77f, -3.63f, 0.54f), ["wingtip_2"] = new(6.79f, -3.62f, 0.54f), ["gear_f"] = new(0, 3.83f, -0.02f),
            ["wheel_lf"] = new(0, 4.38f, -1.27f), ["wheel_lr"] = new(-1.92f, -1.54f, -0.98f), ["wheel_rr"] = new(1.91f, -1.54f, -0.98f),
        };
        var donor = new Dictionary<string, Vector3>
        {
            ["aileron_l"] = new(-2.71f, -2.10f, 0.18f), ["elevator_l"] = new(-1.16f, -5.01f, 0.16f), ["seat_dside_f"] = new(0, 4.25f, 0.33f),
            ["wingtip_1"] = new(-4.92f, -2.87f, 0.19f), ["wingtip_2"] = new(4.92f, -2.87f, 0.19f),
            ["wheel_lf"] = new(0, 3.11f, -1.29f), ["wheel_lr"] = new(-1.22f, -0.80f, -1.19f), ["wheel_rr"] = new(1.22f, -0.80f, -1.19f),
        };
        var fit = Gta6VehicleFit.Between(model, donor)!;
        float expected = MathF.Sqrt(4.92f / 6.78f * (9.26f / 11.83f));
        Assert.Equal(expected, fit.Scale.X, 3);
        Assert.Equal(fit.Scale.X, fit.Scale.Y, 5);
        Assert.Equal(fit.Scale.X, fit.Scale.Z, 5);
        // Its main wheels' middle on the donor's (along and up), its wing tips' middle on the donor's centre line.
        var mains = (fit.Apply(model["wheel_lr"]) + fit.Apply(model["wheel_rr"])) / 2;
        Assert.Equal(-0.80f, mains.Y, 3);
        Assert.Equal(-1.19f, mains.Z, 3);
        Assert.Equal(0, (fit.Apply(model["wingtip_1"]).X + fit.Apply(model["wingtip_2"]).X) / 2, 3);
        // A tail dragger's tail wheel (on the middle) is no main wheel: duster's wheel_lr.
        var duster = new Dictionary<string, Vector3>(donor) { ["wheel_lf"] = new(-1.11f, 1.65f, -1.38f), ["wheel_rf"] = new(1.11f, 1.65f, -1.38f), ["wheel_lr"] = new(0, -4.24f, -0.40f) };
        duster.Remove("wheel_rr");
        var onDuster = Gta6VehicleFit.Between(model, duster)!;
        Assert.Equal(1.65f, ((onDuster.Apply(model["wheel_lr"]) + onDuster.Apply(model["wheel_rr"])) / 2).Y, 3);
        Assert.True(Gta6VehicleFit.NoseWheel(model));
        Assert.False(Gta6VehicleFit.NoseWheel(duster));
        // Without wing tips on both, the ailerons span it.
        model.Remove("wingtip_1");
        model.Remove("wingtip_2");
        Assert.Equal(MathF.Sqrt(2.71f / 5.27f * (9.26f / 11.83f)), Gta6VehicleFit.Between(model, donor)!.Scale.X, 3);
    }

    [Fact]
    public void AircraftLampsBelongByNameAndPlace()
    {
        // lazer: red and green by name wherever they are (its are at the intakes), strobes on its fin tops (above the wing
        // tips' 0.19 m); mammatus: beacons on its tips, tail top and belly.
        Assert.Equal("left", Gta6VehicleBody.LampAnchor("navlight_ls", new(-0.72f, 3.51f, -0.35f), 4.92f, 0.19f, 0.5f));
        Assert.Equal("right", Gta6VehicleBody.LampAnchor("navlight_rs", new(0.72f, 3.51f, -0.35f), 4.92f, 0.19f, 0.5f));
        Assert.Equal("fin left", Gta6VehicleBody.LampAnchor("strobelight_1", new(-1.59f, -5.50f, 2.33f), 4.92f, 0.19f, 0.5f));
        Assert.Equal("right", Gta6VehicleBody.LampAnchor("siren1", new(7.33f, 0.33f, 1.27f), 7.38f, 1.27f, 0.5f));
        Assert.Equal("top", Gta6VehicleBody.LampAnchor("siren3", new(0, -6.51f, 2.05f), 7.38f, 1.27f, 0.5f));
        Assert.Equal("belly", Gta6VehicleBody.LampAnchor("strobelight", new(0, -0.87f, -0.50f), 7.38f, 1.27f, 0.5f));
        Assert.Equal("tail", Gta6VehicleBody.LampAnchor("navlight_bs", new(0, -7.52f, 1.89f), 7.38f, 1.27f, 0.5f));
        // polmav's strobelight_4, low at its tail's very end, is a tail light; its siren3 above it on the fin a top one.
        Assert.Equal("tail", Gta6VehicleBody.LampAnchor("strobelight_4", new(0, -7.33f, 0.36f), 1.35f, null, -0.15f, -7.0f, 1.72f));
        // jet2's fin-top beacon, at its very rear, is a top one.
        Assert.Equal("top", Gta6VehicleBody.LampAnchor("strobelight_7", new(0, -22.32f, 10.88f), 21.9f, 1.61f, 1.4f, -20.6f, 10.88f));
        Assert.Equal("top", Gta6VehicleBody.LampAnchor("siren3", new(0, -7.23f, 1.72f), 1.35f, null, -0.15f, -7.0f, 1.72f));
        Assert.Null(Gta6VehicleBody.LampAnchor("navlight_ls_glass", new(-7.35f, 0.36f, 1.27f), 7.38f, 1.27f, 0.5f));
        Assert.Null(Gta6VehicleBody.LampAnchor("headlight_l", new(-3.79f, 0.69f, 1.24f), 7.38f, 1.27f, 0.5f));
    }

    [Fact]
    public void FitStretchesABikeAcrossAsAlong()
    {
        var model = new Dictionary<string, Vector3> { ["wheel_lf"] = new(0, 0.7f, -0.2f), ["wheel_lr"] = new(0, -0.7f, -0.2f) };
        var donor = new Dictionary<string, Vector3> { ["wheel_lf"] = new(0, 0.76f, -0.22f), ["wheel_lr"] = new(0, -0.67f, -0.2f) };
        Assert.True(Gta6VehicleDonors.IsBike(model));
        var fit = Gta6VehicleFit.Between(model, donor)!;
        Assert.Equal(1.43f / 1.4f, fit.Scale.Y, 4);
        Assert.Equal(fit.Scale.Y, fit.Scale.X, 4);
        // A car is no bike, and fits no bike's wheels.
        var car = new Dictionary<string, Vector3> { ["wheel_lf"] = new(-0.8f, 1.3f, 0.3f), ["wheel_lr"] = new(-0.8f, -1.3f, 0.3f) };
        Assert.False(Gta6VehicleDonors.IsBike(car));
        Assert.Null(Gta6VehicleFit.Between(car, donor));
    }

    [Fact]
    public void BoatIsAPropellerOrRudderWithoutWheels()
    {
        // The Sea-Doo mod (GTA V's seashark2: static_prop, handlebars, no rudder) and the Tecnomar 63 (two of each, a wheel).
        var jetski = new Dictionary<string, Vector3>
        {
            ["seat_dside_f"] = new(0, -0.22f, 0.77f), ["handlebars"] = new(0, 0.66f, 0.86f), ["static_prop"] = new(0, -1.59f, -0.02f),
        };
        var yacht = new Dictionary<string, Vector3>
        {
            ["seat_dside_f"] = new(0.04f, 1.20f, 3.92f), ["steeringwheel"] = new(0.06f, 1.68f, 4.27f),
            ["rudder"] = new(-1.29f, -8.32f, 0.26f), ["static_prop2"] = new(1.42f, -9.88f, 0.26f),
        };
        Assert.True(Gta6VehicleDonors.IsBoat(jetski));
        Assert.True(Gta6VehicleDonors.IsBoat(yacht));
        Assert.Equal(Gta6VehicleDonors.JetskiMatchedBones, Gta6VehicleDonors.MatchedBonesFor(jetski));
        Assert.Equal(Gta6VehicleDonors.BoatMatchedBones, Gta6VehicleDonors.MatchedBonesFor(yacht));
        // An airboat's propeller is a boat's; a plane has a rudder too, a car with a rudder bone still has wheels.
        Assert.True(Gta6VehicleDonors.IsBoat(new Dictionary<string, Vector3> { ["prop_1"] = Vector3.Zero, ["rudder"] = Vector3.Zero }));
        Assert.False(Gta6VehicleDonors.IsBoat(new Dictionary<string, Vector3> { ["prop_1"] = Vector3.Zero, ["rudder"] = Vector3.Zero, ["aileron_l"] = Vector3.Zero }));
        Assert.False(Gta6VehicleDonors.IsBoat(new Dictionary<string, Vector3> { ["rudder"] = Vector3.Zero, ["wheel_lf"] = Vector3.Zero, ["wheel_lr"] = Vector3.Zero }));
        Assert.False(Gta6VehicleDonors.IsBoatDriveBone("static_prop_parent"));
        Assert.True(Gta6VehicleDonors.IsBoatClass("boats_util-transport"));
        Assert.False(Gta6VehicleDonors.IsBoatClass("flyers"));
    }

    [Fact]
    public void FitScalesABoatByItsHullOnTheDonorsKeel()
    {
        // The Tecnomar's hull (27.11 x 8.19 m) on calder's (20.46 x 8.44 m, keel 2.45 m down).
        var model = new Dictionary<string, Vector3> { ["seat_dside_f"] = new(0.04f, 1.20f, 3.92f), ["rudder"] = new(-1.29f, -8.32f, 0.26f) };
        var hull = new Gta6BoatHull(new(-4.10f, -11.71f, -0.65f), new(4.09f, 15.40f, 8.11f));
        var donorHull = new Gta6BoatHull(new(-4.22f, -10.35f, -2.45f), new(4.22f, 10.11f, 5.49f));
        var fit = Gta6VehicleFit.Between(model, new Dictionary<string, Vector3>(), hull, donorHull)!;
        float expected = MathF.Sqrt(20.46f / 27.11f * (8.44f / 8.19f));
        Assert.Equal(expected, fit.Scale.X, 4);
        Assert.Equal(fit.Scale.X, fit.Scale.Y, 5);
        Assert.Equal(fit.Scale.X, fit.Scale.Z, 5);
        // Its keel on the donor's, its hull's middle on the donor's middle.
        Assert.Equal(-2.45f, fit.Apply(hull.Min).Z, 4);
        Assert.Equal(donorHull.Middle.X, fit.Apply(hull.Middle).X, 4);
        Assert.Equal(donorHull.Middle.Y, fit.Apply(hull.Middle).Y, 4);
        // No hull, no fit.
        Assert.Null(Gta6VehicleFit.Between(model, new Dictionary<string, Vector3>()));
        Assert.Equal(new Gta6BoatHull(new(-1, -2, 0), new(1, 3, 2)), Gta6BoatHull.Of([new(-1, 3, 0), new(1, -2, 2)]));
        Assert.Null(Gta6BoatHull.Of([]));
    }

    [Fact]
    public void DecimatorReachesItsTargetWithoutTurningFacesOver()
    {
        // A dome of 32 x 32 quads (2,048 triangles), its vertices split per face as an export leaves them at hard edges.
        const int n = 32;
        var positions = new List<Vector3>();
        var indices = new List<int>();
        Vector3 At(int i, int j)
        {
            float x = i / (float)n * 2 - 1, y = j / (float)n * 2 - 1;
            return new Vector3(x, y, 1 - 0.5f * (x * x + y * y));
        }
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
                foreach (var (a, b, c) in new[] { (At(i, j), At(i + 1, j), At(i + 1, j + 1)), (At(i, j), At(i + 1, j + 1), At(i, j + 1)) })
                {
                    indices.AddRange([positions.Count, positions.Count + 1, positions.Count + 2]);
                    positions.AddRange([a, b, c]);
                }
        var part = new Gta6VehiclePart("bodyshell", "dome", "", "", "", [.. positions], [.. positions.Select(_ => Vector3.UnitZ)],
            new Vector2[positions.Count], [.. indices]);

        var reduced = Gta6MeshDecimator.Decimate(part, 200);

        int triangles = reduced.Indices.Length / 3;
        Assert.InRange(triangles, 150, 200);
        for (int t = 0; t < triangles; t++)
        {
            var (a, b, c) = (reduced.Positions[reduced.Indices[t * 3]], reduced.Positions[reduced.Indices[t * 3 + 1]], reduced.Positions[reduced.Indices[t * 3 + 2]]);
            Assert.True(Vector3.Cross(b - a, c - a).Z > 0, $"triangle {t} turned over");
        }
        // The outline stays: the dome still spans its square.
        Assert.Equal(-1, reduced.Positions.Min(p => p.X), 3);
        Assert.Equal(1, reduced.Positions.Max(p => p.Y), 3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DecimatorKeepsBothSidesOfAThinPartFacingTheirOwnWay(bool keepSeams)
    {
        // A gently curved sheet of 24 x 24 quads and its back on the same places, each side with vertices and normals of its
        // own: a moved corner took the place's first vertex, so faces of one side got the other's normal (c2bus's far body).
        const int n = 24;
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var indices = new List<int>();
        foreach (int side in new[] { 1, -1 })
        {
            int first = positions.Count;
            for (int i = 0; i <= n; i++)
                for (int j = 0; j <= n; j++)
                {
                    float x = i / (float)n * 2 - 1, y = j / (float)n * 2 - 1;
                    positions.Add(new Vector3(x, y, 0.1f * (1 - x * x)));
                    normals.Add(Vector3.Normalize(new Vector3(0.2f * x, 0, 1)) * side);
                    uvs.Add(new Vector2(i / (float)n, j / (float)n));
                }
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                {
                    int a = first + i * (n + 1) + j, b = a + n + 1, c = b + 1, d = a + 1;
                    indices.AddRange(side > 0 ? [a, b, c, a, c, d] : [a, c, b, a, d, c]);
                }
        }
        var part = new Gta6VehiclePart("bodyshell", "sheet", "", "", "", [.. positions], [.. normals], [.. uvs], [.. indices]);

        var reduced = Gta6MeshDecimator.Decimate(part, 400, keepSeams);

        int triangles = reduced.Indices.Length / 3, up = 0;
        Assert.InRange(triangles, 100, 400);
        for (int t = 0; t < triangles; t++)
        {
            int a = reduced.Indices[t * 3], b = reduced.Indices[t * 3 + 1], c = reduced.Indices[t * 3 + 2];
            var face = Vector3.Normalize(Vector3.Cross(reduced.Positions[b] - reduced.Positions[a], reduced.Positions[c] - reduced.Positions[a]));
            up += face.Z > 0 ? 1 : 0;
            foreach (int corner in new[] { a, b, c })
                Assert.True(Vector3.Dot(face, reduced.Normals[corner]) > 0.2f, $"triangle {t} lies against a normal of its own");
        }
        Assert.InRange(up, 1, triangles - 1);
    }

    [Fact]
    public void DecimatorKeepingSeamsLeavesEveryFaceOnItsOwnIsland()
    {
        // A dome of 32 x 32 quads, its layout cut down the middle (x = 0): the left half on the map's left island, the right
        // half on its right one, vertices on the cut once for each side.
        const int n = 32;
        var positions = new List<Vector3>();
        var uvs = new List<Vector2>();
        var indices = new List<int>();
        var vertex = new Dictionary<(int, int, bool), int>();
        int At(int i, int j, bool right)
        {
            if (!vertex.TryGetValue((i, j, right), out int v))
            {
                float x = i / (float)n * 2 - 1, y = j / (float)n * 2 - 1;
                vertex[(i, j, right)] = v = positions.Count;
                positions.Add(new Vector3(x, y, 1 - 0.5f * (x * x + y * y)));
                uvs.Add(new Vector2(right ? 0.6f + 0.2f * x : 0.4f + 0.2f * x, 0.5f + 0.4f * y));
            }
            return v;
        }
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                bool right = i >= n / 2;
                indices.AddRange([At(i, j, right), At(i + 1, j, right), At(i + 1, j + 1, right), At(i, j, right), At(i + 1, j + 1, right), At(i, j + 1, right)]);
            }
        var part = new Gta6VehiclePart("bodyshell", "dome", "", "", "", [.. positions], [.. positions.Select(_ => Vector3.UnitZ)], [.. uvs], [.. indices]);

        var reduced = Gta6MeshDecimator.Decimate(part, 300, keepSeams: true);

        Assert.InRange(reduced.Indices.Length / 3, 150, 600);
        for (int t = 0; t < reduced.Indices.Length; t += 3)
        {
            var island = Enumerable.Range(0, 3).Select(k => reduced.TexCoords[reduced.Indices[t + k]].X >= 0.5f).Distinct().ToList();
            Assert.True(island.Count == 1, $"triangle {t / 3} spans both islands");
        }
    }

    [Fact]
    public void DecimatorKeepingSeamsLeavesSwatchFacesOnTheirOwnSwatchAndReachesItsTarget()
    {
        // A dome of 32 x 32 quads, each quad a flat colour's swatch of its own (all its corners on one texture coordinate, as
        // export_vehicle.py lays out flat faces), its vertices split per face: a seam at every place, were swatches seams.
        const int n = 32;
        var positions = new List<Vector3>();
        var uvs = new List<Vector2>();
        var indices = new List<int>();
        Vector3 At(int i, int j)
        {
            float x = i / (float)n * 2 - 1, y = j / (float)n * 2 - 1;
            return new Vector3(x, y, 1 - 0.5f * (x * x + y * y));
        }
        var swatches = new HashSet<Vector2>();
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                var swatch = new Vector2((i * 7 + j * 13) % 128 / 128f, (i * 5 + j * 3) % 8 / 8f);
                swatches.Add(swatch);
                foreach (var (a, b, c) in new[] { (At(i, j), At(i + 1, j), At(i + 1, j + 1)), (At(i, j), At(i + 1, j + 1), At(i, j + 1)) })
                {
                    indices.AddRange([positions.Count, positions.Count + 1, positions.Count + 2]);
                    positions.AddRange([a, b, c]);
                    uvs.AddRange([swatch, swatch, swatch]);
                }
            }
        var part = new Gta6VehiclePart("bodyshell", "dome", "", "", "", [.. positions], [.. positions.Select(_ => Vector3.UnitZ)], [.. uvs], [.. indices]);

        var reduced = Gta6MeshDecimator.Decimate(part, 300, keepSeams: true);

        Assert.InRange(reduced.Indices.Length / 3, 150, 300);
        for (int t = 0; t < reduced.Indices.Length; t += 3)
        {
            var corners = Enumerable.Range(0, 3).Select(k => reduced.TexCoords[reduced.Indices[t + k]]).Distinct().ToList();
            Assert.True(corners.Count == 1 && swatches.Contains(corners[0]), $"triangle {t / 3} spans swatches");
        }
    }

    [Fact]
    public void LampBonesGoToTheModelsLampFacesElseItsBoneOfTheirName()
    {
        // kim4 on fr36: its front indicator's faces on indicator_lf, its rear indicators drawn within its tail lamps (a bone of
        // their own, no faces); trim on a lamp bone, a lamp's glass and the plate's lamp don't count.
        Gta6VehiclePart Part(string bone, string category, params Vector3[] points) => new(bone, "bodyshell", "emis 3", "vehicle_lightsemissive.sps", "",
            points, [.. points.Select(_ => Vector3.UnitZ)], new Vector2[points.Length], [0, 1, 2], category);
        var parts = new[]
        {
            Part("indicator_lf", Gta6VehiclePart.Light, new(-0.70f, 2.10f, 0.10f), new(-0.60f, 2.10f, 0.10f), new(-0.65f, 2.10f, 0.16f)),
            Part("indicator_lf", Gta6VehiclePart.Trim, new(5, 5, 5), new(6, 5, 5), new(5, 6, 5)),
            Part("indicator_lf_glass", Gta6VehiclePart.Lens, new(9, 9, 9), new(9, 8, 9), new(8, 9, 9)),
            Part("taillight_l", Gta6VehiclePart.Light, new(-0.70f, -2.20f, 0.30f), new(-0.60f, -2.20f, 0.30f), new(-0.65f, -2.20f, 0.36f)),
        };
        var model = new Dictionary<string, Vector3> { ["indicator_lr"] = new(-0.47f, -2.23f, 0.36f), ["platelight"] = new(0, -2.3f, 0) };

        var targets = Gta6VehicleBody.LampTargets(parts, ["chassis", "indicator_lf", "indicator_lf_glass", "indicator_lr", "indicator_rr", "platelight",
            "taillight_l", "brakelight_l", "brakelight_r", "brakelight_m"], model, p => p + new Vector3(0, 0.04f, -0.06f));

        // (brakelight_l, drawn in the model's left tail lamp, goes there; brakelight_r and brakelight_m have nothing to go to.)
        Assert.Equal(["brakelight_l", "indicator_lf", "indicator_lr", "taillight_l"], targets.Keys.Order());
        Assert.Equal(targets["taillight_l"], targets["brakelight_l"]);
        Assert.True(Vector3.Distance(new Vector3(-0.65f, 2.10f, 0.12f), targets["indicator_lf"]) < 1e-4f);
        Assert.True(Vector3.Distance(new Vector3(-0.47f, -2.19f, 0.30f), targets["indicator_lr"]) < 1e-4f);
    }

    [Fact]
    public void LightTableGlowPointsMoveWithTheirLampBones()
    {
        // fr36's table, cut down: platelight row 0; indicator_lf row 1 (0x10001); taillight_l a ring of rows 2-3 (0x20002).
        float[] rows = [0, -2.3f, 0, 0.5f, -0.68f, 1.86f, 0.22f, 0.5f, -0.59f, -2.05f, 0.36f, 0.25f, -0.62f, -2.05f, 0.34f, 0.75f];
        (uint, ulong)[] map = [(GtaHash.Joaat("platelight"), 0x10000), (GtaHash.Joaat("indicator_lf"), 0x10001), (GtaHash.Joaat("taillight_l"), 0x20002)];
        var moves = new Dictionary<string, Vector3> { ["indicator_lf"] = new(0.05f, 0.24f, -0.10f), ["taillight_l"] = new(-0.10f, -0.09f, -0.04f), ["headlight_l"] = Vector3.One };

        var shifted = Gta6VehicleRegistry.ShiftLightRows(rows, map, moves, out var lamps);

        float[] expected = [0, -2.3f, 0, 0.5f, -0.63f, 2.10f, 0.12f, 0.5f, -0.69f, -2.14f, 0.32f, 0.25f, -0.72f, -2.14f, 0.30f, 0.75f];
        Assert.All(Enumerable.Range(0, rows.Length), i => Assert.Equal(expected[i], shifted[i], 4));
        Assert.Equal(2, lamps.Count);
    }

    [Fact]
    public void WheelSizesComeFromTheModelsWheelOfTheCornerOrTheAxle()
    {
        static Gta6VehiclePart Wheel(string bone, Vector3 axle, float radius, float half) => new(bone, "", "", "", "",
            [axle + new Vector3(-half, radius, 0), axle + new Vector3(half, 0, -radius), axle + new Vector3(half, -radius, 0)], new Vector3[3], new Vector2[3], [0, 1, 2], Gta6VehiclePart.Paint);
        var bones = new Dictionary<string, Vector3> { ["wheel_lf"] = new(0, 2, -1), ["wheel_lr"] = new(-1, -1, -1), ["wheel_lm1"] = new(-2, 0, -1) };
        var parts = new[] { Wheel("wheel_lf", bones["wheel_lf"], 0.2f, 0.08f), Wheel("wheel_lr", bones["wheel_lr"], 0.3f, 0.1f), Wheel("wheel_lm1", bones["wheel_lm1"], 0.6f, 0.7f) };

        var sizes = Gta6VehicleResize.WheelSizes(parts, bones, ["wheel_lf", "wheel_turn_lf", "wheel_lf_drive", "wheel_lr", "wheel_rr", "wheel_rm1_inr", "wheel_lm2"]);

        Assert.Equal(["wheel_lf", "wheel_lr", "wheel_rm1_inr", "wheel_rr"], sizes.Keys.Order());
        Assert.Equal(0.2f, sizes["wheel_lf"].Radius, 4);
        Assert.Equal(0.16f, sizes["wheel_lf"].Width, 4);
        Assert.Equal(sizes["wheel_lr"], sizes["wheel_rr"]);
        // Two wheels side by side on one bone: as wide as a tyre of their radius.
        Assert.Equal(0.6f, sizes["wheel_rm1_inr"].Radius, 4);
        Assert.Equal(0.39f, sizes["wheel_rm1_inr"].Width, 3);
    }

    [Fact]
    public void AVehicleMovesAboutItsOriginForItsDriversSeat()
    {
        // The Tecnomar 63 on calder: 1.85 m up and 0.76 m forward, never sideways.
        var by = Gta6VehicleResize.ToSeat(new Vector3(0.04f, -0.77f, 1.80f), new Vector3(0.05f, -0.01f, 3.645f));

        Assert.Equal(0, by.X);
        Assert.Equal(0.76f, by.Y, 3);
        Assert.Equal(1.845f, by.Z, 3);
        // As good as there, or a jumbo's cockpit 10 m from a smaller jet's: it stays.
        Assert.Equal(Vector3.Zero, Gta6VehicleResize.ToSeat(new Vector3(0.3f, 1, 1), new Vector3(0, 1.02f, 1.02f)));
        Assert.Equal(Vector3.Zero, Gta6VehicleResize.ToSeat(new Vector3(0, 29, 3), new Vector3(0, 19, 3)));
    }

    [Fact]
    public void AResizedOrMovedFragmentTakesItsCentreAndSphereAlong()
    {
        // A fragment of nothing but its header and a drawable's bounds (at 0x100).
        var data = new byte[0x1000];
        void Write(int at, params float[] values)
        {
            for (int i = 0; i < values.Length; i++)
                BitConverter.TryWriteBytes(data.AsSpan(at + i * 4), values[i]);
        }
        float[] Read(byte[] from, int at, int count) => [.. Enumerable.Range(0, count).Select(i => BitConverter.ToSingle(from, at + i * 4))];
        BitConverter.TryWriteBytes(data.AsSpan(0x18), 0x50000100ul);
        Write(0x60, 0, -1, 2);
        Write(0x80, 0, 1, 3, 10);
        Write(0x120, 0, 1, 3, 10, -5, -6, -7, 0, 5, 6, 7);

        var doubled = Gta6VehicleResize.Scale(data, 0x1000, Gta6DrawableFile.FragmentKind, 2);
        var moved = Gta6VehicleResize.Shift(data, 0x1000, Gta6DrawableFile.FragmentKind, new Vector3(0, 0.5f, -1));

        Assert.Equal([0, -2, 4], Read(doubled, 0x60, 3));
        Assert.Equal([0, 2, 6, 20], Read(doubled, 0x80, 4));
        Assert.Equal([0, -0.5f, 1], Read(moved, 0x60, 3));
        Assert.Equal([0, 1.5f, 2, 10], Read(moved, 0x80, 4));
        Assert.Equal([0, 1.5f, 2, 10, -5, -5.5f, -8, 0, 5, 6.5f, 6], Read(moved, 0x120, 11));
    }

    [Fact]
    public void ASkeletonIsSignedForThePlacesOfItsBones()
    {
        // Two bones: CRC-32 of each one's flags, id, place with the id again, turn and scale (true of the game's own 21
        // bodies looked at 2026-12-22; every port before then kept its donor's).
        var data = new byte[0x1000];
        BitConverter.TryWriteBytes(data.AsSpan(0x128), 0x50000200ul);
        BitConverter.TryWriteBytes(data.AsSpan(0x16C), (ushort)2);
        for (int i = 0; i < 2 * 0x50; i++)
            data[0x200 + i] = (byte)(i * 7 + 1);
        var signed = new List<byte>();
        foreach (int bone in new[] { 0x200, 0x250 })
            foreach (var (at, length) in new[] { (0x40, 4), (0x1C, 4), (0x10, 16), (0, 16), (0x20, 16) })
                signed.AddRange(data.AsSpan(bone + at, length));
        var resource = new Gta6Resource(data, 0x1000);

        Gta6Skeleton.Sign(resource, data, 0x100);
        uint before = BitConverter.ToUInt32(data, 0x168);
        data[0x254 + 0x10]++;
        Gta6Skeleton.Sign(resource, data, 0x100);

        Assert.Equal(OpenSix.Core.Formats.Gtav.Crc32.Append(0, signed.ToArray()), before);
        Assert.NotEqual(before, BitConverter.ToUInt32(data, 0x168));
    }

    [Theory]
    [InlineData("wing_l", "wing_l", true)]
    [InlineData("wing_l", "wing_l_mesh", true)]
    [InlineData("wing_l_tip", "WING_L_FLEX", true)]
    [InlineData("wing_l", "aileron_l", false)]
    [InlineData("wing_l", "wing_l_tip", false)]
    [InlineData("gear_lf_frag", "wheel_lf", true)]
    [InlineData("gear_lf_frag", "gear_lf", true)]
    [InlineData("gear_lf_frag", "wing_l", false)]
    public void APieceThatBreaksOffIsDrawnAsTheModelsOwnPart(string piece, string drawn, bool taken)
    {
        // Bones as mammatus has them: a piece is its own bone's part or its _mesh or _flex child's, never the control
        // surfaces on it; a gear leg's is the whole leg.
        (string Name, int Parent)[] bones = [("chassis", -1), ("wing_l", 0), ("wing_l_mesh", 1), ("aileron_l", 1), ("wing_l_tip", 1),
            ("WING_L_FLEX", 4), ("gear_lf", 0), ("gear_lf_frag", 6), ("wheel_lf", 6)];
        var skeleton = new Gta6Skeleton([.. bones.Select((b, i) => new Gta6Bone(i, b.Name, 0, 0, b.Parent, Quaternion.Identity, Vector3.Zero, Vector3.One))]);
        int Bone(string name) => Array.FindIndex(bones, b => b.Name == name);

        Assert.Equal(taken, Gta6VehicleBody.BreaksFrom(skeleton, Bone(piece), Bone(drawn)));
    }

    [Fact]
    public void TheShapesAnAircraftBreaksIntoGoWithTheirGroup()
    {
        // Records: a child in the vehicle's space and its piece, then a piece of a group about its bone and that group's
        // child, a tree of triangles (2026-12-22: a record is not its child's by number once there are pieces).
        var data = new byte[0x2000];
        void Write(int at, params float[] values)
        {
            for (int i = 0; i < values.Length; i++)
                BitConverter.TryWriteBytes(data.AsSpan(at + i * 4), values[i]);
        }
        void Short(int at, int value) => BitConverter.TryWriteBytes(data.AsSpan(at), (short)value);
        void Pointer(int at, int to) => BitConverter.TryWriteBytes(data.AsSpan(at), 0x50000000ul | (uint)to);
        const int Composite = 0x400, Records = 0x600, Tree = 0x1800;
        int[] shapes = [0x1000, 0x1200, 0x1400, 0x1600];
        Pointer(0x18, 0x200);
        Pointer(0x10, 0x380);
        Pointer(0x3A0, Composite);
        data[Composite + 0x10] = 6;
        Pointer(Composite + 0x70, 0x500);
        Pointer(0x500, shapes[0]);
        Pointer(0x508, shapes[3]);
        Pointer(Composite + 0x78, 0x540);
        Write(0x540 + 64 + 48, 7, 8, 9);
        Short(Composite + 0x98, 2);
        Pointer(0x28, Records);
        Short(0x36, 4);
        for (int i = 0; i < 4; i++)
        {
            Pointer(Records + i * 0x50 + 0x30, shapes[i]);
            Short(Records + i * 0x50 + 0x48, i / 2);
            Short(Records + i * 0x50 + 0x4A, new[] { 0, -1, -1, 1 }[i]);
            data[shapes[i] + 0x10] = (byte)(i == 3 ? 5 : 4);
            Write(shapes[i] + 0x20, 1, 2, 3);
            Write(shapes[i] + 0xA0, 1, 2, 3);
        }
        Pointer(shapes[3] + 0x130, Tree);
        // The fourth's place as a wheel's inner disc has it: nothing but a rounding error.
        Write(Records + 3 * 0x50 + 0x10, -1e-7f, 0, -1e-7f);
        // The first shape's rest copy, whose second cluster is cut in two again.
        Pointer(shapes[0] + 0xF8, 0x1900);
        Pointer(0x1920, 0x1A00);
        Pointer(0x1A00 + 0xC0, 0x1B00);
        int[] clusters = [0x1A10, 0x1A70, 0x1B10, 0x1B70];
        foreach (int cluster in clusters)
            Write(cluster + 0x10, 1, 2, 3, 1);
        Write(Tree, 1, 2, 3);
        Write(Tree + 0x30, 1, 2, 3);

        var doubled = Gta6VehicleResize.Scale(data, 0x2000, Gta6DrawableFile.FragmentKind, 2);
        var moved = Gta6VehicleResize.Shift(data, 0x2000, Gta6DrawableFile.FragmentKind, new Vector3(0, 0.5f, -1));

        static float[] Read(byte[] from, int at) => [.. Enumerable.Range(0, 3).Select(i => BitConverter.ToSingle(from, at + i * 4))];
        for (int i = 0; i < 4; i++)
            foreach (int place in new[] { 0x20, 0xA0 })
            {
                Assert.Equal([2, 4, 6], Read(doubled, shapes[i] + place));
                Assert.Equal(i < 2 ? [1, 2.5f, 2] : [1, 2, 3], Read(moved, shapes[i] + place));
            }
        foreach (int cluster in clusters)
        {
            Assert.Equal([2, 4, 6], Read(doubled, cluster + 0x10));
            Assert.Equal([1, 2.5f, 2], Read(moved, cluster + 0x10));
        }
        Assert.Equal([7, 8.5f, 8], Read(moved, 0x540 + 64 + 48));
        Assert.Equal([-1e-7f, 0, -1e-7f], Read(moved, Records + 3 * 0x50 + 0x10));
        Assert.Equal([2, 4, 6], Read(doubled, Tree));
        Assert.Equal([0.5f, 1, 1.5f], Read(doubled, Tree + 0x30));
        var records = Gta6VehicleResize.RecordsByChild(new Gta6Resource(data, 0x2000));
        Assert.Equal([(0, Records), (1, Records + 3 * 0x50L)], records.Select(r => (r.Key, r.Value.At)));
    }

    [Theory]
    [InlineData("door_dside_f", 1.07f, 0.08f, -2.46f, null, true)]
    [InlineData("door_pside_f", 1.07f, 0.10f, -2.58f, null, true)]
    [InlineData("door_pside_r", 1.05f, -0.50f, -5.92f, null, false)]
    [InlineData("door_dside_r", 1.05f, -2.33f, 1.80f, null, false)]
    [InlineData("door_dside_f", -0.05f, 0.10f, 0.20f, null, true)]
    [InlineData("bonnet", 0f, 0f, 0.80f, null, false)]
    [InlineData("bonnet", 0f, 0f, 0.40f, null, true)]
    [InlineData("door_dside_f", -0.60f, 0f, -0.98f, 2.5f, true)]
    [InlineData("door_dside_f", -0.60f, 0f, -2.80f, 2.5f, false)]
    public void ADoorsHingeMovesToTheModelsOnItsOwnSide(string panel, float x, float across, float along, float? planeReach, bool moves) =>
        Assert.Equal(moves, Gta6VehicleBody.HingeMoves(panel, new Vector3(x, 0, 0), new Vector3(across, along, 0), planeReach));

    [Fact]
    public void AFarDoorTakesADonorDoorThatTurnsItsWay()
    {
        // bus2's doors (all on the right; the front pair with limits, the rear without) and the C2 bus's.
        var hinges = new Dictionary<string, Vector3>
        {
            ["door_dside_f"] = new(1.07f, 7.91f, 0), ["door_pside_f"] = new(1.07f, 7.25f, 0), ["door_dside_r"] = new(1.05f, 1.42f, 0), ["door_pside_r"] = new(1.05f, 0.76f, 0),
        };
        var donor = Gta6VehicleDoors.Turns(hinges, new Dictionary<string, int> { ["door_dside_f"] = 1, ["door_pside_f"] = -1 });
        Assert.Equal([1, -1, 1, -1], donor.Values.Select(d => d.Turn));
        Assert.Equal([1, -1], Gta6VehicleDoors.Turns(hinges.Take(2).ToDictionary(), new Dictionary<string, int>()).Values.Select(d => d.Turn));
        var model = new Dictionary<string, Vector3>
        {
            ["chassis"] = Vector3.Zero, ["door_dside_f"] = new(1.16f, 5.46f, 0), ["door_pside_f"] = new(1.17f, 4.67f, 0), ["door_dside_r"] = new(-1.28f, 4.46f, 0),
            ["door_pside_r"] = new(0.55f, -5.53f, 0),
        };
        var axes = new Dictionary<string, Vector3> { ["door_dside_f"] = Vector3.UnitZ, ["door_pside_f"] = -Vector3.UnitZ, ["door_pside_r"] = Vector3.UnitZ };
        var names = Gta6VehicleDoors.Pair(model, axes, donor);
        Assert.Equal(new Dictionary<string, string> { ["door_dside_r"] = "fixed_door_dside_r", ["door_pside_r"] = "door_dside_r" }, names);
        var renamed = Gta6VehicleDoors.Rename(model, names);
        Assert.Equal(model["door_pside_r"], renamed["door_dside_r"]);
        Assert.False(renamed.ContainsKey("door_pside_r"));
        Assert.Empty(Gta6VehicleDoors.Pair(hinges, axes, donor));
        Assert.Empty(Gta6VehicleDoors.Pair(model, new Dictionary<string, Vector3>(), donor));
        var by = renamed["door_dside_r"] - hinges["door_dside_r"];
        Assert.False(Gta6VehicleBody.HingeMoves("door_dside_r", hinges["door_dside_r"], by, null));
        Assert.True(Gta6VehicleBody.HingeMoves("door_dside_r", hinges["door_dside_r"], by, null, turnsAlike: true));
        Assert.False(Gta6VehicleBody.HingeMoves("door_dside_r", hinges["door_dside_r"], by with { X = -2.3f }, null, turnsAlike: true));
    }

    [Fact]
    public void AHullLongerThanTheDonorsStartsStretchedFromTheWheelsOn()
    {
        // bus2 and the C2 bus, about: 1.1 m longer behind, 10 cm shorter ahead.
        (Vector3 Low, Vector3 High) donor = (new(-1.2f, -6.5f, -1), new(1.2f, 6, 2)), model = (new(-1.3f, -7.6f, -1), new(1.3f, 5.9f, 2));
        var stretch = Gta6VehicleCollision.LengthStretch.Between(donor, model, (-4.5f, 4.5f), 0.3f)!;
        Assert.Equal(-7.6f, stretch.Apply(new(1, -6.5f, 2)).Y, 4);
        Assert.Equal(-6.05f, stretch.Apply(new(1, -5.5f, 2)).Y, 4);
        Assert.Equal(new Vector3(1, -4.5f, 0), stretch.Apply(new(1, -4.5f, 0)));
        Assert.Equal(new Vector3(1, 2, 0), stretch.Apply(new(1, 2, 0)));
        Assert.Equal(new Vector3(1, 6, 0), stretch.Apply(new(1, 6, 0)));

        // Both ends within the snap's reach, a donor longer than the model (its hitch), and one with nothing past its wheels.
        Assert.Null(Gta6VehicleCollision.LengthStretch.Between(donor, (donor.Low - new Vector3(0, 0.25f, 0), donor.High), (-4.5f, 4.5f), 0.3f));
        Assert.Null(Gta6VehicleCollision.LengthStretch.Between(model, donor, (-4.5f, 4.5f), 0.3f));
        Assert.Null(Gta6VehicleCollision.LengthStretch.Between(donor, model, (-6.4f, 4.5f), 0.3f));
    }

    // The installed ports' numbers: only real wheels count, whatever else of the donor's isn't polygons or boxes.
    [Fact]
    public void AHullIsStretchedFromTheRealWheelsOnly()
    {
        static (Vector3 Low, Vector3 High) Ends(float low, float high) => (new(-1, low, 0), new(1, high, 2));

        var bus = Gta6VehicleCollision.WheelSpan([("wheel_lf", 3.56f, 4.55f), ("brakedisc_lf", 3.83f, 4.28f), ("wheel_lr", -3.89f, -2.9f)]);
        Assert.Equal((-3.89f, 4.55f), bus);
        var busStretch = Gta6VehicleCollision.LengthStretch.Between(Ends(-6.3f, 6.46f), Ends(-7.54f, 5.28f), bus, 0.3f)!;
        Assert.Equal(-7.54f, busStretch.Apply(new(0, -6.3f, 0)).Y, 3);
        Assert.Equal(6.46f, busStretch.Apply(new(0, 6.46f, 0)).Y, 3);

        // The yacht: glass and hull pieces, no wheels. Its bow would have been stretched from 0.4 to 1.5 m.
        var yacht = Gta6VehicleCollision.WheelSpan([("bodyshell", -11.75f, 11.47f), ("windscreen", 0.24f, 1.68f)]);
        Assert.Null(yacht);
        Assert.Null(Gta6VehicleCollision.LengthStretch.Between(Ends(-11.89f, 11.88f), Ends(-13.32f, 13.01f), yacht, 0.34f));

        // The Cessna: a lamp behind the donor's hull is no wheel.
        var plane = Gta6VehicleCollision.WheelSpan([("wheel_lf", 2.68f, 2.96f), ("wheel_lr", 0.13f, 0.41f), ("strobelight_4_glass", -4.34f, -4.32f)]);
        Assert.Equal((0.13f, 2.96f), plane);
        var planeStretch = Gta6VehicleCollision.LengthStretch.Between(Ends(-3.61f, 3.41f), Ends(-5.63f, 3.28f), plane, 0.3f)!;
        Assert.Equal(-5.63f, planeStretch.Apply(new(0, -3.61f, 0)).Y, 3);
        Assert.Equal(1.5f, planeStretch.Apply(new(0, 1.5f, 0)).Y, 3);

        // A helicopter: rotors, no wheels.
        Assert.Null(Gta6VehicleCollision.WheelSpan([("rotor_main", -5.1f, 4.7f), ("rotor_rear", -7.4f, -5.4f)]));
    }

    [Fact]
    public void AWallOverAnEndDoorStopsAtItsInside()
    {
        (Vector3 Low, Vector3 High) rear = (new(-0.6f, -7.39f, 0.06f), new(0.6f, -7.34f, 1.75f)), front = (new(-0.6f, 7.34f, 0.06f), new(0.6f, 7.39f, 1.75f));
        Assert.Equal(new Vector3(0.9f, -7.34f, 0.8f), Gta6VehicleCollision.InsideOf(new(0.9f, -7.54f, 0.8f), rear));
        Assert.Equal(new Vector3(0.9f, -7.3f, 0.8f), Gta6VehicleCollision.InsideOf(new(0.9f, -7.3f, 0.8f), rear));
        Assert.Equal(new Vector3(0.9f, 7.34f, 0.8f), Gta6VehicleCollision.InsideOf(new(0.9f, 7.54f, 0.8f), front));
        Assert.Equal(new Vector3(0.9f, 7.3f, 0.8f), Gta6VehicleCollision.InsideOf(new(0.9f, 7.3f, 0.8f), front));
    }

    [Fact]
    public void AFarDoorsCollisionGoesOntoTheModelsDoor()
    {
        // bus2's right-hand rear leaf (moved with the bus) onto the C2 bus's rear door: a quarter turn, its outside to the back.
        (Vector3 Low, Vector3 High) side = (new(1.18f, 1.07f, -1.04f), new(1.27f, 1.67f, 0.98f)), rear = (new(-0.6f, -5.13f, -0.32f), new(0.6f, -5.08f, 1.37f));
        var onto = Gta6VehicleCollision.Onto(side, rear);
        Assert.NotNull(onto);
        void At(Vector3 expected, Vector3 from) => Assert.True(Vector3.Distance(expected, Vector3.Transform(from, onto.Value)) < 1e-3f, $"{Vector3.Transform(from, onto.Value)}");
        At((rear.Low + rear.High) / 2, (side.Low + side.High) / 2);
        At(new Vector3(0, rear.Low.Y, 0.525f), new Vector3(side.High.X, 1.37f, -0.03f));
        At(new Vector3(0, -5.105f, rear.High.Z), new Vector3(1.225f, 1.37f, side.High.Z));
        Assert.True(onto.Value.GetDeterminant() > 0);
        // A leaf further along the same side only moves; one already on it stays for the snap.
        var ahead = Gta6VehicleCollision.Onto(side, (side.Low + new Vector3(0, 2, 0), side.High + new Vector3(0, 2, 0)))!.Value;
        Assert.True(Vector3.Distance(side.Low + new Vector3(0, 2, 0), Vector3.Transform(side.Low, ahead)) < 1e-3f);
        Assert.Null(Gta6VehicleCollision.Onto(side, (side.Low + new Vector3(0, 0.3f, 0), side.High + new Vector3(0, 0.3f, 0))));
    }

    [Theory]
    [InlineData("gas_mover", true)]
    [InlineData("brake_mover", true)]
    [InlineData("sunvisor_l_mover", true)]
    [InlineData("seatbase_lf", true)]
    [InlineData("steer_parent", false)]
    [InlineData("seat_dside_r", false)]
    [InlineData("poles", false)]
    public void ACabsPedalsGoWithTheDriversSeat(string bone, bool goes) => Assert.Equal(goes, Gta6VehicleBody.CabBone(bone));

    [Fact]
    public void AResizedOrMovedFragmentTakesItsBrokenPartsDamagePanesAndInsideAlong()
    {
        // Every place a fragment keeps besides its body (2026-12-22: a damaged Cessna's wheels hung behind it), each in a
        // table of its own.
        var data = new byte[0x4000];
        void Write(int at, params float[] values)
        {
            for (int i = 0; i < values.Length; i++)
                BitConverter.TryWriteBytes(data.AsSpan(at + i * 4), values[i]);
        }
        void Number(int at, uint value) => BitConverter.TryWriteBytes(data.AsSpan(at), value);
        void Pointer(int at, int to) => BitConverter.TryWriteBytes(data.AsSpan(at), 0x50000000ul | (uint)to);
        void List(int at, int to, uint count)
        {
            Pointer(at, to);
            Number(at + 8, count | count << 16);
        }
        // The body's drawable at 0x200 and, after it, the damaged one, each with a model's box; a turned box of the first.
        Pointer(0x18, 0x200);
        Number(0xD8, 1);
        Write(0x230, -5, -6, -7);
        Write(0x340, -1, -2, -3);
        Pointer(0x360, 0x480);
        List(0x480, 0x500, 1);
        Pointer(0x500, 0x520);
        Pointer(0x538, 0x560);
        Write(0x560, 1, 2, 3, 1, 4, 5, 6, 4);
        Pointer(0x2B0, 0x600);
        List(0x640, 0x680, 1);
        Write(0x680, 1, 2, 3, 0, 4, 5, 6, 0, 0, 1, 0, 0, 0, 0, 1, 0, 1, 0, 0, 0);
        // The damage model.
        Pointer(0xA0, 0x800);
        List(0x840, 0xA00, 1);
        Write(0xA00, 1, 2, 3);
        List(0x890, 0xA20, 2);
        Write(0xA20 + 0x58, 7);
        List(0x8D0, 0xA80, 1);
        Write(0xA80, 1, 2, 3, 1, 4, 5, 6, 4);
        List(0x8F0, 0xB00, 1);
        List(0xB00, 0xC80, 1);
        Write(0xC80, 1, 2, 3, 0.25f);
        List(0xB50, 0xCA0, 1);
        Write(0xCB0, 2, 99);
        Pointer(0x900, 0xD00);
        Write(0xD00, 1, 2, 3, 1, 4, 5, 6, 4);
        Number(0xD20, 1);
        Pointer(0xD28, 0xDC0);
        Write(0xDC0, 1, 2, 3, 1, 4, 5, 6, 4);
        Number(0xD70, 1);
        Pointer(0xD78, 0xE00);
        Write(0xE00, 1, 2, 3, 1);
        Pointer(0xE8, 0xE40);
        List(0xE50, 0xE80, 3);
        Number(0xE88, 1);
        Number(0xE90, 2);
        Number(0xE94, 3);
        Write(0xEA0, 1, 2, 3, 1);
        // One pane, 40 cells a metre across y and z, facing x at 1.5 m.
        Pointer(0xF0, 0x1000);
        Number(0x1000, 0x56475748);
        Number(0x1004, 1u << 16);
        Number(0x1010, 0x20);
        Write(0x1020, 0, 0, 1, 0, 40, 0, 0, 0, 0, 40, 0, 0, -10, -20, -1.5f, 24);
        // One bound of the inside, a box.
        Pointer(0x38, 0x1100);
        Pointer(0x1100, 0x1140);
        Number(0x1110, 1);
        Write(0x1150, 1, 2, 3);
        Pointer(0x1160, 0x1200);
        data[0x1210] = 13;
        Write(0x1220, 0.5f, 0.5f, 0.5f);
        Write(0x1270 + 7 * 16, -0.5f, 0.5f, 0.5f);

        var by = new Vector3(0, 0.5f, -1);
        var doubled = Gta6VehicleResize.Scale(data, 0x4000, Gta6DrawableFile.FragmentKind, 2);
        var moved = Gta6VehicleResize.Shift(data, 0x4000, Gta6DrawableFile.FragmentKind, by);

        static float[] Read(byte[] from, int at, int count) => [.. Enumerable.Range(0, count).Select(i => BitConverter.ToSingle(from, at + i * 4))];
        foreach (int place in new[] { 0x560, 0xA00, 0xA80, 0xC80, 0xD00, 0xDC0, 0xE00, 0xEA0, 0x1150 })
        {
            Assert.Equal([2, 4, 6], Read(doubled, place, 3));
            Assert.Equal([1, 2.5f, 2], Read(moved, place, 3));
        }
        foreach (int repeated in new[] { 0x56C, 0x57C, 0xA8C, 0xD1C, 0xDCC, 0xE0C, 0xEAC })
            Assert.Equal(2 * BitConverter.ToSingle(data, repeated), BitConverter.ToSingle(doubled, repeated));
        Assert.Equal([-2, -4, -6], Read(doubled, 0x340, 3));
        Assert.Equal([-1, -1.5f, -4], Read(moved, 0x340, 3));
        // The turned box's axes are y, z and x.
        Assert.Equal([2, 4, 6, 0, 8, 10, 12], Read(doubled, 0x680, 7));
        Assert.Equal([1.5f, 1, 3, 0, 4.5f, 4, 6], Read(moved, 0x680, 7));
        Assert.Equal([0, 14], [Read(doubled, 0xA48, 1)[0], Read(doubled, 0xA78, 1)[0]]);
        Assert.Equal([0, 6], [Read(moved, 0xA48, 1)[0], Read(moved, 0xA78, 1)[0]]);
        // A corner's inverse mass and a cell's other numbers stay, its volume grows.
        Assert.Equal(0.25f, Read(doubled, 0xC8C, 1)[0]);
        Assert.Equal([16, 99], Read(doubled, 0xCB0, 2));
        Assert.Equal([2, 99], Read(moved, 0xCB0, 2));
        // The same cell of the pane for the same spot of the vehicle, and the distance from it in metres.
        static Vector3 Cell(byte[] from, Vector3 p)
        {
            var m = Read(from, 0x1020, 16);
            return new Vector3(p.X * m[0] + p.Y * m[4] + p.Z * m[8] + m[12], p.X * m[1] + p.Y * m[5] + p.Z * m[9] + m[13], p.X * m[2] + p.Y * m[6] + p.Z * m[10] + m[14]);
        }
        var spot = new Vector3(1.75f, 0.5f, 1);
        Assert.Equal(new Vector3(10, 20, 0.25f), Cell(data, spot));
        Assert.Equal(new Vector3(10, 20, 0.5f), Cell(doubled, spot * 2));
        Assert.Equal(new Vector3(10, 20, 0.25f), Cell(moved, spot + by));
        Assert.Equal([1, 1, 1], Read(doubled, 0x1220, 3));
        Assert.Equal([-1, 1, 1], Read(doubled, 0x1270 + 7 * 16, 3));
        Assert.Equal([0.5f, 0.5f, 0.5f], Read(moved, 0x1220, 3));
    }

    [Fact]
    public void SimplifiedPaintTakesTheFacesOfTheLiveryOverIt()
    {
        static Gta6VehiclePart Sheet(string material, string kind, float height, int faces) => new("bodyshell", "bodyshell", material, "vehicle_paint3.sps", "PRIMARY",
            [.. Enumerable.Range(0, faces + 2).Select(i => new Vector3(i / 2, i % 2, height))], [.. Enumerable.Repeat(Vector3.UnitZ, faces + 2)], new Vector2[faces + 2],
            [.. Enumerable.Range(0, faces).SelectMany(i => new[] { i, i + 1, i + 2 })], kind);
        var livery = Sheet("skin", Gta6VehiclePart.Decal, 0.002f, 8) with { Livery = "sign_1.dds" };
        Gta6VehiclePart[] whole = [Sheet("skin", Gta6VehiclePart.Paint, 0, 8), Sheet("other", Gta6VehiclePart.Paint, 0, 8), livery];
        Gta6VehiclePart[] level = [Sheet("skin", Gta6VehiclePart.Paint, 0, 5), Sheet("other", Gta6VehiclePart.Paint, 0, 5), Sheet("skin", Gta6VehiclePart.Decal, 0.002f, 3) with { Livery = "sign_1.dds" }];

        var result = Gta6VehicleBody.PaintUnderLiveries(whole, level, out int shared);

        Assert.Equal(1, shared);
        Assert.Equal(level[2].Indices, result[0].Indices);
        Assert.Equal(Gta6VehiclePart.Paint, result[0].Category);
        Assert.All(result[0].Positions, p => Assert.Equal(0, p.Z, 5));
        Assert.Same(level[1], result[1]);
        Assert.Same(level[2], result[2]);
    }

    [Fact]
    public void AircraftLightsHaveGlowPointsToo()
    {
        Assert.True(Gta6VehicleBody.HasGlowPoints("strobelight_2"));
        Assert.True(Gta6VehicleBody.HasGlowPoints("navlight_ls"));
        Assert.True(Gta6VehicleBody.HasGlowPoints("landinglight_l"));
        Assert.True(Gta6VehicleBody.HasGlowPoints("taillight_l"));
        Assert.False(Gta6VehicleBody.HasGlowPoints("headlightcase_lf"));
        Assert.False(Gta6VehicleBody.HasGlowPoints("wingtip_1"));
    }

    [Fact]
    public void AlphaOnlyTexturesReadBlackAsTheGpuSamplesThem()
    {
        // GTA V's "black" is an A8 map: the GPU samples it (0, 0, 0, alpha). A colour map's pixels stay as they are.
        var alphaOnly = new Formats.Gtav.Texture { Name = "black", Width = 2, Height = 2, Levels = 1, Stride = 2, Format = Formats.Gtav.TextureFormat.A8, Data = [255, 128, 0, 64] };
        var coloured = new Formats.Gtav.Texture { Name = "grey", Width = 1, Height = 1, Levels = 1, Stride = 4, Format = Formats.Gtav.TextureFormat.A8R8G8B8, Data = [10, 20, 30, 255] };

        var black = Gta6VehiclePort.AsSampled(alphaOnly, Imaging.BcDecoder.DecodeToBgra(alphaOnly));
        var grey = Gta6VehiclePort.AsSampled(coloured, Imaging.BcDecoder.DecodeToBgra(coloured));

        Assert.Equal<byte>([0, 0, 0, 255, 0, 0, 0, 128, 0, 0, 0, 0, 0, 0, 0, 64], black);
        Assert.Equal(Imaging.BcDecoder.DecodeToBgra(coloured), grey);
    }

    [Fact]
    public void DecimatorTakesAFaceOfNoArea()
    {
        // A strip of 64 quads and one triangle with its corners in a line (sierra25's _mid failed on one, 2026-12-15).
        var positions = new List<Vector3>();
        var indices = new List<int>();
        for (int i = 0; i < 64; i++)
        {
            int at = positions.Count;
            positions.AddRange([new(i, 0, 0), new(i + 1, 0, 0), new(i + 1, 1, 0), new(i, 1, 0)]);
            indices.AddRange([at, at + 1, at + 2, at, at + 2, at + 3]);
        }
        indices.AddRange([positions.Count, positions.Count + 1, positions.Count + 2]);
        positions.AddRange([new(0, 2, 0), new(1, 2, 0), new(2, 2, 0)]);
        var part = new Gta6VehiclePart("bodyshell", "strip", "", "", "", [.. positions], [.. positions.Select(_ => Vector3.UnitZ)],
            new Vector2[positions.Count], [.. indices]);

        var reduced = Gta6MeshDecimator.Decimate(part, 40);

        Assert.InRange(reduced.Indices.Length / 3, 1, 129);
    }

    [Fact]
    public void TiledCoordinatesMoveByWholeRepeatsIntoTheProgramsRange()
    {
        // Two triangles sharing an edge, far out in a repeating texture (coordinates 120 to 125): each lands about 0, moved
        // by whole repeats (the texture repeats), the shared vertices split where the triangles moved differently.
        var part = new Gta6VehiclePart("bodyshell", "o", "carbon", "vehicle_mesh.sps", "",
            [Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.One], [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            [new(120.25f, 40.5f), new(121.75f, 40.5f), new(120.25f, 42.5f), new(125.0f, 43.0f)], [0, 1, 2, 1, 3, 2], Gta6VehiclePart.Tiled);
        int over = 0;

        var wrapped = Gta6VehicleTile.Wrap(part, ref over);

        Assert.Equal(0, over);
        for (int t = 0; t < 2; t++)
        {
            var corners = Enumerable.Range(0, 3).Select(k => wrapped.TexCoords[wrapped.Indices[t * 3 + k]]).ToArray();
            var originals = Enumerable.Range(0, 3).Select(k => part.TexCoords[part.Indices[t * 3 + k]]).ToArray();
            Assert.All(corners, uv => Assert.InRange(MathF.Max(MathF.Abs(uv.X), MathF.Abs(uv.Y)), 0, 3.99f));
            var shift = originals[0] - corners[0];
            Assert.Equal(MathF.Round(shift.X), shift.X);   // whole repeats
            Assert.All(Enumerable.Range(0, 3), k => Assert.Equal(originals[k] - shift, corners[k]));
            Assert.Equal(part.Positions[part.Indices[t * 3]], wrapped.Positions[wrapped.Indices[t * 3]]);
        }
        Assert.Equal(6, wrapped.Positions.Length);   // the shared edge split: the triangles moved by different repeats
    }

    // A hull (a box) with a deck in it named as the inside: with its lid on nothing of the inside is seen, whatever it is
    // called; without, the deck stays and what lies under the deck doesn't.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnOpenVehiclesInsideStaysInItsFarModel(bool lid)
    {
        static Gta6VehiclePart Quads(string name, params Vector3[][] quads) => new(name, name, "", "", "", [.. quads.SelectMany(q => q)],
            [.. quads.SelectMany(q => Enumerable.Repeat(Vector3.UnitZ, 4))], new Vector2[quads.Length * 4],
            [.. quads.SelectMany((_, i) => new[] { i * 4, i * 4 + 1, i * 4 + 2, i * 4, i * 4 + 2, i * 4 + 3 })]);
        static Vector3[] Level(float z, float x, float y) => [new(-x, -y, z), new(x, -y, z), new(x, y, z), new(-x, y, z)];
        var walls = new List<Vector3[]>
        {
            new Vector3[] { new(-2, -5, 0), new(-2, 5, 0), new(-2, 5, 2), new(-2, -5, 2) }, new Vector3[] { new(2, -5, 0), new(2, 5, 0), new(2, 5, 2), new(2, -5, 2) },
            new Vector3[] { new(-2, -5, 0), new(2, -5, 0), new(2, -5, 2), new(-2, -5, 2) }, new Vector3[] { new(-2, 5, 0), new(2, 5, 0), new(2, 5, 2), new(-2, 5, 2) },
        };
        if (lid)
            walls.Add(Level(2, 2, 5));
        var hull = Quads("bodyshell", [.. walls]);
        var inside = Quads("Interior1", Level(1.5f, 2, 5), Level(0.5f, 1.5f, 4));

        var seen = Gta6VehicleFarBody.SeenInside([hull, inside], new HashSet<Gta6VehiclePart> { inside });

        if (lid)
        {
            Assert.Empty(seen);
            return;
        }
        var deck = Assert.Single(seen);
        Assert.Equal(6, deck.Indices.Length);
        Assert.Equal(4, deck.Positions.Length);
        Assert.All(deck.Positions, p => Assert.Equal(1.5f, p.Z));
    }

    // One of the school bus's panes, 32 triangles, in a model reduced to a fortieth.
    [Fact]
    public void AWindowPaneIsNotSimplifiedAway()
    {
        var positions = Enumerable.Range(0, 34).Select(i => new Vector3(0, i / 2 / 16f, i % 2 * 0.7f)).ToArray();
        var pane = new Gta6VehiclePart("window_lm1", "window_lm1", "", "vehicle_vehglass.sps", "", positions, [.. positions.Select(_ => Vector3.UnitX)],
            new Vector2[34], [.. Enumerable.Range(0, 32).SelectMany(i => i % 2 == 0 ? new[] { i, i + 1, i + 2 } : [i, i + 2, i + 1])]);

        var reduced = Gta6VehicleFarBody.Simplify(pane, 1 / 40.0, keepSeams: false);

        float area = Enumerable.Range(0, reduced.Indices.Length / 3).Sum(t => Vector3.Cross(reduced.Positions[reduced.Indices[t * 3 + 1]] - reduced.Positions[reduced.Indices[t * 3]],
            reduced.Positions[reduced.Indices[t * 3 + 2]] - reduced.Positions[reduced.Indices[t * 3]]).Length() / 2);
        Assert.InRange(area, 0.7f * 0.8f, 0.7f * 1.01f);
        Assert.InRange(reduced.Indices.Length / 3, 2, 16);
    }

    // Fifty curved panes side by side and a budget they can't keep their surface in: the level stays near its budget.
    [Fact]
    public void KeepingSurfaceDoesNotLetALevelGrowWithoutEnd()
    {
        var positions = Enumerable.Range(0, 34).Select(i => new Vector3(MathF.Sin(i / 2) * 0.5f, i / 2 / 16f, i % 2 * 0.7f)).ToArray();
        int[] indices = [.. Enumerable.Range(0, 32).SelectMany(i => i % 2 == 0 ? new[] { i, i + 1, i + 2 } : [i, i + 2, i + 1])];
        var parts = Enumerable.Range(0, 50).Select(n => new Gta6VehiclePart("window_lm1", $"pane{n}", "", "vehicle_vehglass.sps", "", [.. positions.Select(p => p + new Vector3(0, n * 1.2f, 0))],
            [.. positions.Select(_ => Vector3.UnitX)], new Vector2[34], indices)).ToList();

        var free = parts.Sum(p => Gta6VehicleFarBody.Simplify(p, 0.1, keepSeams: false).Indices.Length / 3);
        var level = Gta6VehicleFarBody.SimplifyLevel(parts, 160, _ => false, out string? note);

        Assert.True(free > 240, $"{free} triangles: the panes need no limit");
        Assert.InRange(level.Sum(p => p.Indices.Length / 3), 0, 240);
        Assert.Contains("limit of 240 triangles was reached", note);
    }

    // The school bus: a part of loose slivers, which loses its surface with any triangle taken, and a pane. The pane's few
    // triangles bring back more surface each, so it is whole though the slivers would take all the level has.
    [Fact]
    public void ANoisyPartDoesNotTakeAPanesTriangles()
    {
        Gta6VehiclePart Part(string name, Vector3[] positions, int[] indices) => new(name, name, "", "", "", positions, [.. positions.Select(_ => Vector3.UnitX)], new Vector2[positions.Length], indices);
        var pane = Part("window_lm1", [.. Enumerable.Range(0, 34).Select(i => new Vector3(1, i / 2 / 8f, i % 2 * 1.2f))],
            [.. Enumerable.Range(0, 32).SelectMany(i => i % 2 == 0 ? new[] { i, i + 1, i + 2 } : [i, i + 2, i + 1])]);
        var slivers = Part("bonnet", [.. Enumerable.Range(0, 5000).SelectMany(i => new Vector3[] { new(1, 3 + i % 100 * 0.02f, i / 100 * 0.02f), new(1, 3.02f + i % 100 * 0.02f, i / 100 * 0.02f), new(1, 3 + i % 100 * 0.02f, i / 100 * 0.02f + 0.02f) })],
            [.. Enumerable.Range(0, 15000)]);

        var level = Gta6VehicleFarBody.SimplifyLevel([slivers, pane], 100, _ => false, out _);

        float area = Enumerable.Range(0, level[1].Indices.Length / 3).Sum(t => Vector3.Cross(level[1].Positions[level[1].Indices[t * 3 + 1]] - level[1].Positions[level[1].Indices[t * 3]],
            level[1].Positions[level[1].Indices[t * 3 + 2]] - level[1].Positions[level[1].Indices[t * 3]]).Length() / 2);
        Assert.InRange(area, 2.4f * 0.8f, 2.4f * 1.01f);
        Assert.InRange(level.Sum(p => p.Indices.Length / 3), 0, 150);
    }

    // The school bus's side: a large panel of many ribs may not lose square metres because they are a small share of it.
    [Fact]
    public void ALargePanelKeepsItsSurface()
    {
        const int Ribs = 60;
        Vector3[] positions = [.. Enumerable.Range(0, Ribs).SelectMany(i => new Vector3[] { new(1, i % 2 * 5.2f, i / 2 * 0.1f), new(1, i % 2 * 5.2f + 5, i / 2 * 0.1f), new(1, i % 2 * 5.2f + 5, i / 2 * 0.1f + 0.09f), new(1, i % 2 * 5.2f, i / 2 * 0.1f + 0.09f) })];
        int[] indices = [.. Enumerable.Range(0, Ribs).SelectMany(i => new[] { i * 4, i * 4 + 1, i * 4 + 2, i * 4, i * 4 + 2, i * 4 + 3 })];
        var panel = new Gta6VehiclePart("chassis", "side", "", "", "", positions, [.. positions.Select(_ => Vector3.UnitX)], new Vector2[positions.Length], indices);
        float Area(Gta6VehiclePart part) => Enumerable.Range(0, part.Indices.Length / 3).Sum(t => Vector3.Cross(part.Positions[part.Indices[t * 3 + 1]] - part.Positions[part.Indices[t * 3]],
            part.Positions[part.Indices[t * 3 + 2]] - part.Positions[part.Indices[t * 3]]).Length() / 2);

        var level = Gta6VehicleFarBody.SimplifyLevel([panel], 102, _ => false, out _);

        Assert.True(Area(panel) - Area(level[0]) <= 0.26f, $"{Area(level[0])} of {Area(panel)} m2 left");
    }

    // A window rounded at its front, of two faces 4 mm apart as the Sierra's: both keep their shape.
    [Fact]
    public void AWindowKeepsItsShape()
    {
        const int Steps = 16;
        Vector3[] Face(float x) => [.. Enumerable.Range(0, Steps + 1).SelectMany(i => new Vector3[] { new(x, i * 0.06f, 0), new(x, i * 0.06f, 0.45f * MathF.Sqrt(1 - i * i / (Steps * Steps + 1f))) })];
        var positions = Face(1).Concat(Face(0.996f)).ToArray();
        int inner = positions.Length / 2;
        var window = new Gta6VehiclePart("window_rf", "window_rf", "", "vehicle_vehglass.sps", "", positions, [.. positions.Select((_, v) => v < inner ? Vector3.UnitX : -Vector3.UnitX)],
            new Vector2[positions.Length], [.. Enumerable.Range(0, Steps).SelectMany(i => new[] { i * 2, i * 2 + 2, i * 2 + 3, i * 2, i * 2 + 3, i * 2 + 1 }),
                .. Enumerable.Range(0, Steps).SelectMany(i => new[] { i * 2, i * 2 + 3, i * 2 + 2, i * 2, i * 2 + 1, i * 2 + 3 }).Select(v => v + inner)]);
        static float Area(Gta6VehiclePart part) => Enumerable.Range(0, part.Indices.Length / 3).Sum(t => Vector3.Cross(part.Positions[part.Indices[t * 3 + 1]] - part.Positions[part.Indices[t * 3]],
            part.Positions[part.Indices[t * 3 + 2]] - part.Positions[part.Indices[t * 3]]).Length() / 2);
        Assert.Equal(Gta6VehiclePart.Glass, window.Category);

        var reduced = Gta6VehicleFarBody.Simplify(window, 0.05, keepSeams: false);

        Assert.InRange(Area(reduced), Area(window) * 0.965f, Area(window) * 1.001f);
        Assert.InRange(reduced.Indices.Length / 3, 6, 32);
    }

    // The far body of the school bus: its front door, 2.33 m from bus2's, on the hull with its window and its lamp left alone;
    // the bonnet, 5 cm off, on its own bone.
    [Fact]
    public void AFarBodysMovedDoorIsPartOfItsHull()
    {
        (string Name, int Parent)[] bones = [("chassis", -1), ("bodyshell", 0), ("door_droop_dside_f", 1), ("door_dside_f", 2), ("window_lf", 3), ("doorlight_lf", 3), ("bonnet", 1), ("door_pside_r", 1)];
        var skeleton = new Gta6Skeleton([.. bones.Select((b, i) => new Gta6Bone(i, b.Name, 0, 0, b.Parent, Quaternion.Identity, Vector3.Zero, Vector3.One))]);
        var parts = new[] { "door_dside_f", "window_lf", "doorlight_lf", "bonnet", "door_pside_r", "bodyshell" }
            .Select(b => new Gta6VehiclePart(b, b, "", "", "", [], [], [], [], b == "doorlight_lf" ? Gta6VehiclePart.Light : Gta6VehiclePart.Paint)).ToList();
        var notes = new List<string>();

        var panels = Gta6VehicleBody.FarFixedPanels(skeleton, [([skeleton.Bones[2]], new(0, -2.33f, 0)), ([skeleton.Bones[6]], new(0, 0.05f, 0))], [skeleton.Bones[7]]);
        var placed = Gta6VehicleBody.PanelsOnHull(parts, skeleton, panels, notes);

        Assert.Equal(["door_dside_f", "door_pside_r"], panels.Select(p => p.Name));
        Assert.Equal(["bodyshell", "bodyshell", "doorlight_lf", "bonnet", "bodyshell", "bodyshell"], placed.Select(p => p.Bone));
        Assert.Contains("Lamps left on them: doorlight_lf", Assert.Single(notes));
    }

    // The school bus's lamps: a red tail lamp and an amber indicator without a lens get one on their glass, a clear lamp and
    // one that has a lens stay as they are, and a red one the donor has no red glass for is named.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALampWithoutALensGetsOneInItsColour(bool redGlass)
    {
        // (A map of four plain colours: red, amber, grey, red.)
        byte[] map = [58, 68, 150, 255, 41, 129, 184, 255, 135, 147, 150, 255, 33, 33, 85, 255];
        static Gta6VehiclePart Lamp(string bone, float x, int colour, string kind = Gta6VehiclePart.Light) => new(bone, bone, "", "", "",
            [new(x, 0, 0), new(x + 0.2f, 0, 0), new(x + 0.2f, 0, 0.1f), new(x, 0, 0.1f)], [.. Enumerable.Repeat(-Vector3.UnitY, 4)],
            [.. Enumerable.Repeat(new Vector2((colour + 0.5f) / 4, 0.5f), 4)], [0, 1, 2, 0, 2, 3], kind);
        List<Gta6VehiclePart> parts = [Lamp("taillight_l", 0, 0), Lamp("indicator_lr", 1, 1), Lamp("reversinglight_l", 2, 2), Lamp("indicator_rr", 3, 2),
            Lamp("brakelight_l", 4, 3), Lamp("brakelight_l_glass", 4, 2, Gta6VehiclePart.Lens)];
        var notes = new List<string>();

        var result = Gta6VehicleLampLenses.Add(parts, redGlass ? ["indicator_lr_glass", "taillight_glass_l"] : ["indicator_lr_glass"], new Gta6VehicleTextures("bus", map, 4, 1), notes);

        var lenses = result.Skip(parts.Count).ToList();
        Assert.Equal(redGlass ? ["taillight_glass_l", "indicator_lr_glass"] : ["indicator_lr_glass"], lenses.Select(l => l.Bone));
        Assert.All(lenses, l => Assert.Equal(Gta6VehiclePart.Lens, l.Category));
        Assert.All(lenses.SelectMany(l => l.Positions), p => Assert.Equal(-0.004f, p.Y, 4));
        Assert.Contains(notes, n => n.Contains("stay bare reflectors: indicator_rr."));
        Assert.Equal(!redGlass, notes.Any(n => n.StartsWith("WARNING: Lamps: taillight_l (red)")));
    }

    // The 300 SL's tail lamp: its lens lies in the lamp, behind the red shell. Only a lens before the lamp is one over it.
    [Theory]
    [InlineData(0.01f, true)]
    [InlineData(0f, false)]
    [InlineData(-0.01f, false)]
    [InlineData(-0.3f, true)]
    public void ALensBehindItsLampIsNone(float lensAt, bool given)
    {
        var lamp = LampFace("taillight_l", "vehicle_lightsemissive.sps", Gta6VehiclePart.Light, 0);
        var lens = LampFace("taillight_l_glass", "vehicle_lights.sps", Gta6VehiclePart.Lens, lensAt);

        var result = Gta6VehicleLampLenses.Add([lamp, lens], ["taillight_l_glass"], new Gta6VehicleTextures("red", RedMap, 1, 1), []);

        Assert.Equal(given ? 3 : 2, result.Count);
    }

    // The police Mustang's: a grey layer of glass in the lamp's picture, a lens by its material; and any other layer leaves
    // the lamp the colour of its glowing face.
    [Fact]
    public void ALayerOverARedLampLeavesItRed()
    {
        var glass = LampFace("taillight_l", "vehicle_badges.sps", Gta6VehiclePart.Textured, -0.002f) with { Material = "vehicle_generic_glasswindows2.003" };
        Assert.True(Gta6VehicleLampLenses.IsPaintedGlass(glass));
        Assert.False(Gta6VehicleLampLenses.IsPaintedGlass(glass with { Material = "badge" }));
        Assert.False(Gta6VehicleLampLenses.IsPaintedGlass(glass with { Shader = "vehicle_mesh.sps" }));

        var lamp = LampFace("taillight_l", "vehicle_lightsemissive.sps", Gta6VehiclePart.Light, 0);
        var layer = LampFace("taillight_l", "vehicle_badges.sps", Gta6VehiclePart.Light, -0.002f) with { TexCoords = [.. Enumerable.Repeat(new Vector2(0.75f, 0.5f), 4)] };
        var notes = new List<string>();
        Gta6VehicleLampLenses.Add([lamp, layer], ["taillight_l_glass"], new Gta6VehicleTextures("red", [.. RedMap, 250, 250, 250, 255], 2, 1), notes);
        Assert.Contains(notes, n => n.Contains("taillight_l (red, on taillight_l_glass)"));
    }

    [Fact]
    public void ARedLensHasNoClearPatches()
    {
        byte[] values = [0x3F, 0xFF, 0xFF, 0xFE, 0x3F, 0xFF, 0x05, 0xFE, 0x3F, 0xFF, 0x05, 0xFE, 0x3F, 0xFF, 0x07, 0xFE], clear = [0x3F, 0xFF, 0xFF, 0xFF];
        Gta6VehicleLampLenses.ColourAll(values);
        Gta6VehicleLampLenses.ColourAll(clear);
        Assert.Equal([0x3F, 0xFF, 0x05, 0xFE, 0x3F, 0xFF, 0x05, 0xFE, 0x3F, 0xFF, 0x05, 0xFE, 0x3F, 0xFF, 0x07, 0xFE], values);
        Assert.Equal([0x3F, 0xFF, 0xFF, 0xFF], clear);
    }

    // The Ferrari's tail lenses named the tail lamp and had the glass colour of italirsx's clear cover: bare chrome.
    [Theory]
    [InlineData(1, new byte[] { 0x0E, 0, 0, 0, 0x0E, 0, 0, 0xFF, 0x10, 0, 0, 0xF4, 0x0E, 0, 0, 0 })]
    [InlineData(2, new byte[] { 0x0A, 0, 0, 0, 0x0A, 0, 0, 0xFF, 0x0A, 0, 0, 0xF4, 0x12, 0, 0, 0 })]
    [InlineData(0, new byte[] { 0x02, 0, 0, 0, 0x0E, 0, 0, 0xFF, 0x10, 0, 0, 0xF4, 0x12, 0, 0, 0 })]
    public void AMadeLensHasGlassOfItsLampsColour(int look, byte[] expected)
    {
        byte[] values = [0x02, 0, 0, 0, 0x0E, 0, 0, 0xFF, 0x10, 0, 0, 0xF4, 0x12, 0, 0, 0];
        Gta6VehicleLampLenses.TintAll(values, (Gta6VehicleLampLenses.Look)look);
        Assert.Equal(expected, values);
    }

    [Fact]
    public void ALensMadeForARedLampIsRed()
    {
        var lamp = LampFace("taillight_l", "vehicle_lightsemissive.sps", Gta6VehiclePart.Light, -2);
        var result = Gta6VehicleLampLenses.Add([lamp], ["taillight_l_glass"], new Gta6VehicleTextures("red", RedMap, 1, 1), []);
        Assert.Equal(Gta6VehicleLampLenses.Look.Red, Assert.Single(result, p => p.Category == Gta6VehiclePart.Lens).Tint);
        Assert.Equal(Gta6VehicleLampLenses.Look.Clear, Assert.Single(result, p => p.Category == Gta6VehiclePart.Light).Tint);
    }

    [Theory]
    [InlineData("indicator_lf", 2f, 2)]
    [InlineData("indicator_lr", -2f, 1)]
    public void AnIndicatorIsRedOnlyAtTheBack(string bone, float y, int look)
    {
        var lamp = LampFace(bone, "vehicle_lightsemissive.sps", Gta6VehiclePart.Light, y);
        var result = Gta6VehicleLampLenses.Add([lamp], [bone + "_glass"], new Gta6VehicleTextures("red", RedMap, 1, 1), []);
        Assert.Equal(look, (int)Assert.Single(result, p => p.Category == Gta6VehiclePart.Lens).Tint);
    }

    // The Supra's front (issue 4): one clear pane over headlight and indicator took the indicator's amber glass.
    [Fact]
    public void APaneOverAHeadlightAndItsIndicatorIsTheHeadlights()
    {
        Gta6VehiclePart headlight = Front("headlight_l", 0, 0.1f, 2), indicator = Front("indicator_lf", 0.15f, 0.1f, 2);
        var pane = Front("bodyshell", -0.02f, 0.3f, 2.05f) with { Kind = Gta6VehiclePart.Lens };
        var small = Front("bodyshell", 0.15f, 0.1f, 2.05f) with { Kind = Gta6VehiclePart.Lens };

        Assert.Equal("headlight_l", Gta6VehicleLampLenses.ClearLampUnder(pane, [headlight, indicator]));
        Assert.Null(Gta6VehicleLampLenses.ClearLampUnder(small, [headlight, indicator]));
        Assert.Null(Gta6VehicleLampLenses.ClearLampUnder(pane, [indicator]));
    }

    [Fact]
    public void AHeadlightsPaneTakesGlassOfItsSide()
    {
        string[] glass = ["indicator_lf_glass", "headlight_glass_r", "headlight_hi_l_glass"];
        Assert.Equal("headlight_glass_r", Gta6VehicleLampLenses.ClearGlassFor("headlight_r", glass));
        Assert.Equal("headlight_hi_l_glass", Gta6VehicleLampLenses.ClearGlassFor("drlight_lf", glass));
        Assert.Null(Gta6VehicleLampLenses.ClearGlassFor("headlight_l", glass[..2]));
    }

    // Under that pane the indicator keeps its amber, on a lens of its own; a pane of its own does for it as before.
    [Theory]
    [InlineData("headlight_l_glass", false, true)]
    [InlineData("indicator_lf_glass", true, true)]
    [InlineData("indicator_lf_glass", false, false)]
    public void AnIndicatorUnderClearGlassGetsItsOwnLens(string bone, bool white, bool given)
    {
        var indicator = Front("indicator_lf", 0.15f, 0.1f, 2);
        var pane = Front(bone, -0.02f, 0.3f, 2.05f) with { Kind = Gta6VehiclePart.Lens, Tint = white ? Gta6VehicleLampLenses.Look.White : Gta6VehicleLampLenses.Look.Clear };

        var result = Gta6VehicleLampLenses.Add([indicator, pane], ["indicator_lf_glass", "headlight_l_glass"], new Gta6VehicleTextures("amber", [73, 99, 137, 255], 1, 1), []);

        Assert.Equal(given ? 3 : 2, result.Count);
        if (given)
            Assert.Equal(("indicator_lf_glass", Gta6VehicleLampLenses.Look.Amber), (result[2].Bone, result[2].Tint));
    }

    // The covers of its bumper lamps, far from any lens of the donor: clear. Not one over an indicator, a siren's, or any at the back.
    [Theory]
    [InlineData("bumper_f", 0.5f, 2f, true)]
    [InlineData("bumper_f", 0f, 2f, false)]
    [InlineData("indicator_lf_glass", 0.5f, 2f, false)]
    [InlineData("siren1_glass", 0.5f, 2f, false)]
    [InlineData("bumper_r", 0.5f, -2f, false)]
    public void AFrontLensOverNoIndicatorIsClear(string bone, float x, float y, bool clear)
    {
        var lens = Front(bone, x, 0.1f, y + 0.02f) with { Kind = Gta6VehiclePart.Lens };
        var result = Gta6VehicleLampLenses.ClearAtFront([Front("indicator_lf", 0, 0.1f, y), lens], Gta6VehicleBody.IsLampName, null);
        Assert.Equal(clear ? Gta6VehicleLampLenses.Look.White : Gta6VehicleLampLenses.Look.Clear, result[1].Tint);
    }

    // The school bus's stop sign: its lamps' covers are red in the model. Window glass has no picture, a grey one no colour,
    // and a lens from nose to tail is not all of one colour.
    [Theory]
    [InlineData("vehicle_lights.sps", 109, 54, 48, 2f, 1)]
    [InlineData("vehicle_lights.sps", 184, 129, 41, 2f, 2)]
    [InlineData("vehicle_lights.sps", 118, 118, 118, 2f, 3)]
    [InlineData("vehicle_vehglass.sps", 109, 54, 48, 2f, 3)]
    [InlineData("vehicle_lights.sps", 109, 54, 48, -2f, 3)]
    public void AFrontLensHasTheColourOfItsOwnPicture(string shader, byte red, byte green, byte blue, float back, int look)
    {
        var lens = Front("misc_v", 0.5f, 0.1f, 2) with { Kind = Gta6VehiclePart.Lens, Shader = shader };
        lens.Positions[0] = lens.Positions[0] with { Y = back };
        var result = Gta6VehicleLampLenses.ClearAtFront([lens], Gta6VehicleBody.IsLampName, new Gta6VehicleTextures("sign", [blue, green, red, 255], 1, 1));
        Assert.Equal(look, (int)result[0].Tint);
    }

    // The police ATV's tail lamp, a warm red nearer to amber; an indicator of that colour is amber.
    [Theory]
    [InlineData("taillight_l", 1)]
    [InlineData("brakelight_l", 1)]
    [InlineData("indicator_lf", 2)]
    public void NoTailLampIsAmber(string bone, int look)
    {
        var result = Gta6VehicleLampLenses.Add([Front(bone, 0, 0.1f, 2)], [bone + "_glass"], new Gta6VehicleTextures("warm", [73, 99, 137, 255], 1, 1), []);
        Assert.Equal(look, (int)result[1].Tint);
    }

    [Fact]
    public void AClearLensLosesTheDonorsColourAndIndicator()
    {
        byte[] glass = [0x0A, 1, 2, 3, 0x12, 1, 2, 3, 0x00, 1, 2, 3, 0x0E, 1, 2, 3], on = [0x3F, 0xFF, 0x06, 0xFE, 0x3F, 0xFF, 0x05, 0xFE], off = [.. on], mirror = [.. on];
        Gta6VehicleLampLenses.ClearAll(glass, [new(0, 2, 0), new(0, 1, 0), new(0, 2, 0), new(0, -2, 0)]);
        Gta6VehicleLampLenses.Relight(on, "headlight_l_glass", true);
        Gta6VehicleLampLenses.Relight(off, "bodyshell", false);
        Gta6VehicleLampLenses.Relight(mirror, "door_dside_f", false);
        Assert.Equal([0x02, 1, 2, 3, 0x02, 1, 2, 3, 0x00, 1, 2, 3, 0x0E, 1, 2, 3], glass);
        Assert.Equal([0x3F, 0xFF, 0x04, 0xFE, 0x3F, 0xFF, 0x05, 0xFE], on);
        Assert.Equal([0x3F, 0xFF, 0xFF, 0xFE, 0x3F, 0xFF, 0x05, 0xFE], off);
        Assert.Equal([0x3F, 0xFF, 0x06, 0xFE, 0x3F, 0xFF, 0x05, 0xFE], mirror);
    }

    // The Supra's indicators lie between amber and none; the bus's clear lamps and the Sierra's dark tail lamps are far from any line.
    [Theory]
    [InlineData(137, 99, 73, 2)]
    [InlineData(137, 99, 74, 2)]
    [InlineData(150, 68, 58, 1)]
    [InlineData(150, 110, 100, 1)]
    [InlineData(150, 147, 135, 0)]
    [InlineData(0, 0, 0, 0)]
    public void AWarmLampHasTheNearerColour(float red, float green, float blue, int look) =>
        Assert.Equal(look, (int)Gta6VehicleLampLenses.LookOf(new Vector3(red, green, blue)));

    // The Supra on comet7 (issue 4): the strip over a tyre wider than the wing came out through it. Behind the wing it ends
    // under its skin, which may curve in past the tyre's middle; suspension so far in is only seen through the open arch.
    [Theory]
    [InlineData("wing_rf", 0.05f, 0.83f)]
    [InlineData("wing_rf", 0.2f, 0.915f)]
    [InlineData("bumper_f", -0.05f, 0.73f)]
    [InlineData("suspension_rf", -0.05f, 0.915f)]
    public void AWheelWellEndsUnderTheSkin(string bone, float wing, float widest)
    {
        var skeleton = new Gta6Skeleton([new(0, "chassis", 0, 0, -1, Quaternion.Identity, Vector3.Zero, Vector3.One), new(1, "wheel_rf", 0, 0, 0, Quaternion.Identity, new(0.8f, 1.2f, 0), Vector3.One)]);
        // (A roof over the wheel, open to it from outside only, and the wing's skin beside it.)
        Gta6VehiclePart Panel(Vector3 normal, params Vector3[] corners) => new(bone, bone, "paint", "vehicle_paint1.sps", "", corners,
            [.. Enumerable.Repeat(normal, 4)], new Vector2[4], [0, 1, 2, 0, 2, 3]);
        var roof = Panel(Vector3.UnitZ, new(0.5f, 0.6f, 0.5f), new(0.9f, 0.6f, 0.5f), new(0.9f, 1.8f, 0.5f), new(0.5f, 1.8f, 0.5f));
        float x = 0.8f + wing;
        var skin = Panel(Vector3.UnitX, new(x, 0.6f, 0.2f), new(x, 1.8f, 0.2f), new(x, 1.8f, 0.8f), new(x, 0.6f, 0.8f));

        var well = Assert.Single(Gta6VehicleBody.WheelWells([roof, skin], skeleton, null, []));

        Assert.All(well.Positions, p => Assert.InRange(p.X, 0.5f, widest + 1e-4f));
        Assert.Equal(widest, well.Positions.Max(p => p.X), 3);
    }

    // A lamp or pane facing ahead, 10 cm high.
    static Gta6VehiclePart Front(string bone, float x, float width, float y) => new(bone, bone, "lights", "vehicle_lightsemissive.sps", "",
        [new(x, y, 0), new(x + width, y, 0), new(x + width, y, 0.1f), new(x, y, 0.1f)], [.. Enumerable.Repeat(Vector3.UnitY, 4)], [.. Enumerable.Repeat(new Vector2(0.5f), 4)],
        [0, 2, 1, 0, 3, 2], Gta6VehiclePart.Light);

    static readonly byte[] RedMap = [20, 20, 120, 255];

    // A 10 cm square facing the vehicle's back, its picture the first of the map's pixels.
    static Gta6VehiclePart LampFace(string bone, string shader, string kind, float y) => new(bone, bone, "lights", shader, "",
        [new(0, y, 0), new(0.1f, y, 0), new(0.1f, y, 0.1f), new(0, y, 0.1f)], [.. Enumerable.Repeat(-Vector3.UnitY, 4)], [.. Enumerable.Repeat(new Vector2(0.25f, 0.5f), 4)],
        [0, 1, 2, 0, 2, 3], kind);

    // A donor without the lamp's own glass: another of its colour, on its side; a bone without a side is no trouble.
    [Fact]
    public void ALampTakesTheNearestGlassOfItsColour()
    {
        string[] glass = ["taillight_glass", "brakelight_glass_r", "brakelight_l_glass", "indicator_lf_glass", "headlight_l_glass"];
        Assert.Equal("brakelight_l_glass", Gta6VehicleLampLenses.GlassFor("brakelight_l", "brakelight", Gta6VehicleLampLenses.Look.Red, glass));
        Assert.Equal("taillight_glass", Gta6VehicleLampLenses.GlassFor("taillight_l", "taillight", Gta6VehicleLampLenses.Look.Red, glass));
        Assert.Equal("brakelight_glass_r", Gta6VehicleLampLenses.GlassFor("taillight_r", "taillight", Gta6VehicleLampLenses.Look.Red, glass[1..]));
        Assert.Equal("indicator_lf_glass", Gta6VehicleLampLenses.GlassFor("indicator_lr", "indicator", Gta6VehicleLampLenses.Look.Amber, glass));
        Assert.Null(Gta6VehicleLampLenses.GlassFor("taillight_l", "taillight", Gta6VehicleLampLenses.Look.Red, glass[3..]));
    }

    // The Sierra's far body: ribbed panels that would take all its triangles, and a rounded window. The window comes first.
    [Fact]
    public void AWindowGetsItsTrianglesBeforeThePanels()
    {
        const int Steps = 8;
        Vector3[] pane = [.. Enumerable.Range(0, Steps + 1).SelectMany(i => new Vector3[] { new(1, i * 0.12f, 1), new(1, i * 0.12f, 1.02f + 0.45f * MathF.Sqrt(1 - MathF.Pow(i * 2f / Steps - 1, 2))) })];
        var window = new Gta6VehiclePart("window_rf", "window_rf", "", "vehicle_vehglass.sps", "", pane, [.. pane.Select(_ => Vector3.UnitX)], new Vector2[pane.Length],
            [.. Enumerable.Range(0, Steps).SelectMany(i => new[] { i * 2, i * 2 + 2, i * 2 + 3, i * 2, i * 2 + 3, i * 2 + 1 })]);
        Gta6VehiclePart Ribs(int at)
        {
            Vector3[] rib = [.. Enumerable.Range(0, 16).SelectMany(i => new Vector3[] { new(1, -1.5f, at * 0.6f + i * 0.03f), new(1, -0.5f, at * 0.6f + i * 0.03f), new(1, -0.5f, at * 0.6f + i * 0.03f + 0.02f), new(1, -1.5f, at * 0.6f + i * 0.03f + 0.02f) })];
            return new("chassis", "side" + at, "", "", "", rib, [.. rib.Select(_ => Vector3.UnitX)], new Vector2[rib.Length], [.. Enumerable.Range(0, 16).SelectMany(i => new[] { i * 4, i * 4 + 1, i * 4 + 2, i * 4, i * 4 + 2, i * 4 + 3 })]);
        }
        static float Area(Gta6VehiclePart part) => Enumerable.Range(0, part.Indices.Length / 3).Sum(t => Vector3.Cross(part.Positions[part.Indices[t * 3 + 1]] - part.Positions[part.Indices[t * 3]],
            part.Positions[part.Indices[t * 3 + 2]] - part.Positions[part.Indices[t * 3]]).Length() / 2);

        var level = Gta6VehicleFarBody.SimplifyLevel([.. Enumerable.Range(0, 8).Select(Ribs), window], 68, _ => false, out _);

        Assert.InRange(Area(level[^1]) / Area(window), 0.97f, 1.001f);
        Assert.InRange(level.Sum(p => p.Indices.Length / 3), 0, 102);
    }

    // The 747: the parts under its livery keep their seams and alone are more than a far level's limit; no other part got a
    // triangle more.
    [Fact]
    public void ALevelOverItsLimitStillClosesItsHoles()
    {
        static Gta6VehiclePart Quads(string name, int count, Func<int, Vector3> at, float width)
        {
            Vector3[] points = [.. Enumerable.Range(0, count).SelectMany(i => new[] { at(i), at(i) + new Vector3(0, width, 0), at(i) + new Vector3(0, width, 1), at(i) + new Vector3(0, 0, 1) })];
            return new("chassis", name, name, "", "", points, [.. points.Select(_ => Vector3.UnitX)], [.. points.Select((_, i) => new Vector2(i / 4 * 2 + i % 4 / 2, (i + 1) % 4 / 2))],
                [.. Enumerable.Range(0, count).SelectMany(i => new[] { i * 4, i * 4 + 1, i * 4 + 2, i * 4, i * 4 + 2, i * 4 + 3 })]);
        }
        var painted = Quads("painted", 200, i => new(1, i * 0.1f, 0), 0.1f);
        var hull = Quads("hull", 16, i => new(1, i * 1.5f, 2), 1);

        var level = Gta6VehicleFarBody.SimplifyLevel([painted, hull], 60, part => part.Material == "painted", out _);

        Assert.InRange(level[0].Indices.Length / 3, 91, 400);
        Assert.Equal(32, level[1].Indices.Length / 3);
    }

    // A long round hull with fewer sides lies up to a share of its length inside the model's: that is no hole.
    [Fact]
    public void ARoundHullsFewerSidesAreNoLoss()
    {
        const int Around = 64, Along = 20;
        Vector3[] points = [.. Enumerable.Range(0, (Around + 1) * (Along + 1)).Select(i => (Angle: i % (Around + 1) * MathF.Tau / Around, Y: i / (Around + 1) * 3f)).Select(p => new Vector3(3 * MathF.Cos(p.Angle), p.Y, 3 * MathF.Sin(p.Angle)))];
        var hull = new Gta6VehiclePart("chassis", "hull", "", "", "", points, [.. points.Select(p => Vector3.Normalize(p with { Y = 0 }))], new Vector2[points.Length],
            [.. Enumerable.Range(0, Around * Along).Select(i => i / Around * (Around + 1) + i % Around).SelectMany(v => new[] { v, v + Around + 1, v + 1, v + 1, v + Around + 1, v + Around + 2 })]);

        var level = Gta6VehicleFarBody.SimplifyLevel([hull], 60, _ => false, out var note);

        Assert.InRange(level[0].Indices.Length / 3, 20, 90);
        Assert.Null(note);
    }

    // The school bus's front: loose panels, and 1 cm behind them one inner skin that needs few triangles. The panels' surface
    // is lost when they go, however near the inner skin lies: it faces the other way.
    [Fact]
    public void AThinSheetKeepsBothItsSides()
    {
        const int Side = 20;
        Vector3[] panels = [.. Enumerable.Range(0, 24).Select(i => new Vector3(1, i % 6 * 0.5f, i / 6 * 0.5f))
            .SelectMany(p => new[] { p, p + new Vector3(0, 0.4f, 0), p + new Vector3(0, 0.4f, 0.4f), p + new Vector3(0, 0, 0.4f) })];
        Vector3[] skin = [.. Enumerable.Range(0, (Side + 1) * (Side + 1)).Select(i => new Vector3(0.99f, i % (Side + 1) * 0.15f, i / (Side + 1) * 0.1f))];
        int[] indices = [.. Enumerable.Range(0, 24).SelectMany(q => new[] { q * 4, q * 4 + 1, q * 4 + 2, q * 4, q * 4 + 2, q * 4 + 3 }),
            .. Enumerable.Range(0, Side * Side).Select(q => panels.Length + q / Side * (Side + 1) + q % Side)
                .SelectMany(at => new[] { at, at + Side + 2, at + 1, at, at + Side + 1, at + Side + 2 })];
        var sheet = new Gta6VehiclePart("bodyshell", "front", "", "", "", [.. panels, .. skin],
            [.. panels.Select(_ => Vector3.UnitX), .. skin.Select(_ => -Vector3.UnitX)], new Vector2[panels.Length + skin.Length], indices);
        static float Outside(Gta6VehiclePart part) => Enumerable.Range(0, part.Indices.Length / 3).Select(t => part.Positions[part.Indices[t * 3]] is var a
            ? Vector3.Cross(part.Positions[part.Indices[t * 3 + 1]] - a, part.Positions[part.Indices[t * 3 + 2]] - a).X / 2 : 0).Where(x => x > 0).Sum();

        var simpler = Gta6VehicleFarBody.Simplify(sheet, 0.03, false);

        Assert.InRange(Outside(simpler), Outside(sheet) - 0.3f, Outside(sheet) + 0.01f);
        Assert.InRange(simpler.Indices.Length / 3, 24, 200);
    }

    // The school bus's rear door: a panel round a window opening, its edges cut into many short ones. Simplified, no triangle
    // of it may lie across the opening, and it must still end with far fewer than it had.
    [Fact]
    public void ASimplifiedPanelStaysClearOfItsWindow()
    {
        const int Side = 40;
        static bool Open(int y, int z) => y is >= 10 and < 30 && z is >= 6 and < 16;
        Vector3[] positions = [.. Enumerable.Range(0, (Side + 1) * (Side + 1)).Select(i => new Vector3(MathF.Sin(i * 7) * 0.002f, i % (Side + 1) * 0.04f, i / (Side + 1) * 0.04f))];
        int[] indices = [.. Enumerable.Range(0, Side * Side).Where(q => !Open(q % Side, q / Side)).SelectMany(q =>
        {
            int at = q / Side * (Side + 1) + q % Side;
            return new[] { at, at + 1, at + Side + 2, at, at + Side + 2, at + Side + 1 };
        })];
        var panel = new Gta6VehiclePart("boot", "door", "", "", "", positions, [.. positions.Select(_ => Vector3.UnitX)], new Vector2[positions.Length], indices);

        foreach (var reduced in new[] { Gta6VehicleFarBody.Simplify(panel, 0.002, keepSeams: false), Gta6VehicleFarBody.SimplifyLevel([panel], 40, _ => false, out _)[0] })
        {
            float across = 0;
            for (int y = 0; y < 40; y++)
                for (int z = 0; z < 20; z++)
                {
                    var p = new Vector2(0.4f + (y + 0.5f) * 0.02f, 0.24f + (z + 0.5f) * 0.02f);
                    across += Enumerable.Range(0, reduced.Indices.Length / 3).Any(t => Inside(p, reduced, t)) ? 0.02f * 0.02f : 0;
                }
            Assert.InRange(across, 0, 0.06f);
            Assert.InRange(reduced.Indices.Length / 3, 8, panel.Indices.Length / 3 / 4);
        }

        static bool Inside(Vector2 p, Gta6VehiclePart part, int t)
        {
            var c = Enumerable.Range(0, 3).Select(k => part.Positions[part.Indices[t * 3 + k]]).Select(v => new Vector2(v.Y, v.Z)).ToArray();
            float Turn(Vector2 a, Vector2 b) => (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
            float u = Turn(c[0], c[1]), v = Turn(c[1], c[2]), w = Turn(c[2], c[0]);
            return u > 0 && v > 0 && w > 0 || u < 0 && v < 0 && w < 0;
        }
    }

    // A panel's inner skin 3 cm behind its outer one: with a hole in the outer skin the check sees the inner one's back.
    [Fact]
    public void AHoleBeforeAnInnerSkinIsFound()
    {
        static Gta6VehicleSelfCheck.Mesh Skin(float x, float from, float to, bool turned)
        {
            Vector3[] p = [new(x, from, 0), new(x, to, 0), new(x, to, 2), new(x, from, 2)];
            return new(p, turned ? [0, 2, 1, 0, 3, 2] : [0, 1, 2, 0, 2, 3]);
        }
        var inner = Skin(0.97f, 0, 6, turned: true);
        Gta6VehicleSelfCheck.Mesh[] whole = [Skin(1, 0, 6, turned: false), inner], open = [Skin(1, 0, 4, turned: false), inner];

        Assert.Equal(0, Gta6VehicleSelfCheck.Opened(whole, whole));
        Assert.InRange(Gta6VehicleSelfCheck.Lost(whole, open), 0, 0.001f);
        Assert.InRange(Gta6VehicleSelfCheck.Opened(whole, open), 0.25f, 0.4f);

        // Two whole sheets that run through each other aren't a hole: the game draws the outer one, though it lies behind.
        Gta6VehicleSelfCheck.Mesh[] crossed = [Skin(0.96f, 0, 6, turned: false), inner];
        Assert.Equal(0, Gta6VehicleSelfCheck.Opened(whole, crossed));
        Assert.InRange(Gta6VehicleSelfCheck.Opened(whole, [Skin(0.96f, 0, 4, turned: false), inner]), 0.25f, 0.4f);
        // But one far behind it is: what shows there is inside.
        Assert.InRange(Gta6VehicleSelfCheck.Opened(whole, [Skin(0.5f, 0, 6, turned: false), inner]), 0.9f, 1);
    }

    static Gta6VehicleSelfCheck.Mesh Box(float x, float y, float low, float high, bool lid)
    {
        Vector3[] p = [new(-x, -y, low), new(x, -y, low), new(x, y, low), new(-x, y, low), new(-x, -y, high), new(x, -y, high), new(x, y, high), new(-x, y, high)];
        int[] sides = [0, 1, 2, 0, 2, 3, 0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7];
        return new(p, lid ? [.. sides, 4, 5, 6, 4, 6, 7] : sides);
    }

    // The Sierra's rear door at 90 m (2026-12-22): the right outline at the right depth, with normals pointing anywhere.
    [Fact]
    public void TheSelfCheckSeesCrumpledPanels()
    {
        Vector3[] corners = [new(0, 0, 0), new(0, 4, 0), new(0, 4, 2), new(0, 0, 2)];
        Gta6VehicleSelfCheck.Mesh Panel(Vector3 normal) => new(corners, [0, 1, 2, 0, 2, 3], [normal, normal, normal, normal]);

        Assert.Equal(0, Gta6VehicleSelfCheck.Turning([Panel(Vector3.UnitX)], [Panel(Vector3.Normalize(new(1, 0.5f, 0)))]));
        Assert.True(Gta6VehicleSelfCheck.Turning([Panel(Vector3.UnitX)], [Panel(Vector3.UnitZ)]) > 0.9f);
        Assert.InRange(Gta6VehicleSelfCheck.Lost([Panel(Vector3.UnitX)], [Panel(Vector3.UnitZ)]), 0, 0.001f);
    }

    // Plain colours are the best a far body can do; on a body seen from close by they are a loss.
    [Theory]
    [InlineData("polmav", Gta6VehicleSelfCheck.PlainLook, false)]
    [InlineData("calder_mid", Gta6VehicleSelfCheck.PlainLook, true)]
    [InlineData("polmav", Gta6VehicleSelfCheck.LostLook, true)]
    public void PlainColoursAreNoWarningFromAfar(string entry, string look, bool warned)
    {
        Assert.Equal(warned, Gta6VehicleSelfCheck.Look(entry, $"Textured parts. {look} 89% of its outside.")!.Contains(Gta6VehicleSelfCheck.Warning));
        Assert.Null(Gta6VehicleSelfCheck.Look(entry, "Wheels: 4."));
    }

    // An empty hull covers the same outline as a full one: only its depth tells.
    [Fact]
    public void TheSelfCheckSeesAnEmptyHull()
    {
        var full = Box(2, 5, 0, 2, lid: true);

        Assert.InRange(Gta6VehicleSelfCheck.Lost([full], [full]), 0, 0.001f);
        Assert.True(Gta6VehicleSelfCheck.Lost([full], [Box(2, 5, 0, 2, lid: false)]) > 0.5f);
        Assert.True(Gta6VehicleSelfCheck.Lost([full], [Box(2, 2.5f, 0, 2, lid: true)]) > 0.3f);
    }

    [Fact]
    public void AMissingColourMapIsAWarning()
    {
        var lines = Gta6VehicleSelfCheck.Textures(new Dictionary<string, bool> { ["body_n"] = false, ["seats_d"] = true, ["dash_d"] = true });

        Assert.Equal(2, lines.Count);
        Assert.StartsWith("WARNING: ", lines[0]);
        Assert.Contains("2 colour maps not found in the model's files: dash_d, seats_d", lines[0]);
        Assert.DoesNotContain("WARNING", lines[1]);
        Assert.Empty(Gta6VehicleSelfCheck.Textures(new Dictionary<string, bool>()));
    }

    // What `seat` measured in game with these offsets in the C2 bus's and the Tecnomar's seat records (2026-12-22 and 23),
    // the hips 10 cm behind and 10 cm over the seat they sit on.
    [Theory]
    [InlineData(0, -2, 0, -0.80f, 4.96f, 0.29f)]
    [InlineData(0, -3, 0, -0.80f, 4.00f, 0.35f)]
    [InlineData(0, -5, 0, -0.80f, 2.00f, 0.35f)]
    [InlineData(0.24f, -2.29f, 0.36f, -0.76f, 4.69f, 0.37f)]
    [InlineData(0.35f, -4.34f, 0.35f, -0.55f, 2.66f, 0.66f)]
    [InlineData(0.30f, -4.34f, 0, -0.59f, 2.66f, 0.41f)]
    [InlineData(0.35f, -4.60f, 0.10f, -0.54f, 2.40f, 0.49f)]
    [InlineData(-0.09f, -1.50f, -3.54f, -0.08f, -0.84f, 2.21f, true)]
    [InlineData(-0.09f, -1.42f, -3.78f, -0.08f, -0.82f, 1.99f, true)]
    public void ASeatedBodyStaysWithinReachOfItsRecordsPlace(float x, float y, float z, float hipsX, float hipsY, float hipsZ, bool yacht = false)
    {
        var clip = yacht ? new Vector3(0.05f, -0.01f, 3.65f) : new Vector3(-0.80f, 5.05f, 0.20f);
        var body = Gta6VehicleSeats.BodyAt(clip, clip + new Vector3(x, y, z), ownRecord: true) + new Vector3(0, -0.1f, 0.1f);
        Assert.InRange(Vector3.Distance(body, new Vector3(hipsX, hipsY, hipsZ)), 0, 0.2f);
    }

    // The Tecnomar's seat bone at 1.79 m and no seat record of its own: the body stayed at 3.93 m (2026-12-22).
    [Fact]
    public void WithoutASeatRecordTheBodyStaysAtItsClip() =>
        Assert.Equal(3.93f, Gta6VehicleSeats.BodyAt(new Vector3(0.01f, -0.19f, 3.93f), new Vector3(0.04f, -0.78f, 1.79f), ownRecord: false).Z);

    [Fact]
    public void ABrokenBodyIsNoDonor()
    {
        string[] names = ["bus2", "bus2_hi", "bus2_frag", "bus2_frag_hi", "sandking", "sandking_4dr"];

        Assert.True(Gta6VehicleDonors.IsOtherState("bus2_frag", names));
        Assert.False(Gta6VehicleDonors.IsOtherState("sandking_4dr", names));
        Assert.False(Gta6VehicleDonors.IsOtherState("bus2", names));
    }

    [Fact]
    public void DecimatorLeavesAPartWithinItsTargetAlone()
    {
        var part = new Gta6VehiclePart("bodyshell", "tri", "", "", "", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            new Vector2[3], [0, 1, 2]);
        Assert.Same(part, Gta6MeshDecimator.Decimate(part, 10));
    }
    [Fact]
    public void GlowingFacesGetTheirOwnSwatchAndAnEmissiveMap()
    {
        // A 256-pixel colour map: swatch A (red) shared by an unlit and a glowing face, swatch B (green) only glowing faces
        // use, and a glowing patterned face (an island).
        const int size = 256;
        var bgra = new byte[size * size * 4];
        void Fill(int x0, int y0, int w, int h, byte b, byte g, byte r)
        {
            for (int y = y0; y < y0 + h; y++)
                for (int x = x0; x < x0 + w; x++)
                    (bgra[(y * size + x) * 4], bgra[(y * size + x) * 4 + 1], bgra[(y * size + x) * 4 + 2], bgra[(y * size + x) * 4 + 3]) = (b, g, r, 255);
        }
        Fill(0, 0, 32, 32, 0, 0, 255);
        Fill(32, 0, 32, 32, 0, 255, 0);
        Fill(64, 128, 128, 112, 255, 255, 255);
        var a = new Vector2(16, 16) / size;
        var b = new Vector2(48, 16) / size;
        Gta6VehiclePart Part(string shader, params Vector2[] uvs) => new("bodyshell", "o", "m", shader, "", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY],
            [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ], uvs, [0, 1, 2], Gta6VehiclePart.Textured);
        var unlit = Part("vehicle_generic.sps", a, a, a);
        var glowingA = Part("vehicle_lightsemissive.sps", a, a, a);
        var glowingB = Part("vehicle_dash_emissive.sps", b, b, b);
        var island = Part("vehicle_emissive_opaque.sps", new Vector2(64, 128) / size, new Vector2(192, 128) / size, new Vector2(64, 240) / size);
        var textures = new Gta6VehicleTextures("test", bgra, size, size);

        var glow = textures.Glow([unlit, glowingA, glowingB, island]);

        byte[] Pixel(byte[] map, int x, int y) => map.AsSpan((y * size + x) * 4, 4).ToArray();
        Assert.Equal(1, glow.Shared);
        var own = Assert.Single(glow.Swatches);
        Assert.Equal(a, own.Key);
        Assert.Equal(new Vector2(80, 16) / size, own.Value);   // the first free cell
        Assert.Equal(Pixel(bgra, 16, 16), Pixel(bgra, 80, 16));   // the colour copied
        Assert.Equal(Pixel(bgra, 16, 16), Pixel(glow.Bgra!, 80, 16));   // and lit
        Assert.Equal([0, 0, 0, 255], Pixel(glow.Bgra!, 16, 16));   // the shared swatch stays dark
        Assert.Equal(Pixel(bgra, 48, 16), Pixel(glow.Bgra!, 48, 16));   // only glowing faces use B: lit where it is
        Assert.Equal(Pixel(bgra, 80, 160), Pixel(glow.Bgra!, 80, 160));   // inside the island
        Assert.Equal([0, 0, 0, 255], Pixel(glow.Bgra!, 180, 230));   // past its long edge
        Assert.Equal(own.Value, glow.Apply(glowingA).TexCoords[0]);
        Assert.Same(unlit, glow.Apply(unlit));
        Assert.False(Gta6VehicleGlow.Glows(glowingA with { Bone = "taillight_l" }));   // a switched lamp doesn't glow all the time
        var map = textures.GlowMap()!;
        Assert.Equal(("test_glow_e", 128), (map.Name, map.Width));
        Assert.Null(textures.SpecMap());   // an export without a spec map keeps the engine's
    }

    [Fact]
    public void SpecMapFollowsAGlowingSwatchToItsCopy()
    {
        // A 256-pixel colour map with swatch A (an unlit and a glowing face) and its half-size spec map: A glossy chrome
        // (R metalness 255, G roughness 20), the rest the export's matte background (G 235).
        const int size = 256, half = size / 2;
        var bgra = new byte[size * size * 4];
        var spec = new byte[half * half * 4];
        for (int i = 0; i < half * half; i++)
            (spec[i * 4], spec[i * 4 + 1], spec[i * 4 + 2], spec[i * 4 + 3]) = (255, 235, 0, 255);
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
                (spec[(y * half + x) * 4], spec[(y * half + x) * 4 + 1], spec[(y * half + x) * 4 + 2]) = (255, 20, 255);
        var a = new Vector2(16, 16) / size;
        Gta6VehiclePart Part(string shader) => new("bodyshell", "o", "m", shader, "", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY],
            [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ], [a, a, a], [0, 1, 2], Gta6VehiclePart.Textured);
        var textures = new Gta6VehicleTextures("test", bgra, size, size) { SpecBgra = spec, SpecWidth = half, SpecHeight = half };

        var glow = textures.Glow([Part("vehicle_generic.sps"), Part("vehicle_lightsemissive.sps")]);

        var own = Assert.Single(glow.Swatches).Value * size;   // the copy's middle, in colour map pixels
        int at = ((int)own.Y / 2 * half + (int)own.X / 2) * 4;
        Assert.Equal([255, 20, 255, 255], spec.AsSpan(at, 4).ToArray());
        var map = textures.SpecMap()!;
        Assert.Equal(("test_atlas_s", half), (map.Name, map.Width));
        Assert.Equal(64, (textures with { Skip = 1 }).SpecMap()!.Width);   // a far body's copy takes a smaller level
    }

    [Fact]
    public void DecalsKeepTheirAlphaAndLoseOnlyTrianglesClearAllOver()
    {
        // A decal map clear but for a 16-pixel mark (half see-through at its edge) at (100, 100).
        const int size = 256;
        var bgra = new byte[size * size * 4];
        for (int y = 100; y < 116; y++)
            for (int x = 100; x < 116; x++)
                (bgra[(y * size + x) * 4 + 2], bgra[(y * size + x) * 4 + 3]) = (255, (byte)(x == 100 ? 128 : 255));
        Vector2 Uv(float x, float y) => new Vector2(x, y) / size;
        // Triangle 0 covers the mark only with its inside (none of its corners is on it); triangle 1 lies on clear pixels.
        var decal = new Gta6VehiclePart("bonnet", "o", "decal_star", "vehicle_badges.sps", "",
            [Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [.. Enumerable.Repeat(Vector3.UnitZ, 6)],
            [Uv(60, 60), Uv(180, 60), Uv(60, 180), Uv(10, 10), Uv(40, 10), Uv(10, 40)], [0, 1, 2, 3, 4, 5], Gta6VehiclePart.Decal);

        var kept = Gta6VehicleBody.WithoutClearTriangles(decal, (bgra, size, size));

        Assert.Equal(Gta6VehiclePart.Decal, decal.Category);
        Assert.Equal([0, 1, 2], kept.Indices);
        var drawn = decal with { Indices = [0, 1, 2] };
        Assert.Same(drawn, Gta6VehicleBody.WithoutClearTriangles(drawn, (bgra, size, size)));
        var map = new Gta6VehicleTextures("test", new byte[size * size * 4], size, size) { Decals = (bgra, size, size) }.DecalMap()!;
        Assert.Equal(("test_decals", OpenSix.Core.Formats.Gtav.TextureFormat.DXT5), (map.Name, map.Format));
        var decoded = OpenSix.Core.Imaging.BcDecoder.DecodeToBgra(map, 0);
        Assert.Equal(0, decoded[(10 * size + 10) * 4 + 3]);
        Assert.Equal(255, decoded[(108 * size + 108) * 4 + 3]);
        Assert.InRange(decoded[(108 * size + 100) * 4 + 3], 100, 160);
        Assert.Null(new Gta6VehicleTextures("test", bgra, size, size).DecalMap());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void LiveryLiesBetweenThePaintAndABadgeAndFacesItsNormals(float times)
    {
        // (100 times as large, the 747's rudder: faces of metres, once left out, kept the livery on the paint's depth.)
        // A 6 cm painted square (its second face wound against its normals, as the police Mustang's left rear quarter is),
        // its livery (the same faces) and a 2 cm badge half a millimetre over the paint's first face.
        Gta6VehiclePart Square(string material, string shader, float size, float z, int[] indices, string? kind) =>
            new("bodyshell", "o", material, shader, "", [new(0, 0, z), new(size * times, 0, z), new(size * times, size * times, z), new(0, size * times, z)],
                [.. Enumerable.Repeat(Vector3.UnitZ, 4)], new Vector2[4], indices, kind);
        var paint = Square("body [PRIMARY]", "vehicle_paint3.sps", 0.06f, 0, [0, 1, 2, 0, 3, 2], null);
        var livery = Square("body [PRIMARY]", "vehicle_paint3.sps", 0.06f, 0, [0, 1, 2, 0, 3, 2], Gta6VehiclePart.Decal) with { Livery = "car_sign_1" };
        var badge = Square("badge", "vehicle_badges.sps", 0.02f, 0.0005f, [0, 1, 2, 0, 2, 3], Gta6VehiclePart.Decal) with
        {
            Positions = [.. new Vector3[] { new(0.035f, 0.005f, 0), new(0.055f, 0.005f, 0), new(0.055f, 0.025f, 0), new(0.035f, 0.025f, 0) }
                .Select(p => p * times + new Vector3(0, 0, 0.0005f))],
        };
        Assert.True(livery.IsLivery);
        Assert.False(badge.IsLivery);
        Assert.Equal(Gta6VehiclePart.Paint, paint.Category);

        var notes = new List<string>();
        var lifted = Gta6VehicleBody.LiveriesFacingOut(Gta6VehicleBody.LiftOverlays([paint, livery, badge], notes), notes);

        Assert.All(lifted[0].Positions, p => Assert.Equal(0, p.Z, 5));
        Assert.All(lifted[1].Positions, p => Assert.Equal(0.002f, p.Z, 5));
        Assert.All(lifted[2].Positions, p => Assert.Equal(0.0045f, p.Z, 5));
        Assert.Equal([0, 1, 2, 0, 2, 3], lifted[1].Indices);
        Assert.Equal("car_sign_1", lifted[1].Livery);
    }

    [Fact]
    public void ALiveryStaysOverPaintWithASheetOnItsBack()
    {
        // A bonnet: painted, its livery, on the same places the sheet of its underside (which lies on a larger one, so it is a
        // layer up), and along one edge a strip that joins the two sides, as a fold's face does.
        Gta6VehiclePart Sheet(string material, string shader, Vector3 normal, Vector3[] corners, string? kind) =>
            new("bonnet", "o", material, shader, "", corners, [.. Enumerable.Repeat(normal, 4)], new Vector2[4],
                Vector3.Dot(Vector3.Cross(corners[1] - corners[0], corners[2] - corners[0]), normal) > 0 ? [0, 1, 2, 0, 2, 3] : [0, 2, 1, 0, 3, 2], kind);
        Vector3[] bonnet = [new(0, 0, 0), new(0.5f, 0, 0), new(0.5f, 0.5f, 0), new(0, 0.5f, 0)];
        Vector3[] larger = [new(-0.1f, -0.1f, 0), new(0.6f, -0.1f, 0), new(0.6f, 0.6f, 0), new(-0.1f, 0.6f, 0)];
        Vector3[] edge = [new(0, 0, 0), new(0, 0.5f, 0), new(0, 0.5f, -0.2f), new(0, 0, -0.2f)];
        var paint = Sheet("body [PRIMARY]", "vehicle_paint3.sps", Vector3.UnitZ, bonnet, null);
        var livery = Sheet("body [PRIMARY]", "vehicle_paint3.sps", Vector3.UnitZ, bonnet, Gta6VehiclePart.Decal) with { Livery = "car_sign_1" };
        var underside = Sheet("black", "vehicle_interior2.sps", -Vector3.UnitZ, bonnet, Gta6VehiclePart.Textured);
        var liner = Sheet("liner", "vehicle_interior2.sps", -Vector3.UnitZ, larger, Gta6VehiclePart.Textured);
        var fold = Sheet("rim", "vehicle_interior2.sps", -Vector3.UnitX, edge, Gta6VehiclePart.Textured);

        var lifted = Gta6VehicleBody.LiftOverlays([paint, livery, underside, liner, fold], []);

        Assert.Equal(-0.003f, lifted[2].Positions[1].Z, 5);
        Assert.Equal(-0.003f, lifted[2].Positions[2].Z, 5);
        for (int v = 0; v < 4; v++)
            Assert.Equal(0.002f, lifted[1].Positions[v].Z - lifted[0].Positions[v].Z, 5);
        Assert.Equal(0.001f, lifted[0].Positions[1].Z, 5);
        Assert.Equal(0.001f, lifted[0].Positions[2].Z, 5);
        // At the fold the corners it joins take the whole move.
        Assert.Equal(0.003f, lifted[0].Positions[0].Z, 5);
        Assert.Equal(0.003f, lifted[4].Positions[0].Length(), 5);
    }

    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6DataFactAttribute : FactAttribute
    {
        public Gta6DataFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "packs.rpf")) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    // The root list's items of a vehicleinfo: type, name (+8) and where they are.
    static List<(uint Type, uint Name, int Block, int Offset)> Items(Gta6Pso pso)
    {
        var list = pso.Block(pso.RootIndex).Slice(pso.Struct(pso.Blocks[pso.RootIndex - 1].TypeHash)!.Members
            .First(m => m.Type is Gta6PsoType.AtArray32 or Gta6PsoType.AtArray32Owned).Offset, 16);
        var at = pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(list[8..]))!.Value;
        var items = new List<(uint, uint, int, int)>();
        for (int i = 0; i < BinaryPrimitives.ReadUInt32LittleEndian(list); i++)
            if (pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(pso.Block(at.Block).Slice(at.Offset + i * 8, 8))) is { } item)
                items.Add((pso.Blocks[item.Block - 1].TypeHash, BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(item.Block)[(item.Offset + 8)..]), item.Block, item.Offset));
        return items;
    }

    [Fact]
    public void RoofBarIsTheSirensOnTheRoofAndWhatLiesWithinThem()
    {
        // 2015polstang: siren1..8 on its roof bar (housing extra_1), siren17..20 inside the windscreen, siren9/10 in the grille.
        static Gta6VehiclePart Box(string bone, Vector3 low, Vector3 high)
        {
            Vector3[] corners = [low, new(high.X, low.Y, low.Z), new(low.X, high.Y, low.Z), new(low.X, low.Y, high.Z),
                new(high.X, high.Y, low.Z), new(high.X, low.Y, high.Z), new(low.X, high.Y, high.Z), high];
            return new Gta6VehiclePart(bone, bone, "m", "vehicle_lightsemissive.sps", "", corners, [.. corners.Select(_ => Vector3.UnitZ)],
                [.. corners.Select(_ => Vector2.Zero)], [0, 1, 2, 4, 5, 7]);
        }
        var parts = new List<Gta6VehiclePart>
        {
            Box("bodyshell", new(-0.9f, -2.3f, 0.2f), new(0.9f, 2.3f, 1.05f)),
            Box("siren1", new(-0.58f, -0.40f, 1.13f), new(-0.45f, -0.35f, 1.15f)),
            Box("siren2.001", new(0.45f, -0.40f, 1.13f), new(0.58f, -0.35f, 1.15f)),
            Box("siren_glass", new(-0.59f, -0.54f, 1.12f), new(0.59f, -0.21f, 1.16f)),
            Box("extra_1", new(-0.60f, -0.51f, 1.04f), new(0.60f, -0.23f, 1.16f)),
            Box("siren17", new(-0.28f, 0.10f, 0.96f), new(-0.17f, 0.11f, 0.98f)),
            Box("siren9", new(-0.11f, 2.21f, 0.26f), new(-0.10f, 2.22f, 0.27f)),
            Box("misc_a", new(-0.6f, -0.5f, 1.04f), new(0.6f, 1.5f, 1.08f)),
        };
        var bar = Gta6VehicleSirens.RoofBar(parts);
        Assert.Equal(["siren1", "siren2.001", "siren_glass", "extra_1"], bar.Order().Select(i => parts[i].Bone));
        Assert.True(Gta6VehicleSirens.IsSirenBone("siren12"));
        Assert.True(Gta6VehicleSirens.IsSirenBone("siren_glass"));
        Assert.False(Gta6VehicleSirens.IsSirenBone("siren_roof_round_1"));
        Assert.True(Gta6VehicleSirens.IsRoofMount("buffalo6_siren_roofbar1_mount_02", "buffalo6"));
        Assert.False(Gta6VehicleSirens.IsRoofMount("buffalo6_siren_roofbar1_mount_02_hi", "buffalo6"));
        Assert.False(Gta6VehicleSirens.IsRoofMount("buffalo6_bullbar_heavy_01_sirens_integrated", "buffalo6"));
        Assert.Empty(Gta6VehicleSirens.RoofBar([parts[0], parts[5], parts[6]]));
    }

    [Gta6DataFact]
    public void CopiedVehicleinfoOfAnEmergencyModelKeepsItsRoofMountAndFitsALightBarEverywhere()
    {
        // buffalo6's police configs and presets fit cmn_siren_roofbar1_02 or _03 (common_vehicle), whose mod raises the
        // trigger under which buffalo6's chassis fits its roof mount, the bar's socket (2026-12-16).
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        var bars = Gta6VehicleMetadata.LightBarMods(packs, keys);
        Assert.Contains(GtaHash.Joaat("cmn_siren_roofbar1_02"), bars);
        Assert.Contains(GtaHash.Joaat("cmn_siren_roofbar1_03"), bars);
        Assert.DoesNotContain(GtaHash.Joaat("cmn_siren_grill_bar1_01_x1"), bars);
        var (info, flags, _, _) = Gta6VehicleMetadata.Extract(packs, keys, "buffalo6/vehicleinfo");
        ulong[] mounts = [Rpf9Names.Hash("buffalo6_siren_roofbar1_mount_01"), Rpf9Names.Hash("buffalo6_siren_roofbar1_mount_02")];
        uint anchor = Gta6VehicleSirens.BoneHash("siren_roof_round_1");
        var (data, copyFlags) = Gta6VehicleInfo.Copy(info, flags, "buffalo6", "polstang", new Dictionary<uint, uint>(),
            removeMods: Gta6VehicleMetadata.WheelMods(packs, keys), sirens: new Gta6SirenFit(mounts.ToHashSet(), anchor, bars));
        var copy = Gta6Pso.LoadResource(data, copyFlags);
        int attachAt = copy.Struct(Gta6VehicleInfo.PartType)!.Members.First(m => m.NameHash == 0x079BABA7).Offset;
        var kept = Items(copy).Where(i => i.Type == Gta6VehicleInfo.PartType
            && mounts.Contains(BinaryPrimitives.ReadUInt64LittleEndian(copy.Block(i.Block)[(i.Offset + 0x20)..]))).ToList();
        Assert.Equal(2, kept.Count);
        Assert.All(kept, p => Assert.Equal(anchor, BinaryPrimitives.ReadUInt32LittleEndian(copy.Block(p.Block)[(p.Offset + attachAt)..])));
        // Every config and preset fits a light bar (read back as XML: each item's text names one).
        var xml = System.Xml.Linq.XDocument.Parse(System.Text.Encoding.UTF8.GetString(Gta6PsoXml.Write(copy, new Gta6PsoNames(Formats.Meta.MetaNames.LoadDefault(), null)).Xml).TrimStart('﻿'));
        uint Hash(string text) => !text.StartsWith("0x", StringComparison.Ordinal) ? GtaHash.Joaat(text)
            : text.Length == 10 ? Convert.ToUInt32(text[2..], 16) : 0;
        foreach (uint type in new[] { Gta6VehicleInfo.ConfigType, Gta6VehicleInfo.PresetType })
        {
            var items = xml.Root!.Element("Data")!.Elements("Item").Where(i => (string?)i.Attribute("type") == $"UNK_TYPE_0x{type:X8}").ToList();
            Assert.NotEmpty(items);
            Assert.All(items, item => Assert.Contains(item.Descendants().Where(e => !e.HasElements && e.Value.Length > 0).Select(e => Hash(e.Value.Trim())), bars.Contains));
        }
        // And the police interior, emptied but the standard of every config with a bar.
        int slotAt = copy.Struct(Gta6VehicleInfo.SlotType)!.Members.First(m => m.NameHash == GtaHash.Joaat("slot")).Offset;
        var interiors = Items(copy).Where(i => i.Type == Gta6VehicleInfo.SlotType
            && BinaryPrimitives.ReadUInt32LittleEndian(copy.Block(i.Block)[(i.Offset + slotAt)..]) == GtaHash.Joaat("interior")).Select(i => i.Name).ToHashSet();
        Assert.All(Items(copy).Where(i => i.Type == Gta6VehicleInfo.ConfigType), c => Assert.Contains(
            Gta6VehicleInfo.ModsOf(copy, data, copy.Struct(Gta6VehicleInfo.ConfigType)!, c.Block, c.Offset), interiors.Contains));
    }

    [Gta6DataFact]
    public void CopiedVehicleinfoLosesEveryLoadAndKeepsOtherFields()
    {
        // biff's flatbed config names its load in 618C23A5 and its generators include common cargo generators (0x18DABBA6,
        // 0xC9AA6A2E): flatbed3 spawned loaded (2026-12-16). buffalo6's features name siren bars in single fields
        // (51AAB7C1 data): cleared, 2015polstang lost its rear plate. Loads go; other fields stay, and the log says so.
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        var wheels = Gta6VehicleMetadata.WheelMods(packs, keys);
        var common = Gta6VehicleMetadata.CommonMods(packs, keys);
        Assert.Contains(0x18DABBA6u, common.LoadGenerators.Keys);
        Assert.Contains(0xC9AA6A2Eu, common.LoadGenerators.Keys);
        var cargo = common.SlotOf.Where(s => s.Value == Gta6VehicleInfo.CargoSlot).Select(s => s.Key).ToHashSet();
        foreach (var (donor, name) in new[] { ("biff", "flatbed3"), ("buffalo6", "polstang") })
        {
            var (info, flags, _, _) = Gta6VehicleMetadata.Extract(packs, keys, $"{donor}/vehicleinfo");
            var log = new List<string>();
            var (data, copyFlags) = Gta6VehicleInfo.Copy(info, flags, donor, name, new Dictionary<uint, uint>(), log: log, removeMods: wheels, common: common);
            var copy = Gta6Pso.LoadResource(data, copyFlags);
            var values = Formats.Gta6.Gta6PsoFields.Of(copy).Where(f => f.Type is Gta6PsoType.StringHash or Gta6PsoType.PartialStringHash)
                .Select(f => BinaryPrimitives.ReadUInt32LittleEndian(copy.Block(f.Block)[f.At..])).ToHashSet();
            Assert.DoesNotContain(values, v => cargo.Contains(v) || common.LoadGenerators.ContainsKey(v));
            Assert.Contains(log, l => l.Contains("strip:", StringComparison.Ordinal));
            if (donor == "buffalo6")
            {
                Assert.Contains(log, l => l.Contains("kept (not cargo)", StringComparison.Ordinal));
                Assert.Contains(0x17B64888u, values);
            }
        }
    }

    /// <summary>biff is a cab and a chassis with one of the game's beds: flatbed3 wore a tipper's or a tanker's over its own deck (2026-12-24).</summary>
    [Gta6DataFact]
    public void CopiedVehicleinfoLosesTheGamesTruckBeds()
    {
        const uint bedSlot = 0x1C9DD6FE, truckBedLists = 0x4B1B65A0;
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        var common = Gta6VehicleMetadata.CommonMods(packs, keys);
        Assert.Contains(common.BedParts, mod => common.SlotOf[mod] == bedSlot);
        Assert.Contains(truckBedLists, common.LoadGenerators.Keys);
        var (info, flags, _, _) = Gta6VehicleMetadata.Extract(packs, keys, "biff/vehicleinfo");
        var (data, copyFlags) = Gta6VehicleInfo.Copy(info, flags, "biff", "flatbed3", new Dictionary<uint, uint>(), removeMods: Gta6VehicleMetadata.CargoMods(packs, keys), common: common);
        bool OfABed(uint value) => common.BedParts.Contains(value) || common.LoadGenerators.ContainsKey(value);
        Assert.Contains(Names(info, flags), OfABed);
        Assert.DoesNotContain(Names(data, copyFlags), OfABed);

        static HashSet<uint> Names(byte[] file, ulong fileFlags)
        {
            var pso = Gta6Pso.LoadResource(file, fileFlags);
            return Formats.Gta6.Gta6PsoFields.Of(pso).Where(f => f.Type is Gta6PsoType.StringHash or Gta6PsoType.PartialStringHash)
                .Select(f => BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(f.Block)[f.At..])).ToHashSet();
        }
    }

    /// <summary>
    /// The Peterbilt's shared mudflaps hovered 33 cm behind it and the yacht's search lights over its deck: they hang from
    /// the donor's bones (2026-12-24). A spawn brings none, and all else it brought: plates and their frames, tyres, trims,
    /// also from the common generators that bring both (0xB33293E9 on fr36, 0x40FD34F4 on pmp700, 0xBF459528 on buffalo6).
    /// </summary>
    [Gta6DataFact]
    public void CopiedVehicleinfoLosesTheSharedPartsThatHangFromTheDonorsBones()
    {
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        var common = Gta6VehicleMetadata.CommonMods(packs, keys);
        const uint plates = 0xA239AC32, plateFrames = 0xE6190438, steeringWheels = 0x74D5E091, aerials = 0xEE6777A4;
        Assert.DoesNotContain(common.HangingParts, mod => common.SlotOf[mod] is plates or plateFrames || Gta6VehicleInfo.RimSlots.Contains(common.SlotOf[mod]));
        Assert.Contains(common.HangingParts, mod => common.SlotOf[mod] == steeringWheels);
        Assert.Contains(common.HangingParts, mod => common.SlotOf[mod] == aerials);
        var cargo = Gta6VehicleMetadata.CargoMods(packs, keys);
        // The same without hanging parts to take out: what every other step of the copy leaves.
        var uncured = new Gta6VehicleMetadata.Gta6CommonMods
        {
            SlotOf = common.SlotOf, ModelOf = common.ModelOf, LoadGenerators = common.LoadGenerators, GroupMounts = common.GroupMounts, BedParts = common.BedParts,
            HangingParts = new HashSet<uint>(), Furniture = common.Furniture, Generators = common.Generators, Source = common.Source,
        };
        foreach (string donor in new[] { "phantom3", "calder", "polmav", "biff", "fr36", "pmp700", "buffalo6", "contender", "comet7", "italirsx", "dominator7", "gauntlet4", "cypher", "sandkingxt", "shuttle" })
        {
            var (info, flags, _, _) = Gta6VehicleMetadata.Extract(packs, keys, $"{donor}/vehicleinfo");
            var (plain, plainFlags) = Gta6VehicleInfo.Copy(info, flags, donor, "hangtest", new Dictionary<uint, uint>(), removeMods: cargo, common: uncured);
            var before = Spawned(plain, plainFlags);
            Assert.True(before.Overlaps(common.HangingParts), donor);
            var (data, copyFlags) = Gta6VehicleInfo.Copy(info, flags, donor, "hangtest", new Dictionary<uint, uint>(), removeMods: cargo, common: common);
            var copy = Gta6Pso.LoadResource(data, copyFlags);
            var after = Spawned(data, copyFlags);
            Assert.DoesNotContain(after, common.IsCargo);
            Assert.Equal(before.Except(common.HangingParts).Order(), after.Order());
            var names = Gta6VehicleInfo.ItemNames(copy).Where(i => i.Type == Gta6VehicleInfo.PresetType).Select(i => i.Name).ToList();
            Assert.Equal(names.Count, names.Distinct().Count());
            Assert.DoesNotContain(names, n => common.Generators.ContainsKey((uint)n));
        }

        // A body without a seat of its own on the driver's side keeps the game's there, and only there.
        var (info36, flags36, _, _) = Gta6VehicleMetadata.Extract(packs, keys, "fr36/vehicleinfo");
        uint driver = GtaHash.Joaat("mod_seat_dside_f_attach");
        IReadOnlySet<uint>? asked = null;
        var (kept, keptFlags) = Gta6VehicleInfo.Copy(info36, flags36, "fr36", "hangtest", new Dictionary<uint, uint>(), common: common,
            removeMods: Gta6VehicleMetadata.WheelMods(packs, keys), bareMounts: mounts => { asked = mounts; return new HashSet<uint> { driver }; });
        Assert.Contains(driver, asked!);
        Assert.Contains(GtaHash.Joaat("steeringwheel"), asked!);
        var left = Spawned(kept, keptFlags).Where(common.HangingParts.Contains).ToList();
        Assert.NotEmpty(left);
        Assert.All(left, mod => Assert.Contains(driver, common.Furniture[mod]));

        HashSet<uint> Spawned(byte[] file, ulong fileFlags) => Gta6VehicleGenerators.Spawned(file, fileFlags, common);
    }

    /// <summary>
    /// Two generators naming each other, one of which can't be copied: the other's copy went on naming a copy that was never
    /// written. None of the game's 6546 names itself in a circle (2026-12-24), so two of them are made to here.
    /// </summary>
    [Gta6DataFact]
    public void AGeneratorThatCantBeCopiedLeavesNoCopyNamingIt()
    {
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        var common = Gta6VehicleMetadata.CommonMods(packs, keys);
        var (info, flags, _, _) = Gta6VehicleMetadata.Extract(packs, keys, "fr36/vehicleinfo");
        var target = Gta6Pso.LoadResource(info, flags);
        var (source, sourceFlags, _, _) = Gta6VehicleMetadata.Extract(packs, keys, "common_vehicle");
        var pso = Gta6Pso.LoadResource(source, sourceFlags);
        var named = Values(target);
        var including = common.Generators.Where(g => g.Value.Includes.Count > 0).OrderBy(g => g.Key).ToList();
        uint first = including.First(g => named.Contains(g.Key)).Key;
        uint second = including.First(g => !named.Contains(g.Key) && g.Value.Options.Any(s => s.Any(common.HangingParts.Contains))).Key;
        var members = pso.Struct(Gta6VehicleInfo.PresetType)!.Members;
        var includes = members.First(m => m.NameHash == Gta6VehicleMetadata.IncludesMember);
        long At(uint generator) => pso.Blocks[common.Generators[generator].Block - 1].Offset + common.Generators[generator].Offset;
        foreach (var (from, to) in new[] { (first, second), (second, first) })
        {
            var place = pso.Resolve(Gta6VehicleInfo.ArrayHeader(source, At(from) + includes.Offset, includes.Type).Pointer)!.Value;
            BinaryPrimitives.WriteUInt32LittleEndian(source.AsSpan(checked((int)(pso.Blocks[place.Block - 1].Offset + place.Offset))), to);
        }
        // The first one's last array now lies in a block of a type the vehicle's file has none of.
        var last = members.Last(m => m.Type == Gta6PsoType.AtArray32);
        int foreign = 1 + Enumerable.Range(0, pso.Blocks.Count).First(b => pso.Blocks[b].Length >= 64 && target.Blocks.All(t => t.TypeHash != pso.Blocks[b].TypeHash));
        Gta6VehicleInfo.SetArray(source, At(first) + last.Offset, last.Type, 1, foreign, 0);
        var circle = common.Generators.ToDictionary(g => g.Key, g => g.Key == first ? g.Value with { Includes = [second, .. g.Value.Includes.Skip(1)] }
            : g.Key == second ? g.Value with { Includes = [first, .. g.Value.Includes.Skip(1)] } : g.Value);
        var changed = new Gta6VehicleMetadata.Gta6CommonMods
        {
            SlotOf = common.SlotOf, ModelOf = common.ModelOf, LoadGenerators = common.LoadGenerators, GroupMounts = common.GroupMounts, BedParts = common.BedParts,
            HangingParts = common.HangingParts, Furniture = common.Furniture, Generators = circle, Source = Gta6Pso.LoadResource(source, sourceFlags),
        };

        var log = new List<string>();
        var (data, copyFlags) = Gta6VehicleGenerators.Trim(info, flags, "hangtest", changed, common.HangingParts, log);

        Assert.Contains(log, line => line.Contains($"{first:X8} stays the common one"));
        var copy = Gta6Pso.LoadResource(data, copyFlags);
        var values = Values(copy);
        var items = Gta6VehicleInfo.ItemNames(copy).Select(i => (uint)i.Name).ToHashSet();
        Assert.Contains(first, values);
        Assert.All(common.Generators.Keys.Select(g => GtaHash.Joaat(Gta6VehicleInfo.OwnName("hangtest", g))).Where(values.Contains), own => Assert.Contains(own, items));

        static HashSet<uint> Values(Gta6Pso of) => [.. Gta6PsoFields.Of(of).Where(f => f.Type is Gta6PsoType.StringHash or Gta6PsoType.PartialStringHash)
            .Select(f => BinaryPrimitives.ReadUInt32LittleEndian(of.Block(f.Block)[f.At..]))];
    }

    [Fact]
    public void APlateInTheAirGoesOntoTheNearestFlatSpot()
    {
        // c2bus's front plate hung 1.3 m ahead of its nose. The wall here faces forward at y 2, x -1 to 1, z 0 to 1.
        static Gta6VehiclePart Wall(float lean) => new("bodyshell", "wall", "", "", "",
            [new(-1, 2, 0), new(1, 2, 0), new(1, 2 - lean, 1), new(-1, 2 - lean, 1)], [Vector3.UnitY, Vector3.UnitY, Vector3.UnitY, Vector3.UnitY], new Vector2[4], [0, 1, 2, 0, 2, 3]);
        var half = new Vector2(0.146f, 0.073f);
        var place = Gta6VehicleBody.PlateOnSurface([Wall(0)], new Vector3(0, 3.2f, 0.5f), 1, half);
        Assert.NotNull(place);
        Assert.True((place.Value - new Vector3(0, 2.003f, 0.5f)).Length() < 0.001f);
        // Below the wall: up onto it, whole.
        var above = Gta6VehicleBody.PlateOnSurface([Wall(0)], new Vector3(0, 2.1f, -0.2f), 1, half);
        Assert.True(above!.Value.Z >= 0.073f);
        // Over a slot of a grille 3 cm high, too.
        var grille = Wall(0) with { Positions = [new(-1, 2, 0), new(1, 2, 0), new(1, 2, 0.505f), new(-1, 2, 0.505f), new(-1, 2, 0.535f), new(1, 2, 0.535f), new(1, 2, 1), new(-1, 2, 1),
            new(-1, 1.8f, 0.4f), new(1, 1.8f, 0.4f), new(1, 1.8f, 0.6f), new(-1, 1.8f, 0.6f)], Indices = [0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7, 8, 9, 10, 8, 10, 11] };
        Assert.True((Gta6VehicleBody.PlateOnSurface([grille], new Vector3(0, 3.2f, 0.52f), 1, half)!.Value - new Vector3(0, 2.003f, 0.52f)).Length() < 0.001f);
        // On the wall or behind it, where nothing shows, it stays; a wall leaning back 45 degrees can't carry one.
        Assert.Null(Gta6VehicleBody.PlateOnSurface([Wall(0)], new Vector3(0, 2.01f, 0.5f), 1, half));
        Assert.Null(Gta6VehicleBody.PlateOnSurface([Wall(0)], new Vector3(0, 1.8f, 0.5f), 1, half));
        Assert.Null(Gta6VehicleBody.PlateOnSurface([Wall(1)], new Vector3(0, 3.2f, 0.5f), 1, half));
    }

    [Fact]
    public void ASeatIsACushionWithABackrestBehind()
    {
        static List<(Vector3, Vector3, Vector3)> Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d) => [(a, b, c), (a, c, d)];
        var at = new Vector3(-0.4f, 1, 0.3f);
        var cushion = Quad(at + new Vector3(-0.25f, -0.3f, -0.1f), at + new Vector3(0.25f, -0.3f, -0.1f), at + new Vector3(0.25f, 0.3f, -0.05f), at + new Vector3(-0.25f, 0.3f, -0.05f));
        var back = Quad(at + new Vector3(-0.25f, -0.25f, -0.1f), at + new Vector3(0.25f, -0.25f, -0.1f), at + new Vector3(0.25f, -0.45f, 0.6f), at + new Vector3(-0.25f, -0.45f, 0.6f));
        var floor = cushion.Select(t => (t.Item1 - new Vector3(0, 0, 0.35f), t.Item2 - new Vector3(0, 0, 0.35f), t.Item3 - new Vector3(0, 0, 0.35f))).ToList();
        Assert.True(Gta6VehicleFurniture.IsSeat([.. cushion, .. back], at));
        Assert.False(Gta6VehicleFurniture.IsSeat(cushion, at));
        Assert.False(Gta6VehicleFurniture.IsSeat([.. floor, .. back], at));
    }

    [Gta6DataFact]
    public void AVehicleInstallsFilesAreFoundWithoutANameList()
    {
        // Only the app builds the name list; without it a class's registry wasn't found, and the names were left out without
        // a word (2026-12-23).
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        using (var levels = Rpf9Archive.Open(Path.Combine(Gta6Folder, "levels.rpf"), keys))
        {
            foreach (string vehicleClass in new[] { "cars_muscle", "cars_pickup", "trucks" })
                Assert.NotEmpty(Formats.Gta6.Gta6Pso.Load(Gta6VehicleInstaller.Registry(levels, vehicleClass)).Blocks);
            Assert.Contains("no vehicle class \"hovercraft\"", Assert.Throws<InvalidDataException>(() => Gta6VehicleInstaller.Registry(levels, "hovercraft")).Message);
            Assert.Contains("OpenSix app", Assert.Throws<InvalidDataException>(() => Gta6VehicleDonors.Classes(levels)).Message);
        }
        using var data = Rpf9Archive.Open(Path.Combine(Gta6Folder, "data.rpf"), keys);
        var texts = Gta6VehicleInstaller.GlobalTexts(data);
        Assert.Equal(13, texts.Count);
        Assert.Contains("data/lang/american_final", texts.Select(t => t.Nested));
        Assert.All(texts, t => Assert.NotEmpty(t.Data));
    }

    [Gta6DataFact]
    public void CopiedVariationFileLeavesTheDonorsObjectItsName()
    {
        // lazer's variation file holds its ejection seat's too, which the game finds by the object's name: an addon's copy
        // was a second one of that name (2026-12-21).
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        ulong lazer = Rpf9Names.Hash("lazer"), seat = Rpf9Names.Hash("prop_am_ac_ejectionseat_01a"), addon = Rpf9Names.Hash("f22a");
        using var archive = Rpf9Archive.Open(packs, keys, Rpf9Names.TryLoad(Rpf9Names.DefaultFile));
        using var metadata = archive.OpenNested(archive.Entries.First(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(Gta6VehicleMetadata.NestedPath)));
        static int At(byte[] data, ulong name) => Enumerable.Range(0, data.Length / 8).Select(i => i * 8).FirstOrDefault(i => BitConverter.ToUInt64(data, i) == name, -1);
        var (file, flags) = metadata.Entries.Where(e => e.IsResource && e.Size < 0x10000).Select(e => (Data: metadata.Extract(e), Flags: e.ResourceFlags!.Value))
            .First(f => At(f.Data, lazer) >= 0 && At(f.Data, seat) >= 0 && Gta6Pso.LoadResource(f.Data, f.Flags).Struct(Gta6VehicleMetadata.VariationType) != null);
        BitConverter.TryWriteBytes(file.AsSpan(At(file, lazer)), addon);
        var before = (byte[])file.Clone();

        Assert.Equal(1, Gta6VehicleMetadata.NameOtherVariations(file, flags, "f22a"));

        Assert.Equal(-1, At(file, seat));
        Assert.True(At(file, addon) >= 0);
        int seatAt = At(before, seat);
        Assert.All(Enumerable.Range(0, file.Length).Where(i => file[i] != before[i]), i => Assert.InRange(i, seatAt, seatAt + 7));
    }

    [Fact]
    public void OnlyAircraftMoveForTheirDriversSeat()
    {
        // As the vehicles tested in game (2026-12-22): model's seat, donor's.
        var (shift, seat) = Gta6VehicleSeats.Reach(new(-0.28f, -0.60f, 0.36f), new(-0.28f, 0.55f, 0.26f), aircraft: true); // c182
        Assert.Equal((0f, 1.15f, 0f), (shift.X, MathF.Round(shift.Y, 2), seat.Length()));
        // Within a metre a driver's body half a metre off is better than a camera 2 m off.
        Assert.Equal(default, Gta6VehicleSeats.Reach(new(-0.5f, 1, 0.5f), new(-0.5f, 1.9f, 0.5f), aircraft: false));
    }

    [Theory]
    [InlineData(-0.56f, 2.77f, 0.57f, -0.80f, 5.06f, 0.21f)] // c2bus
    [InlineData(0.04f, -0.78f, 1.79f, 0.05f, -0.01f, 3.65f)] // tecnomar63
    [InlineData(-0.5f, 1, 0.5f, -0.5f, 2.1f, 0.5f)]
    [InlineData(-0.54f, 28.58f, 2.82f, -0.52f, 18.74f, 1.18f)]
    public void ASeatRecordsOffsetBringsTheBodyToTheModelsSeat(float x, float y, float z, float clipX, float clipY, float clipZ)
    {
        Vector3 model = new(x, y, z), clip = new(clipX, clipY, clipZ);

        var (shift, seat) = Gta6VehicleSeats.Reach(model, clip, aircraft: false);

        Assert.Equal(Vector3.Zero, shift);
        Assert.InRange(Vector3.Distance(model, Gta6VehicleSeats.BodyAt(clip, clip + seat, ownRecord: true)), 0, 0.001f);
    }

    [Gta6DataFact]
    public void ABoatsDriverGetsASeatOfItsOwn()
    {
        // The Tecnomar can't be moved for its driver (a boat floats by its origin): it gets calder's layout and driver's seat
        // under names of its own, the seat with an offset (2026-12-22).
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var (seats, layouts) = Gta6VehicleSeats.Read(packs, keys);
        var (info, flags, _, _) = Gta6VehicleMetadata.Extract(packs, keys, "calder/vehicleinfo");
        uint layout = Gta6VehicleSeats.LayoutOf(info, flags, layouts)!.Value;
        Assert.Equal(0xF99E0CD8u, layout);
        var move = new Gta6SeatMove("tecnomar63", "calder", layout, new(0, -0.76f, -1.86f));

        var (ownSeats, ownLayouts) = Gta6VehicleSeats.AddVehicles(seats, layouts, [move]);

        foreach (var (original, data) in new[] { (seats, ownSeats), (layouts, ownLayouts) })
        {
            var (before, after) = (Gta6Pso.Load(original), Gta6Pso.Load(data));
            Assert.True(after.ChecksumValid);
            for (int block = 1; block <= before.Blocks.Count; block++)
                if (block != before.RootIndex)
                    Assert.True(before.Block(block).SequenceEqual(after.Block(block)[..before.Blocks[block - 1].Length]), $"block {block}");
        }
        // The copies read as their originals do, but for the names and the offset.
        static string[] Record(byte[] data, string name)
        {
            var lines = System.Text.Encoding.UTF8.GetString(Gta6PsoXml.Read(data, Gta6PsoNames.Shared()).Xml).Split('\n').Select(l => l.TrimEnd()).ToList();
            int at = lines.FindIndex(l => l.Trim() == $"<Name>{name}</Name>"), end = lines.FindIndex(at, l => l == "    </Item>");
            return [.. lines.GetRange(at, end - at)];
        }
        string[] seat = Record(seats, "0xFF4721B2"), ownSeat = Record(ownSeats, $"0x{move.OwnSeat:X8}");
        Assert.Equal(seat.Length, ownSeat.Length);
        var changed = Enumerable.Range(1, seat.Length - 1).Where(i => seat[i] != ownSeat[i]).ToList();
        Assert.Contains("A6E59CB7", ownSeat[Assert.Single(changed)]);
        Assert.Contains("y=\"-0.76", ownSeat[changed[0]]);
        string[] first = Record(layouts, "0xF99E0CD8"), own = Record(ownLayouts, $"0x{move.OwnLayout:X8}");
        Assert.Equal(first.Length, own.Length);
        changed = [.. Enumerable.Range(1, first.Length - 1).Where(i => first[i] != own[i])];
        Assert.Contains($"0x{move.OwnSeat:X8}", own[Assert.Single(changed)]);

        // Its vehicleinfo names its own layout, calder's nothing else.
        var (copy, _) = Gta6VehicleInfo.Copy(info, flags, "calder", "tecnomar63", new Dictionary<uint, uint>(), seat: move);
        Assert.True(copy.AsSpan().IndexOf(BitConverter.GetBytes(move.OwnLayout)) > 0);
        Assert.Equal(-1, copy.AsSpan().IndexOf(BitConverter.GetBytes(layout)));
        Assert.Throws<InvalidOperationException>(() => Gta6VehicleSeats.AddVehicles(ownSeats, ownLayouts, [move]));

        // And the C2 bus's after it, bus2's driver's: the first vehicle's own stay.
        var (bus, busFlags, _, _) = Gta6VehicleMetadata.Extract(packs, keys, "bus2/vehicleinfo");
        var second = new Gta6SeatMove("c2bus", "bus2", Gta6VehicleSeats.LayoutOf(bus, busFlags, layouts)!.Value, new(0.24f, -2.29f, 0.36f));
        var (bothSeats, bothLayouts) = Gta6VehicleSeats.AddVehicles(seats, layouts, [move, second]);
        Assert.Equal(ownSeat, Record(bothSeats, $"0x{move.OwnSeat:X8}"));
        Assert.Contains("y=\"-2.29", string.Join('\n', Record(bothSeats, $"0x{second.OwnSeat:X8}")));
        Assert.Single(Record(bothLayouts, $"0x{second.OwnLayout:X8}"), l => l.Contains($"0x{second.OwnSeat:X8}"));
    }

    [Gta6DataFact]
    public void MovedVehiclesHandlingMovesWithIt()
    {
        // An addon moved for its driver's seat kept its donor's handling, whose places are metres from the vehicle's origin:
        // c2bus stood on its tail when it drove, the Cessna tipped onto its tail and the Tecnomar floated too high (2026-12-22).
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        byte[] original;
        using (var archive = Rpf9Archive.Open(Path.Combine(Gta6Folder, "data.rpf"), keys, Rpf9Names.TryLoad(Rpf9Names.DefaultFile)))
            original = archive.Extract(archive.Entries.First(e => e.NameHash == Rpf9Names.Hash(Gta6VehicleHandling.EntryPath)));
        Gta6HandlingMove[] moves =
        [
            new("c2bus", "bus2", 1, new(0, 2.29f, -0.36f)), new("c182", "mammatus", 0.727f, new(0, 1.15f, -0.11f)),
            new("tecnomar63", "calder", 1.134f, new(0, 0.77f, 1.86f)), new("f22a", "lazer", 1.327f, new(0, -2.29f, -0.18f)),
            new("as350", "polmav", 0.993f, new(0, -0.23f, 0.06f)), new("b744", "jet2", 1.522f, default),
        ];

        var data = Gta6VehicleHandling.AddVehicles(original, moves);

        var before = Gta6Pso.Load(original);
        var after = Gta6Pso.Load(data);
        Assert.True(after.ChecksumValid);
        foreach (var move in moves)
        {
            var donor = Gta6VehicleHandling.CentreOfMass(before, move.Donor)!.Value;
            Assert.Null(Gta6VehicleHandling.CentreOfMass(before, move.Name));
            Assert.Equal(donor, Gta6VehicleHandling.CentreOfMass(after, move.Donor));
            var own = Gta6VehicleHandling.CentreOfMass(after, move.Name)!.Value;
            Assert.True((donor * move.Size + move.Shift - own).Length() < 1e-4f, $"{move.Name}: {own}");
        }
        // The game's own data is as it was (but the root's list, which moved).
        for (int block = 1; block <= before.Blocks.Count; block++)
            if (block != before.RootIndex)
                Assert.True(before.Block(block).SequenceEqual(after.Block(block)[..before.Blocks[block - 1].Length]), $"block {block}");
        // The Tecnomar's floating boxes: tops moved with the hull, what the game takes from the hull (0) left to it.
        List<float[]> Tops(Gta6Pso pso, int from) => [.. Gta6PsoFields.Of(pso)
            .Where(f => f.Member.NameHash == Gta6VehicleHandling.FloatHighMember && f.At >= from && from >= 0)
            .Select(f => Enumerable.Range(0, 3).Select(k => BitConverter.ToSingle(pso.Block(f.Block)[(f.At + k * 4)..])).ToArray())];
        int boxes = Gta6PsoFields.Of(before).Where(f => f.Member.NameHash == Gta6VehicleHandling.FloatHighMember).Select(f => before.Blocks[f.Block - 1].Length).First();
        Assert.Contains(Tops(after, boxes), top => top[1] == 0 && Math.Abs(top[2] - (2.75f * 1.134f + 1.86f)) < 1e-3f);
        Assert.Throws<InvalidOperationException>(() => Gta6VehicleHandling.AddVehicles(data, moves));
        Assert.Throws<InvalidDataException>(() => Gta6VehicleHandling.AddVehicles(original, [new("c2bus", "no_such_donor", 1, new(0, 1, 0))]));
    }

    [Gta6DataFact]
    public void CopiedVehicleinfoHasASpecOfItsOwnWithTheAddonsName()
    {
        // contender's spec (F7A3BE22) is also a modType of the common data, which once kept its key: two specs under one
        // key, the donor's won, and sierra25's HUD read "Contender" (2026-12-15).
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        var (info, flags, _, _) = Gta6VehicleMetadata.Extract(packs, keys, "contender/vehicleinfo");
        uint label = GtaHash.Joaat("sierra25");
        var donor = Gta6Pso.LoadResource(info, flags);
        var (copyData, copyFlags) = Gta6VehicleInfo.Copy(info, flags, "contender", "sierra25", new Dictionary<uint, uint>(),
            nameLabel: label, makeLabel: GtaHash.Joaat("sierra25_make"));
        var copy = Gta6Pso.LoadResource(copyData, copyFlags);

        var donorSpec = Assert.Single(Items(donor), i => i.Type == Gta6VehicleInfo.SpecType);
        var spec = Assert.Single(Items(copy), i => i.Type == Gta6VehicleInfo.SpecType);
        Assert.NotEqual(donorSpec.Name, spec.Name);
        uint Member(Gta6Pso pso, (uint Type, uint Name, int Block, int Offset) item, uint member) => BinaryPrimitives.ReadUInt32LittleEndian(
            pso.Block(item.Block)[(item.Offset + pso.Struct(item.Type)!.Members.First(m => m.NameHash == member).Offset)..]);
        const uint labelMember = 0x73B59518, specMember = 0x7204A391, presetSpecMember = 0x954DEE30, handlingMember = 0xFB1F80FF;
        Assert.Equal(label, Member(copy, spec, labelMember));
        // Every config and preset names the copy's spec; their handling stays the donor's (the game has no sierra25 handling).
        var configs = Items(copy).Where(i => i.Type == Gta6VehicleInfo.ConfigType).ToList();
        var presets = Items(copy).Where(i => i.Type == 0xFC1C7000).ToList();
        Assert.NotEmpty(configs);
        Assert.NotEmpty(presets);
        Assert.All(configs, c => Assert.Equal(spec.Name, Member(copy, c, specMember)));
        Assert.All(presets, p => Assert.Equal(spec.Name, Member(copy, p, presetSpecMember)));
        Assert.All(configs, c => Assert.Equal(GtaHash.Joaat("contender"), Member(copy, c, handlingMember)));
        // The slot items' labels are their mods' names: kept.
        var donorSlots = Items(donor).Where(i => i.Type == Gta6VehicleInfo.SlotType).Select(i => Member(donor, i, labelMember)).ToList();
        var slots = Items(copy).Where(i => i.Type == Gta6VehicleInfo.SlotType).Select(i => Member(copy, i, labelMember)).ToList();
        Assert.Contains(donorSlots, l => l != 0);
        Assert.Equal(donorSlots, slots);
    }

    [Gta6DataFact]
    public void CopiedVehicleinfoHasAShopKeyOfItsOwnAndNoTrims()
    {
        // The spec's label is its item's key in the shops' catalog, the item's model the spec's name. A config's, which the
        // shops ask for first, is a trim's: zorrusso's stood for the vehicle in amgone (2026-12-23).
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        foreach (var (donorName, name, key, spec, trims) in new[] { ("contender", "sierra25", 0xC79273DFu, 0xF7A3BE22u, 0), ("zorrusso", "amgone", 0xEA61B00Bu, 0x2B150455u, 1) })
        {
            var (info, flags, _, _) = Gta6VehicleMetadata.Extract(packs, keys, $"{donorName}/vehicleinfo");
            var donor = Gta6Pso.LoadResource(info, flags);
            Assert.Equal([(key, spec)], Gta6VehicleInfo.ShopKeys(donor));
            Assert.Equal(trims, Trims(donor).Distinct().Count(t => t != 0));
            var (data, copyFlags) = Gta6VehicleInfo.Copy(info, flags, donorName, name, new Dictionary<uint, uint>(), nameLabel: GtaHash.Joaat(name));
            var copy = Gta6Pso.LoadResource(data, copyFlags);
            Assert.Equal([(GtaHash.Joaat(name), GtaHash.Joaat($"{name}/{spec:x8}"))], Gta6VehicleInfo.ShopKeys(copy));
            Assert.All(Trims(copy), t => Assert.Equal(0u, t));
        }

        static List<uint> Trims(Gta6Pso pso) => [.. Items(pso).Where(i => i.Type == Gta6VehicleInfo.ConfigType).Select(i =>
            BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(i.Block)[(i.Offset + pso.Struct(i.Type)!.Members.First(m => m.NameHash == 0x73B59518).Offset)..]))];
    }

    [Gta6DataFact]
    public void TheModShopOffersNoneOfTheDonorsPartsOrLiveries()
    {
        foreach (var (donor, name) in new[] { ("contender", "sierra25"), ("zorrusso", "amgone"), ("bus2", "c2bus"), ("lazer", "f22a") })
            Assert.True(OffersLeftOut(donor, name) > 0, donor);
    }

    [Gta6DataFact]
    public void SpawnSetupsKeepOnlyTheDonorsStandardOfItsEmptiedParts()
    {
        // 4 of contender's 17 configs fit the front bumper that takes the Sierra's grille off (2026-12-23); its bed is in all.
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        var (info, flags, _, _) = Gta6VehicleMetadata.Extract(packs, keys, "contender/vehicleinfo");
        var (data, copyFlags) = Gta6VehicleInfo.Copy(info, flags, "contender", "sierra25", new Dictionary<uint, uint>());
        var (before, after) = (Gta6Pso.LoadResource(info, flags), Gta6Pso.LoadResource(data, copyFlags));

        // How many configs and generators hold a part of the slot.
        static (int Configs, int Generators) Holding(Gta6Pso pso, byte[] file, uint slot)
        {
            var parts = Items(pso).Where(i => i.Type == Gta6VehicleInfo.SlotType).Where(i => BinaryPrimitives.ReadUInt32LittleEndian(
                pso.Block(i.Block)[(i.Offset + pso.Struct(i.Type)!.Members.First(m => m.NameHash == GtaHash.Joaat("slot")).Offset)..]) == slot).Select(i => i.Name).ToHashSet();
            int Of(uint type) => Items(pso).Where(i => i.Type == type).Count(i => Gta6VehicleInfo.ModsOf(pso, file, pso.Struct(type)!, i.Block, i.Offset).Any(parts.Contains));
            return (Of(Gta6VehicleInfo.ConfigType), Of(Gta6VehicleInfo.PresetType));
        }
        uint front = GtaHash.Joaat("bumper_f"), rear = GtaHash.Joaat("bumper_r");
        const uint bed = 0x1C9DD6FE;
        Assert.Equal((6, 3), Holding(before, info, front));
        Assert.Equal((0, 0), Holding(after, data, front));
        Assert.Equal((17, 5), Holding(before, info, rear));
        Assert.Equal((15, 5), Holding(after, data, rear));
        Assert.Equal(Holding(before, info, bed), Holding(after, data, bed));

        // The conditions on the mods fitted (contender's one names three exhausts) keep their names.
        static List<int> Conditions(Gta6Pso pso, byte[] file) => [.. Items(pso).Where(i => i.Type == 0x63368D27)
            .Select(i => Gta6VehicleInfo.ModsOf(pso, file, pso.Struct(i.Type)!, i.Block, i.Offset).Count)];
        Assert.NotEmpty(Conditions(before, info));
        Assert.Equal(Conditions(before, info), Conditions(after, data));
    }

    [Gta6DataFact]
    public void TheModShopOffersNoSetWithTheDonorsPartsOrLiveries()
    {
        // contender offers 27 sets of mods, each with its standard rear bumper and bed. 10 of them bring nothing else of
        // its own (engine, transmission...): those stay on offer, the ones with its liveries or other parts go.
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        var (info, flags, _, _) = Gta6VehicleMetadata.Extract(packs, keys, "contender/vehicleinfo");
        var (data, copyFlags) = Gta6VehicleInfo.Copy(info, flags, "contender", "sierra25", new Dictionary<uint, uint>());
        Assert.Equal(27, SetOffers(Gta6Pso.LoadResource(info, flags), info));
        Assert.Equal(10, SetOffers(Gta6Pso.LoadResource(data, copyFlags), data));

        // The three off-road kits show their paint, height and wheels, but bring 1 to 9 of the emptied parts too: a kit
        // that only half works goes (2026-12-23). The copy keeps the items' order, so a kit is found by its place.
        var (before, after) = (Gta6Pso.LoadResource(info, flags), Gta6Pso.LoadResource(data, copyFlags));
        var (offeredBefore, offeredAfter) = (Offered(before, info), Offered(after, data));
        foreach (uint kit in new uint[] { 0x1079F22E, 0x0A276555, 0xF869C1DA })
        {
            Assert.Contains(kit, offeredBefore);
            Assert.DoesNotContain(Items(after)[Items(before).ToList().FindIndex(i => i.Name == kit)].Name, offeredAfter);
        }

        static List<uint> Offered(Gta6Pso pso, byte[] file) => [.. Items(pso).Where(i => i.Type == Gta6VehicleInfo.SpecType)
            .SelectMany(i => Gta6VehicleInfo.ModsOf(pso, file, pso.Struct(i.Type)!, i.Block, i.Offset))];

        static int SetOffers(Gta6Pso pso, byte[] file)
        {
            List<uint> Named(uint type, uint name) => [.. Items(pso).Where(i => i.Type == type && (name == 0 || i.Name == name))
                .SelectMany(i => Gta6VehicleInfo.ModsOf(pso, file, pso.Struct(type)!, i.Block, i.Offset))];
            var sets = Items(pso).Where(i => i.Type == 0xF5E9D7DF).Select(i => i.Name).ToHashSet();
            return Named(Gta6VehicleInfo.SpecType, 0).Distinct().Count(offer => Named(Gta6VehicleInfo.SlotType, offer).Any(sets.Contains));
        }
    }

    [Gta6DataFact]
    public void TheModShopOffersNoSharedPartsThatHungFromTheDonorsOwn()
    {
        // The Sierra's shop sold snorkels that showed nothing: they hang from contender's own snorkel, which it goes without.
        // Its bonnet has the catches' bones. biff's footboards hang from the game's truck beds, which an addon goes without.
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        var common = Gta6VehicleMetadata.CommonMods(packs, keys);
        const uint snorkels = 0xFA3FD14B, catches = 0xC6A09CFE, footboardMount = 0x4EF47934;
        var (info, flags, lost) = Lost("contender");
        Assert.Contains(snorkels, lost);
        Assert.DoesNotContain(catches, lost);
        var (data, copyFlags) = Gta6VehicleInfo.Copy(info, flags, "contender", "sierra25", new Dictionary<uint, uint>(), new Dictionary<uint, uint>(),
            lostGroups: lost);
        var before = Groups(Gta6Pso.LoadResource(info, flags));
        var after = Groups(Gta6Pso.LoadResource(data, copyFlags));
        Assert.Contains(snorkels, before);
        Assert.Contains(catches, after);
        Assert.Equal(before.Where(g => !lost.Contains(g)), after);
        Assert.Equal(20, before.Count - after.Count);

        var biff = Lost("biff");
        var footboards = Groups(Gta6Pso.LoadResource(biff.Info, biff.Flags)).Where(g => common.GroupMounts.TryGetValue(g, out var mounts) && mounts.Contains(footboardMount)).ToList();
        Assert.NotEmpty(footboards);
        Assert.All(footboards, g => Assert.Contains(g, biff.Lost));

        (byte[] Info, ulong Flags, HashSet<uint> Lost) Lost(string donor)
        {
            var (donorInfo, donorFlags, _, _) = Gta6VehicleMetadata.Extract(packs, keys, $"{donor}/vehicleinfo");
            using var levels = Rpf9Archive.Open(Path.Combine(Gta6Folder, "levels.rpf"), keys, Rpf9Names.Shared());
            string vehicleClass = Gta6VehicleDonors.Classes(levels).First(c =>
            {
                using var archive = levels.OpenNested(levels.Entries.First(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(Gta6VehiclePort.NestedPath(c))));
                return archive.Entries.Any(e => e.NameHash == Rpf9Names.Hash(donor));
            });
            using var stock = new Gta6NestedArchives(Path.Combine(Gta6Folder, "levels.rpf"), keys);
            HashSet<uint> Bones()
            {
                using var archive = levels.OpenNested(levels.Entries.First(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(Gta6VehiclePort.NestedPath(vehicleClass))));
                return [.. new[] { "", "_mid", "_hi" }.Select(s => archive.Entries.First(e => e.IsResource && e.NameHash == Rpf9Names.Hash(donor + s)))
                    .SelectMany(e => Gta6VehicleBody.BoneIds(archive.Extract(e), e.ResourceFlags!.Value, e.Flags & 0xFF))];
            }
            return (donorInfo, donorFlags, Gta6VehicleInstaller.LostGroups(stock, donor, vehicleClass, donorInfo, donorFlags, common, Bones));
        }

        static List<uint> Groups(Gta6Pso pso) => [.. Items(pso).Where(i => i.Type == Gta6VehicleInfo.SpecType).SelectMany(i => Names(pso, i, Gta6VehicleInfo.SharedOffersMember))];
    }

    // How many of the donor's offers the addon's shop leaves out, each checked to be an emptied part or a livery.
    static int OffersLeftOut(string donor, string name)
    {
        // The Sierra's shop sold contender's bumpers, which took its grille off and brought nothing, and its liveries,
        // which didn't show (2026-12-23).
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        var (info, flags, _, _) = Gta6VehicleMetadata.Extract(packs, keys, $"{donor}/vehicleinfo");
        var (data, copyFlags) = Gta6VehicleInfo.Copy(info, flags, donor, name, new Dictionary<uint, uint>());
        var (before, after) = (Gta6Pso.LoadResource(info, flags), Gta6Pso.LoadResource(data, copyFlags));

        // By place: the copy's items have other names, but stand where the donor's do.
        var old = Items(before).Where(i => i.Type == Gta6VehicleInfo.SlotType).ToList();
        var now = Items(after).Where(i => i.Type == Gta6VehicleInfo.SlotType).ToList();
        Assert.Equal(old.Count, now.Count);
        var liveries = Items(before).Where(i => i.Type == 0x44CC9D8C).Select(i => i.Name).ToHashSet();
        // (Offers that bring a set of mods are checked on their own below.)
        var sets = Items(after).Where(i => i.Type == 0xF5E9D7DF).Select(i => i.Name).ToHashSet();
        var bringing = now.Where(i => Names(after, i, GtaHash.Joaat("features")).Any(sets.Contains)).Select(i => i.Name).ToHashSet();
        var gone = new HashSet<uint>();
        var slotOf = new Dictionary<uint, uint>();
        for (int i = 0; i < old.Count; i++)
        {
            slotOf[old[i].Name] = slotOf[now[i].Name] = Names(after, now[i], GtaHash.Joaat("slot")).Single();
            if (Names(before, old[i], GtaHash.Joaat("elements")).Count > 0 && Names(after, now[i], GtaHash.Joaat("elements")).Count == 0
                || Names(before, old[i], GtaHash.Joaat("features")).Any(liveries.Contains))
                gone.Add(now[i].Name);
        }
        // (Some donors have a spec for each of a few kinds.)
        var specs = Items(before).Where(i => i.Type == Gta6VehicleInfo.SpecType).Zip(Items(after).Where(i => i.Type == Gta6VehicleInfo.SpecType)).ToList();
        Assert.NotEmpty(specs);
        int leftOut = 0;
        foreach (var (specBefore, spec) in specs)
        {
            var offers = Names(after, spec, Gta6VehicleInfo.ShopOffersMember);
            var offered = Names(before, specBefore, Gta6VehicleInfo.ShopOffersMember);
            Assert.Empty(offers.Intersect(gone));
            // The rest is offered as before, cargo aside, which goes from every list, and a category that lost its last
            // offer isn't listed.
            var kept = Enumerable.Range(0, old.Count).Where(i => offered.Contains(old[i].Name) && !gone.Contains(now[i].Name) && !bringing.Contains(now[i].Name) && slotOf[now[i].Name] != Gta6VehicleInfo.CargoSlot);
            Assert.All(kept, i => Assert.Contains(now[i].Name, offers));
            var emptied = offered.Where(slotOf.ContainsKey).Select(o => slotOf[o]).Except(offers.Where(slotOf.ContainsKey).Select(o => slotOf[o])).Where(s => s != Gta6VehicleInfo.CargoSlot);
            Assert.Empty(Names(after, spec, Gta6VehicleInfo.ShopCategoriesMember).Intersect(emptied));
            leftOut += offered.Count - offers.Count;
        }
        return leftOut;
    }

    // A member's names: a list's, or its one.
    static List<uint> Names(Gta6Pso pso, (uint Type, uint Name, int Block, int Offset) item, uint member)
    {
        var field = pso.Struct(item.Type)!.Members.First(m => m.NameHash == member);
        var at = pso.Block(item.Block)[(item.Offset + field.Offset)..];
        if (field.Type is not (Gta6PsoType.AtArray or Gta6PsoType.AtArrayLarge or Gta6PsoType.AtArray32 or Gta6PsoType.AtArray32Owned))
            return [BinaryPrimitives.ReadUInt32LittleEndian(at)];
        bool pointerFirst = field.Type is Gta6PsoType.AtArray or Gta6PsoType.AtArrayLarge;
        int count = field.Type == Gta6PsoType.AtArray ? BinaryPrimitives.ReadUInt16LittleEndian(at[8..]) : BinaryPrimitives.ReadInt32LittleEndian(at[(pointerFirst ? 8 : 0)..]);
        if (count == 0 || pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(at[(pointerFirst ? 0 : 8)..])) is not { } target)
            return [];
        var result = new List<uint>();
        for (int e = 0; e < count; e++)
            result.Add(BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(target.Block)[(target.Offset + e * 4)..]));
        return result;
    }

    [Gta6DataFact]
    public void SeatMoversRestWhereTheDonorsRigHoldsThem()
    {
        // The 747's jet2, 1.52 times as big: the rig put the pilot's seat 15.6 m behind the cockpit (2026-12-23).
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        using var levels = Rpf9Archive.Open(Path.Combine(Gta6Folder, "levels.rpf"), keys, Rpf9Names.Shared());
        using var flyers = levels.OpenNested(levels.Entries.First(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(Gta6VehiclePort.NestedPath("flyers"))));
        var entry = flyers.Entries.First(e => e.IsResource && e.NameHash == Rpf9Names.Hash("jet2"));
        ulong flags = entry.ResourceFlags!.Value;
        uint kind = entry.Flags & 0xFF;
        IReadOnlyList<Gta6Bone> Bones(byte[] data) => Gta6DrawableFile.Load(data, flags, kind).Drawables[0].Skeleton!.Bones;
        List<(string Name, Vector3 At)> Global(byte[] data) => [.. Gta6DrawableFile.Load(data, flags, kind).Drawables[0].Model.Skeleton!.Bones.Select(b => (b.Name, b.Global.Translation))];
        var shipped = flyers.Extract(entry);
        var places = Bones(shipped).Where(b => Gta6VehicleBody.IsSeatMover(b.Name)).ToDictionary(b => b.Name, b => b.Translation);
        Assert.Contains("seat_base_lf_mover", places.Keys);
        Assert.Same(shipped, Gta6VehicleBody.HoldSeats(shipped, flags, kind, places));

        var bigger = Gta6VehicleResize.Scale(shipped, flags, kind, 1.52f);
        var held = Gta6VehicleBody.HoldSeats(bigger, flags, kind, places);
        var (before, after) = (Global(bigger), Global(held));
        for (int i = 0; i < before.Count; i++)
            if (places.TryGetValue(before[i].Name, out var place) && Vector3.Distance(place, Bones(bigger)[i].Translation) >= Gta6VehicleBody.DriverReach)
                Assert.InRange(Vector3.Distance(place, Bones(held)[i].Translation), 0, 1e-3f);
            else
                Assert.InRange(Vector3.Distance(before[i].At, after[i].At), 0, 1e-3f);
        int mover = before.FindIndex(b => b.Name == "seat_base_lf_mover");
        Assert.InRange(before[mover].At.Y - after[mover].At.Y, 15, 16);
    }

    [Gta6DataFact]
    public void CopiedVehicleinfoRenamesEverySlotHoldingTheDonorsParts()
    {
        // contender's bed slot (CBC45BE8: contender_pickup, its bed and tailgate, and a rear bumper) is named in the common
        // data, so the copy once kept its name with no elements, and the game fitted contender's slot of that name: sierra25
        // opened contender's tailgate (2026-12-15). Every slot with parts of the donor's is the copy's own, under a new name.
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        foreach (var (donorName, name) in new[] { ("contender", "sierra25"), ("zorrusso", "amgone") })
        {
            var (info, flags, _, _) = Gta6VehicleMetadata.Extract(packs, keys, $"{donorName}/vehicleinfo");
            var donor = Gta6Pso.LoadResource(info, flags);
            var partSlots = Gta6VehicleInfo.DonorPartSlots(donor, Rpf9Names.Hash(donorName));
            Assert.NotEmpty(partSlots);
            if (donorName == "contender")
                Assert.Contains(0xCBC45BE8u, partSlots);
            var (data, copyFlags) = Gta6VehicleInfo.Copy(info, flags, donorName, name, new Dictionary<uint, uint>());
            // The name fits in the donor's place: the copy keeps the donor's size.
            Assert.Equal(flags, copyFlags);
            Assert.Equal(info.Length, data.Length);
            var copy = Gta6Pso.LoadResource(data, copyFlags);
            var copyNames = Items(copy).Select(i => i.Name).ToHashSet();
            Assert.Empty(partSlots.Intersect(copyNames));
            // Nothing in the copy names them any more (configs' and presets' fitted mods, lists of mods...).
            var left = Gta6PsoFields.Of(copy).Where(f => f.Type is Gta6PsoType.StringHash or Gta6PsoType.PartialStringHash)
                .Select(f => BinaryPrimitives.ReadUInt32LittleEndian(copy.Block(f.Block)[f.At..])).Where(partSlots.Contains).ToList();
            Assert.Empty(left);
            // And no slot of the copy holds a part whose model isn't the addon's.
            Assert.Empty(Gta6VehicleInfo.DonorPartSlots(copy, Rpf9Names.Hash(name)));
        }
    }

    [Gta6DataFact]
    public void AnAddonsMetadataSharesNoNameWithTheGamesOrAnotherAddons()
    {
        // The game keeps the items of all loaded files in one list a type, and takes out the first of a name when a file unloads. Liveries
        // under seashark's names crashed the game at +0xD89EFC with seadoo gone; biff's body slot (652CE12D), which the common
        // data names, kept its name in flatbed3's copy, and both trucks were drawn with one body (2026-12-23).
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        using var archive = Rpf9Archive.Open(packs, keys, Rpf9Names.TryLoad(Rpf9Names.DefaultFile));
        using var metadata = archive.OpenNested(archive.Entries.First(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(Gta6VehicleMetadata.NestedPath)));
        // Every file of the game's with a variation, by the vehicle it names.
        var variations = metadata.Entries.Where(e => e.IsResource).Select(e => (Data: metadata.Extract(e), Flags: e.ResourceFlags!.Value))
            .Where(f => Gta6Pso.LoadResource(f.Data, f.Flags).Struct(Gta6VehicleMetadata.VariationType) != null).ToList();
        const uint liveryType = 0xB07176AB, componentType = 0x44CC9D8C;
        var data = GtaHash.Joaat("data");
        var addons = new List<(string Owner, Gta6Pso File)>();
        var kept = new List<(string Owner, Gta6Pso File)>();
        var donors = new List<Gta6Pso>();
        foreach (var (donorName, name) in new[] { ("seashark", "seadoo"), ("seashark", "seadoo2"), ("biff", "flatbed3"), ("phantom3", "pete379"), ("contender", "sierra25"), ("polmav", "as350") })
        {
            ulong donorHash = Rpf9Names.Hash(donorName);
            var (file, fileFlags) = variations.Single(f => Gta6VehicleInfo.ItemNames(Gta6Pso.LoadResource(f.Data, f.Flags)).Any(i => i.Name == donorHash));
            var (info, flags, _, _) = Gta6VehicleMetadata.Extract(packs, keys, $"{donorName}/vehicleinfo");
            donors.AddRange([Gta6Pso.LoadResource(file, fileFlags), Gta6Pso.LoadResource(info, flags)]);
            kept.AddRange([(name, donors[^2]), (name, donors[^1])]);
            var names = new Dictionary<uint, uint>();
            var own = (byte[])file.Clone();
            int liveries = Gta6VehicleMetadata.NameItems(own, fileFlags, name, names);
            var variation = Gta6Pso.LoadResource(own, fileFlags);
            var (copyData, copyFlags) = Gta6VehicleInfo.Copy(info, flags, donorName, name, new Dictionary<uint, uint>(), names);
            var copy = Gta6Pso.LoadResource(copyData, copyFlags);
            // The slot with the body, which the common data names in biff's and phantom3's case.
            var bodySlot = donorName switch { "biff" => 0x652CE12Du, "phantom3" => 0xB51E0325u, _ => 0u };
            Assert.Equal(bodySlot != 0, Gta6VehicleInfo.ItemNames(donors[^1]).Any(i => i.Name == bodySlot));
            Assert.DoesNotContain(Gta6PsoFields.Of(copy).Where(f => f.Type is Gta6PsoType.StringHash or Gta6PsoType.PartialStringHash),
                f => bodySlot != 0 && BinaryPrimitives.ReadUInt32LittleEndian(copy.Block(f.Block)[f.At..]) == bodySlot);
            // The variations' own names, the models', stay: they are Build's (see CopiedVariationFileLeavesTheDonorsObjectItsName).
            Assert.Equal(Gta6VehicleInfo.ItemNames(donors[^2]).Where(i => i.Wide), Gta6VehicleInfo.ItemNames(variation).Where(i => i.Wide));
            addons.AddRange([(name, copy), (name, variation)]);
            // Every livery is still there, and the vehicleinfo names the copy's where it named the donor's.
            var ownLiveries = Gta6VehicleInfo.ItemNames(variation).Where(i => i.Type == liveryType).Select(i => (uint)i.Name).ToList();
            Assert.Equal(liveries, ownLiveries.Count);
            Assert.Equal(donorName == "biff", liveries == 0);
            List<uint> Named(Gta6Pso pso) => [.. Gta6PsoFields.Of(pso).Where(f => f.Member.Owner.Hash == componentType && f.Member.NameHash == data)
                .Select(f => BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(f.Block)[f.At..])).Where(n => n != 0)];
            var before = Named(donors[^1]);
            Assert.Equal(before.Select(n => names.GetValueOrDefault(n, n)), Named(copy));
            Assert.Equal(donorName == "biff", before.Count == 0);
            Assert.All(Named(copy), n => Assert.Contains(n, ownLiveries));
            // The same port again gives the same names.
            var again = new Dictionary<uint, uint>();
            var second = (byte[])file.Clone();
            Gta6VehicleMetadata.NameItems(second, fileFlags, name, again);
            Assert.Equal(own, second);
            Assert.Equal(copyData, Gta6VehicleInfo.Copy(info, flags, donorName, name, new Dictionary<uint, uint>(), again).Data);
        }
        var stock = metadata.Entries.Where(e => e.IsResource).Select(e => Gta6Pso.LoadResource(metadata.Extract(e), e.ResourceFlags!.Value));
        Assert.DoesNotContain(Gta6VehicleInstallCheck.SharedNames(addons, stock), p => !p.Contains($"{Gta6VehicleMetadata.VariationType:X8}", StringComparison.Ordinal));
        // Copies that kept the names are what mods-check reports, with the game's and with each other's.
        var problems = Gta6VehicleInstallCheck.SharedNames(kept, donors);
        Assert.Contains(problems, p => p.StartsWith("seadoo and the game share 31 names of type B07176AB", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("seadoo2 and seadoo share 31 names of type B07176AB", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("flatbed3 and the game share", StringComparison.Ordinal) && p.Contains("0CAEF606", StringComparison.Ordinal));
    }

    [Gta6DataFact]
    public void AnAddonsSlotsAreListedWhereItsDonorsAre()
    {
        // common_vehicle lists the cars' paint and livery slots by name: renamed slots are listed beside the donor's, or the addon would lose them there.
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        var (common, commonFlags, _, _) = Gta6VehicleMetadata.Extract(packs, keys, "common_vehicle");
        const uint listType = 0x3148B4B0;
        static List<(uint Name, List<uint> Mods)> Lists(Gta6Pso pso)
        {
            var member = pso.Struct(listType)!.Members.First(m => m.NameHash == GtaHash.Joaat("mods"));
            Assert.Equal(Gta6PsoType.AtArray32, member.Type);
            return [.. Items(pso).Where(i => i.Type == listType).Select(i =>
            {
                var header = pso.Block(i.Block)[(i.Offset + member.Offset)..];
                uint count = BinaryPrimitives.ReadUInt32LittleEndian(header);
                Assert.Equal(count, BinaryPrimitives.ReadUInt32LittleEndian(header[4..])); // the capacity, the count's in all of the game's
                var at = count == 0 ? default : pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(header[8..]))!.Value;
                return (i.Name, Enumerable.Range(0, (int)count).Select(n => BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(at.Block)[(at.Offset + n * 4)..])).ToList());
            })];
        }
        var slots = new List<IReadOnlyDictionary<uint, uint>>();
        foreach (var (donor, name) in new[] { ("contender", "sierra25"), ("comet7", "mb300sl"), ("comet7", "mb300sl2"), ("polmav", "as350") })
        {
            var (info, flags, _, _) = Gta6VehicleMetadata.Extract(packs, keys, $"{donor}/vehicleinfo");
            var names = new Dictionary<uint, uint>();
            Gta6VehicleInfo.Copy(info, flags, donor, name, new Dictionary<uint, uint>(), names);
            slots.Add(names);
        }
        var before = Lists(Gta6Pso.LoadResource(common, commonFlags));
        int Listed(IReadOnlyDictionary<uint, uint> names) => before.Sum(l => l.Mods.Count(names.ContainsKey));
        Assert.Equal([13, 38, 38, 0], slots.Select(Listed));

        var (data, dataFlags, added) = Gta6VehicleMetadata.ListSlots(common, commonFlags, slots)!.Value;

        Assert.Equal(13 + 38 + 38, added);
        var grown = Gta6Pso.LoadResource(data, dataFlags);
        var after = Lists(grown);
        Assert.Equal(before.Select(l => l.Name), after.Select(l => l.Name));
        foreach (var (was, now) in before.Zip(after))
        {
            Assert.Equal(was.Mods, now.Mods.Take(was.Mods.Count));
            // Every slot the donor offers, each addon on it offers too, and nothing else is new.
            Assert.Equal(slots.SelectMany(s => was.Mods.Where(s.ContainsKey).Select(m => s[m])).Order(), now.Mods.Skip(was.Mods.Count).Order());
        }
        // The rest is the game's: all that differs in the blocks' old bytes are the longer lists' counts and pointers.
        var original = Gta6Pso.LoadResource(common, commonFlags);
        int longer = before.Zip(after).Count(l => l.First.Mods.Count != l.Second.Mods.Count), changed = 0;
        Assert.InRange(longer, 1, 4);
        for (int block = 1; block <= original.Blocks.Count; block++)
        {
            var old = original.Block(block);
            var own = grown.Block(block);
            for (int i = 0; i < old.Length; i++)
                changed += old[i] == own[i] ? 0 : 1;
        }
        Assert.InRange(changed, longer, longer * 16);
        // No block lies across the two memory chunks the game loads the file into.
        var chunks = Rpf9Archive.ResourceChunks((long)(dataFlags & 0xFFFFFFF0));
        Assert.All(grown.Blocks, b => Assert.True(chunks.Count == 1 || b.Offset >= chunks[0] || b.Offset + b.Length <= chunks[0]));
        Assert.Null(Gta6VehicleMetadata.ListSlots(common, commonFlags, [slots[3]]));
    }

    // The model-info record's name (a string pointer at +8) and the block and offset it points to.
    static (Gta6PsoField Field, int Block, int Offset) ModelName(Gta6Pso pso)
    {
        var field = Gta6PsoFields.Of(pso).Single(f => f.Type == Gta6PsoType.StringPointer && f.Member.Owner.Hash == Gta6VehicleMetadata.ModelInfoType && f.Member.Offset == 8);
        var target = pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(pso.Block(field.Block)[field.At..]))!.Value;
        return (field, target.Block, target.Offset);
    }

    [Gta6DataFact]
    public void GrowingAResourceBlockKeepsEverythingTheResourceHeld()
    {
        // pmp700's vehicleinfo (system 0x21F40: memory chunks 0x20000 and 0x1F40) has no room between its data and its
        // schema; its name's block moves to the end with the new bytes after its own.
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        var (info, flags, _, _) = Gta6VehicleMetadata.Extract(packs, keys, "pmp700/vehicleinfo");
        var donor = Gta6Pso.LoadResource(info, flags);
        var (_, block, _) = ModelName(donor);
        byte[] added = [.. "s500w222"u8, 0];
        var (data, grownFlags, at) = Gta6Pso.AppendToResourceBlock(info, flags, block, added);

        long system = (long)(grownFlags & 0xFFFFFFF0);
        Assert.Equal(flags >> 32, grownFlags >> 32);
        Assert.Equal(flags & 0xF, grownFlags & 0xF);
        Assert.Equal(data.Length, system);
        Assert.True(system > info.Length);
        var grown = Gta6Pso.LoadResource(data, grownFlags);
        Assert.Equal(donor.Blocks.Count, grown.Blocks.Count);
        for (int b = 1; b <= donor.Blocks.Count; b++)
        {
            Assert.Equal(donor.Blocks[b - 1].TypeHash, grown.Blocks[b - 1].TypeHash);
            if (b != block)
            {
                Assert.Equal(donor.Blocks[b - 1], grown.Blocks[b - 1]);
                Assert.True(donor.Block(b).SequenceEqual(grown.Block(b)));
            }
        }
        // The block holds what it did, then the new bytes; it lies in one memory chunk, whose count the page map has.
        Assert.Equal(donor.Blocks[block - 1].Length, at);
        Assert.True(grown.Block(block)[..at].SequenceEqual(donor.Block(block)));
        Assert.True(grown.Block(block)[at..].SequenceEqual(added));
        var chunks = Rpf9Archive.ResourceChunks(system);
        var moved = grown.Blocks[block - 1];
        Assert.True(chunks.Count == 1 || moved.Offset >= chunks[0] || moved.Offset + moved.Length <= chunks[0]);
        long pageMap = (long)(BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(8)) & 0x0FFFFFFF);
        Assert.Equal(chunks.Count, data[pageMap + 8]);
        // Everything reads as it did.
        Assert.True(Gta6PsoXml.Write(donor, new Gta6PsoNames()).Xml.AsSpan().SequenceEqual(Gta6PsoXml.Write(grown, new Gta6PsoNames()).Xml));
    }

    [Gta6DataFact]
    public void CopiedVehicleinfoTakesANameLongerThanItsDonors()
    {
        // s500w222 on pmp700 once failed: the donor's name was overwritten in place and couldn't grow (2026-12-15).
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        var (info, flags, _, _) = Gta6VehicleMetadata.Extract(packs, keys, "pmp700/vehicleinfo");
        var donor = Gta6Pso.LoadResource(info, flags);
        var (_, donorBlock, donorOffset) = ModelName(donor);
        foreach (string name in new[] { "s500w222", "2015polstang" })
        {
            var log = new List<string>();
            var (data, copyFlags) = Gta6VehicleInfo.Copy(info, flags, "pmp700", name, new Dictionary<uint, uint>(), log: log);
            Assert.NotEqual(flags, copyFlags);
            var copy = Gta6Pso.LoadResource(data, copyFlags);
            var (field, block, _) = ModelName(copy);
            Assert.Equal(name, copy.PointedString(BinaryPrimitives.ReadUInt64LittleEndian(copy.Block(field.Block)[field.At..])));
            Assert.Equal(donorBlock, block);

            // No string of the copy is the donor's name, nor points where it is.
            foreach (var f in Gta6PsoFields.Of(copy).Where(f => f.Type == Gta6PsoType.StringPointer))
            {
                ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(copy.Block(f.Block)[f.At..]);
                Assert.NotEqual("pmp700", copy.PointedString(pointer));
                Assert.NotEqual((donorBlock, donorOffset), copy.Resolve(pointer));
            }
            // The rest as the in-place copies have it: the same blocks (the name's longer by it), the same items.
            Assert.Equal(donor.Blocks.Count, copy.Blocks.Count);
            for (int b = 1; b <= donor.Blocks.Count; b++)
                Assert.Equal(donor.Blocks[b - 1].Length + (b == block ? name.Length + 1 : 0), copy.Blocks[b - 1].Length);
            Assert.Equal(Items(donor).Select(i => i.Type), Items(copy).Select(i => i.Type));
            Assert.Equal(Gta6PsoXml.Write(donor, new Gta6PsoNames()).Issues, Gta6PsoXml.Write(copy, new Gta6PsoNames()).Issues);
            Assert.Contains(log, l => l.Contains("items renamed"));
        }
    }

    [Fact]
    public void DoubleSidedTurnsOpenPiecesRoundAndLeavesClosedOnes()
    {
        // An open sheet (two triangles) and a closed tetrahedron in one part: only the sheet gets back faces.
        Vector3[] positions = [new(0, 0, 0), new(1, 0, 0), new(1, 1, 0), new(0, 1, 0), new(5, 0, 0), new(6, 0, 0), new(5, 1, 0), new(5, 0, 1)];
        int[] indices = [0, 1, 2, 0, 2, 3, 4, 6, 5, 4, 5, 7, 5, 6, 7, 6, 4, 7];
        var part = new Gta6VehiclePart("bodyshell", "x", "m", "vehicle_paint1.sps", "", positions, [.. positions.Select(_ => Vector3.UnitZ)],
            new Vector2[positions.Length], indices);
        var doubled = Gta6VehicleBody.DoubleSided(part);
        Assert.Equal(indices.Length + 6, doubled.Indices.Length);
        Assert.Equal(positions.Length + 4, doubled.Positions.Length);
        // The sheet's first face, corners turned round.
        Assert.Equal([positions[0], positions[2], positions[1]], doubled.Indices[indices.Length..(indices.Length + 3)].Select(i => doubled.Positions[i]));
        Assert.All(doubled.Normals[positions.Length..], n => Assert.Equal(-Vector3.UnitZ, n));
    }

    [Fact]
    public void NearestGridFindsTheNearestPointOfFlatLineAndSolidSets()
    {
        var random = new Random(7);
        Vector3 Next(float x, float y, float z) => new((float)random.NextDouble() * x, (float)random.NextDouble() * y, (float)random.NextDouble() * z);
        foreach (var (x, y, z) in new[] { (1f, 1f, 0f), (2f, 0f, 0f), (1f, 1f, 1f) })
        {
            Vector3[] points = [.. Enumerable.Range(0, 500).Select(_ => Next(x, y, z))];
            var grid = new Gta6PedPartConverter.NearestGrid(points);
            for (int q = 0; q < 200; q++)
            {
                // Near the set and up to 3 m from it.
                var query = Next(x, y, z) + (q % 2 == 0 ? Vector3.Zero : Next(3, 3, 3) - new Vector3(1.5f));
                float best = points.Min(p => Vector3.DistanceSquared(p, query));
                Assert.Equal(best, Vector3.DistanceSquared(points[grid.Nearest(query)], query));
            }
        }
    }

    // A unit cube's twelve triangles, wound outward.
    static (Vector3[] Points, List<(int A, int B, int C)> Triangles) Cube(Vector3 low, Vector3 high)
    {
        Vector3[] points = [.. Enumerable.Range(0, 8).Select(i => new Vector3((i & 1) == 0 ? low.X : high.X, (i & 2) == 0 ? low.Y : high.Y, (i & 4) == 0 ? low.Z : high.Z))];
        int[][] faces = [[0, 2, 3, 1], [4, 5, 7, 6], [0, 1, 5, 4], [2, 6, 7, 3], [0, 4, 6, 2], [1, 3, 7, 5]];
        var triangles = new List<(int A, int B, int C)>();
        foreach (var f in faces)
        {
            triangles.Add((f[0], f[1], f[2]));
            triangles.Add((f[0], f[2], f[3]));
        }
        return (points, triangles);
    }

    [Fact]
    public void CollisionEdgeAnglesAreTheConvexAngleIn255thsOfHalfATurn()
    {
        // A box's edges: 90 degrees (127) between its faces, 0 across each face's diagonal (flat), 255 with no neighbour.
        var (points, triangles) = Cube(Vector3.Zero, Vector3.One);
        var neighbours = Gta6VehicleCollision.Neighbours(triangles);
        Assert.DoesNotContain(-1, neighbours);
        var rows = new byte[triangles.Count * 16];
        for (int t = 0; t < triangles.Count; t++)
        {
            var (a, b, c) = triangles[t];
            BinaryPrimitives.WriteUInt16LittleEndian(rows.AsSpan(t * 16 + 4), (ushort)a);
            BinaryPrimitives.WriteUInt16LittleEndian(rows.AsSpan(t * 16 + 6), (ushort)b);
            BinaryPrimitives.WriteUInt16LittleEndian(rows.AsSpan(t * 16 + 8), (ushort)c);
            for (int e = 0; e < 3; e++)
                BinaryPrimitives.WriteInt16LittleEndian(rows.AsSpan(t * 16 + 10 + e * 2), (short)neighbours[t * 3 + e]);
        }
        Gta6VehicleCollision.EdgeAngles(rows, points);
        var angles = Enumerable.Range(0, triangles.Count).SelectMany(t => rows.Skip(t * 16).Take(3)).ToList();
        Assert.Equal(24, angles.Count(a => a == 127));
        Assert.Equal(12, angles.Count(a => a == 0));
        BinaryPrimitives.WriteInt16LittleEndian(rows.AsSpan(10), -1);
        Gta6VehicleCollision.EdgeAngles(rows, points);
        Assert.Equal(255, rows[0]);
    }

    [Fact]
    public void CollisionCoverageFindsABoundNoPieceIsNear()
    {
        // A bed floor 1.6 x 2 m: under a piece lying on it, covered; with the only piece a metre away, all a hole.
        var (floor, floorTriangles) = Cube(new Vector3(-0.8f, -3, -0.84f), new Vector3(0.8f, -1, -0.39f));
        var mesh = new Gta6CollisionMesh("chassis.col.003", "chassis", floor, [.. floorTriangles.SelectMany(t => new[] { t.A, t.B, t.C })]);
        List<(Vector3 A, Vector3 B, Vector3 C)> Piece(Vector3 low, Vector3 high)
        {
            var (p, t) = Cube(low, high);
            return [.. t.Select(x => (p[x.A], p[x.B], p[x.C]))];
        }
        var covered = Gta6VehicleCollision.Uncovered(mesh, [Piece(new Vector3(-0.82f, -3.02f, -0.86f), new Vector3(0.82f, -0.98f, -0.37f))], false);
        Assert.True(covered.Area > 9);
        Assert.Equal(0, covered.Uncovered, 0.01f);
        var far = Gta6VehicleCollision.Uncovered(mesh, [Piece(new Vector3(-1, 0, -1), new Vector3(1, 2, 1))], false);
        Assert.Equal(far.Area, far.Uncovered, 0.01f);
        Assert.Equal(far.Area, far.Hole, 0.01f);
    }

    [Fact]
    public void CollisionPiecesInsideTheBodyKeepTheirShapeAndPanelsSnapToTheFirstSurfaceOut()
    {
        // The engine, radiator and seats keep the donor's shape; the hull and the outside panels go onto the model's.
        Assert.Equal(Gta6VehicleCollision.Role.Inside, Gta6VehicleCollision.RoleOf(new("engineblock", false)));
        Assert.Equal(Gta6VehicleCollision.Role.Inside, Gta6VehicleCollision.RoleOf(new("radiator", false)));
        Assert.Equal(Gta6VehicleCollision.Role.Inside, Gta6VehicleCollision.RoleOf(new("seat_base_lf", false)));
        Assert.Equal(Gta6VehicleCollision.Role.Panel, Gta6VehicleCollision.RoleOf(new("bonnet", false)));
        Assert.Equal(Gta6VehicleCollision.Role.Panel, Gta6VehicleCollision.RoleOf(new("door_dside_f", false)));
        Assert.Equal(Gta6VehicleCollision.Role.Hull, Gta6VehicleCollision.RoleOf(new("anything", false, Root: true)));
        // A bonnet's top at z 0.28 under the model's bonnet at 0.30, its windscreen at 0.55 and an inner surface at 0.20:
        // the first surface out (0.30), not the outermost (0.55) nor the nearer one behind.
        List<(Vector3 A, Vector3 B, Vector3 C)> Plane(float z) => [(new(-1, -1, z), new(1, -1, z), new(0, 2, z))];
        var surfaces = Plane(0.30f).Concat(Plane(0.55f)).Concat(Plane(0.20f)).ToList();
        Assert.Equal(0.02f, Gta6VehicleCollision.NearestAlong(new Vector3(0, 0, 0.28f), Vector3.UnitZ, surfaces, 0.3f)!.Value, 0.001f);
        Assert.Equal(-0.08f, Gta6VehicleCollision.NearestAlong(new Vector3(0, 0, 0.28f), Vector3.UnitZ, Plane(0.20f), 0.3f)!.Value, 0.001f);
        Assert.Null(Gta6VehicleCollision.NearestAlong(new Vector3(0, 0, 0.28f), Vector3.UnitZ, Plane(0.80f), 0.3f));
    }

    [Fact]
    public void ACanopyOpensUpAsTheModelsDoes()
    {
        var up = Vector3.UnitX;
        // lazer's canopy bone stands square and turns about +x; the F-22's stands half round about z and turns about its -x.
        Vector3[] raptor = [-Vector3.UnitX, -Vector3.UnitY, Vector3.UnitZ];
        Assert.False(Gta6VehicleBody.AboutUpright(up, raptor));
        var turn = Gta6VehicleBody.DoorTurn(Matrix4x4.Identity, up, up, false, out bool upright);
        Assert.False(upright);
        Assert.True(Vector3.Distance(up, Vector3.Transform(up, turn)) < 1e-4f);
        Assert.True(Vector3.Distance(Vector3.UnitZ, Vector3.Transform(Vector3.UnitZ, turn)) < 1e-4f);

        // A canopy opening the other way takes its axis along, about its own z.
        turn = Gta6VehicleBody.DoorTurn(Matrix4x4.Identity, up, -up, false, out _);
        Assert.True(Vector3.Distance(-up, Vector3.Transform(up, turn)) < 1e-4f);

        // A gullwing on a car's swinging door is still turned onto the model's axis reversed.
        var wing = Vector3.UnitY;
        Assert.True(Gta6VehicleBody.AboutUpright(wing, [Vector3.UnitX, -Vector3.UnitZ, Vector3.UnitY]));
        Assert.True(Gta6VehicleBody.AboutUpright(wing, null));
        turn = Gta6VehicleBody.DoorTurn(Matrix4x4.Identity, -Vector3.UnitZ, wing, true, out upright);
        Assert.True(upright);
        Assert.True(Vector3.Distance(-wing, Vector3.Transform(-Vector3.UnitZ, turn)) < 1e-4f);
    }

    // Two squares side by side, the left on the map's left half and the right on its right half.
    static Gta6VehiclePart TwoSquares(string kind) => new("bodyshell", "body", "skin", "vehicle_paint3.sps", "PRIMARY",
        [new(0, 0, 0), new(1, 0, 0), new(1, 1, 0), new(0, 1, 0), new(1, 0, 0), new(2, 0, 0), new(2, 1, 0), new(1, 1, 0)], [.. Enumerable.Repeat(Vector3.UnitZ, 8)],
        [new(0.1f, 0.1f), new(0.4f, 0.1f), new(0.4f, 0.9f), new(0.1f, 0.9f), new(0.6f, 0.1f), new(0.9f, 0.1f), new(0.9f, 0.9f), new(0.6f, 0.9f)],
        [0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7], kind);

    // A map 8 pixels square: its left half in one colour (BGRA), its right half in another.
    static byte[] Halves(byte[] left, byte[] right) => [.. Enumerable.Range(0, 64).SelectMany(i => i % 8 < 4 ? left : right)];

    static readonly Gta6VehiclePaint[] SomePaints =
        [new(0xA1, new(0.9f, 0.63f, 0.09f), true), new(0xA2, new(0.18f, 0.43f, 0.32f), true), new(0xA3, new(0.94f, 0.94f, 0.94f), true), new(0xA4, new(0.05f, 0.05f, 0.05f), true)];

    /// <summary>The flatbed's middle body took 29648098, which draws a few of the donor's body faces, and lost its textured parts from 15 to 30 m.</summary>
    [Fact]
    public void TexturedPartsTakeTheGamesOwnTexturedProgram()
    {
        var other = new Gta6VehicleBody.TexturedCandidate(7, 0x29648098, Opaque: true, Dials: false, Inside: 0, Body: 40);
        var own = new Gta6VehicleBody.TexturedCandidate(14, Gta6VehicleBody.TexturedProgram, Opaque: true, Dials: false, Inside: 0, Body: 0);
        Assert.Equal(14, Gta6VehicleBody.BestTextured([other, own], isFarBody: false));
        Assert.Equal(7, Gta6VehicleBody.BestTextured([other], isFarBody: false));
        // A far body's shows with either (the 747's far livery).
        Assert.Equal(7, Gta6VehicleBody.BestTextured([other, own], isFarBody: true));
        Assert.Equal(-1, Gta6VehicleBody.BestTextured([], isFarBody: false));
        // The live dials' shader and one of a later pass still come last, and among the program's own the inside decides.
        Assert.Equal(7, Gta6VehicleBody.BestTextured([own with { Dials = true }, other], isFarBody: false));
        Assert.Equal(7, Gta6VehicleBody.BestTextured([own with { Opaque = false }, other], isFarBody: false));
        Assert.Equal(11, Gta6VehicleBody.BestTextured([own, own with { Shader = 11, Inside = 5 }], isFarBody: false));
    }

    /// <summary>The Ferrari's two rear indicators, drawn with 29648098 in its middle body alone, cost that body its textured parts.</summary>
    [Fact]
    public void AMiddleBodysLampsTakeTheOtherTexturedProgramOnlyWithTheCloseBody()
    {
        const uint Lamps = 0x03B27476, Textured = Gta6VehicleBody.LampTexturedProgram;
        Gta6VehicleBody.LampCandidate[] rear = [new(4, Lamps, 20), new(6, Textured, 60)];
        // In both bodies (the Mustang, the AMG One): as the donor draws the bone. The close and the far body aren't told.
        Assert.Equal(6, Gta6VehicleBody.BestLamp(rear, new HashSet<uint> { Lamps, Textured }));
        Assert.Equal(6, Gta6VehicleBody.BestLamp(rear, null));
        // In the middle body only: the next one, or none (the lamps' own shader then).
        Assert.Equal(4, Gta6VehicleBody.BestLamp(rear, new HashSet<uint> { Lamps }));
        Assert.Equal(-1, Gta6VehicleBody.BestLamp([rear[1]], new HashSet<uint> { Lamps }));
        Assert.Equal(-1, Gta6VehicleBody.BestLamp([rear[1]], new HashSet<uint>()));
        // In neither: nothing changes.
        Assert.Equal(4, Gta6VehicleBody.BestLamp([rear[0], new(9, Lamps, 5)], new HashSet<uint> { Lamps }));
    }

    // The school bus's yellow on a far body without a shader for its colour map (2026-12-22).
    [Fact]
    public void ATexturedPartTakesThePalettesNearestPaints()
    {
        var textures = new Gta6VehicleTextures("test", Halves([20, 160, 230, 255], [240, 240, 240, 255]), 8, 8);
        var part = TwoSquares(Gta6VehiclePart.Textured);
        var colours = Gta6VehicleColours.Of([part], textures, SomePaints, [240, 238, 236])!;

        var pieces = colours.Split([Gta6VehicleColours.InPlain(part, textures)], [Gta6VehicleColours.InPlain(part, textures)], textures, 0);

        Assert.Equal(2, pieces.Count);
        Assert.All(pieces, piece => Assert.Equal((Gta6VehiclePart.Paint, 6, 4), (piece.Category, piece.Indices.Length, piece.Positions.Length)));
        Assert.Equal(0xA1u, colours.Used[pieces.Single(piece => piece.Positions.All(p => p.X <= 1)).ColourId]);
        Assert.Equal(0xA3u, colours.Used[pieces.Single(piece => piece.Positions.All(p => p.X >= 1)).ColourId]);
        Assert.Equal([238, 240], colours.Used.Keys.Order());
    }

    // The bus's yellow stood on F4, a lamp's number, and was drawn grey (2026-12-23).
    [Fact]
    public void PaintsStayOffTheLampsMaterialIds()
    {
        var table = new Gta6VehicleMaterialTable([.. Enumerable.Repeat(GtaHash.Joaat("black"), 256)], new bool[256], new bool[256]);
        table.Materials[0xEA] = 1;
        table.Cabin[0xE9] = true;

        var free = Gta6VehicleColours.FreeIds(table, new HashSet<int> { 0xEB });

        Assert.Equal([0xEC, 0xE8, 0xE7], free.Take(3));
        Assert.Null(Gta6VehicleSelfCheck.Paints(new Dictionary<int, uint> { [0xEC] = 1 }));
        Assert.Contains("(ED, F4)", Gta6VehicleSelfCheck.Paints(new Dictionary<int, uint> { [0xF4] = 1, [0xEC] = 1, [0xED] = 1 }));
    }

    [Fact]
    public void WithTooFewFreeIdsTheNearestColourIsTakenAndSaid()
    {
        var textures = new Gta6VehicleTextures("test", Halves([20, 160, 230, 255], [240, 240, 240, 255]), 8, 8);
        var part = TwoSquares(Gta6VehiclePart.Textured);

        var one = Gta6VehicleColours.Of([part], textures, SomePaints, [236])!;
        one.Split([Gta6VehicleColours.InPlain(part, textures)], [Gta6VehicleColours.InPlain(part, textures)], textures, 0);

        Assert.True(one.RanOut);
        Assert.Equal([236], one.Used.Keys);
        Assert.False(Gta6VehicleColours.Of([part], textures, SomePaints, [236, 235, 234])!.RanOut);
    }

    [Fact]
    public void ALiveryColoursThePaintItCoversAndLeavesTheRest()
    {
        var textures = new Gta6VehicleTextures("test", new byte[256], 8, 8) { Decals = (Halves([81, 110, 45, 255], [0, 0, 0, 0]), 8, 8) };
        var paint = TwoSquares(Gta6VehiclePart.Paint);
        var livery = TwoSquares(Gta6VehiclePart.Decal) with { Livery = "biff_sign" };
        var colours = Gta6VehicleColours.Of([paint, livery], textures, SomePaints, [240])!;

        var painted = Gta6VehicleColours.PaintInLiveries([paint, livery])[0];
        var pieces = colours.Split([painted], [painted], textures, 0);

        Assert.Equal((Gta6VehiclePart.Paint, false), (painted.Category, painted.IsLivery));
        Assert.Equal([-1, 240], pieces.Select(piece => piece.ColourId));
        Assert.All(pieces[0].Positions, p => Assert.True(p.X >= 1));
        Assert.Equal("PRIMARY", pieces[0].Layer);
        Assert.Equal(0xA2u, colours.Used[240]);
        Assert.Null(Gta6VehicleColours.Of([paint], textures, SomePaints, [240]));
    }

    // A flat panel whose corners kept a bevel's slant (the Sierra's doors at 90 m, 2026-12-22), and a sharp fold beside it.
    [Fact]
    public void ASimplifiedPanelIsShadedByItsOwnFaces()
    {
        var slanted = Vector3.Normalize(new Vector3(1, 0, 1));
        var slight = Vector3.Normalize(new Vector3(0.1f, 0, 1));
        var part = new Gta6VehiclePart("door", "door", "", "", "", [new(0, 0, 0), new(1, 0, 0), new(1, 1, 0), new(0, 1, 0), new(1, 0, -1), new(1, 1, -1)],
            [slight, slanted, slanted, slanted, Vector3.UnitX, Vector3.UnitX], new Vector2[6], [0, 1, 2, 0, 2, 3, 1, 4, 5, 1, 5, 2]);

        var shaded = Gta6VehicleFarBody.Shaded(part);

        Assert.Equal(part.Indices.Select(i => part.Positions[i]), shaded.Indices.Select(i => shaded.Positions[i]));
        Assert.Equal(slight, shaded.Normals[shaded.Indices[0]]);
        Assert.All(shaded.Indices.Skip(1).Take(5).Where(i => shaded.Positions[i] != Vector3.Zero), i => Assert.Equal(Vector3.UnitZ, shaded.Normals[i]));
        Assert.All(shaded.Indices.Skip(6), i => Assert.Equal(Vector3.UnitX, shaded.Normals[i]));
        Assert.Equal(8, shaded.Positions.Length);
    }

    // A closed box with a second one a centimetre inside it (a door's inner skin), and one behind a pane.
    [Fact]
    public void AFarLevelLeavesOutWhatNeverShows()
    {
        static Gta6VehiclePart Cube(string name, float half, float x, string kind)
        {
            Vector3[] corners = [.. Enumerable.Range(0, 8).Select(i => new Vector3(x + ((i & 1) == 0 ? -half : half), (i & 2) == 0 ? -half : half, (i & 4) == 0 ? -half : half))];
            return new(name, name, "", "", "", corners, [.. corners.Select(Vector3.Normalize)], new Vector2[8],
                [0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5], kind);
        }

        var left = Gta6VehicleFarBody.OnlySeen([Cube("outer", 1, 0, Gta6VehiclePart.Paint), Cube("inner", 0.9f, 0, Gta6VehiclePart.Trim),
            Cube("pane", 1, 4, Gta6VehiclePart.Glass), Cube("seat", 0.9f, 4, Gta6VehiclePart.Trim)]);

        Assert.Equal([36, 0, 36, 36], left.Select(part => part.Indices.Length));
    }

    // The top of the BMW's rear wheel arch (2026-12-24): hidden from the side, the end and above, in sight between them.
    [Fact]
    public void AFarLevelKeepsWhatShowsBetweenTheSidesAndTheEnds()
    {
        static Gta6VehiclePart Quad(string name, Vector3 middle, Vector3 across, Vector3 up) => new(name, name, "", "", "",
            [middle - across - up, middle + across - up, middle + across + up, middle - across + up], new Vector3[4], new Vector2[4], [0, 1, 2, 0, 2, 3], Gta6VehiclePart.Paint);
        static int Left(float wall) => Gta6VehicleFarBody.OnlySeen([Quad("arch", Vector3.Zero, new(0.2f, -0.2f, 0), new(0, 0, 0.2f)),
            Quad("roof", new(0, 0, 1), new(3, 0, 0), new(0, 3, 0)), Quad("side", new(2, 0, 0), new(0, wall, 0), Vector3.UnitZ), Quad("end", new(0, 2, 0), new(wall, 0, 0), Vector3.UnitZ),
            Quad("other side", new(-2, 0, 0), new(0, 3, 0), Vector3.UnitZ), Quad("other end", new(0, -2, 0), new(3, 0, 0), Vector3.UnitZ)])[0].Indices.Length;

        Assert.Equal(6, Left(1));
        Assert.Equal(0, Left(3));
    }

    // The 747's cabin side: panels with a window opening each, and a centimetre behind them panes under every panel, only some
    // of them at an opening, and the cabin wall behind those. A pane behind another pane stays.
    [Theory]
    [InlineData(Gta6VehiclePart.Glass)]
    [InlineData(Gta6VehiclePart.Light)]
    [InlineData(Gta6VehiclePart.Lens)]
    public void AFarLevelLeavesOutGlassAndLampsBehindPanels(string kind)
    {
        static Gta6VehiclePart Sheet(string of, float x, params (float Y, float Z, float Width, float Height)[] boxes)
        {
            Vector3[] at = [.. boxes.SelectMany(b => new Vector3[] { new(x, b.Y, b.Z), new(x, b.Y + b.Width, b.Z), new(x, b.Y + b.Width, b.Z + b.Height), new(x, b.Y, b.Z + b.Height) })];
            return new("chassis", of, "", "", "", at, [.. at.Select(_ => Vector3.UnitX)], new Vector2[at.Length],
                [.. Enumerable.Range(0, boxes.Length).SelectMany(q => new[] { q * 4, q * 4 + 1, q * 4 + 2, q * 4, q * 4 + 2, q * 4 + 3 })], of);
        }
        // (An opening from 4 to 4.3 along and 0.4 to 0.8 up.)
        (float, float, float, float)[] round = [(0, 0, 4, 1.2f), (4.3f, 0, 4, 1.2f), (4, 0, 0.3f, 0.4f), (4, 0.8f, 0.3f, 0.4f)];
        var (near, far) = (Sheet(Gta6VehiclePart.Paint, 1, round), Sheet(Gta6VehiclePart.Paint, 0.98f, round));
        var panes = Sheet(kind, 0.99f, (1, 0.4f, 0.3f, 0.4f), (2, 0.4f, 0.3f, 0.4f), (3.98f, 0.38f, 0.34f, 0.44f));
        var second = Sheet(Gta6VehiclePart.Glass, 0.985f, (4, 0.4f, 0.3f, 0.4f));

        var left = Gta6VehicleFarBody.WithoutCovered([near, far, panes, second]);

        Assert.Equal([24, 24, 6, 6], left.Select(part => part.Indices.Length));
        Assert.All(left[2].Indices, i => Assert.InRange(left[2].Positions[i].Y, 3.9f, 4.4f));
    }

    // The Sierra's indicators: a cover 2 mm over the lamp, in two halves with a gap of 4 mm. The lamp doesn't count as showing.
    [Fact]
    public void ALampBehindACoverWithAGapIsLeftOut()
    {
        static Gta6VehiclePart Sheet(string of, float x, params (float Low, float High)[] halves)
        {
            Vector3[] at = [.. halves.SelectMany(h => new Vector3[] { new(x, 0, h.Low), new(x, 0.3f, h.Low), new(x, 0.3f, h.High), new(x, 0, h.High) })];
            return new("bodyshell", of, "", "", "", at, [.. at.Select(_ => Vector3.UnitX)], new Vector2[at.Length],
                [.. Enumerable.Range(0, halves.Length).SelectMany(q => new[] { q * 4, q * 4 + 1, q * 4 + 2, q * 4, q * 4 + 2, q * 4 + 3 })], of);
        }
        var cover = Sheet(Gta6VehiclePart.Textured, 1, (0, 0.148f), (0.152f, 0.3f));
        var (lamp, back) = (Sheet(Gta6VehiclePart.Light, 0.998f, (0, 0.3f)), Sheet(Gta6VehiclePart.Paint, 0.99f, (0, 0.3f)));

        var left = Gta6VehicleFarBody.WithoutCovered([cover, lamp, back]);

        Assert.Equal([12, 0, 6], left.Select(part => part.Indices.Length));
    }

    [Fact]
    public void WhatIsDrawnGoesIntoTheModelGivenForIt()
    {
        // Three models of 3, 2 and 3 geometries; the first has one empty. Two of the four drawn elsewhere take empty places
        // or are added, and the others' order stays.
        int[] model = [0, 0, 0, 1, 1, 2, 2, 2];
        var result = Gta6VehicleBody.SortIntoParts(model, [true, false, true, true, false, true, true, false], new int[8], 3);
        Assert.Equal([0, 3, 2, 5, 6], result[0]);
        Assert.Equal([1, 4], result[1]);
        Assert.Equal([7], result[2]);
        Assert.Equal(Enumerable.Range(0, 8), result.SelectMany(r => r).Order());
    }

    [Fact]
    public void ABreakableModelKeepsItsOwnAndNoneIsLeftWithoutAGeometry()
    {
        int[] model = [0, 1, 1, 2];
        var result = Gta6VehicleBody.SortIntoParts(model, [true, true, false, true], [0, 1, 1, 0], 3);
        Assert.Equal([0], result[0]);
        Assert.Equal([1, 2], result[1]);
        Assert.Equal([3], result[2]);
        // What overflowed into another model comes home, into the empty geometry or added.
        result = Gta6VehicleBody.SortIntoParts([0, 0, 0, 1, 1], [true, true, true, true, false], [0, 1, 1, 1, 0], 2);
        Assert.Equal([0, 4], result[0]);
        Assert.Equal([3, 1, 2], result[1]);
    }

    [Fact]
    public void ARoleGoesToTheSameModelInEveryBody()
    {
        Assert.Equal([2, 1, 0, 0, 0], new[] { Gta6VehiclePart.Textured, Gta6VehiclePart.Trim, Gta6VehiclePart.Paint, Gta6VehiclePart.Light, "glass" }.Select(role => Gta6VehicleBody.HomePart(role, 3)));
        Assert.Equal([1, 1, 0], new[] { Gta6VehiclePart.Textured, Gta6VehiclePart.Trim, Gta6VehiclePart.Paint }.Select(role => Gta6VehicleBody.HomePart(role, 2)));
        Assert.Equal([0, 0], new[] { Gta6VehiclePart.Textured, Gta6VehiclePart.Trim }.Select(role => Gta6VehicleBody.HomePart(role, 1)));
    }

    [Fact]
    public void AModelWithoutARoleGetsTheLargestOpaqueOne()
    {
        static Dictionary<string, int> Homes(int[] breakable, int donorTextured, params (string Role, int Triangles)[] roles) =>
            Gta6VehicleBody.RoleHomes(roles.ToDictionary(r => r.Role, r => r.Triangles), 3, breakable.ToHashSet(), donorTextured);
        const string Glass = Gta6VehiclePart.Glass, Paint = Gta6VehiclePart.Paint, Trim = Gta6VehiclePart.Trim, Textured = Gta6VehiclePart.Textured, Tiled = Gta6VehiclePart.Tiled;
        var homes = Homes([], 0, (Glass, 90), (Paint, 20), (Tiled, 30), (Trim, 5), (Textured, 50));
        Assert.Equal((0, 0, 0, 1, 2), (homes[Glass], homes[Paint], homes[Tiled], homes[Trim], homes[Textured]));
        // No trim (00f350d), and neither trim nor textured surfaces: glass stays.
        homes = Homes([], 0, (Glass, 90), (Paint, 20), (Tiled, 30), (Textured, 50));
        Assert.Equal((0, 0, 1, 2), (homes[Glass], homes[Paint], homes[Tiled], homes[Textured]));
        homes = Homes([], 0, (Glass, 90), (Paint, 20), (Tiled, 30));
        Assert.Equal((0, 2, 1), (homes[Glass], homes[Paint], homes[Tiled]));
        // An aircraft's breakable model is its own; its textured surfaces go to the donor's.
        homes = Homes([1], 2, (Glass, 9), (Trim, 40), (Textured, 50));
        Assert.Equal((0, 0, 2), (homes[Glass], homes[Trim], homes[Textured]));
        homes = Homes([1], 2, (Glass, 9), (Trim, 40), (Paint, 50));
        Assert.Equal((0, 0, 2), (homes[Glass], homes[Trim], homes[Paint]));
        // 18 geometries in the first (the Sierra): the smallest opaque role that is enough goes to the emptiest; 17 stay.
        homes = Homes([], 0, (Glass, 90), (Paint, 20), (Tiled, 30), (Trim, 5), (Textured, 50));
        Dictionary<string, int> Full(int glass) => Gta6VehicleBody.Relieved(homes, new Dictionary<string, int> { [Glass] = glass, [Paint] = 4, [Tiled] = 7, [Trim] = 1, [Textured] = 4 }, 3, new HashSet<int>());
        Assert.Equal((0, 1, 0, 1, 2), (Full(7)[Glass], Full(7)[Paint], Full(7)[Tiled], Full(7)[Trim], Full(7)[Textured]));
        Assert.Equal(homes, Full(6));
    }

    [Fact]
    public void AnOverfullOrEmptyPartIsNamed()
    {
        static List<(Vector3[], int[], int)> Body(params (int Drawn, int Empty)[] parts) =>
            [.. parts.SelectMany((p, part) => Enumerable.Repeat((new Vector3[] { new(0, 0, 0), new(1, 0, 0), new(0, 1, 0) }, new[] { 0, 1, 2 }, part), p.Drawn)
                .Concat(Enumerable.Repeat((new Vector3[3], new[] { 0, 1, 2 }, part), p.Empty)))];
        Assert.Empty(Gta6VehicleSelfCheck.PartSizes("italirsx_hi", true, Body((17, 0), (1, 7), (13, 0))));
        // kim4's close and middle body with everything in the first part (2026-12-23).
        Assert.Equal(3, Gta6VehicleSelfCheck.PartSizes("fr36_hi", true, Body((22, 0), (0, 8), (0, 10))).Count);
        Assert.Single(Gta6VehicleSelfCheck.PartSizes("fr36_mid", false, Body((18, 0), (0, 8), (0, 13))));
    }

    [Fact]
    public void ABoneRecordNamesTheRootAndItsBones()
    {
        var record = Gta6VehicleBody.BoneRecord([9, 310]);
        Assert.Equal(0x90, record.Length);
        Assert.Equal((1, 2, 1 << 6), (record[0], record[1], record[38]));
        Assert.Equal(3, record.Count(b => b != 0));
    }

    [Fact]
    public void AModelThatGrowsGetsRoomForItsBoneRecords()
    {
        // The Sierra (2026-12-23): 311 bones, and more geometries in a model than the donor had there. Only their number was
        // written; the game read what lay behind the donor's records as bones and crashed (+4DA5B7D).
        const int Skeleton = 0x100, Model = 0x200, Models = 0x300, Records = 0x400, Placed = 0x800;
        byte[] Body()
        {
            var data = new byte[0x1000];
            void Pointer(int at, int to) => BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(at), 0x5000_0000UL | (uint)to);
            void Number(int at, int value) => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at), (ushort)value);
            Pointer(0x18, Skeleton);
            Number(Skeleton + 0x6C, 311);
            Pointer(0x50, Models);
            Pointer(Models, Models + 0x10);
            Number(Models + 8, 1);
            Number(Models + 10, 1);
            Pointer(Models + 0x10, Model);
            Number(Model + 0x10, 1);
            Number(Model + 0x12, 1);
            Number(Model + 0x14, 311);
            data[Model + 0x31] = 0x31;
            Number(Model + 0x36, 1);
            Pointer(Model + 0x28, Records);
            data[Records] = 1;
            data.AsSpan(Records + 0x90, 0x200).Fill(0xFF);
            return data;
        }
        static List<string> Past(byte[] data)
        {
            // (No geometry to read: only the records are looked at.)
            var read = data.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(read.AsSpan(Model + 0x10), 0);
            return Gta6VehicleBody.BoneRecordFaults(read, 0x1000, 0).Past;
        }
        var body = Body();
        Assert.Empty(Past(body));

        var numberOnly = Body();
        numberOnly[Model + 0x36] = 3;
        Assert.Equal(["level 0 part 0 geometry 1: bone 311, 312, 313, 314 of 311", "level 0 part 0 geometry 2: bone 311, 312, 313, 314 of 311"], Past(numberOnly));
        Assert.Contains("THE GAME CRASHES ON IT", Assert.Single(Gta6VehicleSelfCheck.BoneRecords("contender_hi", (Past(numberOnly), []))));

        long[] geometries = [0xA00, 0xB00, 0xC00];
        var records = new[] { Gta6VehicleBody.BoneRecord([5]), Gta6VehicleBody.BoneRecord([310]), Gta6VehicleBody.BoneRecord([]) };
        var appended = new List<(byte[] Bytes, Action<long> Placed)>();
        var patch = body.ToArray();
        Gta6VehicleBody.WriteModel(new Gta6Resource(body, 0x1000), patch, appended, Model, geometries, geometries.ToDictionary(g => g, _ => (ushort)0),
            geometries.ToDictionary(g => g, _ => (Vector3.Zero, Vector3.One)), records);
        var (bytes, placed) = Assert.Single(appended);
        Assert.Equal(records.SelectMany(r => r), bytes);
        bytes.CopyTo(patch, Placed);
        placed(Placed);
        Assert.Equal((3, 3, 3), (patch[Model + 0x10], patch[Model + 0x12], patch[Model + 0x36]));
        Assert.Empty(Past(patch));
        Assert.Equal(0x5000_0000UL | Placed, BinaryPrimitives.ReadUInt64LittleEndian(patch.AsSpan(Model + 0x28)));
    }

    [Fact]
    public void AGeometryWithoutItsProgramsInputsIsFound()
    {
        // The Ferrari's middle body (2026-12-24): its seat belts stood in a geometry of another program, without normals.
        const uint Textured = 0x5A693BBE;
        Assert.Empty(Gta6VehicleBody.InputsLacking(Textured, [0, 4, 20, 24, 25, 28, 29, 33]));
        Assert.Empty(Gta6VehicleBody.InputsLacking(Textured, [0, 4, 24, 25, 28, 29, 33]));
        Assert.Empty(Gta6VehicleBody.InputsLacking(0xBD71BDBF, [0, 16, 20, 24, 28]));
        Assert.Equal([4, 25, 29, 33], Gta6VehicleBody.InputsLacking(Textured, [0, 16, 20, 24, 28]));
        Assert.Empty(Gta6VehicleBody.InputsLacking(0x12345678, []));
        Assert.StartsWith(Gta6VehicleSelfCheck.Warning, Assert.Single(Gta6VehicleSelfCheck.Layouts("italirsx_mid", ["level 0 part 0 geometry 15: input 4 of program 5A693BBE"])));
        Assert.Empty(Gta6VehicleSelfCheck.Layouts("italirsx_mid", []));
    }

    [Gta6DataFact]
    public void TheGamesBodiesNameEveryBoneTheyAreDrawnOn()
    {
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        using var levels = Rpf9Archive.Open(Path.Combine(Gta6Folder, "levels.rpf"), keys, Rpf9Names.Shared());
        var wanted = new[] { "contender", "buffalo6", "bus2", "lazer" }.SelectMany(donor => new[] { "", "_mid", "_hi" }.Select(s => Rpf9Names.Hash(donor + s))).ToHashSet();
        int read = 0;
        foreach (string vehicleClass in Gta6VehicleDonors.Classes(levels))
        {
            using var archive = levels.OpenNested(levels.Entries.First(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(Gta6VehiclePort.NestedPath(vehicleClass))));
            foreach (var entry in archive.Entries.Where(e => e.IsResource && e.NameHash is { } hash && wanted.Contains(hash)))
            {
                var (past, lacking) = Gta6VehicleBody.BoneRecordFaults(archive.Extract(entry), entry.ResourceFlags!.Value, entry.Flags & 0xFF);
                Assert.Empty(past);
                Assert.Empty(lacking);
                Assert.Empty(Gta6VehicleBody.LayoutFaults(archive.Extract(entry), entry.ResourceFlags!.Value, entry.Flags & 0xFF));
                read++;
            }
        }
        Assert.Equal(wanted.Count, read);
    }

    [Fact]
    public void TheCheckMeasuresHowMuchSitsInTheSamePart()
    {
        static (Vector3[], int[], int) Square(float x, int part) =>
            ([new(x, 0, 0), new(x, 0.1f, 0), new(x, 0, 0.1f), new(x, 0.1f, 0.1f)], [0, 1, 2, 2, 1, 3], part);
        Assert.Equal(1f, Gta6VehicleSelfCheck.SamePart([Square(0.05f, 0), Square(1.05f, 2)], [Square(0.05f, 0), Square(1.05f, 2)]), 3);
        Assert.Equal(0.5f, Gta6VehicleSelfCheck.SamePart([Square(0.05f, 0), Square(1.05f, 2)], [Square(0.05f, 0), Square(1.05f, 0)]), 3);
        // Two parts in one place, the same in both bodies.
        Assert.Equal(1f, Gta6VehicleSelfCheck.SamePart([Square(0.05f, 0), Square(0.05f, 1)], [Square(0.05f, 0), Square(0.05f, 1)]), 3);
    }

    [Fact]
    public void AMissingCollisionIsAWarning()
    {
        Assert.Empty(Gta6VehicleSelfCheck.Collision(24));
        Assert.StartsWith("WARNING: Check: the model's collision could not be read", Assert.Single(Gta6VehicleSelfCheck.Collision(null)));
        Assert.StartsWith("WARNING: Check: the model has no collision", Assert.Single(Gta6VehicleSelfCheck.Collision(0)));
    }

    [Fact]
    public void TheSmallestTwoGeometriesOfOneKindAreJoinedFirst()
    {
        Assert.Equal((1, 3), Gta6VehicleBody.Smallest([("9 a", 59000, 100), ("9 a", 500, 100), ("7 a", 10, 10), ("9 a", 300, 100), (null, 1, 1), (null, 1, 1)]));
        Assert.Null(Gta6VehicleBody.Smallest([("9 a", 59000, 100), ("9 a", 59000, 100), ("7 a", 10, 10)]));
    }
}
