using System.Numerics;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Tests;

public class Gta6ClothingPlaceTests
{
    // The surface of an upright elliptic tube, or of its front half, in patches.
    static List<Gta6ClothingPlace.Spot> Tube(Vector3 centre, float halfWide, float halfDeep, float tall, bool frontOnly = false,
        Gta6ClothingPlace.Look look = Gta6ClothingPlace.Look.Cloth)
    {
        const int around = 48, up = 12;
        var spots = new List<Gta6ClothingPlace.Spot>();
        for (int a = 0; a < around; a++)
        {
            var (sin, cos) = MathF.SinCos((a + 0.5f) * 2 * MathF.PI / around);
            if (frontOnly && sin > 0)
                continue;
            for (int u = 0; u < up; u++)
                spots.Add(new(centre + new Vector3(halfWide * cos, halfDeep * sin, tall * ((u + 0.5f) / up - 0.5f)),
                    MathF.PI * (halfWide + halfDeep) / around * tall / up, look));
        }
        return spots;
    }

    // Boxes and places as the garments of two mods have them (a man's and a woman's ped).
    [Theory]
    [InlineData("a watch", 0.51f, 0.03f, 0.05f, 0.04f, 0.04f, 0.06f, "watch", "bracelet")]
    [InlineData("a bracelet", -0.5f, 0.03f, 0.04f, 0.03f, 0.04f, 0.04f, "bracelet", "watch")]
    [InlineData("a man's glasses", 0, -0.02f, 0.735f, 0.08f, 0.085f, 0.05f, "glasses", null)]
    [InlineData("a woman's glasses", 0, -0.035f, 0.665f, 0.08f, 0.07f, 0.05f, "glasses", null)]
    [InlineData("a cap", 0, 0, 0.80f, 0.09f, 0.14f, 0.15f, "hat", null)]
    [InlineData("a full-face helmet", 0, 0, 0.745f, 0.12f, 0.14f, 0.28f, "hat", "mask")]
    [InlineData("a balaclava", 0, 0, 0.735f, 0.09f, 0.12f, 0.26f, "mask", "hat")]
    [InlineData("a chain", 0, -0.02f, 0.53f, 0.09f, 0.13f, 0.24f, "necklace", null)]
    [InlineData("a vest with pouches", 0, 0, 0.2f, 0.25f, 0.16f, 0.6f, "vest", "top")]
    [InlineData("a tight sleeveless shirt", 0, 0, 0.25f, 0.17f, 0.12f, 0.6f, "top", "vest")]
    public void AGarmentIsToldByWhereItSits(string what, float x, float y, float z, float halfWide, float halfDeep, float tall, string kind, string? or)
    {
        var found = Gta6ClothingPlace.Of(Tube(new(x, y, z), halfWide, halfDeep, tall), "accs");
        Assert.True((found.Kind, found.Or) == (kind, or), $"{what}: {found}");
        Assert.Contains(found.Kind, Gta6ClothingPort.Kinds);
    }

    [Fact]
    public void AMaskCoversTheFaceBelowTheEyes() => Assert.Equal("mask", Gta6ClothingPlace.Of(Tube(new(0, 0, 0.68f), 0.08f, 0.12f, 0.14f, frontOnly: true), "accs").Kind);

    [Fact]
    public void ABackpackIsBehind() =>
        Assert.Equal("bag", Gta6ClothingPlace.Of([.. Tube(new(0, 0.23f, 0.35f), 0.2f, 0.06f, 0.5f), .. Tube(new(0, 0, 0.35f), 0.15f, 0.13f, 0.1f)], "accs").Kind);

    [Fact]
    public void BothHandsAreGloves() =>
        Assert.Equal("gloves", Gta6ClothingPlace.Of([.. Tube(new(0.54f, 0.03f, -0.05f), 0.05f, 0.05f, 0.2f), .. Tube(new(-0.54f, 0.03f, -0.05f), 0.05f, 0.05f, 0.2f)], "accs").Kind);

    [Fact]
    public void AJacketHasSleeves() =>
        Assert.Equal("top", Gta6ClothingPlace.Of([.. Tube(new(0, 0, 0.25f), 0.22f, 0.15f, 0.6f), .. Tube(new(0.34f, 0.04f, 0.25f), 0.06f, 0.06f, 0.3f), .. Tube(new(-0.34f, 0.04f, 0.25f), 0.06f, 0.06f, 0.3f)], "accs").Kind);

    // Seen on the game's own men: what the first limits got wrong.
    [Fact]
    public void ABeardAPrintAndABeltAreNoGarments()
    {
        var beard = Tube(new(0, -0.02f, 0.63f), 0.08f, 0.1f, 0.16f, frontOnly: true, Gta6ClothingPlace.Look.Strands);
        Assert.Contains("beard", Gta6ClothingPlace.Of(beard, "berd").Nothing);
        Assert.Equal("mask", Gta6ClothingPlace.Of([.. beard.Select(s => s with { Look = Gta6ClothingPlace.Look.Cloth })], "berd").Kind);
        Assert.Contains("print", Gta6ClothingPlace.Of(Tube(new(0, 0.1f, 0.45f), 0.2f, 0.08f, 0.15f, look: Gta6ClothingPlace.Look.Print), "decl").Nothing);
        Assert.Contains("belt", Gta6ClothingPlace.Of([.. Tube(new(0, 0, 0), 0.22f, 0.17f, 0.16f), .. Tube(new(0.18f, -0.08f, 0.3f), 0.02f, 0.02f, 0.5f)], "task").Nothing);
    }

