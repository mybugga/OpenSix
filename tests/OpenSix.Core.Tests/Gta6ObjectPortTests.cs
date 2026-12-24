using System.Numerics;
using System.Runtime.InteropServices;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Crypto;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Tests;

/// <summary>GTA V objects as GTA VI props (<see cref="Gta6ObjectPort"/>).</summary>
public class Gta6ObjectPortTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6DataFactAttribute : FactAttribute
    {
        public Gta6DataFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "levels.rpf")) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    static string GtavFolder => Environment.GetEnvironmentVariable("OPENSIX_GTAV") ?? @"E:\Epic Games\Grand Theft Auto V Legacy";

    sealed class GtavFactAttribute : FactAttribute
    {
        public GtavFactAttribute()
        {
            if (!GtavAudioFolder.IsGtav(GtavFolder) || !GtaVKeys.TryLoadFromDirectory(GtaVKeys.DefaultDirectory, out _))
                Skip = "A GTA V installation and its keys are not available.";
        }
    }

    static readonly Lazy<Rpf9Keys> Keys = new(() => Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!);

    // A flat grid of `side` x `side` squares, a metre each, in the ground plane.
    static (Vector3[] Positions, ushort[] Indices) Grid(int side)
    {
        var positions = Enumerable.Range(0, (side + 1) * (side + 1)).Select(i => new Vector3(i % (side + 1), i / (side + 1), 0)).ToArray();
        var indices = new List<ushort>();
        for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
            {
                int corner = y * (side + 1) + x;
                foreach (int vertex in new[] { corner, corner + 1, corner + side + 2, corner, corner + side + 2, corner + side + 1 })
                    indices.Add((ushort)vertex);
            }
        return (positions, [.. indices]);
    }

    static CollisionBound Collision(params (Vector3[], ushort[])[] meshes) => BoundOf(Embedding(builder => Gta6ObjectCollision.Build(builder, meshes)!));

    static CollisionBound BoundOf(Gta6Resource resource) => CollisionBound.ReadGta6(resource, 0x5000_0000UL | (ulong)resource.PointerAt(BoundAt));

    const int BoundAt = 0xC8;

    static Gta6Resource Embedding(Func<Gta6ResourceBuilder, Gta6ResourceBuilder.Block> bound)
    {
        var builder = new Gta6ResourceBuilder();
        var root = builder.System(0xE0);
        var pageMap = builder.System(0x20);
        root.Link(0x08, pageMap);
        root.Link(BoundAt, bound(builder));
        var (data, flags) = builder.Build(pageMap);
        return new Gta6Resource(data, flags);
    }

    [Fact]
    public void ResourceBuilderPlacesBlocksAndCountsTheirChunks()
    {
        var builder = new Gta6ResourceBuilder();
        var root = builder.System(0x20);
        var pageMap = builder.System(0x10);
        var big = builder.System(0x12345);
        root.Link(0, pageMap);
        root.Link(8, big, 0x10, 5);
        builder.Graphics([1, 2, 3]);
        var texture = builder.Graphics([7], 0x1000);
        root.Link(0x10, texture);
        var (data, flags) = builder.Build(pageMap);

        var resource = new Gta6Resource(data, flags);
        Assert.Equal(0x20000, resource.SystemSize);
        Assert.Equal(0x5000_0000UL | 0x30 + 0x10 | 5, resource.U64(8));
        Assert.Equal(0x6000_0000UL, resource.U64(0x10));
        Assert.Equal(7, data[resource.SystemSize]);
        Assert.Equal(1, data[resource.SystemSize + 0x10]);
        Assert.Equal((1, 1), (resource.U8(0x20 + 8), resource.U8(0x20 + 9)));
    }

    [Fact]
    public void CollisionKeepsEveryTriangle()
    {
        var (positions, indices) = Grid(20);
        var composite = Collision((positions, indices));
        var bvh = Assert.Single(composite.Children).Bound;
        Assert.Equal(CollisionBoundType.Bvh, bvh.Type);
        Assert.Equal(indices.Length / 3, bvh.Polygons.Count);
        Assert.Equal(positions.Length, bvh.Vertices.Count);
        static string Key(IEnumerable<Vector3> corners) => string.Join(" ", corners.Select(v => $"{MathF.Round(v.X)},{MathF.Round(v.Y)}").Order());
        var expected = indices.Chunk(3).Select(t => Key(t.Select(v => positions[v]))).Order();
        Assert.Equal(expected, bvh.Polygons.Select(p => Key([bvh.Vertices[p.Vertex0], bvh.Vertices[p.Vertex1], bvh.Vertices[p.Vertex2]])).Order());
    }

    [Fact]
    public void CollisionOverTheIndexLimitIsSplit()
    {
        var composite = Collision(Grid(200));
        Assert.True(composite.Children.Count > 1);
        Assert.Equal(200 * 200 * 2, composite.Children.Sum(child => child.Bound.Polygons.Count));
        Assert.All(composite.Children, child => Assert.InRange(child.Bound.Vertices.Count, 3, 32767));
    }

    // Two blocks with a sheet beside them, a foot under one and a knob in it: the blocks and the foot become hulls. The sheet has no volume,
    // and the knob doesn't stick out.
    [Fact]
    public void AMovingObjectRestsOnHulls()
    {
        Vector3[] block = [.. Enumerable.Range(0, 8).Select(i => new Vector3((i & 1) * 0.4f, (i >> 1 & 1) * 0.6f, (i >> 2) * 0.8f))];
        ushort[] sides = [0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5];
        var far = new Vector3(2, 0, 0);
        (Vector3[], ushort[])[] meshes = [(block, sides), ([.. block.Select(point => point + far), block[0] + far / 2], sides), ([-far, far - far * 3, new(-3, 1, 0)], [0, 1, 2]),
            ([.. block.Select(point => point / 20 - new Vector3(0, 0, 0.1f))], sides), ([.. block.Select(point => point / 20 + new Vector3(0.2f))], sides)];
        var resource = Embedding(builder => Gta6ObjectCollision.Build(builder, meshes, moves: true)!);
        var composite = BoundOf(resource);

        Assert.Equal(3, composite.Children.Count);
        Assert.Equal(-0.1f, composite.BoundsMin.Z, 0.002f);
        foreach (var hull in composite.Children.Select(child => child.Bound).Where(bound => bound.BoundsMin.Z > -0.05f))
        {
            Assert.Equal(CollisionBoundType.Geometry, hull.Type);
            Assert.Equal((8, 12), (hull.Vertices.Count, hull.Polygons.Count));
            Assert.Equal(0.04f, hull.Margin, 4);
            Assert.Equal(0.4f + 0.002f, hull.BoundsMax.X - hull.BoundsMin.X, 3);
        }
        long at = resource.PointerAt(BoundAt), first = Enumerable.Range(0, 3).Select(i => resource.PointerAt(resource.PointerAt(at + 0x70) + i * 8))
            .First(hull => MemoryMarshal.Read<float>(resource.Slice(hull + 0x38, 4)) > -0.05f);
        float Value(long offset) => MemoryMarshal.Read<float>(resource.Slice(offset, 4));
        Assert.Equal(2 * 0.4f * 0.6f * 0.8f, Value(at + 0x6C), 3);
        Assert.Equal(1.2f, Value(at + 0x50), 3);
        Assert.Equal((0.6f * 0.6f + 0.8f * 0.8f) / 12, Value(first + 0x60), 4);
        // A corner of the block for each eighth of the directions, and no edge without a neighbour.
        long octants = resource.PointerAt(first + 0xC0);
        Assert.Equal(8, Enumerable.Range(0, 8).Select(octant => resource.U32(resource.PointerAt(octants + 0x20 + octant * 8))).Distinct().Count());
        var polygons = MemoryMarshal.Cast<byte, short>(resource.Slice(resource.PointerAt(first + 0x88), 12 * 16)).ToArray();
        Assert.All(Enumerable.Range(0, 12), row => Assert.All(polygons[(row * 8 + 5)..(row * 8 + 8)], other => Assert.InRange(other, 0, 11)));
        // The list of each corner's last polygon has a second, empty one behind it, whose pointer the game follows too: nothing else may lie there.
        var targets = Enumerable.Range(0, (int)resource.SystemSize / 8).Select(i => resource.U64(i * 8L)).Where(value => value >> 28 == 5).Select(value => (long)(value & 0xFFF_FFFF)).ToHashSet();
        foreach (long uses in Enumerable.Range(0, 3).Select(i => resource.PointerAt(resource.PointerAt(resource.PointerAt(at + 0x70) + i * 8) + 0x108)).Where(uses => uses >= 0))
        {
            Assert.Equal(0ul, resource.U64(uses + 0x28));
            Assert.DoesNotContain(targets, target => target > uses && target < uses + 0x30);
        }
    }

    // The game's own hulls made anew from their corners (convex ones: about half of the game's aren't quite), a capsule and a ball.
    [Gta6DataFact]
    public void HullsAndRoundPartsAreAsInTheGamesOwnProps()
    {
        using var levels = Rpf9Archive.Open(Path.Combine(Gta6Folder, "levels.rpf"), Keys.Value);
        foreach (var (place, name) in new[] { ("electronics/am_electronics", "prop_am_speaker_premier_01a"), ("furniture/am_furniture_lounge", "prop_am_calypso_cushion_01a"),
            ("level_design/am_ld_drugs", "prop_am_shroom_01a"), ("level_design/am_ld_mission", "prop_am_ld_ufo_crystal_ball_01a") })
        {
            var stock = StockProp(levels, place, name);
            var expected = BoundOf(stock);
            var built = Embedding(builder => Gta6ObjectCollision.Build(builder, expected, Matrix4x4.Identity, moves: true)!);
            var actual = BoundOf(built);
            Assert.Equal(expected.Children.Select(child => child.Bound.Type).Order(), actual.Children.Select(child => child.Bound.Type).Order());
            Assert.All(expected.Children.Where(child => child.Bound.Type == CollisionBoundType.Geometry), child =>
                Assert.Contains(actual.Children, other => other.Bound.Vertices.Count == child.Bound.Vertices.Count && other.Bound.Polygons.Count == child.Bound.Polygons.Count));
            // Centre of gravity, inertia and volume, and what its children are.
            foreach (int at in new[] { 0x50, 0x54, 0x58, 0x60, 0x64, 0x68, 0x6C })
                Assert.Equal(BoundValue(stock, at), BoundValue(built, at), 0.0005f);
            Assert.Equal(stock.U32(stock.PointerAt(BoundAt) + 0x9C), built.U32(built.PointerAt(BoundAt) + 0x9C));
        }
    }

    static Gta6Resource StockProp(Rpf9Archive levels, string place, string name)
    {
        using var props = levels.OpenNested(levels.Entries.First(entry => entry.IsArchive && entry.NameHash == Rpf9Names.Hash("levels/americas/props/" + place)));
        var entry = props.Entries.First(entry => entry.IsResource && entry.NameHash == Rpf9Names.Hash(name));
        return new Gta6Resource(props.Extract(entry), entry.ResourceFlags!.Value);
    }

    static float BoundValue(Gta6Resource resource, int at) => MemoryMarshal.Read<float>(resource.Slice(resource.PointerAt(BoundAt) + at, 4));

    // The bar has enough parts for its composite to have a tree.
    [Gta6DataFact]
    public void BoxesAndCylindersAreAsInTheGamesOwnProps()
    {
        using var levels = Rpf9Archive.Open(Path.Combine(Gta6Folder, "levels.rpf"), Keys.Value);
        foreach (var (place, name, parts, tree) in new[] { ("furniture/am_chairs", "prop_am_bench_int_08a", 5, false), ("commercial/am_bar", "mint_bar_wood_01a", 15, true) })
        {
            var stock = StockProp(levels, place, name);
            var expected = BoundOf(stock);
            var built = Embedding(builder => Gta6ObjectCollision.Build(builder, expected, Matrix4x4.Identity)!);
            var actual = BoundOf(built);

            Assert.Equal(parts, actual.Children.Count);
            foreach (var child in expected.Children)
            {
                var same = Assert.Single(actual.Children, other => other.Bound.Type == child.Bound.Type
                    && Vector3.Distance(other.Transform.Translation, child.Transform.Translation) < 1e-3f);
                Assert.True(Vector3.Distance(same.Bound.BoundsMax, child.Bound.BoundsMax) < 1e-3f);
                Assert.Equal(child.Bound.Margin, same.Bound.Margin, 3);
                Assert.Equal(child.Bound.SphereRadius, same.Bound.SphereRadius, 3);
                // Along the same lines; which way a side points makes no difference to a box or cylinder.
                Assert.Equal(1, MathF.Abs(Vector3.Dot(Along(same.Transform), Along(child.Transform))), 3);
            }
            // (The game's own box is around the boxes of the cylinders, which reach a little further than they do.)
            Assert.True(Vector3.Distance(actual.BoundsMin, expected.BoundsMin) < 0.03f && Vector3.Distance(actual.BoundsMax, expected.BoundsMax) < 0.03f);
            // Centre of gravity, inertia and volume.
            foreach (int at in new[] { 0x50, 0x54, 0x58, 0x60, 0x64, 0x68, 0x6C })
                Assert.Equal(BoundValue(stock, at), BoundValue(built, at), 2);
            foreach (var resource in new[] { stock, built })
                Assert.Equal(tree, resource.PointerAt(resource.PointerAt(BoundAt) + 0xA0) >= 0);
        }

        static Vector3 Along(Matrix4x4 place) => Vector3.TransformNormal(Vector3.UnitY, place);
    }

    [Fact]
    public void TintPalettesColourVertices()
    {
        // Rows of 256: the default tint's (orange, white, then black), a grey one, the default's again, and one unlike it only in a column no vertex has.
        const int Orange = 0xFF6A00, Grey = 0x333333, Rows = 4, Columns = 256;
        var pixels = new byte[Columns * Rows * 4];
        new byte[] { 0x00, 0x6A, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF }.CopyTo(pixels, 0);
        pixels.AsSpan(0, Columns * 4).CopyTo(pixels.AsSpan(Columns * 4 * 2));
        pixels.AsSpan(0, Columns * 4).CopyTo(pixels.AsSpan(Columns * 4 * 3));
        pixels[Columns * 4 * 4 - 4] = 0x77;
        pixels.AsSpan(Columns * 4, Columns * 4).Fill(0x33);
        var palette = TextureEncoder.Encode("sign_tnt", Columns, Rows, pixels, TextureFormat.A8R8G8B8, 1);

        var drawable = new Drawable();
        foreach (string? name in new[] { "SIGN_TNT", null, "elsewhere_tnt" })
        {
            var shader = new DrawableShader();
            if (name != null)
                shader.Textures[GtaHash.Joaat("TintPaletteSampler")] = name;
            drawable.Shaders.Add(shader);
        }
        // Vertices of nothing but a colour, whose blue byte (the third) is the palette's column.
        DrawableGeometry Geometry(int shader) => new()
        {
            ShaderIndex = shader, VertexCount = 3, Stride = 4, ComponentFlags = 1 << 4, ComponentTypes = 9UL << 16,
            Vertices = [0xD3, 0xD3, 0, 0xFF, 0xFF, 0xFF, 1, 0xFF, 0, 0, 2, 0xFF], Indices = [0, 1, 2],
        };

        Texture? Find(string name) => name.Equals(palette.Name, StringComparison.OrdinalIgnoreCase) ? palette : null;
        var tints = new Gta6ObjectTints(drawable, Find);
        Assert.Equal([Orange, Gta6ObjectTints.White, 0], tints.Of(Geometry(0)));
        Assert.Null(tints.Of(Geometry(1)));
        Assert.Null(tints.Of(Geometry(2)));
        Assert.Equal(["elsewhere_tnt"], tints.Missing);

        Assert.Equal([Grey, Grey, Grey], new Gta6ObjectTints(drawable, Find, 1).Of(Geometry(0)));
        Assert.Equal([Orange, Gta6ObjectTints.White, 0], new Gta6ObjectTints(drawable, Find, Rows).Of(Geometry(0)));
        drawable.Lods[0].Add(Geometry(1));
        Assert.Equal([0], Gta6ObjectTints.Distinct(drawable, Find));
        drawable.Lods[1].Add(Geometry(0));
        Assert.Equal([0, 1], Gta6ObjectTints.Distinct(drawable, Find));
    }

    [Fact]
    public void NamesThatAreTakenGetASuffix()
    {
        // The game has the bench, and both the crate's own name and its first other one, and every name of the last.
        string[] game = ["prop_bench", "crate", "crate_addon", "full", "full_addon", "full_addon2", "full_addon3"];
        IReadOnlySet<string> Defined(IEnumerable<string> names) => names.Intersect(game).ToHashSet();
        string[] models = ["Prop_Bench", "crate", "My Sign-1", "my_sign_1", "lamp", "full"];
        var names = Gta6ObjectPort.NewNames(models, Defined);
        Assert.Equal(["prop_bench_addon", "crate_addon2", "my_sign_1", "my_sign_1_addon", "lamp"], models[..^1].Select(model => names[model]));
        Assert.DoesNotContain("full", names.Keys);
        Assert.Equal(names, Gta6ObjectPort.NewNames(models, Defined));
        Assert.Equal("prop_bench", Gta6ObjectPort.NewNames(["Prop_Bench"], _ => new HashSet<string>())["Prop_Bench"]);
    }

    [GtavFact]
    public void WhatAnObjectLosesIsNamed()
    {
        // A .yft and a .ydr with lights, and things without.
        var expected = new Dictionary<string, bool> { ["prop_streetlight_01"] = true, ["prop_worklight_03b"] = true, ["prop_chair_01a"] = false, ["prop_roadcone01a"] = false };
        Assert.True(GtaVKeys.TryLoadFromDirectory(GtaVKeys.DefaultDirectory, out var keys));
        var mod = Directory.CreateTempSubdirectory("opensix-object-");
        try
        {
            var stock = new Gta6ObjectStock(GtavFolder, keys);
            foreach (string model in expected.Keys)
            {
                string file = model + (stock.Read(model + ".ydr") == null ? ".yft" : ".ydr");
                File.WriteAllBytes(Path.Combine(mod.FullName, file), stock.Read(file)!);
            }
            var source = new Gta6ObjectSource(mod.FullName, keys, [], GtavFolder);
            foreach (var (model, lights) in expected)
            {
                Assert.True(source.Describes(model));
                Assert.Equal(lights, source.NotCarriedOver(model, source.Load(model).Drawable).Contains("lights"));
            }
            Assert.DoesNotContain(new Gta6ObjectSource(mod.FullName, keys, []).Models, new Gta6ObjectSource(mod.FullName, keys, []).Describes);
        }
        finally
        {
            mod.Delete(recursive: true);
        }
    }

    [GtavFact]
    public void GtavFillsInWhatTheModLacks()
    {
        const string Model = "prop_trafficdiv_02", Texture = "Prop_TrafficDiv_01";
        Assert.True(GtaVKeys.TryLoadFromDirectory(GtaVKeys.DefaultDirectory, out var keys));
        var mod = Directory.CreateTempSubdirectory("opensix-object-");
        try
        {
            File.WriteAllBytes(Path.Combine(mod.FullName, Model + ".yft"), new Gta6ObjectStock(GtavFolder, keys).Read(Model + ".yft")!);
            var log = new List<string>();
            Assert.Null(new Gta6ObjectSource(mod.FullName, keys, log).FindTexture(Model, null, Texture));
            // This model's textures are in another one's dictionary, which only its archetype tells.
            var source = new Gta6ObjectSource(mod.FullName, keys, log, GtavFolder);
            Assert.NotNull(source.FindTexture(Model, null, Texture));
            Assert.Null(source.FindTexture(Model, null, "no_such_texture"));
            Assert.NotNull(source.DrawDistance(Model));
            Assert.Empty(log);
            Assert.Throws<DirectoryNotFoundException>(() => new Gta6ObjectSource(mod.FullName, keys, log, mod.FullName));
        }
        finally
        {
            mod.Delete(recursive: true);
        }
    }

    [GtavFact]
    public void ObjectsMoveIfTheyDoInGtav()
    {
        string[] moving = ["prop_roadcone01a", "prop_chair_01a", "prop_box_wood01a", "prop_bin_01a", "prop_barrier_work01a"];
        // Fixed by the archetype, and by the fragment: a light no force moves, a bench and a vending machine that take some.
        string[] standing = ["prop_billboard_01", "prop_mp_barrier_01", "prop_streetlight_01", "prop_bench_01a", "prop_vend_soda_01"];
        Assert.True(GtaVKeys.TryLoadFromDirectory(GtaVKeys.DefaultDirectory, out var keys));
        var mod = Directory.CreateTempSubdirectory("opensix-object-");
        try
        {
            var stock = new Gta6ObjectStock(GtavFolder, keys);
            foreach (string model in moving.Concat(standing))
            {
                string file = model + (stock.Read(model + ".ydr") == null ? ".yft" : ".ydr");
                File.WriteAllBytes(Path.Combine(mod.FullName, file), stock.Read(file)!);
            }
            var source = new Gta6ObjectSource(mod.FullName, keys, [], GtavFolder);
            Assert.Equal(moving.Order(), source.Models.Where(source.Moves).Order());
            // Nothing says so without GTA V's archetypes.
            var alone = new Gta6ObjectSource(mod.FullName, keys, []);
            Assert.Equal(source.Models, alone.Models);
            Assert.DoesNotContain(alone.Models, alone.Moves);
        }
        finally
        {
            mod.Delete(recursive: true);
        }
    }

    [Gta6DataFact]
    public void ModelsStandWhereTheReplacedPropDoes()
    {
        // The bench stands on its origin.
        float floor = Assert.NotNull(Gta6ObjectPort.Floor(Gta6Folder, Keys.Value, "prop_am_bench_int_08a"));
        Assert.InRange(floor, -0.1f, 0.1f);
        Assert.Null(Gta6ObjectPort.Floor(Gta6Folder, Keys.Value, "no_such_prop"));

        // A slab with its origin on top, as something carried by a handle.
        const float Bottom = -0.35f;
        Vector3[] corners = [new(0, 0, Bottom), new(1, 0, Bottom), new(0, 1, 0), new(1, 1, 0)];
        var drawable = new Drawable();
        drawable.Shaders.Add(new DrawableShader());
        drawable.Lods[0].Add(new DrawableGeometry
        {
            ShaderIndex = 0, VertexCount = 4, Stride = 12, ComponentFlags = 1, ComponentTypes = 6,
            Vertices = MemoryMarshal.AsBytes(corners.AsSpan()).ToArray(), Indices = [0, 1, 2, 1, 3, 2],
        });
        var bound = Collision((corners, [0, 1, 2, 1, 3, 2]));
        var donors = Gta6ObjectDonors.Load(Gta6Folder, Keys.Value);
        foreach (float? wanted in new float?[] { null, floor, 0 })
        {
            var built = Gta6ObjectModel.Build("slab", drawable, bound, _ => null, donors, [], wanted);
            float lowest = wanted ?? Bottom;
            Assert.Equal(lowest, built.Minimum.Z, 4);
            Assert.Equal(lowest - Bottom, built.Maximum.Z, 4);
            var read = Gta6DrawableFile.Load(built.Data, built.Flags, Gta6DrawableFile.DrawableKind).Drawables[0];
            Assert.Equal(lowest, read.Model.Lods[0].SelectMany(geometry => geometry.Positions()).Min(point => point.Z), 3);
            Assert.Equal(lowest, read.Bound!.BoundsMin.Z, 2);
        }
    }

    // The command line has no list of the game's names on a PC the app never opened the game on.
    [Gta6DataFact]
    public void APropIsTheSameWithoutTheListOfTheGamesNames()
    {
        Vector3[] corners = [new(0, 0, 0), new(1, 0, 0), new(0, 1, 0), new(1, 1, 0)];
        var drawable = new Drawable();
        drawable.Shaders.Add(new DrawableShader());
        drawable.Lods[0].Add(new DrawableGeometry
        {
            ShaderIndex = 0, VertexCount = 4, Stride = 12, ComponentFlags = 1, ComponentTypes = 6,
            Vertices = MemoryMarshal.AsBytes(corners.AsSpan()).ToArray(), Indices = [0, 1, 2, 1, 3, 2],
        });
        var bound = Collision((corners, [0, 1, 2, 1, 3, 2]));
        byte[] Built(Rpf9Names? names)
        {
            using var levels = Rpf9Archive.Open(Path.Combine(Gta6Folder, "levels.rpf"), Keys.Value, names);
            return Gta6ObjectModel.Build("slab", drawable, bound, _ => null, Gta6ObjectDonors.Load(levels), []).Data;
        }
        Assert.Equal(Built(Rpf9Names.Shared()), Built(null));
    }

    [Gta6DataFact]
    public void ArchetypesAreAdded()
    {
        const string Archive = "levels/americas/props/furniture/am_chairs_metadata", Donor = "mint_ferry_lounge_seating_01";
        using var levels = Rpf9Archive.Open(Path.Combine(Gta6Folder, "levels.rpf"), Keys.Value);
        using var metadata = levels.OpenNested(levels.Entries.First(entry => entry.IsArchive && entry.NameHash == Rpf9Names.Hash(Archive)));
        var file = metadata.Entries.First(entry => entry.IsResource && entry.Flags == Gta6AssetAddons.ArchetypeKind);
        byte[] data = metadata.Extract(file);
        ulong flags = file.ResourceFlags!.Value;

        var models = Enumerable.Range(1, 5).Select(i => new Gta6PropModel($"o6_test_object_{i}", new Vector3(-i), new Vector3(i), 60 + i)).ToList();
        var (grown, grownFlags) = Gta6PropArchetype.Append(data, flags, Donor, models);
        Assert.Equal(Count(data, flags) + 5, Count(grown, grownFlags));
        // The entry's chunk list has room for as many chunks as the stock file has.
        Assert.True(Rpf9Archive.ResourceChunks((long)(grownFlags & 0xFFFFFFF0)).Count <= metadata.TablePlace(file).Items.Length / 8);
        // Added once: a second time their names are taken.
        Assert.Throws<InvalidDataException>(() => Gta6PropArchetype.Append(grown, grownFlags, Donor, models));
    }

    [Gta6DataFact]
    public void MovableObjectsAreMarkedAsTheGamesOwn()
    {
        const string Archive = "levels/americas/props/furniture/am_chairs_metadata", Donor = "mint_ferry_lounge_seating_01";
        const uint Movable = 0x20000, FixedKind = 1, MovableKind = 3;
        using var levels = Rpf9Archive.Open(Path.Combine(Gta6Folder, "levels.rpf"), Keys.Value);
        using var metadata = levels.OpenNested(levels.Entries.First(entry => entry.IsArchive && entry.NameHash == Rpf9Names.Hash(Archive)));
        var file = metadata.Entries.First(entry => entry.IsResource && entry.Flags == Gta6AssetAddons.ArchetypeKind);
        var (grown, flags) = Gta6PropArchetype.Append(metadata.Extract(file), file.ResourceFlags!.Value, Donor,
            [new("o6_test_fixed", -Vector3.One, Vector3.One, 60), new("o6_test_movable", -Vector3.One, Vector3.One, 60, Movable: true)]);

        var archetypes = Archetypes(grown, flags);
        // The two fields go together in every plain archetype of the file, the game's own and ours.
        Assert.All(archetypes.Values, a => Assert.Equal((a.Flags & Movable) != 0 ? MovableKind : FixedKind, a.Mobility));
        Assert.Equal(archetypes[GtaHash.Joaat(Donor)], archetypes[GtaHash.Joaat("o6_test_fixed")]);
        var moving = archetypes[GtaHash.Joaat("o6_test_movable")];
        Assert.Equal(archetypes[GtaHash.Joaat(Donor)].Flags | Movable, moving.Flags);
        Assert.Equal(moving.Flags, moving.FlagsCopy);
    }

    static Dictionary<uint, (uint Flags, uint FlagsCopy, uint Mobility)> Archetypes(byte[] data, ulong flags)
    {
        const uint BaseArchetype = 0x82D6FC83;
        var pso = Gta6PropArchetype.Load(data, flags);
        var type = pso.Struct(BaseArchetype)!;
        int At(uint name) => type.Members.Single(member => member.NameHash == name).Offset;
        int stride = (type.Size + type.Alignment - 1) / type.Alignment * type.Alignment;
        var found = new Dictionary<uint, (uint, uint, uint)>();
        for (int block = 1; block <= pso.Blocks.Count; block++)
        {
            if (pso.Blocks[block - 1].TypeHash != BaseArchetype)
                continue;
            var records = pso.Block(block).ToArray();
            for (int at = 0; at + type.Size <= records.Length; at += stride)
            {
                uint Read(uint name) => BitConverter.ToUInt32(records, at + At(name));
                found[Read(0xE6E17F14)] = (Read(GtaHash.JoaatCaseSensitive("flags")), Read(0xC067A638), Read(0x07D164A8));
            }
        }
        return found;
    }

    // Kept names count only for the archives as they are, and only whole.
    [Fact]
    public void KeptNamesOfChangedArchivesOrDamagedFilesAreNotUsed()
    {
        string folder = Directory.CreateTempSubdirectory("opensix-names-").FullName;
        try
        {
            string first = Path.Combine(folder, "first.rpf"), second = Path.Combine(folder, "second.rpf"), kept = Path.Combine(folder, "names.bin");
            File.WriteAllBytes(first, new byte[100]);
            File.WriteAllBytes(second, new byte[200]);
            var time = File.GetLastWriteTimeUtc(first);
            string Now() => Gta6ObjectDefinitions.Source([first, second]);
            string before = Now();
            Assert.Null(Gta6ObjectDefinitions.Kept(kept, before));
            Gta6ObjectDefinitions.Keep(kept, before, [("a.ztyp", [(1, 2), (3, 4)]), ("b.ztyp", [])]);
            var read = Gta6ObjectDefinitions.Kept(kept, Now())!;
            Assert.Equal(["a.ztyp", "b.ztyp"], read.Select(r => r.File));
            Assert.Equal([(1u, 2ul), (3u, 4ul)], read[0].Archetypes);

            // Another size, the same time.
            File.WriteAllBytes(first, new byte[101]);
            File.SetLastWriteTimeUtc(first, time);
            Assert.Null(Gta6ObjectDefinitions.Kept(kept, Now()));
            // The same size, another time (either way).
            File.WriteAllBytes(first, new byte[100]);
            foreach (int seconds in new[] { 1, -1 })
            {
                File.SetLastWriteTimeUtc(first, time.AddSeconds(seconds));
                Assert.Null(Gta6ObjectDefinitions.Kept(kept, Now()));
            }
            File.SetLastWriteTimeUtc(first, time);
            Assert.NotNull(Gta6ObjectDefinitions.Kept(kept, Now()));
            // An archive more or fewer.
            Assert.Null(Gta6ObjectDefinitions.Kept(kept, Gta6ObjectDefinitions.Source([first])));
            Assert.Null(Gta6ObjectDefinitions.Kept(kept, Gta6ObjectDefinitions.Source([first, second, kept])));

            // Cut short anywhere, or any byte changed.
            byte[] whole = File.ReadAllBytes(kept);
            for (int i = 0; i < whole.Length; i++)
            {
                File.WriteAllBytes(kept, whole[..i]);
                Assert.Null(Gta6ObjectDefinitions.Kept(kept, before));
                byte[] damaged = [.. whole];
                damaged[i] ^= 0x10;
                File.WriteAllBytes(kept, damaged);
                Assert.Null(Gta6ObjectDefinitions.Kept(kept, before));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Gta6DataFact]
    public void NamesTheGameDefinesAreFound()
    {
        const string Stock = "prop_am_bench_int_08a", Own = "o6_test_object";
        string kept = Path.Combine(Path.GetTempPath(), $"o6-archetypes-{Guid.NewGuid():N}.bin");
        try
        {
            var definitions = Gta6ObjectDefinitions.Find(Gta6Folder, Keys.Value, [Stock, Own], kept);
            // The prop archive's own, and those of the districts and interiors that place it.
            Assert.Equal(34, definitions.Count);
            Assert.Contains(definitions, d => d.File.Contains("props/furniture/am_chairs_metadata"));
            Assert.All(definitions, d => Assert.Equal([Stock], d.Names));
            // The kept names say the same; a list cut short is read from the game again.
            long size = new FileInfo(kept).Length;
            var written = File.GetLastWriteTimeUtc(kept);
            Assert.Equal(definitions.Select(d => d.File), Gta6ObjectDefinitions.Find(Gta6Folder, Keys.Value, [Stock, Own], kept).Select(d => d.File));
            Assert.Equal(written, File.GetLastWriteTimeUtc(kept));
            File.WriteAllBytes(kept, File.ReadAllBytes(kept)[..(int)(size / 2)]);
            Assert.Equal(34, Gta6ObjectDefinitions.Find(Gta6Folder, Keys.Value, [Stock], kept).Count);
            Assert.Equal(size, new FileInfo(kept).Length);
        }
        finally
        {
            File.Delete(kept);
        }
    }

    static int Count(byte[] data, ulong flags)
    {
        var pso = Gta6PropArchetype.Load(data, flags);
        var member = pso.Struct(pso.Blocks[pso.RootIndex - 1].TypeHash)!.Members.First(m => m.NameHash == GtaHash.Joaat("archetypes"));
        return BitConverter.ToUInt16(pso.Block(pso.RootIndex).Slice(member.Offset + 8, 2));
    }
}
