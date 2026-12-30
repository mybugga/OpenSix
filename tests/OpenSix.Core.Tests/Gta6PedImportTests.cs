using System.Buffers.Binary;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;

namespace OpenSix.Core.Tests;

public class Gta6PedImportTests
{
    static readonly string[] PedFiles =
    [
        @"addon\example_ped\uppr_000_u.ydd", @"addon\example_ped\uppr_001_u.ydd", @"addon\example_ped\uppr_diff_000_a_uni.ytd",
        @"addon\example_ped\uppr_diff_000_b_uni.ytd", @"addon\example_ped\lowr_000_u.ydd", @"addon\example_ped\lowr_diff_000_a_uni.ytd",
        @"addon\example_ped\feet_000_u.ydd", @"addon\example_ped\feet_diff_000_a_uni.ytd", @"addon\example_ped\head_000_r.ydd",
        @"addon\example_ped\head_diff_000_a_whi.ytd", @"addon\example_ped\hand_000_r.ydd", @"addon\example_ped\hand_diff_000_a_whi.ytd",
        @"addon\example_ped\hair_002_u.ydd", @"addon\example_ped\berd_001_u.ydd", @"addon\example_ped\teef_000_u.ydd",
        @"addon\example_ped\readme.txt",
    ];

    static Gta6TargetPart Part(string archive, string name, Gta6ImportKind kind) => new(archive, name, kind, [name + ".zdd", name + "+hi.zdd", name + "+lo.zdd"]);

    static Gta6PedTarget Jason() => new()
    {
        Model = "player_story000_01",
        Parts =
        [
            Part("metapeds_t", "tshirtcrewneck_mr1_012_regular_cc_un_short_full", Gta6ImportKind.Top),
            Part("metapeds_j", "jacketbomber_mr1_005_regular_o_hl_long_full", Gta6ImportKind.OuterTop),
            Part("metapeds_s", "shortscargo_mr1_001_regular_mw_long_full", Gta6ImportKind.Bottom),
            Part("metapeds_s", "shoescanvas_mr1_001_low_fh_full", Gta6ImportKind.Shoes),
        ],
        Head = new Gta6TargetHead("metapeds_player", "player_story000_01_head_mr1_cau_000_m", 0xC85EE3B916769181, 0x242B967B64E4E425),
        SkinAlbedos = [0xC17045096FB434EB, 0xC1EA3112FBC3488C],
        Grooms =
        [
            new Gta6TargetGroom("metapeds_cutscene_g_l", "cs_jason_hairflow_mr1_000_wavy_l05_non_non_m_full", Gta6ImportKind.Hair, [1, 2]),
            new Gta6TargetGroom("metapeds_b", "beardfull_mr1_008_straight_l05_n_full", Gta6ImportKind.Beard, [3]),
        ],
        HairDonor = new Gta6TargetGroom("metapeds_player", "player_story000_01_hairbuzzcut_mr1_000_straight_l01_non_non_n_full", Gta6ImportKind.Hair, [4]),
        BeardDonor = new Gta6TargetGroom("metapeds_b", "beardstubble_mr1_003_straight_l01_n_full", Gta6ImportKind.Beard, [5]),
    };

    [Theory]
    [InlineData("tshirtcrewneck_mr1_035_slim_cc_tu_short_full", Gta6ImportKind.Top)]
    [InlineData("player_story000_01_sweatshirtcrewneck_mr1_000_regular_cc_un_long_full", Gta6ImportKind.Top)]
    [InlineData("cs_raul_shirtcasual_mr1_000_slim_h_oc_un_mid_full", Gta6ImportKind.Top)]
    [InlineData("tanktopcasual_mr1_001_regular_un_full", Gta6ImportKind.Top)]
    [InlineData("hoodiezip_mr1_002_regular_c_hu_long_full", Gta6ImportKind.OuterTop)]
    [InlineData("jacketsuit_mr1_000_slim_c_hl_long_full", Gta6ImportKind.OuterTop)]
    [InlineData("pantstactical_mr1_001_regular_mw_long_holsterright_alt_00", Gta6ImportKind.Bottom)]
    [InlineData("player_story000_01_pantsjeans_mr1_002_regular_mw_long_full", Gta6ImportKind.Bottom)]
    [InlineData("shortscargo_mr1_001_regular_mw_long_full", Gta6ImportKind.Bottom)]
    [InlineData("bootstactical_mr1_000_mid_fh_full", Gta6ImportKind.Shoes)]
    [InlineData("shoessneakers_mr1_004_low_fh_full", Gta6ImportKind.Shoes)]
    [InlineData("cs_jason_hairflow_mr1_000_wavy_l05_non_non_m_full", Gta6ImportKind.Hair)]
    [InlineData("player_story000_01_hairbuzzcut_mr1_000_straight_l01_non_non_n_full", Gta6ImportKind.Hair)]
    [InlineData("cs_jason_beardstubble_mr1_000_straight_l02_n_full", Gta6ImportKind.Beard)]
    public void KnowsWhatEachPartIs(string part, Gta6ImportKind kind) => Assert.Equal(kind, Gta6PedImportPlan.KindOf(part));