    // The print on a vest doesn't count for what the vest is.
    [Fact]
    public void APrintOnAGarmentIsNotLookedAt()
    {
        var vest = Tube(new(0, 0, 0.2f), 0.25f, 0.16f, 0.6f);
        Assert.Equal("vest", Gta6ClothingPlace.Of([.. vest, .. Tube(new(0, 0, 0.9f), 0.3f, 0.3f, 0.3f, look: Gta6ClothingPlace.Look.Print)], "task").Kind);
    }

    [Fact]
    public void AnAirBottleWithAMaskIsOnTheBack() =>
        Assert.Equal("bag", Gta6ClothingPlace.Of([.. Tube(new(0, 0.27f, 0.2f), 0.08f, 0.08f, 0.5f), .. Tube(new(0, 0, 0.3f), 0.2f, 0.14f, 0.15f), .. Tube(new(0, 0, 0.72f), 0.09f, 0.12f, 0.1f)], "accs").Kind);

    [Fact]
    public void ABalaclavaReachesTheNeck() => Assert.Equal(new Gta6ClothingPlace.Found("mask"), Gta6ClothingPlace.Of(Tube(new(0, 0, 0.67f), 0.12f, 0.12f, 0.32f), "task"));

    [Fact]
    public void AWatchAndABraceletAreNoGloves() =>
        Assert.Contains("both wrists", Gta6ClothingPlace.Of([.. Tube(new(0.5f, 0.03f, 0.03f), 0.04f, 0.04f, 0.04f), .. Tube(new(-0.5f, 0.03f, 0.03f), 0.04f, 0.04f, 0.04f)], "accs").Nothing);

    // An empty stand-in, teeth, and a holster on a thigh are left out, each with its reason.
    [Fact]
    public void WhatIsNothingToWearIsSaidSo()
    {
        Assert.Contains("empty", Gta6ClothingPlace.Of([new(new(0, 0.01f, 0.01f), 1e-6f)], "accs").Nothing);
        Assert.Contains("empty", Gta6ClothingPlace.Of([new(new(0, -0.02f, 0.71f), 5e-4f), new(new(0.01f, -0.02f, 0.72f), 5e-4f)], "accs").Nothing);
        Assert.Contains("face", Gta6ClothingPlace.Of(Tube(new(0, -0.055f, 0.64f), 0.05f, 0.035f, 0.1f), "teef").Nothing);
        Assert.Contains("holster", Gta6ClothingPlace.Of(Tube(new(-0.18f, 0, -0.3f), 0.08f, 0.08f, 0.25f), "task").Nothing);
    }

    static Skeleton Ped(Vector3 headMovedBy)
    {
        var ped = new Skeleton();
        foreach (var (name, parent) in new[] { ("SKEL_ROOT", -1), ("SKEL_Spine3", 0), ("SKEL_Head", 1) })
        {
            var place = PedBindPose.Of(name);
            if (name == "SKEL_Head")
                place *= Matrix4x4.CreateRotationZ(0.5f) * Matrix4x4.CreateTranslation(headMovedBy);
            ped.Bones.Add(new Bone(name, 0, parent, place) { Global = place });
        }
        return ped;
    }

    // Add-on peds can be modelled in the middle of a movement; a garment without bones of its own is numbered by such a ped.
    [Fact]
    public void AGarmentStandsOnTheBonesOfItsOwnPed()
    {
        var posed = Ped(new(-0.2f, 0.3f, -0.2f));
        Assert.True(PedBindPose.HasOwnPose(posed));
        var full = PedBindPose.Complete(null, posed);
        Assert.Equal(posed.Bones.Select(b => b.Name), full.Bones.Take(3).Select(b => b.Name));
        Assert.Equal(posed.Bones[2].Global, full.Bones[2].Global);
        Assert.Contains(full.Bones, b => b.Name == "SKEL_L_Foot");

        var own = new Skeleton();
        own.Bones.Add(new Bone("SKEL_Head", 31086, -1, Matrix4x4.Identity));
        Assert.Equal(posed.Bones[2].Global, PedBindPose.Complete(own, posed).Bones[0].Global);
        Assert.Equal(PedBindPose.Of("SKEL_Head"), PedBindPose.Complete(own).Bones[0].Global);
    }

    [Fact]
    public void AnOrdinaryPedChangesNothingForAGarmentWithBones()
    {
        var ped = Ped(Vector3.Zero);
        ped.Bones[2].Global = PedBindPose.Of("SKEL_Head");
        Assert.False(PedBindPose.HasOwnPose(ped));
        var own = new Skeleton();
        own.Bones.Add(new Bone("SKEL_Head", 31086, -1, Matrix4x4.Identity));
        Assert.Equal(PedBindPose.Complete(own).Bones.Select(b => (b.Name, b.Global)), PedBindPose.Complete(own, ped).Bones.Select(b => (b.Name, b.Global)));
    }
}
