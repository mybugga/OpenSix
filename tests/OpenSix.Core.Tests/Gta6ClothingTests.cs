using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

/// <summary>GTA V clothes ported into GTA VI (<see cref="Gta6ClothingPort"/>): their meshes, and their kits in the shared library.</summary>
public class Gta6ClothingTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6GameFactAttribute : FactAttribute
    {
        public Gta6GameFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "packs.rpf")) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    sealed class Gta6GameTheoryAttribute : TheoryAttribute
    {
        public Gta6GameTheoryAttribute() => Skip = new Gta6GameFactAttribute().Skip;
    }

    const string Shirt = "player_story000_01_tshirtcrewneck_mr1_001_slim_cc_un_short_full";

    static byte[] Library()
    {
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        using var packs = Rpf9Archive.Open(Path.Combine(Gta6Folder, "packs.rpf"), keys);
        return packs.Extract(packs.Entries.First(e => !e.IsArchive && !e.IsResource && e.NameHash == Rpf9Names.Hash(Gta6ClothingKits.LibraryPath)));
    }

    static bool Same(Gta6Wearable a, Gta6Wearable b) => a.Kit == b.Kit && a.Parent == b.Parent && a.Category == b.Category
        && a.States.SequenceEqual(b.States) && a.PedTypes.SequenceEqual(b.PedTypes);

    // New kits are copies of their donor in all but hash and look, and nothing else of the library changes.
    [Gta6GameFact]
    public void NewKitsJoinTheSharedLibrary()
    {
        var library = Library();
        var before = Gta6ClothingKits.Read(Gta6Pso.Load(library));
        var donor = before.First(k => k.Drawable == Rpf9Names.Hash(Shirt) && k.States.Count > 1);
        var look = new Gta6WearableLook(0x1111, 0x2222, 0x3333, 0x4444, 0x6666);
        var after = Gta6ClothingKits.Read(Gta6Pso.Load(Gta6ClothingKits.Add(library, [(0xABC00001, donor.Kit, look), (0xABC00002, donor.Kit, look with { Albedo = 0x5555 })])));
        Assert.Equal(before.Count + 2, after.Count);
        Assert.All(before.Zip(after), pair => Assert.True(Same(pair.First, pair.Second)));
        var added = after[^2];
        Assert.Equal((0xABC00001u, donor.Parent, donor.Category), (added.Kit, added.Parent, added.Category));
        Assert.Equal(donor.PedTypes, added.PedTypes);
        Assert.Equal(donor.States.Select(s => s.Name), added.States.Select(s => s.Name));
        Assert.All(added.States, state => Assert.Equal((0x1111ul, 0x2222ul), (state.Drawable, state.Albedo)));
        Assert.All(after[^1].States, state => Assert.Equal(0x5555ul, state.Albedo));
        Assert.Equal(donor.States.Select(s => s.Layer), added.States.Select(s => s.Layer));
        Assert.Contains(donor.States, s => s.CutAway != 0);
        Assert.Equal(donor.States.Select(s => s.CutAway == 0 ? 0 : 0x6666ul), added.States.Select(s => s.CutAway));
        Assert.Throws<InvalidDataException>(() => Gta6ClothingKits.Add(library, [(donor.Kit, donor.Kit, look)]));
    }

    // The kit a garment's colours stand on names no body masks, those in between do: a new garment is a copy of the first in
    // everything (its copy for under other clothes in each state, too) and takes the masks of the second in every state.
    [Gta6GameTheory]
    [InlineData("tshirtsports_mr1_001_loose_cc_un_short_full")]
    [InlineData("pantschinos_mr1_001_loose_hw_long_full")]
    public void ANewGarmentTakesOverItsDonorsMasks(string part)
    {
        var library = Library();
        var before = Gta6ClothingKits.Read(Gta6Pso.Load(library));
        ulong hash = Rpf9Names.Hash(part);
        var donor = Gta6ClothingKits.DonorOf(before, hash)!;
        uint masks = Gta6ClothingKits.MasksOf(before, hash);
        Assert.DoesNotContain(donor.States, s => s.Masked);
        var look = new Gta6WearableLook(0x1111, 0x2222, 0x3333, 0x4444, 0x6666);
        var pso = Gta6Pso.Load(Gta6ClothingKits.Add(library, [(0xABC00001, donor.Kit, look), (0xABC00002, donor.Kit, look with { Masks = masks }), (0xABC00003, donor.Kit, look with { Masks = masks })]));
        var after = Gta6ClothingKits.Read(pso);
        Assert.All(before.Zip(after), pair => Assert.True(Same(pair.First, pair.Second)));
        Assert.All(after[^3].States, s => Assert.False(s.Masked));
        Assert.All(after[^2].States, s => Assert.True(s.Masked));
        // A kit of its own names its layer in every state; on the body's, its lists would point at itself.
        Assert.All(donor.States, s => Assert.Equal(GtaHash.Joaat(part.StartsWith("tshirt") ? "layer_55" : "layer_40"), s.Layer));
        // No state is left to the parent, which would dress the wearer in the game's own mesh there.
        foreach (var added in after.TakeLast(3))
        {
            Assert.Equal(donor.States.Select(s => s.Layer), added.States.Select(s => s.Layer));
            Assert.All(donor.States.Zip(added.States), pair => Assert.Equal((0x1111ul, 0x2222ul, pair.First.CutAway != 0 ? 0x6666ul : 0), (pair.Second.Drawable, pair.Second.Albedo, pair.Second.CutAway)));
        }
        if (part.StartsWith("tshirt"))
            Assert.All(after[^1].States, s => Assert.Equal(0x6666ul, s.CutAway));
        Assert.Equal(after[^3].States, after[^2].States.Select(s => s with { Masked = false }));
        Assert.Equal((donor.Parent, donor.Category), (after[^2].Parent, after[^2].Category));
        // As the game's other reader sees them.
        var kits = Gta6CharacterKits.Read(pso);
        var worn = kits.Resolve(masks)[0];
        Assert.True(worn.SunTanMask != 0);
        foreach (uint kit in (uint[])[0xABC00002, 0xABC00003])
            Assert.Equal((worn.SunTanMask, worn.HairCullMask, 0x1111ul), kits.Resolve(kit) is [var dressed] ? (dressed.SunTanMask, dressed.HairCullMask, dressed.Drawable) : default);
        Assert.Equal((0u, null), (Gta6ClothingKits.MasksOf(before, 0x1111), Gta6ClothingKits.DonorOf(before, 0x1111)));
    }

    // Lucia's open shirt lets her black top show; a closed top modelled on it hides of it what the game's closed tops do, and
    // nothing else changes. One that hides underwear already keeps its own list.
    [Gta6GameFact]
    public void AClosedTopHidesTheUnderwearBeneathIt()
    {
        var library = Library();
        var pso = Gta6Pso.Load(library);
        var before = Gta6ClothingKits.Read(pso);
        Gta6Wearable Of(string part) => Gta6ClothingKits.DonorOf(before, Rpf9Names.Hash(part))!;
        uint underwear = GtaHash.Joaat("layer_25");
        var open = Of("player_story000_00_shirtcrop_fr1_002_regular_c_oc_un_long_full");
        var closed = Of("shirtcrop_fr1_002_slim_c_cc_un_short_full");
        uint like = Gta6ClothingKits.HidesUnderwear(pso, before);
        var pieces = Gta6ClothingKits.HiddenBy(pso, before.First(k => k.Kit == like)).First(l => l.Layer == underwear).Pieces;
        Assert.Equal([0, 1, 6, 7, 9, 11, 39], Enumerable.Range(0, 256).Where(bit => (pieces[bit / 8] >> bit % 8 & 1) != 0));
        var look = new Gta6WearableLook(0x1111, 0x2222, 0x3333, 0x4444, 0x6666);
        var changed = Gta6Pso.Load(Gta6ClothingKits.Add(library, [(0xABC00001, open.Kit, look), (0xABC00002, open.Kit, look with { OverUnderwear = like }), (0xABC00003, closed.Kit, look with { OverUnderwear = like })]));
        var after = Gta6ClothingKits.Read(changed);
        Assert.All(before.Zip(after), pair => Assert.True(Same(pair.First, pair.Second)));
        List<string> Lists(Gta6Pso file, Gta6Wearable kit) => [.. Gta6ClothingKits.HiddenBy(file, kit).Select(l => $"{l.Layer:X8}:{Convert.ToHexString(l.Pieces)}")];
        string added = $"{underwear:X8}:{Convert.ToHexString(pieces)}";
        Assert.DoesNotContain(Lists(pso, open), l => l.StartsWith($"{underwear:X8}"));
        Assert.Equal(Lists(pso, open), Lists(changed, after[^3]));
        Assert.Equal(Lists(pso, open).Append(added).Order(StringComparer.Ordinal), Lists(changed, after[^2]));
        Assert.Equal(Lists(pso, closed), Lists(changed, after[^1]));
        Assert.Equal(after[^3].States, after[^2].States);
        // In place of another garment, too.
        var (file, kits) = Gta6ClothingKits.Replace(library, Rpf9Names.Hash("tanktopcropped_fr1_003_slim_un_full"), [look with { OverUnderwear = like }], open.Kit);
        var replaced = Gta6Pso.Load(file);
        Assert.All(Gta6ClothingKits.Read(replaced).Where(k => kits.Contains(k.Kit) && k.Parent == 0), k => Assert.Contains(added, Lists(replaced, k)));
    }

    // The library keeps its kits' states in four blocks, the first three filled to 1 MB: what is added beside one of those
    // goes to the last, and what is added beside one of the last stays there.
    [Gta6GameFact]
    public void DataForAFullBlockGoesToAnotherOfItsType()
    {
        const int limit = 0x100000, size = 184;
        var library = Library();
        var pso = Gta6Pso.Load(library);
        uint type = pso.Blocks[11].TypeHash;
        int[] blocks = [.. Enumerable.Range(1, pso.Blocks.Count).Where(b => pso.Blocks[b - 1].TypeHash == type)];
        Assert.Equal([12, 13, 14, 15], blocks);
        Assert.All(blocks[..3], b => Assert.True(pso.Blocks[b - 1].Length + size + 16 > limit));
        var growth = new Gta6PsoGrowth(pso);
        var added = new List<(ulong Pointer, byte[] Bytes)>();
        foreach (int block in blocks)
        {
            var bytes = pso.Block(block)[..size].ToArray();
            ulong pointer = growth.AppendLike((ulong)block, bytes);
            Assert.Equal(15, (int)(pointer & 0xFFFFF));
            added.Add((pointer, bytes));
        }
        var grown = Gta6Pso.Load(growth.Apply(library));
        Assert.All(blocks[..3], b => Assert.Equal(pso.Blocks[b - 1].Length, grown.Blocks[b - 1].Length));
        Assert.Equal(pso.Blocks[14].Length + 4 * size, grown.Blocks[14].Length);
        Assert.All(added, a =>
        {
            var (block, offset) = grown.Resolve(a.Pointer)!.Value;
            Assert.Equal(a.Bytes, grown.Block(block).Slice(offset, size).ToArray());
        });
    }

    // The game's closed shirts cover the chest of what Lucia wears beneath them; its open ones don't.
    [Gta6GameTheory]
    [InlineData("shirtcrop_fr1_002_slim_c_cc_un_short_full", true)]
    [InlineData("tshirtcrop_fr1_005_loose_cc_un_short_full", true)]
    [InlineData("shirtcrop_fr1_008_regular_h_oc_un_mid_full", false)]
    [InlineData("player_story000_00_shirtcrop_fr1_002_regular_c_oc_un_long_full", false)]
    public void OnlyClosedShirtsCoverTheChest(string shirt, bool covers)
    {
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        Gta6Drawable Of(string name)
        {
            var (data, flags, kind) = Gta6PedAssembly.ExtractPart(Gta6Folder, keys, name)!.Value;
            return Gta6DrawableFile.Load(data, flags, kind).Drawables[0];
        }
        Assert.Equal(covers, Gta6ClothingPort.CoversChest(Of(shirt), Of(Gta6ClothingPort.Underwear)));
    }

    // Where the kits' properties no longer fit into their blocks, the library gets another, next to those, and what was in it
    // reads as before: the same kits, and the same number of entries leading to the same data. While they fit, none is added.
    [Gta6GameFact]
    public void AFullLibraryGetsANewBlock()
    {
        const uint properties = 0x100;
        var library = Library();
        var stock = Gta6Pso.Load(library);
        var before = Gta6ClothingKits.Read(stock);
        var donor = Gta6ClothingKits.DonorOf(before, Rpf9Names.Hash("tshirtsports_mr1_001_loose_cc_un_short_full"))!;
        var look = new Gta6WearableLook(0x1111, 0x2222, 0x3333, 0x4444, Masks: Gta6ClothingKits.MasksOf(before, donor.Drawable));
        byte[] With(int colours) => Gta6ClothingKits.Add(library, [.. Enumerable.Range(0, colours).Select(i => (0xABC00000 + (uint)i, donor.Kit, look with { Albedo = 0x5000 + (uint)i }))]);
        int[] BlocksOf(Gta6Pso pso) => [.. Enumerable.Range(1, pso.Blocks.Count).Where(b => pso.Blocks[b - 1].TypeHash == properties)];
        Assert.Equal(stock.Blocks.Select(b => b.TypeHash), Gta6Pso.Load(With(10)).Blocks.Select(b => b.TypeHash));

        var full = With(400);
        var pso = Gta6Pso.Load(full);
        Assert.True(pso.ChecksumValid);
        Assert.Equal(stock.Blocks.Count + 1, pso.Blocks.Count);
        Assert.Equal([.. BlocksOf(stock), BlocksOf(stock)[^1] + 1], BlocksOf(pso));
        Assert.All(BlocksOf(pso), b => Assert.True(pso.Blocks[b - 1].Length <= 0x100000));
        Assert.Equal(stock.Blocks[stock.RootIndex - 1].TypeHash, pso.Blocks[pso.RootIndex - 1].TypeHash);
        var kits = Gta6ClothingKits.Read(pso);
        string Told(Gta6Wearable kit) => $"{kit.Kit:X8} {kit.Parent:X8} {kit.Category:X8} {string.Join(',', kit.States)} {string.Join(',', kit.PedTypes)}";
        Assert.Equal(before.Select(Told), kits.Take(before.Count).Select(Told));
        Assert.Equal(400, kits.Count - before.Count);
        Assert.All(kits.Skip(before.Count).Select((kit, i) => (kit, i)), k =>
        {
            Assert.Equal(donor.PedTypes, k.kit.PedTypes);
            Assert.All(k.kit.States, s => Assert.Equal((0x1111ul, 0x5000 + (ulong)k.i), (s.Drawable, s.Albedo)));
        });
        // Every pointer leads to the start of an entry.
        for (int b = 1; b <= pso.Blocks.Count; b++)
        {
            var data = pso.Block(b).ToArray();
            foreach (int place in Gta6PsoPointers.In(pso, pso.Blocks[b - 1].TypeHash, data))
            {
                var (block, offset) = pso.Resolve(BitConverter.ToUInt64(data, place))!.Value;
                Assert.Equal(0, offset % (pso.Struct(pso.Blocks[block - 1].TypeHash)?.Size ?? 4));
                Assert.True(offset < pso.Blocks[block - 1].Length);
            }
        }
        // And more can be added to it.
        Assert.Equal(kits.Count + 1, Gta6ClothingKits.Read(Gta6Pso.Load(Gta6ClothingKits.Add(full, [(0xABD00000, donor.Kit, look)]))).Count);
    }

    // CJ's clothes, named after him, would otherwise take the installed ped's place without a word, and he them.
    [Theory]
    [InlineData("a_donor", "", "A ped named cj is installed")]
    [InlineData("", "a_donor", "A clothing pack named cj is installed")]
    public void APackDoesNotTakeThePlaceOfOneOfAnotherSort(string installed, string arriving, string told)
    {
        var folder = Directory.CreateTempSubdirectory("opensix-pack-names-");
        try
        {
            string mods = Path.Combine(folder.FullName, "mods"), state = Path.Combine(mods, Gta6AddonInstaller.StateFile), pack = Path.Combine(folder.FullName, "cj.o6ped");
            Directory.CreateDirectory(Path.GetDirectoryName(state)!);
            File.WriteAllText(state, JsonSerializer.Serialize(new Gta6AddonState { Packs = [new("cj", installed, "cj.o6ped")] }, Gta6PortOptions.Json));
            string before = File.ReadAllText(state);
            Gta6ModelPack.Write(pack, new Gta6PackManifest { Name = "cj", Donor = arriving }, new Dictionary<string, byte[]>());
            Assert.Contains(told, Gta6AddonInstaller.Refusal(mods, [pack]));
            Assert.Contains(told, Assert.Throws<InvalidOperationException>(() => Gta6AddonInstaller.Install(pack, folder.FullName, mods, null!)).Message);
            Assert.Equal(before, File.ReadAllText(state));
            File.Delete(state);
            Assert.Null(Gta6AddonInstaller.Refusal(mods, [pack]));
            string other = Path.Combine(folder.FullName, "other.o6ped");
            Gta6ModelPack.Write(other, new Gta6PackManifest { Name = "cj", Donor = installed }, new Dictionary<string, byte[]>());
            Assert.Contains("both named cj", Assert.Throws<InvalidOperationException>(() => Gta6AddonInstaller.Install([pack, other], folder.FullName, mods, null!)).Message);
            Assert.False(File.Exists(state));
            Assert.Empty(Directory.EnumerateFiles(mods, "*.o6ped", SearchOption.AllDirectories));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    // Taking clothes out drops their lines and the redirects of lists they alone were in; everything else stays as it was.
    [Fact]
    public void ClothesTakenOutLeaveNoLists()
    {
        List<Rpf9ManifestSection> before = [new("models", ["redirect A 10 x"]), new("parts", ["redirect A 20 old", "redirect A 30 old"]), new("rambo", ["add B 02 rambo"]),
            new("textures", ["redirect A 40 old"]), new("bags", ["add C 02 bags"]), new("clothes", ["redirect A 50 old"])];
        var after = Gta6AddonInstaller.Merge(before, new HashSet<string> { "bags" }, [("parts", "redirect A 20 new"), ("clothes", "redirect A 50 new")],
            new HashSet<string> { "redirect A 30", "redirect A 40" });
        Assert.Equal(["models: redirect A 10 x", "parts: redirect A 20 new", "rambo: add B 02 rambo", "clothes: redirect A 50 new"],
            after.SelectMany(section => section.Lines.Select(line => $"{section.Group}: {line}")));
    }

    // Its colours are those of its own number or name; others' never, even when it has none.
    [Theory]
    [InlineData("uppr_000_u", "uppr_000_u accs_001_u", "uppr_diff_000_a_uni uppr_diff_000_b_uni accs_diff_001_a_uni", "uppr_diff_000_a_uni uppr_diff_000_b_uni")]
    [InlineData("uppr_000_u", "uppr_000_u accs_001_u hand_002_r", "accs_diff_001_a_uni hand_diff_002_a_whi", "")]
    [InlineData("uppr_000_u", "uppr_000_u uppr_001_u", "uppr_diff_001_a_uni", "")]
    [InlineData("uppr_000_u", "uppr_000_u", "lowr_diff_000_a_uni", "")]
    [InlineData("uppr_004_u", "uppr_004_u uppr_001_u", "uppr_diff_001_a_uni uppr_diff_000_a_uni", "uppr_diff_000_a_uni")]
    [InlineData("uppr_004_u", "uppr_004_u uppr_005_u", "uppr_diff_000_a_uni", "")]
    [InlineData("uppr_004_u", "uppr_004_u", "uppr_diff_000_a_uni uppr_diff_001_a_uni", "")]
    [InlineData("uppr_000_u", "uppr_000_u accs_001_u", "uppr_000_u accs_001_u", "uppr_000_u")]
    [InlineData("uppr_000_u", "uppr_000_u", "blue red", "blue red")]
    [InlineData("uppr_000_u", "uppr_000_u accs_001_u", "blue red", "")]
    [InlineData("mp_m^uppr_000_u", "mp_m^uppr_000_u", "mp_f^uppr_diff_000_a_uni", "")]
    public void AGarmentTakesNoOthersColours(string mesh, string meshes, string textures, string expected)
    {
        static List<string> Files(string names, string extension) => [.. names.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(name => name + extension)];
        var colours = Gta6ClothingSource.ColourFiles(mesh + ".ydd", Files(meshes, ".ydd"), Files(textures, ".ytd"), []);
        Assert.Equal(Files(expected, ".ytd"), colours.Select(c => c.File));
        Assert.Equal(colours.Count, colours.Select(c => c.Letter).Distinct().Count());
    }

    // A place counts as covered when cloth lies over it or it has come a little way through, not when the cloth is open there.
    [Fact]
    public void OnlyCoveredPlacesCountAsCovered()
    {
        Vector3[] sheet = [new(0, -0.01f, 0), new(1, -0.01f, 0), new(1, -0.01f, 1), new(0, -0.01f, 1)];
        float Of(params Vector3[] places) => Gta6PedPartConverter.Covered([(sheet, [0, 1, 2, 0, 2, 3])], [.. places.Select(p => (p, -Vector3.UnitY))]);
        Assert.Equal(1, Of(new(0.2f, 0, 0.5f), new(0.8f, -0.02f, 0.5f)));
        Assert.Equal(0.5f, Of(new(0.2f, 0, 0.5f), new(1.2f, 0, 0.5f)));
        Assert.Equal(0, Of(new(0.2f, 0.2f, 0.5f), new(0.2f, -0.05f, 0.5f)));
        Assert.Equal(0, Of());
    }

    [Fact]
    public void SkinWithClothOnlyBeneathItComesThrough()
    {
        Vector3[] sheet = [new(0, -0.01f, 0), new(1, -0.01f, 0), new(1, -0.01f, 1), new(0, -0.01f, 1)];
        var cover = Gta6PedPartConverter.CoverOf([(sheet, [0, 1, 2, 0, 2, 3])],
            [.. ((Vector3[])[new(0.2f, 0, 0.5f), new(0.2f, -0.015f, 0.5f), new(0.2f, -0.05f, 0.5f), new(1.2f, 0, 0.5f)]).Select(p => (p, -Vector3.UnitY))]);
        Assert.Equal([Gta6PedPartConverter.Cover.Over, Gta6PedPartConverter.Cover.Under, Gta6PedPartConverter.Cover.None, Gta6PedPartConverter.Cover.None], cover);
    }

    // Passing over triangles several at a time finds what asking about every one of them does: cloth over a body, slivers,
    // triangles that lie along the line looked along or have no area, lines of any length, and numbers no vector divides.
    [Theory]
    [InlineData(1, 0.02f)]
    [InlineData(7, 0.5f)]
    [InlineData(1003, 0.03f)]
    [InlineData(4001, 0.004f)]
    [InlineData(6000, 0.05f)]
    public void CoverIsTheSameAsByEveryTriangle(int count, float size)
    {
        var random = new Random(count);
        Vector3 Any(float reach) => new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f) * reach;
        var positions = new List<Vector3>();
        var places = new List<(Vector3 Position, Vector3 Normal)>();
        for (int t = 0; t < count; t++)
        {
            var centre = Vector3.Normalize(Any(1)) * (0.15f + 0.02f * random.NextSingle());
            var (a, b, c) = (centre + Any(size), centre + Any(size), centre + Any(size));
            if (t % 5 == 1)
                c = a + (b - a) * 0.6f + Any(1e-5f);
            else if (t % 50 == 2)
                c = b;
            positions.AddRange([a, b, c]);
            var inPlane = Vector3.Normalize(b - a + (c - a) * random.NextSingle() + Any(1e-7f));
            if (t % 4 == 0 && float.IsFinite(inPlane.X))
                places.Add((centre + inPlane * (random.NextSingle() * 3 - 1.5f), inPlane));
        }
        for (int i = 0; i < 1500; i++)
        {
            var outward = Vector3.Normalize(Any(1));
            places.Add((outward * (0.12f + 0.08f * random.NextSingle()), i % 100 == 0 ? Vector3.Zero : i % 10 == 0 ? outward * (random.NextSingle() * 3) : outward));
        }
        places.Add((new Vector3(30, 0, 0), Vector3.UnitX));
        int split = count / 2 * 3;
        var found = Gta6PedPartConverter.CoverOf([(positions[..split], [.. Enumerable.Range(0, split)]), (positions[split..], [.. Enumerable.Range(0, positions.Count - split)])], places);
        var expected = places.Select(place =>
        {
            var cover = Gta6PedPartConverter.Cover.None;
            for (int t = 0; t < positions.Count; t += 3)
                if (Gta6PedPartConverter.Along(place.Position, place.Normal, positions[t], positions[t + 1], positions[t + 2]) is > -Gta6PedPartConverter.CoverWithin and < Gta6PedPartConverter.CoverBeyond and var distance &&
                    cover != Gta6PedPartConverter.Cover.Over)
                    cover = distance > -Gta6PedPartConverter.CoverSkin ? Gta6PedPartConverter.Cover.Over : Gta6PedPartConverter.Cover.Under;
            return cover;
        }).ToArray();
        Assert.Equal(expected, found);
        if (count > 1000)
            Assert.Equal(3, expected.Distinct().Count());
        Assert.All(Gta6PedPartConverter.CoverOf([], places), cover => Assert.Equal(Gta6PedPartConverter.Cover.None, cover));
    }

    [Fact]
    public void AMeshOfLooseTrianglesIsTold()
    {
        Assert.Equal(1, Gta6PedPartConverter.LooseTriangles(6, [0, 1, 2, 3, 4, 5]));
        Assert.Equal(0, Gta6PedPartConverter.LooseTriangles(4, [0, 1, 2, 0, 2, 3]));
        Assert.Equal(0, Gta6PedPartConverter.LooseTriangles(0, []));
    }

    [Theory]
    [InlineData(null, null, false, true)] // nothing says: a guess
    [InlineData(null, true, true, false)]
    [InlineData(null, false, false, false)]
    [InlineData("jason", true, false, false)]
    [InlineData("female", null, true, false)]
    public void AWearerNobodyNamedIsAGuess(string? given, bool? named, bool female, bool guessed) =>
        Assert.Equal((female, guessed), Gta6ClothingPort.WearerOf(given, named));

    // The measured limit between tops that take their donor's marks for covered skin and those that don't: the game's own long
    // sleeves cover all a T-shirt does, but a T-shirt far from all of what they do.
    [Gta6GameFact]
    public void ATShirtDoesNotCoverTheSkinOfLongSleeves()
    {
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        Gta6Drawable Of(string name)
        {
            var (data, flags, kind) = Gta6PedAssembly.ExtractPart(Gta6Folder, keys, name)!.Value;
            return Gta6DrawableFile.Load(data, flags, kind).Drawables[0];
        }
        var skin = Gta6BodySkin.Of(Gta6PedAssembly.LoadBodySkinDrawables(Gta6Folder, keys, false));
        Gta6Drawable shirt = Of("tshirtcrewneck_mr1_012_regular_cc_un_short_full"), sleeves = Of("tshirtcrewneck_mr1_000_slim_cc_un_long_full");
        Assert.InRange(Gta6ClothingCheck.CoversSkinOf(shirt, sleeves, skin), 0.3f, 0.85f);
        Assert.InRange(Gta6ClothingCheck.CoversSkinOf(sleeves, shirt, skin), 0.85f, 1);
        Assert.Equal(1, Gta6ClothingCheck.CoversSkinOf(shirt, shirt, skin));
    }

    // Replacing a garment changes the kits that wear it and no others.
    [Gta6GameFact]
    public void ReplacingAGarmentDressesOnlyItsKits()
    {
        var library = Library();
        var before = Gta6ClothingKits.Read(Gta6Pso.Load(library));
        var wearing = Gta6ClothingKits.Wearing(before, Rpf9Names.Hash(Shirt)).Select(k => k.Kit).ToHashSet();
        var (file, changed) = Gta6ClothingKits.Replace(library, Rpf9Names.Hash(Shirt), [new(0x1111, 0x2222, 0x3333, 0x4444)]);
        Assert.Equal(library.Length, file.Length);
        Assert.Equal(wearing, changed.ToHashSet());
        var after = Gta6ClothingKits.Read(Gta6Pso.Load(file));
        Assert.All(before.Zip(after), pair => Assert.True(wearing.Contains(pair.First.Kit) || Same(pair.First, pair.Second)));
        Assert.DoesNotContain(after, k => k.Drawable == Rpf9Names.Hash(Shirt));
        Assert.All(before.Zip(after), pair => Assert.Equal(pair.First.States.Select(s => s.Layer), pair.Second.States.Select(s => s.Layer)));
    }

    // Trousers in place of shorts hide the calves, too: the kits get the layer and lists of the trousers they are modelled on.
    [Gta6GameFact]
    public void AReplacementHidesWhatItsDonorHides()
    {
        var library = Library();
        var before = Gta6ClothingKits.Read(Gta6Pso.Load(library));
        ulong shorts = Rpf9Names.Hash("shortscargo_mr1_001_regular_mw_long_full");
        var trousers = Gta6ClothingKits.DonorOf(before, Rpf9Names.Hash("pantschinos_mr1_001_loose_hw_long_full"))!;
        var (file, changed) = Gta6ClothingKits.Replace(library, shorts, [new(0x1111, 0x2222, 0x3333, 0x4444)], trousers.Kit);
        var pso = Gta6Pso.Load(file);
        var after = Gta6ClothingKits.Read(pso);
        var names = changed.ToHashSet();
        Assert.All(before.Zip(after), pair => Assert.True(names.Contains(pair.First.Kit) || Same(pair.First, pair.Second)));
        var wearing = after.Where(k => names.Contains(k.Kit) && k.Drawable == 0x1111).ToList();
        Assert.NotEmpty(wearing);
        string Lists(Gta6Wearable kit) => string.Join("|", Gta6ClothingKits.HiddenBy(pso, kit).Select(l => $"{l.Layer:X8}:{Convert.ToHexString(l.Pieces)}"));
        Assert.Contains(GtaHash.Joaat("layer_2").ToString("X8"), Lists(trousers));
        Assert.All(wearing, kit => Assert.Equal((trousers.States[0].Layer, Lists(trousers)), (kit.States[0].Layer, Lists(kit))));
    }

    // The lists of hidden mesh pieces have 256 bits: the T-shirt hides the upper body's pieces past the first 32, too.
    [Gta6GameFact]
    public void TheListsOfHiddenPiecesAreReadWhole()
    {
        var xml = System.Text.Encoding.UTF8.GetString(Gta6PsoXml.Write(Gta6Pso.Load(Library()), new Gta6PsoNames()).Xml);
        var bits = System.Text.RegularExpressions.Regex.Matches(xml, @"\bBIT(\d+)\b").Select(m => int.Parse(m.Groups[1].Value)).ToHashSet();
        Assert.Contains(bits, bit => bit >= 200);
        Assert.All(bits, bit => Assert.InRange(bit, 0, 255));
    }

    // A replaced garment keeps no mesh of the old one: Jason's T-shirt was worn as the old shirt's cut-away mesh, open at
    // the back, in the new shirt's texture.
    [Gta6GameFact]
    public void AReplacedGarmentKeepsNoMeshOfTheOldOne()
    {
        const string worn = "tshirtcrewneck_mr1_012_regular_cc_un_short_full";
        var library = Library();
        var before = Gta6ClothingKits.Read(Gta6Pso.Load(library)).ToDictionary(k => k.Kit);
        var (file, changed) = Gta6ClothingKits.Replace(library, Rpf9Names.Hash(worn), [new(0x1111, 0x2222, 0x3333, 0x4444)]);
        var after = Gta6ClothingKits.Read(Gta6Pso.Load(file)).Where(k => changed.Contains(k.Kit)).ToList();
        Assert.Contains(changed, kit => before[kit].States.Any(s => s.CutAway == Rpf9Names.Hash("tshirtcrewneck_mr1_012_regular_cc_un_short_cull_00")));
        Assert.All(after.SelectMany(k => k.States), s => Assert.True(s.Drawable is 0 or 0x1111 && s.CutAway is 0 or 0x1111));
    }

    // Every kit of a replaced garment has one of the new one's textures and nothing of the old one's tint: the T-shirt's
    // variants, most of them without states, were told apart by their presets, and tinted a white shirt black.
    [Gta6GameFact]
    public void AReplacementHasItsOwnColoursInEveryKit()
    {
        const string worn = "tshirtcrewneck_mr1_012_regular_cc_un_short_full";
        var library = Library();
        var before = Gta6ClothingKits.Read(Gta6Pso.Load(library)).ToDictionary(k => k.Kit);
        ulong[] albedos = [0x2222, 0x2223, 0x2224];
        var (file, changed) = Gta6ClothingKits.Replace(library, Rpf9Names.Hash(worn), [.. albedos.Select(albedo => new Gta6WearableLook(0x1111, albedo, 0x3333, 0x4444))]);
        var after = Gta6ClothingKits.Read(Gta6Pso.Load(file)).ToDictionary(k => k.Kit);
        Assert.Contains(changed, kit => before[kit].States.Count == 0 && !before[kit].Untinted);
        Assert.All(changed, kit => Assert.True(after[kit].Untinted));
        ulong Shown(uint kit) => after[kit].States.Count > 0 ? after[kit].States[0].Albedo : Shown(after[kit].Parent);
        Assert.All(changed.Select((kit, i) => (kit, i)), k => Assert.Equal(albedos[k.i % 3], Shown(k.kit)));
        Assert.All(changed.Where(kit => before[kit].States.Count == 0 && after[kit].States.Count > 0), kit => Assert.All(after[kit].States, s => Assert.Equal(0ul, s.Drawable)));
        Assert.All(before.Values.Where(k => !changed.Contains(k.Kit)), k => Assert.True(Same(k, after[k.Kit]) && k.Untinted == after[k.Kit].Untinted));
    }

    // A new garment shows its own colours whatever its donor's kit does: a red backpack came out black.
    [Gta6GameFact]
    public void ANewKitTakesNoTintFromItsDonor()
    {
        var library = Library();
        var donor = Gta6ClothingKits.DonorOf(Gta6ClothingKits.Read(Gta6Pso.Load(library)), Rpf9Names.Hash("bagstrapbackpack_mr1_000_regular_ws00_full"))!;
        Assert.False(donor.Untinted);
        var after = Gta6ClothingKits.Read(Gta6Pso.Load(Gta6ClothingKits.Add(library, [(0xABC00001, donor.Kit, new(0x1111, 0x2222, 0x3333, 0x4444))])));
        Assert.True(after[^1].Untinted);
        Assert.False(after.First(k => k.Kit == donor.Kit).Untinted);
    }

    // Two heads on the same bones: the second's nose 4 cm higher and 1 cm further back, its crown 2 cm higher.
    [Fact]
    public void HeadsAreComparedByNoseAndCrown()
    {
        static Vector3[] Head(float nose, float front, float crown) =>
            [new(0, 0, crown), new(0, front, nose), new(0.005f, front + 0.01f, nose + 0.02f), new(0, front - 0.02f, crown - 0.22f), new(0.05f, front - 0.05f, nose)];
        var (face, top) = Gta6HeadFit.Apart(Head(0.71f, -0.12f, 0.846f), Head(0.67f, -0.13f, 0.826f))!.Value;
        Assert.Equal(-0.04f, face.Z, 0.0001f);
        Assert.Equal(-0.01f, face.Y, 0.0001f);
        Assert.Equal(-0.02f, top, 0.0001f);
        Assert.Null(Gta6HeadFit.Apart([new(0, 0, 1)], Head(0.67f, -0.13f, 0.826f)));
    }

    // What a ped's garment for the head was made for is the head in its folder, or the mod's only ones, but no other ped's.
    [Fact]
    public void AHeadIsTheOwnPeds()
    {
        string mod = Directory.CreateTempSubdirectory("opensix-heads").FullName;
        try
        {
            string File(params string[] path)
            {
                string file = Path.Combine([mod, .. path]);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                System.IO.File.WriteAllText(file, "");
                return file;
            }
            string glasses = File("cj", "accs_006_u.ydd"), second = File("cj", "head_001_r.ydd"), first = File("cj", "head_000_r.ydd"), extra = File("extra", "accs_001_u.ydd");
            string[] all = [glasses, second, first, extra];
            Assert.Equal(first, Gta6ClothingSource.HeadOf(glasses, all));
            Assert.Equal(first, Gta6ClothingSource.HeadOf(extra, all));
            Assert.Null(Gta6ClothingSource.HeadOf(extra, [.. all, File("other", "head_000_r.ydd")]));
            Assert.Null(Gta6ClothingSource.HeadOf(File("streamed", "mp_m^accs_000_u.ydd"), all));
        }
        finally
        {
            Directory.Delete(mod, recursive: true);
        }
    }

    // A strap 6 cm over both shoulders is told; one lying on them is not.
    [Fact]
    public void StrapsOverTheShouldersAreMeasured()
    {
        var skin = new List<Vector3>();
        for (int x = -20; x <= 20; x++)
            for (int y = -5; y <= 5; y++)
                skin.Add(new(x * 0.01f, y * 0.01f, 0.55f - MathF.Abs(y) * 0.005f));
        (Vector3[] Positions, int[] Triangles) Straps(float over) =>
            ([.. new[] { -1, 1 }.SelectMany(side => new Vector3[] { new(side * 0.06f, -0.05f, 0.55f + over), new(side * 0.16f, -0.05f, 0.55f + over), new(side * 0.06f, 0.05f, 0.55f + over), new(side * 0.16f, 0.05f, 0.55f + over) })],
                [0, 1, 2, 1, 3, 2, 4, 5, 6, 5, 7, 6]);
        var (high, low) = (Straps(0.06f), Straps(0.01f));
        Assert.Equal(0.06f, Gta6PedPartConverter.OverShoulders(high.Positions, high.Triangles, skin)!.Value.Gap, 0.001f);
        Assert.NotNull(Gta6ClothingCheck.Misplaced("vest", high.Positions, high.Triangles, skin, []));
        Assert.Null(Gta6ClothingCheck.Misplaced("vest", low.Positions, low.Triangles, skin, []));
        Assert.Null(Gta6PedPartConverter.OverShoulders([.. high.Positions.Select(p => p - new Vector3(0, 0, 0.3f))], high.Triangles, skin));
    }

    // Plates 6 cm off chest and back come in on both sides, what is between them less; plates lying on stay as they are.
    [Fact]
    public void WhatHangsOffTheBackIsDrawnIn()
    {
        var skin = new List<Vector3>();
        for (int x = -20; x <= 20; x++)
            for (int z = -10; z <= 55; z++)
                skin.AddRange([new(x * 0.01f, -0.1f, z * 0.01f), new(x * 0.01f, 0.12f, z * 0.01f)]);
        (Vector3[] Positions, int[] Triangles) Plates(float front, float back) =>
            ([.. new[] { -0.1f - front, 0.12f + back }.SelectMany(y => new Vector3[] { new(-0.1f, y, 0.1f), new(0.1f, y, 0.1f), new(-0.1f, y, 0.4f), new(0.1f, y, 0.4f) }), new(0.2f, 0.01f + (back - front) / 2, 0.3f)],
                [0, 1, 2, 1, 3, 2, 4, 5, 6, 5, 7, 6]);
        var (off, on) = (Plates(0.06f, 0.06f), Plates(0.02f, 0.02f));
        Assert.Equal(0.06f, Gta6PedPartConverter.OffTrunk(off.Positions, off.Triangles, skin, back: true)!.Value.Gap, 0.001f);
        Assert.NotNull(Gta6ClothingCheck.Misplaced("vest", off.Positions, off.Triangles, skin, []));
        var (front, back) = Gta6PedPartConverter.DrawIn(off.Positions, off.Triangles, skin);
        Assert.InRange(front, 0.03f, 0.06f);
        Assert.Equal(front, back, 0.001f);
        Assert.Equal(-0.16f + front, off.Positions[0].Y, 0.001f);
        Assert.Equal(0.18f - back, off.Positions[4].Y, 0.001f);
        Assert.Equal(0.01f, off.Positions[8].Y, 0.001f);
        Assert.Null(Gta6ClothingCheck.Misplaced("vest", off.Positions, off.Triangles, skin, []));
        Assert.Equal((0, 0), Gta6PedPartConverter.DrawIn(on.Positions, on.Triangles, skin));
    }

    // Of a full mask's list of hidden head pieces a half mask keeps those it covers; the other lists stay, and a mask that
    // covers all of them keeps the whole list.
    [Gta6GameFact]
    public void OnlyCoveredPiecesOfTheHeadAreHidden()
    {
        var library = Library();
        var pso = Gta6Pso.Load(library);
        var before = Gta6ClothingKits.Read(pso);
        uint head = GtaHash.Joaat("layer_0");
        ulong full = Rpf9Names.Hash("maskstactical_mr1_000_fc_un_full");
        var donor = Gta6ClothingKits.DonorOf(before, full)!;
        List<int> Pieces(Gta6Pso file, Gta6Wearable kit) => Gta6ClothingKits.HiddenBy(file, kit).Where(l => l.Layer == head)
            .SelectMany(l => Enumerable.Range(1, 256).Where(piece => (l.Pieces[(piece - 1) / 8] >> (piece - 1) % 8 & 1) != 0)).ToList();
        List<string> Others(Gta6Pso file, Gta6Wearable kit) => [.. Gta6ClothingKits.HiddenBy(file, kit).Where(l => l.Layer != head).Select(l => $"{l.Layer:X8}:{Convert.ToHexString(l.Pieces)}")];
        var all = Pieces(pso, donor);
        Assert.Contains(1, all);
        var look = new Gta6WearableLook(0x1111, 0x2222, 0x3333, 0x4444);
        var changed = Gta6Pso.Load(Gta6ClothingKits.Add(library, [(0xABC00001, donor.Kit, look), (0xABC00002, donor.Kit, look with { CoversHead = [51, 52, 200] }),
            (0xABC00003, donor.Kit, look with { CoversHead = [] }), (0xABC00004, donor.Kit, look with { CoversHead = all })]));
        var after = Gta6ClothingKits.Read(changed);
        Assert.All(before.Zip(after), pair => Assert.True(Same(pair.First, pair.Second)));
        Assert.Equal([all, [51, 52], [], all], after.TakeLast(4).Select(kit => Pieces(changed, kit)));
        Assert.NotEmpty(Others(pso, donor));
        Assert.All(after.TakeLast(4), kit => Assert.Equal(Others(pso, donor), Others(changed, kit)));
        // In place of the mask itself, too.
        var (file, kits) = Gta6ClothingKits.Replace(library, full, [look with { CoversHead = [51, 52] }]);
        var replaced = Gta6Pso.Load(file);
        Assert.Equal([51, 52], Pieces(replaced, Gta6ClothingKits.Read(replaced).First(kit => kit.Kit == donor.Kit)));
        Assert.Contains(donor.Kit, kits);
    }

    // The game's own glasses, masks, rigs and backpacks sit where the check wants a ported one; 5 cm higher they don't (a jacket
    // whose lower layers then come over the shoulders not until 8 cm).
    [Gta6GameTheory]
    [InlineData("glasses", false, "shadesaviators_mr1_001_regular_ws00_full")]
    [InlineData("glasses", false, "specsrectangle_mr1_003_regular_ws00_full")]
    [InlineData("glasses", true, "shadeswrap_fr1_007_regular_ws00_full")]
    [InlineData("glasses", true, "specsrectangle_fr1_003_regular_ws00_full")]
    [InlineData("mask", false, "maskstactical_mr1_000_fc_un_full")]
    [InlineData("mask", false, "wrapbandana_mr1_000_regular_ws00_full")]
    [InlineData("mask", true, "maskstactical_fr1_000_fc_un_full")]
    [InlineData("mask", true, "wrapbandana_fr1_000_regular_ws00_full")]
    [InlineData("vest", false, "gilettactical_mr1_000_regular_c_full")]
    [InlineData("top", false, "tshirtsports_mr1_001_loose_cc_un_short_full")]
    [InlineData("top", false, "hoodiepullover_mr1_003_regular_c_hd_long_full")]
    [InlineData("top", true, "jackettrack_fr1_001_regular_o_hl_long_full", 0.08f)]
    [InlineData("bag", false, "bagstrapbackpack_mr1_000_regular_ws00_full")]
    [InlineData("bag", true, "bagstrapbackpack_fr1_000_regular_ws00_full")]
    public void TheGamesOwnGarmentsAreInPlace(string kind, bool female, string part, float higher = 0.05f)
    {
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        List<DrawableGeometry> Mesh(string name)
        {
            var (data, flags, type) = Gta6PedAssembly.ExtractPart(Gta6Folder, keys, name)!.Value;
            return Gta6ClothingPort.MostDetailed(Gta6DrawableFile.Load(data, flags, type).Drawables[0]);
        }
        var head = Mesh(female ? "player_story000_00_head_fr1_lat_000_m" : "player_story000_01_head_mr1_cau_000_m").SelectMany(g => g.Positions()).ToList();
        var skin = Gta6PedAssembly.LoadBodySkin(Gta6Folder, keys, female).SelectMany(g => g.Positions()).ToList();
        var geometries = Mesh(part);
        var positions = geometries.SelectMany(g => g.Positions()).ToList();
        var triangles = new List<int>();
        for (int g = 0, first = 0; g < geometries.Count; first += geometries[g++].VertexCount)
            triangles.AddRange(geometries[g].Indices.Select(index => first + index));
        Assert.Null(Gta6ClothingCheck.Misplaced(kind, positions, triangles, skin, head));
        Assert.NotNull(Gta6ClothingCheck.Misplaced(kind, [.. positions.Select(p => p + new Vector3(0, 0, higher))], triangles, skin, head));
        if (kind == "vest")
            Assert.NotNull(Gta6ClothingCheck.Misplaced(kind, [.. positions.Select(p => p + new Vector3(0, higher, 0))], triangles, skin, head));
    }

    // A garment's own skeleton keeps its bones' order (its vertices refer to them by index), stands them where GTA V's peds
    // have them, and gains the ones it leaves out.
    [Fact]
    public void AGarmentsBonesStandWhereThePedHasThem()
    {
        var own = new Skeleton();
        own.Bones.Add(new Bone("SKEL_ROOT", 0, -1, Matrix4x4.Identity));
        own.Bones.Add(new Bone("SKEL_Head", 31086, 0, Matrix4x4.Identity));
        own.Bones.Add(new Bone("MH_Something", 999, 1, Matrix4x4.CreateTranslation(0, 0, 0.1f)));
        var full = PedBindPose.Complete(own);
        Assert.Equal(["SKEL_ROOT", "SKEL_Head", "MH_Something"], full.Bones.Take(3).Select(b => b.Name));
        Assert.Equal(PedBindPose.Of("SKEL_Head"), full.Bones[1].Global);
        Assert.InRange(full.Bones[1].Global.Translation.Z, 0.5f, 0.8f);
        Assert.Contains(full.Bones, b => b.Name == "SKEL_L_Foot" && b.Global.Translation.Z < -0.7f);
        Assert.Equal(full.Bones.Count, full.Bones.Select(b => b.Name).Distinct().Count());
        Assert.InRange(Vector3.Distance(full.Bones[1].Global.Translation, full.Bones[2].Global.Translation), 0.099f, 0.101f);
    }

    static Gta6Skeleton TwoLegs()
    {
        var bones = new List<Gta6Bone>();
        foreach (var (name, parent) in new[] { ("SKEL_ROOT", -1), ("SKEL_L_Thigh", 0), ("BM_L_Thigh", 1), ("SKEL_R_Thigh", 0), ("BM_R_Thigh", 3) })
            bones.Add(new Gta6Bone(bones.Count, name, GtaHash.Joaat(name), 0, parent, Quaternion.Identity, Vector3.Zero, Vector3.One));
        return new Gta6Skeleton(bones);
    }

    // Trousers take the bones of the skin under them, of their own leg even where the other one is nearer, and the vertices
    // of a seam the same ones; what has no skin of its limb near it keeps its own.
    [Fact]
    public void AGarmentHangsOnTheSkinOfItsOwnLimb()
    {
        var body = TwoLegs();
        uint left = GtaHash.Joaat("BM_L_Thigh"), right = GtaHash.Joaat("BM_R_Thigh");
        var skin = new Gta6BodySkin([new(-0.03f, 0, 0), new(-0.03f, 0, 0.01f), new(0.02f, 0, 0), new(0.02f, 0, 0.01f)],
            [[(left, 1)], [(left, 1)], [(right, 1)], [(right, 1)]]);
        Vector3[] cloth = [new(0, 0, 0), new(0, 0, 0), new(0.01f, 0, 0), new(5, 0, 0)];
        (int, float)[][] own = [[(1, 1)], [(1, 1)], [(3, 1)], [(1, 1)]];
        var followed = Gta6PedPartConverter.FollowSkin(cloth, own, skin, body);
        Assert.Equal((2, 1f), Assert.Single(followed[0]));
        Assert.Same(followed[0], followed[1]);
        Assert.Equal((4, 1f), Assert.Single(followed[2]));
        Assert.Same(own[3], Gta6PedPartConverter.FollowSkin(cloth, own, new Gta6BodySkin([new(0.02f, 0, 0)], [[(right, 1)]]), body)[3]);
    }

    // The copy worn under other clothes comes closer to the skin with its layers in order, as one at a seam, and the hem hangs on.
    [Gta6GameTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheCopyForUnderOtherClothesLiesCloser(bool female)
    {
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        var body = Gta6PedAssembly.LoadBodySkeleton(Gta6Folder, keys, female ? Gta6ClipMatch.DefaultFemaleBody : Gta6ClipMatch.DefaultMaleBody);
        var skin = Gta6BodySkin.Of(Gta6PedAssembly.LoadBodySkinDrawables(Gta6Folder, keys, female));
        var bones = body.ToSkeleton().Bones;
        float Height(string name) => bones[body.IndexOf(GtaHash.Joaat(name))].Global.Translation.Z;
        var trunk = Enumerable.Range(0, skin.Points.Count).Where(i => MathF.Abs(skin.Points[i].X) < 0.08f).ToList();
        var chest = trunk.Where(i => skin.Points[i].Z > Height("SKEL_Spine2") + 0.02f && skin.Points[i].Z < Height("SKEL_Spine3") + 0.08f).Take(200).ToList();
        var hem = trunk.Where(i => skin.Points[i].Z < Height("SKEL_Spine0") - 0.02f && skin.Points[i].Z > Height("SKEL_Spine0") - 0.08f).Take(200).ToList();
        Assert.NotEmpty(chest);
        Assert.NotEmpty(hem);
        int spine = body.IndexOf(GtaHash.Joaat("SKEL_Spine2"));
        List<Vector3> Cloth(IEnumerable<int> on, float off) => [.. on.Select(i => skin.Points[i] + skin.Normals![i] * off)];
        float[] Depths(List<Vector3> cloth, List<int> on) => [.. cloth.Select((p, k) => Vector3.Dot(p - skin.Points[on[k]], skin.Normals![on[k]]))];
        List<Vector3> Drawn(List<int> on, float off)
        {
            var cloth = Cloth(on, off);
            Gta6PedPartConverter.DrawToSkin(cloth, [.. on.Select(i => skin.Normals![i])], [.. cloth.Select(_ => new[] { (spine, 1f) })], skin, body);
            return cloth;
        }
        // Its lining, 3 mm inside it, goes along and stays inside everywhere.
        var lined = Cloth(chest, 0.012f).Concat(Cloth(chest, 0.009f)).ToList();
        Gta6PedPartConverter.DrawToSkin(lined, [.. chest.Select(i => skin.Normals![i]), .. chest.Select(i => -skin.Normals![i])], [.. lined.Select(_ => new[] { (spine, 1f) })], skin, body);
        float[] outsides = Depths(lined[..chest.Count], chest), linings = Depths(lined[chest.Count..], chest);
        float outside = outsides.Average();
        Assert.InRange(outside, 0.003f, 0.007f);
        Assert.All(linings.Zip(outsides), pair => Assert.InRange(pair.First, 0, pair.Second - 0.001f));
        Assert.Equal(Cloth(hem, 0.02f), Drawn(hem, 0.02f));
        // A tight top is drawn in as well, not as far; a loose one is left alone.
        var bust = Cloth(chest, 0.022f);
        Gta6PedPartConverter.DrawToSkin(bust, [.. chest.Select(i => skin.Normals![i])], [.. bust.Select(_ => new[] { (spine, 1f) })], skin, body, Gta6PedPartConverter.Closeness.Tight);
        Assert.InRange(Depths(bust, chest).Average(), outside, 0.0111f);
        // Two layers of it, both facing out, stay in order and apart.
        var layers = Cloth(chest, 0.022f).Concat(Cloth(chest, 0.026f)).ToList();
        Gta6PedPartConverter.DrawToSkin(layers, [.. chest.Concat(chest).Select(i => skin.Normals![i])], [.. layers.Select(_ => new[] { (spine, 1f) })], skin, body, Gta6PedPartConverter.Closeness.Tight);
        float[] inner = Depths(layers[..chest.Count], chest), outer = Depths(layers[chest.Count..], chest);
        Assert.All(inner.Zip(outer), pair => Assert.InRange(pair.Second - pair.First, 0.002f, 0.006f));
        Assert.True(Gta6PedPartConverter.IsTight(Cloth(hem, 0.012f), skin));
        Assert.False(Gta6PedPartConverter.IsTight(Cloth(hem, 0.035f), skin));
    }

    // Trousers cut wide come in round the hips to where the game's own are, their lining inside them; down the legs they stay.
    [Gta6GameTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TrousersAreDrawnInRoundTheHips(bool female)
    {
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        var body = Gta6PedAssembly.LoadBodySkeleton(Gta6Folder, keys, female ? Gta6ClipMatch.DefaultFemaleBody : Gta6ClipMatch.DefaultMaleBody);
        var skin = Gta6BodySkin.Of(Gta6PedAssembly.LoadBodySkinDrawables(Gta6Folder, keys, female));
        List<int> Between(float low, float high) => [.. Enumerable.Range(0, skin.Points.Count).Where(i => MathF.Abs(skin.Points[i].X) < 0.25f &&
            MathF.Abs(skin.Normals![i].Z) < 0.5f && skin.Points[i].Z > low && skin.Points[i].Z < high)];
        float[] Drawn(List<int> on, float off, float lining)
        {
            Assert.NotEmpty(on);
            List<Vector3> cloth = [.. on.Select(i => skin.Points[i] + skin.Normals![i] * off), .. on.Select(i => skin.Points[i] + skin.Normals![i] * lining)];
            var own = on.Select(i => skin.Influences[i].Select(entry => (Bone: body.IndexOf(entry.Bone), entry.Weight)).Where(entry => entry.Bone >= 0).ToArray()).ToList();
            Gta6PedPartConverter.DrawToSkin(cloth, [.. on.Select(i => skin.Normals![i]), .. on.Select(i => -skin.Normals![i])], [.. own, .. own], skin, body, Gta6PedPartConverter.Closeness.Trousers);
            return [.. cloth.Select((p, k) => Vector3.Dot(p - skin.Points[on[k % on.Count]], skin.Normals![on[k % on.Count]]))];
        }
        var waist = Between(0, 0.08f);
        var depths = Drawn(waist, 0.035f, 0.031f);
        float[] outside = [.. depths[..waist.Count].Order()], inside = depths[waist.Count..];
        Assert.InRange(outside[outside.Length / 2], 0.007f, 0.014f);
        Assert.InRange(outside[outside.Length * 9 / 10], 0.007f, 0.018f);
        Assert.All(inside.Zip(depths), pair => Assert.True(pair.First > 0 && pair.First < pair.Second));
        var thighs = Between(-0.3f, -0.17f);
        Assert.All(Drawn(thighs, 0.035f, 0.031f)[..thighs.Count], depth => Assert.Equal(0.035f, depth, 0.0001f));
    }

    // The game's own trousers and shorts are told from its skirts; trousers standing 3 cm further off are left alone.
    [Gta6GameTheory]
    [InlineData("pantsjeans_mr1_006_loose_mw_long_full", false, true)]
    [InlineData("pantscargo_mr1_010_loose_mw_long_full", false, true)]
    [InlineData("shortsjeans_mr1_000_slim_lw_mid_full", false, true)]
    [InlineData("pantsdress_fr1_007_flared_hw_long_full", true, true)]
    [InlineData("skirtboho_fr1_001_regular_hw_long_full", true, false)]
    [InlineData("skirtpencil_fr1_000_slim_hw_mid_full", true, false)]
    [InlineData("skirtpencil_fr1_003_regular_mw_high_full", true, false)]
    public void TrousersAreToldFromSkirts(string part, bool female, bool legs)
    {
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        var skin = Gta6BodySkin.Of(Gta6PedAssembly.LoadBodySkinDrawables(Gta6Folder, keys, female));
        var (data, flags, kind) = Gta6PedAssembly.ExtractPart(Gta6Folder, keys, part)!.Value;
        var geometries = Gta6DrawableFile.Load(data, flags, kind).Drawables[0].Model.Lods.First(lod => lod.Count > 0);
        bool Told(float further) => Gta6PedPartConverter.HasLegs(geometries.Select(geometry =>
            ((IReadOnlyList<Vector3>)[.. geometry.Positions().Zip(geometry.Normals()!, (p, n) => p + n * further)], (IReadOnlyList<int>)[.. geometry.Indices.Select(i => (int)i)])), skin);
        Assert.Equal(legs, Told(0));
        Assert.False(Told(0.03f));
    }

    // Cloth with a lining 3 mm inside it, joined at one rim, over skin it partly sinks into: both go out together, the lining
    // stays inside, the rim stays closed and no place moves far from what its neighbour does.
    [Fact]
    public void ClothAndLiningArePushedOutAsOne()
    {
        const int across = 30, along = 40;
        const float step = 0.005f, margin = 0.012f;
        var skin = new List<Vector3>();
        for (int x = -5; x < across + 5; x++)
            for (int z = -5; z < along + 5; z++)
                skin.Add(new(x * step, 0, z * step));
        var skinNormals = skin.Select(_ => -Vector3.UnitY).ToList();
        var places = new List<Vector3>();
        var facing = new List<List<Vector3>>();
        var lining = new List<bool>();
        // From 8 mm inside the skin at one side to 20 mm over it at the other.
        for (int layer = 0; layer < 2; layer++)
            for (int x = 0; x < across; x++)
                for (int z = layer; z < along; z++)
                {
                    places.Add(new(x * step, 0.008f - 0.028f * x / (across - 1) + 0.003f * layer, z * step));
                    facing.Add([layer == 0 ? -Vector3.UnitY : Vector3.UnitY]);
                    lining.Add(layer == 1);
                }
        int At(int layer, int x, int z) => layer == 0 || z == 0 ? x * along + z : across * along + x * (along - 1) + z - 1;
        var neighbours = places.Select(_ => new List<int>()).ToArray();
        void Join(int a, int b)
        {
            neighbours[a].Add(b);
            neighbours[b].Add(a);
        }
        for (int layer = 0; layer < 2; layer++)
            for (int x = 0; x < across; x++)
                for (int z = 0; z < along; z++)
                {
                    if (z + 1 < along)
                        Join(At(layer, x, z), At(layer, x, z + 1));
                    if (x + 1 < across)
                        Join(At(layer, x, z), At(layer, x + 1, z));
                }
        var moves = Gta6PedPartConverter.MoveAsOne(places, [.. lining], [.. facing], neighbours, skin, skinNormals, new([.. skin]), (_, _) => margin, 0.05f);
        var moved = places.Zip(moves, (place, move) => place + move).ToArray();
        for (int x = 0; x < across; x++)
            for (int z = 0; z < along; z++)
            {
                Assert.True(-moved[At(0, x, z)].Y > margin - 0.0005f, $"{x}, {z}: {-moved[At(0, x, z)].Y}");
                if (z > 0)
                    Assert.InRange(moved[At(1, x, z)].Y - moved[At(0, x, z)].Y, 0.0025f, 0.0095f);
                foreach (int near in neighbours[At(1, x, z)])
                    Assert.InRange(Vector3.Distance(moves[At(1, x, z)], moves[near]), 0, 0.003f);
            }
        // Where the cloth hung clear of the skin, away from the pushed part, it stays.
        Assert.Equal(Vector3.Zero, moves[At(0, across - 1, 20)]);
    }

    // A lining 3 mm within the cloth, out through it at one spot: there it goes back in; the cloth, the rest of the lining,
    // the underside of a crease and a rivet through the cloth stay.
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // with a part of what is out folded over, its front outward
    public void ALiningOutThroughTheClothGoesBackIn(bool folded)
    {
        const int side = 30;
        const float step = 0.005f;
        var skin = Enumerable.Range(0, side * side).Select(i => new Vector3(i / side * step, 0, i % side * step)).ToList();
        var body = new Gta6BodySkin(skin, [.. skin.Select(_ => Array.Empty<(uint, float)>())], [.. skin.Select(_ => -Vector3.UnitY)]);
        var positions = new List<Vector3>();
        var triangles = new List<int>();
        void Sheet(Func<int, int, Vector3> at, int across, int along, bool outward)
        {
            int first = positions.Count;
            for (int x = 0; x < across; x++)
                for (int z = 0; z < along; z++)
                    positions.Add(at(x, z));
            for (int x = 0; x + 1 < across; x++)
                for (int z = 0; z + 1 < along; z++)
                {
                    int a = first + x * along + z, b = a + along, c = b + 1, d = a + 1;
                    triangles.AddRange(outward ? [a, b, c, a, c, d] : [a, c, b, a, d, c]);
                }
        }
        bool Out(int x, int z) => x is > 9 and < 13 && z is > 9 and < 13;
        Sheet((x, z) => new(x * step, -0.010f, z * step), side, side, true);
        Sheet((x, z) => new(x * step, Out(x, z) ? -0.012f : -0.007f, z * step), side, side, false);
        int lining = side * side, trims = positions.Count;
        // A fold of cloth over the cloth: its underside 4 mm off it, its top over that.
        Sheet((x, z) => new(0.02f + x * step, -0.014f, 0.09f + z * step), 18, 8, false);
        Sheet((x, z) => new(0.02f + x * step, -0.016f, 0.09f + z * step), 18, 8, true);
        // A rivet, its back out of the cloth.
        Sheet((x, z) => new(0.11f + x * 0.002f, -0.011f, 0.02f + z * 0.002f), 3, 3, false);
        if (folded)
            for (int t = 0; t < triangles.Count; t += 3)
                if (((int[])[triangles[t], triangles[t + 1], triangles[t + 2]]).All(v => v >= lining && v < 2 * lining && Out((v - lining) / side, (v - lining) % side)))
                    (triangles[t + 1], triangles[t + 2]) = (triangles[t + 2], triangles[t + 1]);
        var before = positions.ToArray();
        // What shows is what the check after a port reports: the hump, 1 cm wide with slopes of 5 mm round it.
        Assert.InRange(Gta6PedPartConverter.LiningOutside(positions, triangles, body).Sum(show => show.Area) * 1e6f, 50, 500);
        int moved = Gta6PedPartConverter.TuckLining(positions, triangles, body);
        Assert.Empty(Gta6PedPartConverter.LiningOutside(positions, triangles, body));
        Assert.InRange(moved, 9, 25);
        for (int v = 0; v < positions.Count; v++)
            if (v >= lining && v < trims && Out((v - lining) / side, (v - lining) % side))
                Assert.InRange(positions[v].Y, -0.0095f, -0.004f);
            else if (v < lining || v >= trims)
                Assert.Equal(before[v], positions[v]);
            else
                Assert.InRange(positions[v].Y, -0.0071f, -0.002f);
        Assert.Equal(0, Gta6PedPartConverter.TuckLining(positions, triangles, body));
    }

    // A shirt keeps clear of the trousers it hangs over: more at a waistband than above it, most in front below it.
    [Fact]
    public void AShirtLeavesRoomForTrousers()
    {
        float Room(float height, Vector3 facing) => Gta6PedPartConverter.OverTrousers(new(0, 0, 1 + height), facing, 1);
        Vector3 front = -Vector3.UnitY, back = Vector3.UnitY;
        Assert.Equal(Room(0.3f, back), Room(0.2f, front));
        Assert.True(Room(0.05f, front) > Room(0.2f, front) + 0.009f);
        Assert.True(Room(-0.1f, front) > Room(-0.1f, back) + 0.015f);
        Assert.Equal(0, Gta6PedPartConverter.OverTrousers(default, front, float.MinValue));
    }

    // A garment too far back on the trunk is moved forward as a whole, both sides alike; one with room all round stays.
    [Gta6GameTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AGarmentIsCentredOnTheBody(bool female)
    {
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        var body = Gta6PedAssembly.LoadBodySkeleton(Gta6Folder, keys, female ? Gta6ClipMatch.DefaultFemaleBody : Gta6ClipMatch.DefaultMaleBody);
        var skin = Gta6BodySkin.Of(Gta6PedAssembly.LoadBodySkinDrawables(Gta6Folder, keys, female));
        var bones = body.ToSkeleton().Bones;
        float Height(string name) => bones[body.IndexOf(GtaHash.Joaat(name))].Global.Translation.Z;
        int spine = body.IndexOf(GtaHash.Joaat("SKEL_Spine2"));
        var trunk = Enumerable.Range(0, skin.Points.Count).Where(i => MathF.Abs(skin.Points[i].X) < 0.08f && MathF.Abs(skin.Normals![i].Y) > 0.7f &&
            skin.Points[i].Z > Height("SKEL_Spine0") && skin.Points[i].Z < Height("SKEL_Spine3")).ToList();
        float Moved(float off, float back)
        {
            List<Vector3> cloth = [.. trunk.Select(i => skin.Points[i] + skin.Normals![i] * off + Vector3.UnitY * back)];
            var before = cloth.ToArray();
            float most = Gta6PedPartConverter.Centre(cloth, [.. trunk.Select(i => skin.Normals![i])], [.. trunk.Select(_ => new[] { (spine, 1f) })], skin, body, (_, _) => 0.012f);
            Assert.All(cloth.Zip(before), pair => Assert.Equal((pair.Second.X, pair.Second.Z), (pair.First.X, pair.First.Z)));
            Assert.InRange(most, 0, 0.05f);
            return cloth.Zip(before, (now, then) => now.Y - then.Y).Average();
        }
        Assert.InRange(Moved(0.02f, 0.02f), -0.02f, -0.006f);
        Assert.InRange(Moved(0.02f, -0.02f), 0.006f, 0.02f);
        Assert.Equal(0, Moved(0.03f, 0), 0.001f);
    }

    // The template's skin weight gradients say nothing of a garment's own weights: every vertex gets a scale of zero and no
    // directions, as the game's rigid vertices have (16 bytes, 8 in the coarse levels). Other elements stay.
    [Theory]
    [InlineData(2, 16, "FA414A0C57F13B246CA4514AFFDB776D", "00008080808080808080808080808080")]
    [InlineData(10, 8, "2D47550067BD5F3B", "0000808080808080")]
    public void AGarmentTakesNoWeightGradientsFromTheTemplate(byte format, int stride, string template, string expected)
    {
        var layout = new Gta6GeometryWriter.Layout
        {
            Declaration = [],
            StreamHeader = [],
            Elements = [new Gta6GeometryWriter.Element(24, 28, 4), new Gta6GeometryWriter.Element(Gta6PedPartConverter.WeightGradientSlot, format, stride)],
            IndexHeaderFlags = 0,
        };
        byte[] colours = [1, 2, 3, 4, 5, 6, 7, 8];
        var raw = new Dictionary<int, byte[]> { [24] = [.. colours], [Gta6PedPartConverter.WeightGradientSlot] = Convert.FromHexString(template + template) };
        Gta6PedPartConverter.ClearWeightGradients(raw, layout);
        Assert.Equal(expected + expected, Convert.ToHexString(raw[Gta6PedPartConverter.WeightGradientSlot]));
        Assert.Equal(colours, raw[24]);
        raw.Remove(Gta6PedPartConverter.WeightGradientSlot);
        Gta6PedPartConverter.ClearWeightGradients(raw, layout);
        Assert.Single(raw);
    }

    // Shoes are centred on the feet and long enough for them; a boot's shaft stays on the leg.
    [Fact]
    public void ShoesAreSetOnTheFeet()
    {
        Vector3[] feet = [.. new[] { -0.15f, 0.15f }.SelectMany(x => new Vector3[] { new(x, -0.17f, -1), new(x, 0.13f, -1), new(x, 0, -0.5f) })];
        List<Vector3> shoes = [.. new[] { -0.15f, 0.15f }.SelectMany(x => new Vector3[] { new(x, -0.14f, -1.01f), new(x, 0.15f, -1.01f), new(x, 0.1f, -0.7f) })];
        Assert.InRange(Gta6PedPartConverter.SlideOntoFeet(shoes, feet), -0.0251f, -0.0249f);
        foreach (int at in (int[])[0, 3])
        {
            Assert.InRange(shoes[at].Y, -0.1745f, -0.1735f);
            Assert.InRange(shoes[at + 1].Y, 0.1335f, 0.1345f);
            Assert.InRange(shoes[at].Z, -1.0181f, -1.0179f);
            Assert.Equal(new Vector3(shoes[at].X, 0.1f, -0.7f), shoes[at + 2]);
        }
    }

    // Cloth a centimetre off the game's own bodies moves as the skin under it when the body's shape bones move, where cloth
    // on the plain skeleton is left behind (2026-12-22: the skin came through the ported shirt, jeans and shoes).
    [Gta6GameTheory]
    [InlineData(false, "ambient_malebody")]
    [InlineData(true, "ambient_femalebody")]
    public void ClothFollowsTheBodysShape(bool female, string bodyName)
    {
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        var body = Gta6PedAssembly.LoadBodySkeleton(Gta6Folder, keys, bodyName);
        var parts = Gta6PedAssembly.LoadBodySkinDrawables(Gta6Folder, keys, female);
        var skin = Gta6BodySkin.Of(parts);
        Assert.All(skin.Influences.SelectMany(list => list).Select(entry => entry.Bone).Distinct(), bone => Assert.True(body.IndexOf(bone) >= 0));
        var limbs = Gta6PedPartConverter.LimbsOf(body);
        int Limb(string name) => limbs[body.IndexOf(GtaHash.Joaat(name))];
        Assert.Equal([0, 1, 2, 3, 4, 3], new[] { "BM_Spine5", "BM_L_Bicep", "BM_R_Forearm", "BM_L_Calf", "BM_R_Thigh", "BM_L_Toe" }.Select(Limb));

        // Cloth over every tenth skin point, on the plain bone above the skin's heaviest one.
        var normals = parts.SelectMany(part => part.Model.Lods.First(lod => lod.Count > 0)).SelectMany(geometry => geometry.Normals()!).ToList();
        Assert.Equal(skin.Points.Count, normals.Count);
        int Plain(int bone)
        {
            while (body.Bones[bone].Parent >= 0 && !body.Bones[bone].Name.StartsWith("SKEL_", StringComparison.Ordinal))
                bone = body.Bones[bone].Parent;
            return bone;
        }
        int[] under = [.. Enumerable.Range(0, skin.Points.Count).Where(i => i % 10 == 0)];
        Vector3[] cloth = [.. under.Select(i => skin.Points[i] + normals[i] * 0.01f)];
        (int Bone, float Weight)[] Of(int i) => [.. skin.Influences[i].Select(entry => (body.IndexOf(entry.Bone), entry.Weight))];
        (int Bone, float Weight)[][] own = [.. under.Select(i => new[] { (Plain(Of(i).MaxBy(entry => entry.Weight).Bone), 1f) })];
        var followed = Gta6PedPartConverter.FollowSkin(cloth, own, skin, body);

        // Each shape bone a centimetre and a half out from the bone it hangs on.
        var bind = body.ToSkeleton();
        var moves = body.Bones.Select(bone =>
        {
            if (!bone.Name.StartsWith("BM_", StringComparison.Ordinal) || bone.Parent < 0)
                return Vector3.Zero;
            var way = bind.Bones[bone.Index].Global.Translation - bind.Bones[bone.Parent].Global.Translation;
            return way.Length() < 0.01f ? Vector3.Zero : Vector3.Normalize(way) * 0.015f;
        }).ToArray();
        Vector3 Move((int Bone, float Weight)[] list) => list.Aggregate(Vector3.Zero, (sum, entry) => sum + moves[entry.Bone] * entry.Weight);
        int Through((int Bone, float Weight)[][] worn) => under.Where((i, c) => Vector3.Dot(cloth[c] + Move(worn[c]) - skin.Points[i] - Move(Of(i)), normals[i]) < 0).Count();
        int before = Through(own), after = Through(followed);
        Assert.True(before > under.Length / 50, $"The skin comes through plain cloth at only {before} of {under.Length} points.");
        Assert.True(after <= before / 20, $"The skin comes through at {after} of {under.Length} points ({before} before).");
    }

    // One square of cloth, half of it see-through: the cut runs down the middle.
    [Fact]
    public void SeeThroughPartsAreCutAlongTheMap()
    {
        var vertices = new byte[4 * 20];
        for (int v = 0; v < 4; v++)
        {
            float x = v & 1, y = v >> 1;
            float[] values = [x, y, 0, x, y];
            for (int i = 0; i < 5; i++)
                BinaryPrimitives.WriteSingleLittleEndian(vertices.AsSpan(v * 20 + i * 4), values[i]);
        }
        // Components 0 (position, float3 = 6) and 6 (texture coordinates, float2 = 5).
        var square = new DrawableGeometry
        {
            ShaderIndex = 0, VertexCount = 4, Stride = 20, ComponentFlags = 1 | 1 << 6, ComponentTypes = 6ul | 5ul << 24, Vertices = vertices, Indices = [0, 1, 2, 1, 3, 2],
        };
        Assert.Equal(20 - 8, square.OffsetOf(6));
        const int size = 128;
        var map = new byte[size * size * 4];
        for (int i = 0; i < size * size; i++)
            map[i * 4 + 3] = (byte)(i % size < size / 2 ? 255 : 0);
        var kept = Gta6AlphaCut.Cut([(square, (map, size, size))], 40000)[0]!;
        Assert.True(kept.Indices.Length / 3 > 2);
        var positions = kept.Positions();
        float area = 0;
        for (int t = 0; t < kept.Indices.Length; t += 3)
            area += Vector3.Cross(positions[kept.Indices[t + 1]] - positions[kept.Indices[t]], positions[kept.Indices[t + 2]] - positions[kept.Indices[t]]).Length() / 2;
        Assert.InRange(area, 0.45f, 0.55f);
        Assert.Null(Gta6AlphaCut.Cut([(square, (new byte[size * size * 4], size, size))], 40000)[0]);

        // A slanted edge is followed without teeth: none of its corners lies further off the line than a pixel.
        for (int i = 0; i < size * size; i++)
            map[i * 4 + 3] = (byte)(i % size + 0.3f * (i / size) < 0.7f * size ? 255 : 0);
        var slanted = Gta6AlphaCut.Cut([(square, (map, size, size))], 40000)[0]!;
        var corners = slanted.Indices.Select(i => slanted.Positions()[i]).ToList();
        Assert.All(corners, corner => Assert.True(corner.X + 0.3f * corner.Y < 0.7f + 1.5f / size));
        Assert.Contains(corners, corner => MathF.Abs(corner.X + 0.3f * corner.Y - 0.7f) < 1.5f / size);
        area = 0;
        for (int t = 0; t < corners.Count; t += 3)
            area += Vector3.Cross(corners[t + 1] - corners[t], corners[t + 2] - corners[t]).Length() / 2;
        float painted = Enumerable.Range(0, size * size).Count(i => map[i * 4 + 3] == 255) / (float)(size * size);
        Assert.InRange(area, painted - 0.002f, painted + 0.002f);

        // Two of them share the vertices allowed, and are cut more coarsely for it.
        var both = Gta6AlphaCut.Cut([(square, (map, size, size)), (square, (map, size, size))], 40);
        Assert.InRange(both.Sum(g => g!.Indices.Distinct().Count()), 1, 40);
        Assert.Equal(square, Gta6AlphaCut.Cut([(square, null)], 40)[0]);
    }

    // A lock of hair 10 cm wide whose edge is a row of fine strands along it, with too few vertices for each of them: the edge
    // is one line all the same, without teeth, and the lock stays as wide as it was. Strands with air between them stay too.
    [Fact]
    public void StrandsTooFineForTheVerticesLeaveNoTeeth()
    {
        const int size = 256, rows = 20;
        var vertices = new byte[(rows + 1) * 2 * 20];
        var indices = new List<ushort>();
        for (int row = 0; row <= rows; row++)
            for (int side = 0; side < 2; side++)
            {
                float[] values = [side * 0.1f, row * 0.1f / rows, 0, side, (float)row / rows];
                for (int i = 0; i < 5; i++)
                    BinaryPrimitives.WriteSingleLittleEndian(vertices.AsSpan((row * 2 + side) * 20 + i * 4), values[i]);
            }
        for (int row = 0; row < rows; row++)
            indices.AddRange(new[] { 0, 1, 2, 1, 3, 2 }.Select(i => (ushort)(row * 2 + i)));
        var strip = new DrawableGeometry
        {
            ShaderIndex = 0, VertexCount = (rows + 1) * 2, Stride = 20, ComponentFlags = 1 | 1 << 6, ComponentTypes = 6ul | 5ul << 24, Vertices = vertices, Indices = [.. indices],
        };
        byte[] MapOf(Func<int, int, bool> solid)
        {
            var map = new byte[size * size * 4];
            for (int i = 0; i < size * size; i++)
                map[i * 4 + 3] = (byte)(solid(i % size, i / size) ? 255 : 0);
            return map;
        }
        // Solid to the middle, then four strands of 3 pixels that sway a little, 3 apart.
        var hair = MapOf((x, y) => x < 128 || x < 152 && (x + (int)(2 * MathF.Sin(y / 9f))) % 6 < 3);
        const int budget = 160;
        var cut = Gta6AlphaCut.Cut([(strip, (hair, size, size))], budget)[0]!;
        Assert.InRange(cut.Indices.Distinct().Count(), 1, budget);
        var places = cut.Positions();
        // How far the hair reaches at each height: on every line across, the furthest side it crosses.
        var reach = Enumerable.Range(1, 197).Select(i => i * 0.0005f + 0.00013f).Select(y =>
        {
            float furthest = 0;
            for (int t = 0; t < cut.Indices.Length; t++)
            {
                var (from, to) = (places[cut.Indices[t]], places[cut.Indices[t % 3 == 2 ? t - 2 : t + 1]]);
                if (from.Y <= y != to.Y <= y)
                    furthest = MathF.Max(furthest, from.X + (to.X - from.X) * (y - from.Y) / (to.Y - from.Y));
            }
            return furthest;
        }).ToList();
        Assert.InRange(reach.Min(), 0.049f, 0.061f);
        Assert.True(reach.Max() - reach.Min() < 0.004f, $"teeth of {(reach.Max() - reach.Min()) * 1000:F1} mm");

        var wisps = Gta6AlphaCut.Cut([(strip, (MapOf((x, _) => x % 8 < 3), size, size))], budget)[0]!;
        places = wisps.Positions();
        float area = 0;
        for (int t = 0; t < wisps.Indices.Length; t += 3)
            area += Vector3.Cross(places[wisps.Indices[t + 1]] - places[wisps.Indices[t]], places[wisps.Indices[t + 2]] - places[wisps.Indices[t]]).Length() / 2;
        Assert.InRange(area, 0.003f, 0.0075f);
    }

    // Clothes for the freemode peds without a skeleton name bones by their number in those peds' own.
    [Fact]
    public void AGarmentWithoutASkeletonUsesTheFreemodePeds()
    {
        var full = PedBindPose.Complete(null);
        Assert.Equal(128, full.Bones.Count);
        Assert.Equal(["SKEL_Spine3", "SKEL_R_Clavicle", "SKEL_Head", "SPR_L_Breast"], new[] { 38, 68, 98, 125 }.Select(i => full.Bones[i].Name));
        Assert.Equal(PedBindPose.Of("SKEL_Head"), full.Bones[98].Global);
        Assert.Equal(38, full.Bones[125].Parent);
        Assert.Equal(full.Bones.Count, full.Bones.Select(b => b.Name).Distinct().Count());
    }

    [Theory]
    [InlineData("06b5cd-ZipperJeans3.zip", "zipperjeans3")]
    [InlineData("loose_shirt.rar", "loose_shirt")]
    public void PackNamesComeFromTheModsFile(string file, string name) => Assert.Equal(name, Gta6ClothingPort.PackName(file));
}