    [Theory]
    [InlineData("hairnet_mr1_000_full")]
    [InlineData("armortorsoswat_mr1_001_regular_ws02_full")]
    [InlineData("holsterhip_mr1_000_full")]
    [InlineData("necklacechain_mr1_000_regular_ws03_full")]
    [InlineData("player_story000_01_head_mr1_cau_000_m")]
    [InlineData("hand_mr1_000_nude_cull")]
    public void LeavesOtherPartsAlone(string part) => Assert.Null(Gta6PedImportPlan.KindOf(part));

    [Fact]
    public void ReadsAGtaVPedsComponentsAndTheirFirstTextures()
    {
        var source = Gta6PedSource.FromFiles("addon", PedFiles, @"addon\example_ped.yft");
        Assert.Equal(["head", "berd", "hair", "uppr", "uppr", "lowr", "hand", "feet", "teef"], source.Components.Select(component => component.Slot));
        var upper = source.First("uppr")!;
        Assert.Equal((0, "uppr_000_u"), (upper.Index, upper.Name));
        Assert.EndsWith("uppr_diff_000_a_uni.ytd", upper.TexturePath);
        Assert.Null(source.First("hair")!.TexturePath);
        Assert.Equal(@"addon\example_ped.yft", source.SkeletonPath);
    }

    [Fact]
    public void MapsEachComponentOntoTheTargetsParts()
    {
        var source = Gta6PedSource.FromFiles("addon", PedFiles);
        var rows = Gta6PedImportPlan.Build(source, Jason(), skinTone: 3);
        Assert.Equal(
        [
            (Gta6ImportKind.Top, "uppr_000_u", true), (Gta6ImportKind.OuterTop, "uppr_000_u", false), (Gta6ImportKind.Bottom, "lowr_000_u", true),
            (Gta6ImportKind.Shoes, "feet_000_u", true), (Gta6ImportKind.Head, "head_000_r", true), (Gta6ImportKind.Skin, "hand_000_r skin colour", true),
            (Gta6ImportKind.Eyes, "dark brown iris", true),
            (Gta6ImportKind.Hair, "hair_002_u -> player_story000_01_hairbuzzcut_mr1_000_straight_l01_non_non_n_full", true),
            (Gta6ImportKind.Beard, "berd_001_u -> beardstubble_mr1_003_straight_l01_n_full", true),
        ], rows.Select(row => (row.Kind, row.Source, row.Enabled)));
        Assert.Equal("metapeds_t/tshirtcrewneck_mr1_012_regular_cc_un_short_full (3 entries)", rows[0].Target);
        Assert.Same(source.First("lowr"), rows[2].Component);
        Assert.Equal("cs_jason_hairflow_mr1_000_wavy_l05_non_non_m_full", rows[7].Groom!.Name);
    }

    [Fact]
    public void LeavesOutWhatTheSourceLacksAndTheEyesForLightSkin()
    {
        var source = Gta6PedSource.FromFiles("tee", [@"tee\uppr_000_u.ydd", @"tee\uppr_diff_000_a_uni.ytd"]);
        var rows = Gta6PedImportPlan.Build(source, Jason(), skinTone: 0);
        Assert.DoesNotContain(rows, row => row.Kind is Gta6ImportKind.Bottom or Gta6ImportKind.Shoes or Gta6ImportKind.Head or Gta6ImportKind.Skin);
        Assert.False(rows.Single(row => row.Kind == Gta6ImportKind.Eyes).Enabled);
        // Grooms are always offered (the shortest groom stands in for any hair, or none).
        Assert.Equal(2, rows.Count(row => row.Groom != null));
    }

