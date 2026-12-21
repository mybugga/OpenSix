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

    [Fact]
    public void LiveryLiesBetweenThePaintAndABadgeAndFacesItsNormals()
    {
        // A 6 cm painted square (its second face wound against its normals, as the police Mustang's left rear quarter is),
        // its livery (the same faces) and a 2 cm badge half a millimetre over the paint's first face.
        static Gta6VehiclePart Square(string material, string shader, float size, float z, int[] indices, string? kind) =>
            new("bodyshell", "o", material, shader, "", [new(0, 0, z), new(size, 0, z), new(size, size, z), new(0, size, z)],
                [.. Enumerable.Repeat(Vector3.UnitZ, 4)], new Vector2[4], indices, kind);
        var paint = Square("body [PRIMARY]", "vehicle_paint3.sps", 0.06f, 0, [0, 1, 2, 0, 3, 2], null);
        var livery = Square("body [PRIMARY]", "vehicle_paint3.sps", 0.06f, 0, [0, 1, 2, 0, 3, 2], Gta6VehiclePart.Decal) with { Livery = "car_sign_1" };
        var badge = Square("badge", "vehicle_badges.sps", 0.02f, 0.0005f, [0, 1, 2, 0, 2, 3], Gta6VehiclePart.Decal) with
        {
            Positions = [new(0.035f, 0.005f, 0.0005f), new(0.055f, 0.005f, 0.0005f), new(0.055f, 0.025f, 0.0005f), new(0.035f, 0.025f, 0.0005f)],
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
        var shared = Gta6VehicleMetadata.SharedNames(packs, keys);
        var bars = Gta6VehicleMetadata.LightBarMods(packs, keys);
        Assert.Contains(GtaHash.Joaat("cmn_siren_roofbar1_02"), bars);
        Assert.Contains(GtaHash.Joaat("cmn_siren_roofbar1_03"), bars);
        Assert.DoesNotContain(GtaHash.Joaat("cmn_siren_grill_bar1_01_x1"), bars);
        var (info, flags, _, _) = Gta6VehicleMetadata.Extract(packs, keys, "buffalo6/vehicleinfo");
        ulong[] mounts = [Rpf9Names.Hash("buffalo6_siren_roofbar1_mount_01"), Rpf9Names.Hash("buffalo6_siren_roofbar1_mount_02")];
        uint anchor = Gta6VehicleSirens.BoneHash("siren_roof_round_1");
        var (data, copyFlags) = Gta6VehicleInfo.Copy(info, flags, "buffalo6", "polstang", new Dictionary<uint, uint>(), shared,
            removeMods: Gta6VehicleMetadata.WheelMods(packs, keys), sirens: new Gta6SirenFit(mounts.ToHashSet(), anchor, bars));
        var copy = Gta6Pso.LoadResource(data, copyFlags);
        int attachAt = copy.Struct(Gta6VehicleInfo.PartType)!.Members.First(m => m.NameHash == 0x079BABA7).Offset;
        var kept = Items(copy).Where(i => i.Type == Gta6VehicleInfo.PartType
            && mounts.Contains(BinaryPrimitives.ReadUInt64LittleEndian(copy.Block(i.Block)[(i.Offset + 0x20)..]))).ToList();
        Assert.Equal(2, kept.Count);
        Assert.All(kept, p => Assert.Equal(anchor, BinaryPrimitives.ReadUInt32LittleEndian(copy.Block(p.Block)[(p.Offset + attachAt)..])));
        // Every config and preset fits a light bar (read back as XML: each item's text names one).
        var xml = System.Xml.Linq.XDocument.Parse(System.Text.Encoding.UTF8.GetString(Gta6PsoXml.Write(copy, new Gta6PsoNames()).Xml).TrimStart('﻿'));
        uint Hash(string text) => !text.StartsWith("0x", StringComparison.Ordinal) ? GtaHash.Joaat(text)
            : text.Length == 10 ? Convert.ToUInt32(text[2..], 16) : 0;
        foreach (uint type in new[] { Gta6VehicleInfo.ConfigType, Gta6VehicleInfo.PresetType })
        {
            var items = xml.Descendants("Item").Where(i => (string?)i.Attribute("type") == $"UNK_TYPE_0x{type:X8}").ToList();
            Assert.NotEmpty(items);
            Assert.Equal(Items(copy).Count(item => item.Type == type), items.Count);
            Assert.All(items, item => Assert.Contains(item.Descendants().Where(e => !e.HasElements && e.Value.Length > 0).Select(e => Hash(e.Value.Trim())), bars.Contains));
        }
    }

    [Gta6DataFact]
    public void CopiedVehicleinfoLosesEveryLoadAndKeepsOtherFields()
    {
        // biff's flatbed config names its load in 618C23A5 and its generators include common cargo generators (0x18DABBA6,
        // 0xC9AA6A2E): flatbed3 spawned loaded (2026-12-16). buffalo6's features name siren bars in single fields
        // (51AAB7C1 data): cleared, 2015polstang lost its rear plate. Loads go; other fields stay, and the log says so.
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        var shared = Gta6VehicleMetadata.SharedNames(packs, keys);
        var wheels = Gta6VehicleMetadata.WheelMods(packs, keys);
        var common = Gta6VehicleMetadata.CommonMods(packs, keys);
        Assert.Contains(0x18DABBA6u, common.CargoGenerators.Keys);
        Assert.Contains(0xC9AA6A2Eu, common.CargoGenerators.Keys);
        var cargo = common.SlotOf.Where(s => s.Value == Gta6VehicleInfo.CargoSlot).Select(s => s.Key).ToHashSet();
        foreach (var (donor, name) in new[] { ("biff", "flatbed3"), ("buffalo6", "polstang") })
        {
            var (info, flags, _, _) = Gta6VehicleMetadata.Extract(packs, keys, $"{donor}/vehicleinfo");
            var log = new List<string>();
            var (data, copyFlags) = Gta6VehicleInfo.Copy(info, flags, donor, name, new Dictionary<uint, uint>(), shared, log, wheels, common: common);
            var copy = Gta6Pso.LoadResource(data, copyFlags);
            var values = Formats.Gta6.Gta6PsoFields.Of(copy).Where(f => f.Type is Gta6PsoType.StringHash or Gta6PsoType.PartialStringHash)
                .Select(f => BinaryPrimitives.ReadUInt32LittleEndian(copy.Block(f.Block)[f.At..])).ToHashSet();
            Assert.DoesNotContain(values, v => cargo.Contains(v) || common.CargoGenerators.ContainsKey(v));
            Assert.Contains(log, l => l.Contains("strip:", StringComparison.Ordinal));
            if (donor == "buffalo6")
            {
                Assert.Contains(log, l => l.Contains("kept (not cargo)", StringComparison.Ordinal));
                Assert.Contains(0x17B64888u, values);
            }
        }
    }

    [Gta6DataFact]
    public void CopiedVehicleinfoHasASpecOfItsOwnWithTheAddonsName()
    {
        // contender's spec (F7A3BE22) is also a modType of the common data, which once kept its key: two specs under one
        // key, the donor's won, and sierra25's HUD read "Contender" (2026-12-15).
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        var (info, flags, _, _) = Gta6VehicleMetadata.Extract(packs, keys, "contender/vehicleinfo");
        var shared = Gta6VehicleMetadata.SharedNames(packs, keys);
        uint label = GtaHash.Joaat("sierra25");
        var donor = Gta6Pso.LoadResource(info, flags);
        var (copyData, copyFlags) = Gta6VehicleInfo.Copy(info, flags, "contender", "sierra25", new Dictionary<uint, uint>(), shared,
            nameLabel: label, makeLabel: GtaHash.Joaat("sierra25_make"));
        var copy = Gta6Pso.LoadResource(copyData, copyFlags);

        var donorSpec = Assert.Single(Items(donor), i => i.Type == Gta6VehicleInfo.SpecType);
        Assert.Contains(donorSpec.Name, shared);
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
    public void CopiedVehicleinfoRenamesEverySlotHoldingTheDonorsParts()
    {
        // contender's bed slot (CBC45BE8: contender_pickup, its bed and tailgate, and a rear bumper) is named in the common
        // data, so the copy once kept its name with no elements, and the game fitted contender's slot of that name: sierra25
        // opened contender's tailgate (2026-12-15). Every slot with parts of the donor's is the copy's own, under a new name.
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        var shared = Gta6VehicleMetadata.SharedNames(packs, keys);
        foreach (var (donorName, name) in new[] { ("contender", "sierra25"), ("zorrusso", "amgone") })
        {
            var (info, flags, _, _) = Gta6VehicleMetadata.Extract(packs, keys, $"{donorName}/vehicleinfo");
            var donor = Gta6Pso.LoadResource(info, flags);
            var partSlots = Gta6VehicleInfo.DonorPartSlots(donor, Rpf9Names.Hash(donorName));
            Assert.NotEmpty(partSlots);
            if (donorName == "contender")
                Assert.Contains(0xCBC45BE8u, partSlots.Intersect(shared));
            var (data, copyFlags) = Gta6VehicleInfo.Copy(info, flags, donorName, name, new Dictionary<uint, uint>(), shared);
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
        var shared = Gta6VehicleMetadata.SharedNames(packs, keys);
        var (info, flags, _, _) = Gta6VehicleMetadata.Extract(packs, keys, "pmp700/vehicleinfo");
        var donor = Gta6Pso.LoadResource(info, flags);
        var (_, donorBlock, donorOffset) = ModelName(donor);
        foreach (string name in new[] { "s500w222", "2015polstang" })
        {
            var log = new List<string>();
            var (data, copyFlags) = Gta6VehicleInfo.Copy(info, flags, "pmp700", name, new Dictionary<uint, uint>(), shared, log);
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
}