    [Fact]
    public void TakesAPartsLevelsAndVariantsButNotItsNeighbours()
    {
        string[] entries =
        [
            "pantstactical_mr1_001_regular_mw_long_full.zdd", "pantstactical_mr1_001_regular_mw_long_full+hi.zdd",
            "pantstactical_mr1_001_regular_mw_long_full+lo.zdd", "pantstactical_mr1_001_regular_mw_long_alt_01.zdd",
            "pantstactical_mr1_001_regular_mw_long_holsterright_alt_00+hi.zdd", "pantstactical_mr1_001_regular_mw_longer_full.zdd",
            "pantstactical_mr1_001_regular_mw_long_full.zfid", "pantstactical_mr1_002_regular_mw_long_full.zdd",
        ];
        Assert.Equal(
        [
            "pantstactical_mr1_001_regular_mw_long_alt_01.zdd", "pantstactical_mr1_001_regular_mw_long_full+hi.zdd",
            "pantstactical_mr1_001_regular_mw_long_full+lo.zdd", "pantstactical_mr1_001_regular_mw_long_full.zdd",
            "pantstactical_mr1_001_regular_mw_long_holsterright_alt_00+hi.zdd",
        ], Gta6PedImporter.Variants(entries, "pantstactical_mr1_001_regular_mw_long_full"));
        Assert.Equal(["shorts_alt_00.zdd"], Gta6PedImporter.Variants(["shorts_alt_00.zdd", "shorts_alt_00_cull.zdd"], "shorts_alt_00"));
    }

    [Theory]
    [InlineData(91, 55, 41, 3)]
    [InlineData(180, 140, 125, 0)]
    [InlineData(150, 118, 100, 1)]
    [InlineData(100, 70, 58, 2)]
    public void PicksTheNearestSkinTone(int red, int green, int blue, int tone) =>
        Assert.Equal(tone, Gta6PedImporter.NearestSkinTone(new(red, green, blue)));

    [Theory]
    [InlineData("player_story000_01_head_mr1_cau_000_m", "head_mr1_base_000_m_full")]
    [InlineData("player_story000_00_head_fr1_lat_000_m", "head_fr1_base_000_m_full")]
    public void NamesTheBaseHeadAFaceIsBuiltOn(string head, string baseHead) => Assert.Equal(baseHead, Gta6PedImporter.BaseHeadName(head));

    // A resource of the given section sizes whose page map (at system +0x40) says its chunk counts.
    static byte[] Resource(long system, long graphics, byte fill)
    {
        var data = new byte[system + graphics];
        Array.Fill(data, fill);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(8), 0x5000_0040);
        data[0x48] = 1;
        data[0x49] = 1;
        return data;
    }

    static ulong Flags(long system, long graphics) => (ulong)graphics << 32 | (ulong)system;

    [Fact]
    public void PadsAResourceIntoLargerSections()
    {
        var donor = Resource(0x200, 0x8000, 7);
        var padded = Gta6PedImporter.PadResource(donor, Flags(0x200, 0x8000), Flags(0x400, 0x12000), out string? reason);
        Assert.Null(reason);
        Assert.Equal(0x400 + 0x12000, padded!.Length);
        Assert.True(padded.AsSpan(0x50, 0x200 - 0x50).SequenceEqual(donor.AsSpan(0x50, 0x200 - 0x50)));
        Assert.True(padded.AsSpan(0x200, 0x200).IndexOfAnyExcept((byte)0) < 0);
        Assert.True(padded.AsSpan(0x400, 0x8000).SequenceEqual(donor.AsSpan(0x200, 0x8000)));
        // 0x12000 bytes load as two chunks: 0x10000 and 0x2000.
        Assert.Equal((1, 2), (padded[0x48], padded[0x49]));
    }

    [Fact]
    public void RefusesToPadIntoSmallerSectionsOrOtherVersions()
    {
        var donor = Resource(0x200, 0x8000, 7);
        Assert.Null(Gta6PedImporter.PadResource(donor, Flags(0x200, 0x8000), Flags(0x400, 0x4000), out string? smaller));
        Assert.Contains("larger", smaller);
        Assert.Null(Gta6PedImporter.PadResource(donor, Flags(0x200, 0x8000) | 3, Flags(0x400, 0x10000), out string? version));
        Assert.Contains("versions", version);
        // 0x14000 bytes (chunks 0x10000 + 0x4000) go into 0x18000 (0x10000 + 0x8000): the boundary at 0x10000 is the donor's own.
        var large = Resource(0x200, 0x14000, 1);
        Assert.NotNull(Gta6PedImporter.PadResource(large, Flags(0x200, 0x14000), Flags(0x200, 0x18000), out _));
    }
}

public class Gta6ImportManifestTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "opensix-manifest-" + Guid.NewGuid().ToString("N"));
    readonly string game, mods;

    public Gta6ImportManifestTests()
    {
        game = Path.Combine(root, "game");
        mods = Path.Combine(game, "mods");
        Directory.CreateDirectory(Path.Combine(game, "data", "ttdb", "peds"));
        var packs = new byte[300_000];
        new Random(3).NextBytes(packs);
        File.WriteAllBytes(Path.Combine(game, "packs.rpf"), packs);
    }

    public void Dispose() => Directory.Delete(root, recursive: true);

    static void Scribble(string path, long offset, int length, byte value)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite);
        file.Position = offset;
        file.Write(Enumerable.Repeat(value, length).ToArray());
    }

    // The ranges in which two files of one length differ.
    static List<(int Start, int End)> Differences(string first, string second)
    {
        byte[] a = File.ReadAllBytes(first), b = File.ReadAllBytes(second);
        Assert.Equal(a.Length, b.Length);
        var ranges = new List<(int Start, int End)>();
        for (int i = 0; i < a.Length; i++)
            if (a[i] != b[i])
            {
                if (ranges.Count > 0 && ranges[^1].End == i)
                    ranges[^1] = (ranges[^1].Start, i + 1);
                else
                    ranges.Add((i, i + 1));
            }
        return ranges;
    }

    string Copy(string name)
    {
        string copy = Path.Combine(mods, name);
        Directory.CreateDirectory(mods);
        File.Copy(Path.Combine(game, name), copy);
        return copy;
    }

    [Fact]
    public void UninstallRestoresTheSlotsAndRemovesCopiesThatMatchTheOriginal()
    {
        string packs = Copy("packs.rpf");
        Scribble(packs, 1000, 500, 1);
        Scribble(packs, 200_000, 64, 2);
        new Gta6ImportManifest { Slots = [new("packs.rpf", 1000, 500, "metapeds_t/a.zdd"), new("packs.rpf", 200_000, 64, "metapeds_t/b.zdd")] }.Save(mods);

        var log = Gta6ImportManifest.Uninstall(game, mods);
        Assert.False(File.Exists(packs));
        Assert.False(File.Exists(Path.Combine(mods, Gta6ImportManifest.FileName)));
        Assert.Single(log, line => line.EndsWith("the game's own again.", StringComparison.Ordinal));
    }

    [Fact]
    public void UninstallKeepsACopyOtherModsChanged()
    {
        string packs = Copy("packs.rpf");
        Scribble(packs, 1000, 500, 1);
        new Gta6ImportManifest { Slots = [new("packs.rpf", 1000, 500, "metapeds_t/a.zdd")] }.Save(mods);
        // Another mod's change, outside the import's slots.
        Scribble(packs, 50_000, 8, 9);

        Gta6ImportManifest.Uninstall(game, mods);
        Assert.True(File.Exists(packs));
        Assert.Equal([(50_000, 50_008)], Differences(Path.Combine(game, "packs.rpf"), packs));
    }

    // Imported files lie below what mods change, so that these stay when the ped goes.
    [Fact]
    public void AnImportedPedGoesAndModsStay()
    {
        var keys = Rpf9SyntheticArchive.Keys;
        byte[] stock = Rpf9SyntheticArchive.Build(1, [Rpf9SyntheticArchive.Plain("a", [1, 2, 3]), Rpf9SyntheticArchive.Plain("b", [4, 5, 6])]);
        File.WriteAllBytes(Path.Combine(game, "packs.rpf"), stock);
        string packs = Gta6ModsArchive.Ready(game, mods, "packs.rpf", keys);
        Assert.False(Gta6PedImporter.IsInstalled(mods));
        Assert.Contains("Nothing to uninstall", Assert.Single(Gta6PedImporter.Uninstall(game, mods, keys).Log));
        // Installing clothes writes the record anew, also when there is nothing in it.
        new Gta6ImportManifest().Save(mods);
        Assert.False(Gta6PedImporter.IsInstalled(mods));

        Gta6ModsEdits.Replace(mods, packs, [new([0], [7]), new([1], [8])], keys, Gta6PedImporter.Owner, Rpf9ManifestLayer.Base);
        Gta6ModsEdits.Replace(mods, packs, [1], [9], keys, owner: "package:other", layer: Rpf9ManifestLayer.Packages);
        string texture = @"data\ttdb\peds\ttdb_peds_1_3.ttpf", loose = Path.Combine(mods, texture);
        File.WriteAllBytes(Path.Combine(game, texture), Gta6TextureBackupTests.MadeUp(1, picture: 1));
        Gta6TextureEdits.Replace(game, mods, texture, 0x1234, new byte[64 * 64 * 4], 64, 64, Gta6PedImporter.Owner, Rpf9ManifestLayer.Base);
        Assert.True(Gta6LooseFile.IsDirect(loose));
        Assert.True(Gta6PedImporter.IsInstalled(mods));
        Assert.Empty(Gta6ModsEdits.Users(mods));
        Assert.Equal([7, 9], Loaded());

        var log = Gta6PedImporter.Uninstall(game, mods, keys).Log;

        Assert.Contains(log, line => line.StartsWith("packs.rpf: 2 files", StringComparison.Ordinal));
        Assert.Contains("data/ttdb/peds/ttdb_peds_1_3.ttpf: 1 textures restored.", log);
        Assert.Equal([1, 9], Loaded());
        Assert.False(Gta6PedImporter.IsInstalled(mods));
        Assert.False(Gta6LooseFile.Exists(loose));
        Gta6ModsEdits.RemoveOwner(mods, "package:other", keys);
        Assert.Equal([1, 4], Loaded());
        Assert.Equal(stock, File.ReadAllBytes(Path.Combine(game, "packs.rpf")));

        // The first bytes of both files.
        byte[] Loaded()
        {
            using var archive = Rpf9Archive.Open(packs, keys, null, Gta6ModsArchive.ChangesFor(packs));
            return [.. archive.Entries.Select(entry => archive.Extract(entry)[0])];
        }
    }

    // Two names, one after the other; the packs installed after them read them as the game's own.
    [Gta6GameFact]
    public void ANewPedNameIsInTheFilesThatPacksAreBuiltOn()
    {
        // (Not in the made-up game folder, which has a packs.rpf of its own.)
        string folder = Gta6GameFactAttribute.Folder, mods = Path.Combine(root, "mods");
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        foreach (string name in new[] { "opensix_test_a", "opensix_test_b" })
            Gta6AddonPeds.AddPed(folder, mods, keys, name, "player_story000_01");

        string packs = Path.Combine(mods, "packs.rpf");
        Assert.False(File.Exists(packs));
        byte[] Metapeds(string path)
        {
            using var archive = Rpf9Archive.Open(path, keys);
            return archive.Extract(archive.Entries.First(entry => entry.NameHash == Rpf9Names.Hash(Gta6AddonPeds.MetapedsPath) && !entry.IsArchive && !entry.IsResource));
        }
        Assert.NotEqual(1, Gta6AddonPeds.SizeOf(Metapeds(packs), "opensix_test_a"));
        Assert.NotEqual(1, Gta6AddonPeds.SizeOf(Metapeds(packs), "opensix_test_b"));
        Assert.Equal(2, Gta6ModsEdits.Users(mods).Count);
        Assert.Throws<InvalidOperationException>(() => Gta6AddonPeds.AddPed(folder, mods, keys, "opensix_test_a", "player_story000_01"));

        Gta6ModsEdits.Remove(mods, [.. Gta6ModsEdits.Users(mods)]);
        Assert.Equal(Metapeds(Path.Combine(folder, "packs.rpf")), Metapeds(packs));
    }
}
