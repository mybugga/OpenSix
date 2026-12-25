using System.Globalization;
using System.Numerics;
using System.Xml.Linq;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Formats.Meta;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

/// <summary>The weapon porter: GTA V weapon mods read, and GTA VI's weapon files and catalog taking addons.</summary>
public class Gta6WeaponPortTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6DataFactAttribute : FactAttribute
    {
        public Gta6DataFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "packs.rpf")) || !File.Exists(Rpf9Keys.DefaultFile))
                Skip = "The GTA VI Xbox Series files or OpenSix's GTA VI keys are not available.";
        }
    }

    [Fact]
    public void ReadsAModsWeaponsWithTheirNames()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"opensix-weapon-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "weaponpistol44.meta"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <CWeaponInfoBlob><Infos><Item><Infos>
                  <Item type="CWeaponInfo">
                    <Name>WEAPON_PISTOL44</Name><Model>W_PI_PISTOL44</Model><Audio>AUDIO_ITEM_PISTOL44</Audio>
                    <Group>GROUP_PISTOL</Group><WeaponRange value="50.000000" /><HumanNameHash>WT_PISTOL44</HumanNameHash>
                    <Damage value="60.000000" /><ClipSize value="7" /><TimeBetweenShots value="0.600000" /><DamageFallOffRangeMin value="20.000000" />
                    <DamageFallOffRangeMax value="45.500000" /><DamageFallOffModifier value="0.300000" />
                    <WeaponFlags>CarriedInHand Gun AnimReload</WeaponFlags>
                  </Item>
                  <Item type="CWeaponInfo">
                    <Name>WEAPON_NONAME</Name><Model>w_x</Model><Group>GROUP_SMG</Group>
                    <WeaponFlags>CarriedInHand Automatic Gun</WeaponFlags>
                  </Item>
                  <Item type="CWeaponInfo">
                    <Name>WEAPON_MARKSMAN</Name><Model>w_y</Model><Group>GROUP_RIFLE</Group>
                    <WeaponFlags>CarriedInHand Gun TwoHanded</WeaponFlags>
                  </Item>
                </Infos></Item></Infos></CWeaponInfoBlob>
                """);
            var text = new Gxt2File();
            text.Entries.Add((GtaHash.Joaat("WT_PISTOL44"), "Pistol .44"));
            File.WriteAllBytes(Path.Combine(folder, "global.gxt2"), text.Save());

            var weapons = Gta6WeaponSource.Read(folder);

            Assert.Equal(3, weapons.Count);
            Assert.Equal(new Gta6WeaponSourceWeapon("WEAPON_PISTOL44", "GROUP_PISTOL", "W_PI_PISTOL44", "Pistol .44", 50f, "AUDIO_ITEM_PISTOL44",
                new Gta6WeaponStats(60, 7, 20, 45.5f, 0.3f, 0.6f, false)), weapons[0]);
            Assert.True(weapons[1].Stats.Automatic);
            // No label in the mod's text: a name made from the weapon's.
            Assert.Equal("Noname", weapons[1].DisplayName);
            Assert.Equal([false, false, true], weapons.Select(weapon => weapon.TwoHanded));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void AModWithoutAWeaponSaysWhatItNeeds()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"opensix-weapon-test-{Guid.NewGuid():N}");
        string mod = Path.Combine(folder, "a mod"), mods = Path.Combine(folder, "mods");
        Directory.CreateDirectory(mod);
        try
        {
            Assert.Contains("neither", Refused(mod));
            foreach (string name in new[] { "w_pi_combatpistol.ydr", "w_pi_combatpistol_hi.ydr", "w_pi_combatpistol.ytd" })
                File.WriteAllBytes(Path.Combine(mod, name), []);
            string replaces = Refused(mod);
            Assert.StartsWith("a mod is a replace mod", replaces);
            Assert.Contains("(w_pi_combatpistol)", replaces);
            Assert.Contains("--gtav", replaces);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        string Refused(string source) => Assert.ThrowsAny<Exception>(() => Gta6WeaponPort.Install([source], folder, mods, null!)).Message;
    }

    [Fact]
    public void TheHandsCountMoreThanTheMagazineAndThatMoreThanTheTrigger()
    {
        var wanted = new Gta6WeaponHandling(TwoHanded: true, BoxMagazine: true, Automatic: true);
        int[] likeness = [wanted.Likeness(wanted), wanted.Likeness(new(true, true, false)), wanted.Likeness(new(true, false, true)),
            wanted.Likeness(new(true, false, false)), wanted.Likeness(new(false, true, true)), wanted.Likeness(new(false, false, false))];
        Assert.Equal(likeness.OrderDescending(), likeness);
        Assert.Equal(likeness.Length, likeness.Distinct().Count());
    }

    // An install places its weapons twice, from data read once.
    [Gta6DataFact]
    public void TheGamesWeaponDataIsReadOnceAndStaysAsItIs()
    {
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        Gta6WeaponAddonState State() => new()
        {
            Weapons =
            [
                new() { Name = "WEAPON_TEST_RIFLE", Group = "GROUP_RIFLE", TwoHanded = true, BoxMagazine = true, Stats = new Gta6WeaponStats(Automatic: true) },
                new() { Name = "WEAPON_TEST_PISTOL", Group = "GROUP_PISTOL", BoxMagazine = true, Stats = new Gta6WeaponStats(Automatic: false) },
                new() { Name = "WEAPON_TEST_PISTOL2", Group = "GROUP_PISTOL", BoxMagazine = true, Stats = new Gta6WeaponStats(Automatic: false) },
            ],
        };
        var stock = new Gta6StockWeapons(Gta6Folder, keys);
        var first = Gta6WeaponPort.Place(stock, State());
        var again = Gta6WeaponPort.Place(stock, State());
        var alone = Gta6WeaponPort.Place(new Gta6StockWeapons(Gta6Folder, keys), State());

        foreach (var other in new[] { again, alone })
        {
            Assert.Equal(first.Edits.Keys, other.Edits.Keys);
            foreach (string donor in first.Edits.Keys)
                Assert.Equal(first.Edits[donor], other.Edits[donor]);
        }
        foreach (var file in first.Originals.Values.Select(original => original.File))
            Assert.Equal(Gta6WeaponMetadata.Extract(packs, keys, file.Index), stock.Data(file));
        Assert.Equal(Gta6WeaponMetadata.ElementModels(packs, keys).OrderBy(e => e.Key), stock.Elements.OrderBy(e => e.Key));
        Assert.Equal(Gta6WeaponModels.Archetypes(Gta6Folder, keys), stock.Archetypes);
    }

    // The files an install looks for by name are the same ones without the name list, which only the app builds.
    [Gta6DataFact]
    public void AnInstallsFilesAreFoundWithoutANameList()
    {
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        (string Archive, string Nested, string File)[] files =
        [
            ("data.rpf", Gta6WeaponModels.NestedPath + ".rpf", Gta6WeaponModels.ArchetypeFile),
            ("levels.rpf", Gta6VehiclePort.NestedPath("cars_pickup") + ".rpf", Gta6VehicleRegistry.EntryPath("cars_pickup")),
            ("levels.rpf", Gta6VehiclePort.NestedPath("trucks") + ".rpf", Gta6VehicleRegistry.EntryPath("trucks")),
            (Gta6ItemCatalog.Archive, Gta6ItemCatalog.NestedPath, Gta6ItemCatalog.FilePath),
            (Gta6ItemCatalog.Archive, Gta6ItemPrices.NestedPath, Gta6ItemPrices.FilePath),
            (Gta6ItemCatalog.Archive, Gta6ItemUnlocks.AwardsNestedPath, Gta6ItemUnlocks.AwardsPath),
        ];
        foreach (var group in files.GroupBy(f => f.Archive))
        {
            using var bare = Rpf9Archive.Open(Path.Combine(Gta6Folder, group.Key), keys);
            foreach (var (_, nestedPath, file) in group)
            {
                using var nested = bare.OpenNested(Assert.IsType<Rpf9Entry>(bare.Find(nestedPath)));
                Assert.False(nested.Find(file)?.IsArchive ?? true, $"{nestedPath}/{file}");
            }
            if (group.Key == "data.rpf")
                Assert.Equal(13, Gta6TextDatabase.LanguageArchives(bare).Count);
            if (group.Key == Gta6ItemCatalog.Archive)
                Assert.NotNull(bare.Find(Gta6ItemUnlocks.ListPath));
        }
    }

    [Gta6DataFact]
    public void AWeaponGoesOnTheDonorMostLikeItAndStaysThere()
    {
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        Gta6WeaponAddon Addon(string name, string group, bool twoHanded, bool magazine, bool automatic, string donor = "") => new()
        {
            Name = "WEAPON_TEST_" + name, Group = group, TwoHanded = twoHanded, BoxMagazine = magazine, Stats = new Gta6WeaponStats(Automatic: automatic), Donor = donor,
        };
        var state = new Gta6WeaponAddonState
        {
            Weapons =
            [
                Addon("PISTOL", "GROUP_PISTOL", false, true, false), Addon("REVOLVER", "GROUP_PISTOL", false, false, false),
                Addon("SMALL_SMG", "GROUP_SMG", false, true, true), Addon("LONG_SMG", "GROUP_SMG", true, true, true),
                Addon("SINGLE_SHOT_RIFLE", "GROUP_RIFLE", true, true, false), Addon("MAGAZINE_SHOTGUN", "GROUP_SHOTGUN", true, true, false),
                Addon("PUMP_SHOTGUN", "GROUP_SHOTGUN", true, false, false), Addon("INSTALLED", "GROUP_PISTOL", false, true, false, "WEAPON_PISTOL_POLYMER"),
            ],
        };

        Gta6WeaponPort.Place(new Gta6StockWeapons(Gta6Folder, keys), state);

        Assert.Equal(["WEAPON_PISTOL_SERVICE", "WEAPON_REVOLVER_HEAVY", "WEAPON_SMG_MICRO", "WEAPON_SMG_COMBATPDW", "WEAPON_TACRIFLE_CARBINE", "WEAPON_SHOTGUN_AUTO",
            "WEAPON_SHOTGUN_PUMPACTION", "WEAPON_PISTOL_POLYMER"], state.Weapons.Select(weapon => weapon.Donor));
    }

    [Gta6DataFact]
    public void EveryDonorCanBeCopiedAndHeld()
    {
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        var files = Gta6WeaponMetadata.Files(packs, keys);
        var elements = Gta6WeaponMetadata.ElementModels(packs, keys);
        var gripless = new List<string>();
        foreach (string name in Gta6WeaponPort.Donors.Where(group => group.Key is not ("GROUP_MELEE" or "GROUP_HEAVY")).SelectMany(group => group.Value))
        {
            uint donor = GtaHash.Joaat(name);
            var data = Gta6WeaponMetadata.Extract(packs, keys, files.First(f => f.Weapons.Contains(donor)).Index);
            var edited = Gta6WeaponMetadata.AddWeapons(data, donor,
                [new("WEAPON_TEST_A", "WEAPONSPEC_TEST_A_DEFAULT", "SLOT_TEST_A", 900, Model: "w_test_a", Stats: new Gta6WeaponStats(20, 7, Automatic: false), Magazine: new Gta6WeaponMagazine(7))]);
            Assert.True(Gta6Pso.Load(edited).ChecksumValid, name);
            Assert.False(Gta6WeaponMetadata.Automatic(edited, GtaHash.Joaat("WEAPON_TEST_A")), name);
            var parts = Gta6WeaponMetadata.HeldParts(data, donor, elements);
            if (parts == null || Gta6WeaponModels.DonorGrips(Gta6Folder, keys, parts) == null)
                gripless.Add(name);
        }
        Assert.Empty(gripless);
    }

    [Fact]
    public void AddonNamesFollowTheGamesPattern()
    {
        var addon = new Gta6WeaponAddon { Name = "WEAPON_PISTOL44" };
        Assert.Equal(("WEAPONSPEC_PISTOL44_DEFAULT", "SLOT_PISTOL44"), (addon.Spec, addon.Slot));
        // The game's own spec of its service pistol, by the same pattern.
        Assert.Equal(0x63701876u, GtaHash.Joaat(Gta6WeaponAddon.SpecOf("WEAPON_PISTOL_SERVICE")));
    }

    [Gta6DataFact]
    public void AWeaponFileTakesAddonCopiesInPlace()
    {
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        uint donor = GtaHash.Joaat("WEAPON_PISTOL_SERVICE");
        var file = Gta6WeaponMetadata.Files(packs, keys).First(f => f.Weapons.Contains(donor));
        var data = Gta6WeaponMetadata.Extract(packs, keys, file.Index);

        var edited = Gta6WeaponMetadata.AddWeapons(data, donor,
            [new("WEAPON_TEST_A", "WEAPONSPEC_TEST_A_DEFAULT", "SLOT_TEST_A", 900, 77f), new("WEAPON_TEST_B", "WEAPONSPEC_TEST_B_DEFAULT", "SLOT_TEST_B", 901)]);

        var pso = Gta6Pso.Load(edited);
        Assert.True(pso.ChecksumValid);
        Assert.True(Gta6WeaponMetadata.FitsChunks(data, edited));
        Assert.Equal(Gta6WeaponMetadata.Items(Gta6Pso.Load(data)).Count + 6, Gta6WeaponMetadata.Items(pso).Count);
        Assert.Equal(GtaHash.Joaat("WEAPONSPEC_TEST_B_DEFAULT"), Gta6WeaponMetadata.Spec(edited, GtaHash.Joaat("WEAPON_TEST_B")));
        Assert.Equal(Gta6WeaponMetadata.Spec(data, donor), Gta6WeaponMetadata.Spec(edited, donor));
        // Every field still reads (the pointers past the list's insertion moved with it), the copies' among them.
        Assert.True(Gta6PsoFields.Of(pso).Count > Gta6PsoFields.Of(Gta6Pso.Load(data)).Count);
    }

    [Gta6DataFact]
    public void AnAddonDoesItsOwnDamageFromItsOwnMagazine()
    {
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        var files = Gta6WeaponMetadata.Files(packs, keys);
        var stats = new Gta6WeaponStats(61, 13, 20, 90, 0.25f);
        foreach (string name in Gta6WeaponPort.Donors.Values.Select(donors => donors[0]))
        {
            uint donor = GtaHash.Joaat(name);
            var data = Gta6WeaponMetadata.Extract(packs, keys, files.First(f => f.Weapons.Contains(donor)).Index);

            var edited = Gta6WeaponMetadata.AddWeapons(data, donor, [new("WEAPON_TEST_A", "WEAPONSPEC_TEST_A_DEFAULT", "SLOT_TEST_A", 900, Stats: stats),
                new("WEAPON_TEST_B", "WEAPONSPEC_TEST_B_DEFAULT", "SLOT_TEST_B", 901)]);

            Assert.True(Gta6Pso.Load(edited).ChecksumValid);
            var before = Gta6WeaponMetadata.Stats(data, donor);
            Assert.Equal(before, Gta6WeaponMetadata.Stats(edited, donor));
            Assert.Equal(before, Gta6WeaponMetadata.Stats(edited, GtaHash.Joaat("WEAPON_TEST_B")));
            var own = Gta6WeaponMetadata.Stats(edited, GtaHash.Joaat("WEAPON_TEST_A"));
            Assert.True(own.Damage == 61, $"{name}: {before} became {own}");
            Assert.True(before.ClipSize == null || own.ClipSize == 13, $"{name}: {before} became {own}");
        }
    }

    [Gta6DataFact]
    public void AnAddonFiresOnOrOnceAsItsOwnFlagSays()
    {
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        var files = Gta6WeaponMetadata.Files(packs, keys);
        var stock = new Dictionary<string, bool> { ["WEAPON_PISTOL_SERVICE"] = false, ["WEAPON_SHOTGUN_PUMPACTION"] = false, ["WEAPON_SNIPER_HEAVY"] = false,
            ["WEAPON_SMG_MICRO"] = true, ["WEAPON_AUTORIFLE_ASSAULT"] = true, ["WEAPON_SHOTGUN_AUTO"] = true };
        var names = new MetaNames();
        names.AddRange(["Name", "WeaponFlags", "Automatic"]);
        foreach (var (name, automatic) in stock)
        {
            uint donor = GtaHash.Joaat(name);
            var data = Gta6WeaponMetadata.Extract(packs, keys, files.First(f => f.Weapons.Contains(donor)).Index);
            Assert.Equal(automatic, Gta6WeaponMetadata.Automatic(data, donor));

            var edited = Gta6WeaponMetadata.AddWeapons(data, donor, [new("WEAPON_TEST_A", "WEAPONSPEC_TEST_A_DEFAULT", "SLOT_TEST_A", 900, Stats: new(Automatic: !automatic)),
                new("WEAPON_TEST_B", "WEAPONSPEC_TEST_B_DEFAULT", "SLOT_TEST_B", 901, Stats: new(Automatic: automatic)),
                new("WEAPON_TEST_C", "WEAPONSPEC_TEST_C_DEFAULT", "SLOT_TEST_C", 902)]);

            Assert.True(Gta6Pso.Load(edited).ChecksumValid);
            Assert.Equal((automatic, !automatic, automatic, automatic), (Gta6WeaponMetadata.Automatic(edited, donor), Own("A"), Own("B"), Own("C")));
            // The flag is all that differs from a copy that keeps the donor's.
            string[] flags = Flags("A"), kept = Flags("C");
            Assert.Equal(["Automatic"], flags.Except(kept).Concat(kept.Except(flags)));

            bool Own(string letter) => Gta6WeaponMetadata.Automatic(edited, GtaHash.Joaat("WEAPON_TEST_" + letter));
            string[] Flags(string letter) => XDocument.Load(new MemoryStream(Gta6PsoXml.Read(edited, new Gta6PsoNames(names, ["WEAPON_TEST_" + letter])).Xml))
                .Descendants("WeaponFlags").Single(item => ((string?)item.Parent!.Element("Name"))?.Equals("WEAPON_TEST_" + letter, StringComparison.OrdinalIgnoreCase) == true).Value.Split(' ');
        }
    }

    [Gta6DataFact]
    public void AnAddonFiresAtItsOwnRate()
    {
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        var files = Gta6WeaponMetadata.Files(packs, keys);
        var timings = Assert.Single(Gta6WeaponMetadata.TimingFiles(packs, keys));
        var known = timings.ShotIntervals.Keys.ToHashSet();
        var stock = new Dictionary<string, float> { ["WEAPON_PISTOL_SERVICE"] = 0.16f, ["WEAPON_SMG_MICRO"] = 0.055f, ["WEAPON_AUTORIFLE_ASSAULT"] = 0.1f, ["WEAPON_SHOTGUN_AUTO"] = 0.1f };
        uint own = GtaHash.Joaat("WEAPON_TEST_A"), shared = GtaHash.Joaat("WEAPON_TEST_B");
        var added = new List<(string Weapon, uint Stock, float Interval)>();
        foreach (var (name, interval) in stock)
        {
            uint donor = GtaHash.Joaat(name);
            var data = Gta6WeaponMetadata.Extract(packs, keys, files.First(f => f.Weapons.Contains(donor)).Index);
            uint timing = Gta6WeaponMetadata.Timing(data, donor);
            Assert.Equal(interval, timings.ShotIntervals[timing]);

            var edited = Gta6WeaponMetadata.AddWeapons(data, donor, [new("WEAPON_TEST_A", "WEAPONSPEC_TEST_A_DEFAULT", "SLOT_TEST_A", 900, Stats: new(ShotInterval: 0.6f)),
                new("WEAPON_TEST_B", "WEAPONSPEC_TEST_B_DEFAULT", "SLOT_TEST_B", 901)], timings: known);

            Assert.Equal(GtaHash.Joaat("WEAPON_TEST_A_TIMING"), Gta6WeaponMetadata.Timing(edited, own));
            Assert.Equal(timing, Gta6WeaponMetadata.Timing(edited, donor));
            Assert.Equal(timing, Gta6WeaponMetadata.Timing(edited, shared));
            // Without the timing file's names there is no timing of its own to point at.
            Assert.Equal(timing, Gta6WeaponMetadata.Timing(Gta6WeaponMetadata.AddWeapons(data, donor, [new("WEAPON_TEST_A", "WEAPONSPEC_TEST_A_DEFAULT", "SLOT_TEST_A", 900, Stats: new(ShotInterval: 0.6f))]), own));
            added.Add((name + "_X", timing, interval * 2));
        }

        var file = Gta6WeaponMetadata.AddTimings(timings.Data, added);

        Assert.True(Gta6Pso.Load(file).ChecksumValid);
        Assert.True(Gta6WeaponMetadata.FitsChunks(timings.Data, file));
        var intervals = Gta6WeaponMetadata.ShotIntervals(file);
        Assert.Equal(timings.ShotIntervals.Count + added.Count, intervals.Count);
        Assert.All(timings.ShotIntervals, known => Assert.Equal(known.Value, intervals[known.Key]));
        Assert.All(added, weapon => Assert.Equal(weapon.Interval, intervals[GtaHash.Joaat(weapon.Weapon + "_TIMING")]));

        // Item by item as text: the game's own are as they were, and a copy differs from the one it is of in its name and its usual shot.
        var before = Timings(timings.Data);
        var after = Timings(file);
        Assert.Equal(before, after.Take(before.Count));
        for (int i = 0; i < added.Count; i++)
        {
            var original = before.Single(item => Name(item) == added[i].Stock).Split('\n');
            var copy = after[before.Count + i].Split('\n');
            Assert.Equal(original.Length, copy.Length);
            Assert.Equal(2, original.Zip(copy).Count(line => line.First != line.Second));
        }

        static List<string> Timings(byte[] data) => [.. XDocument.Load(new MemoryStream(Gta6PsoXml.Read(data, new Gta6PsoNames(null)).Xml)).Descendants("Item")
            .Where(item => ((string?)item.Attribute("type"))?.EndsWith("0FC5FF10", StringComparison.Ordinal) == true).Select(item => item.ToString().ReplaceLineEndings("\n"))];
        static uint Name(string item) => Convert.ToUInt32(XElement.Parse(item).Elements().First().Value, 16);
    }

    [Gta6DataFact]
    public void AnAddonsShotsSpreadByItsOwnAccuracy()
    {
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        var files = Gta6WeaponMetadata.Files(packs, keys);
        var accuracies = Assert.IsType<Gta6WeaponMetadata.AccuracyFile>(Gta6WeaponMetadata.Accuracies(packs, keys));
        var known = accuracies.Spreads.Keys.ToHashSet();
        // Each donor's own spread, and the bounds of its group.
        var stock = new Dictionary<string, (float Spread, float Least, float Most)>
        {
            ["WEAPON_PISTOL_SERVICE"] = (2, 2, 3), ["WEAPON_SMG_MICRO"] = (2.5f, 2, 2.5f), ["WEAPON_AUTORIFLE_ASSAULT"] = (2.5f, 2, 2.5f),
            ["WEAPON_AUTORIFLE_BATTLE"] = (2.5f, 2, 2.5f), ["WEAPON_SHOTGUN_AUTO"] = (2, 2, 2),
        };
        uint own = GtaHash.Joaat("WEAPON_TEST_A"), shared = GtaHash.Joaat("WEAPON_TEST_B");
        var added = new List<(string Weapon, uint Stock, float Spread)>();
        foreach (var (name, (spread, least, most)) in stock)
        {
            uint donor = GtaHash.Joaat(name);
            var data = Gta6WeaponMetadata.Extract(packs, keys, files.First(f => f.Weapons.Contains(donor)).Index);
            var (accuracy, group) = Gta6WeaponMetadata.Accuracy(data, donor);
            Assert.Equal(spread, accuracies.Spreads[accuracy]);
            Assert.Equal((least, most), accuracies.Groups[group]);
            Assert.Equal((least, spread, most), (accuracies.Scaled(accuracy, group, 0.1f), accuracies.Scaled(accuracy, group, 1), accuracies.Scaled(accuracy, group, 10)));

            var edited = Gta6WeaponMetadata.AddWeapons(data, donor, [new("WEAPON_TEST_A", "WEAPONSPEC_TEST_A_DEFAULT", "SLOT_TEST_A", 900, Stats: new(SpreadRatio: 1.5f)),
                new("WEAPON_TEST_B", "WEAPONSPEC_TEST_B_DEFAULT", "SLOT_TEST_B", 901, Stats: new(Damage: 30))], accuracies: known);

            Assert.Equal(GtaHash.Joaat("WEAPON_TEST_A_ACCURACY"), Gta6WeaponMetadata.Accuracy(edited, own).Accuracy);
            Assert.Equal(accuracy, Gta6WeaponMetadata.Accuracy(edited, donor).Accuracy);
            Assert.Equal(accuracy, Gta6WeaponMetadata.Accuracy(edited, shared).Accuracy);
            added.Add((name + "_X", accuracy, spread * 1.2f));
        }

        var file = Gta6WeaponMetadata.AddAccuracies(accuracies.Data, added);

        Assert.True(Gta6Pso.Load(file).ChecksumValid);
        Assert.True(Gta6WeaponMetadata.FitsChunks(accuracies.Data, file));
        var spreads = Gta6WeaponMetadata.Spreads(file);
        Assert.Equal(accuracies.Spreads.Count + added.Count, spreads.Count);
        Assert.All(added, weapon => Assert.Equal(weapon.Spread, spreads[GtaHash.Joaat(weapon.Weapon + "_ACCURACY")]));

        // Item by item as text: the game's own are as they were; a copy has its own name and spread, and that of the other state (0.9 of it) where its donor has one.
        var before = Accuracies(accuracies.Data);
        var after = Accuracies(file);
        Assert.Equal(before, after.Take(before.Count));
        for (int i = 0; i < added.Count; i++)
        {
            var original = Values(before.Single(item => Hash(item) == added[i].Stock));
            var copy = Values(after[before.Count + i]);
            var changed = Enumerable.Range(0, original.Count).Where(k => original[k] != copy[k]).ToList();
            Assert.Equal(added[i].Weapon.Contains("SHOTGUN") ? [0, 1] : [0, 1, 6], changed);
            Assert.All(changed.Skip(1), k => Assert.Equal(float.Parse(original[k], CultureInfo.InvariantCulture) * 1.2f, float.Parse(copy[k], CultureInfo.InvariantCulture), 4));
        }

        static List<string> Accuracies(byte[] data) => [.. XDocument.Load(new MemoryStream(Gta6PsoXml.Read(data, new Gta6PsoNames(null)).Xml)).Descendants("Item")
            .Where(item => ((string?)item.Attribute("type"))?.EndsWith("E771FEDC", StringComparison.Ordinal) == true).Select(item => item.ToString())];
        static List<string> Values(string item) => [.. XElement.Parse(item).Elements().Select(field => (string?)field.Attribute("value") ?? field.Value)];
        static uint Hash(string item) => Convert.ToUInt32(Values(item)[0], 16);
    }

    [Gta6DataFact]
    public void AnAddonsOwnMagazineIsTheOnlyOneItTakes()
    {
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        var files = Gta6WeaponMetadata.Files(packs, keys);
        var looks = Gta6WeaponMetadata.ElementLooks(packs, keys);
        var elements = Gta6WeaponMetadata.ElementModels(packs, keys);
        // The surfaces of the donors' own standard magazines; the micro SMG's is in a file of shared parts.
        var finishes = new Dictionary<string, uint> { ["WEAPON_PISTOL_SERVICE"] = 0xC9B80B60, ["WEAPON_SMG_MICRO"] = 0xF74C75E7, ["WEAPON_AUTORIFLE_ASSAULT"] = 0x4E913140, ["WEAPON_SHOTGUN_AUTO"] = 0x777E646E };
        var rounds = new Dictionary<string, int> { ["WEAPON_PISTOL_SERVICE"] = 8, ["WEAPON_SMG_MICRO"] = 20, ["WEAPON_AUTORIFLE_ASSAULT"] = 30, ["WEAPON_SHOTGUN_AUTO"] = 8 };
        foreach (var (name, stock) in rounds)
        {
            uint donor = GtaHash.Joaat(name), own = GtaHash.Joaat("WEAPON_TEST_A"), shared = GtaHash.Joaat("WEAPON_TEST_B"), hidden = GtaHash.Joaat("WEAPON_TEST_C");
            var data = Gta6WeaponMetadata.Extract(packs, keys, files.First(f => f.Weapons.Contains(donor)).Index);

            var edited = Gta6WeaponMetadata.AddWeapons(data, donor,
                [new("WEAPON_TEST_A", "WEAPONSPEC_TEST_A_DEFAULT", "SLOT_TEST_A", 900, Model: "w_test_a", Magazine: new(13, "w_test_a_mag")),
                new("WEAPON_TEST_B", "WEAPONSPEC_TEST_B_DEFAULT", "SLOT_TEST_B", 901, Model: "w_test_b"),
                new("WEAPON_TEST_C", "WEAPONSPEC_TEST_C_DEFAULT", "SLOT_TEST_C", 902, Model: "w_test_c", Magazine: new(17))], looks);

            Assert.True(Gta6Pso.Load(edited).ChecksumValid);
            Assert.Equal((stock, stock), (Gta6WeaponMetadata.MagazineRounds(data, donor), Gta6WeaponMetadata.MagazineRounds(edited, donor)));
            Assert.Equal((13, stock, 17), (Gta6WeaponMetadata.MagazineRounds(edited, own), Gta6WeaponMetadata.MagazineRounds(edited, shared), Gta6WeaponMetadata.MagazineRounds(edited, hidden)));
            Assert.Equal(GtaHash.Joaat("WEAPON_TEST_A_MAGAZINE"), Gta6WeaponMetadata.StandardMagazine(edited, own));
            Assert.Equal(Gta6WeaponMetadata.StandardMagazine(data, donor), Gta6WeaponMetadata.StandardMagazine(edited, donor));
            Assert.Equal(Gta6WeaponMetadata.Magazines(data, donor), Gta6WeaponMetadata.Magazines(edited, donor));
            Assert.Equal([GtaHash.Joaat("WEAPON_TEST_A_MAGAZINE")], Gta6WeaponMetadata.Magazines(edited, own));
            Assert.Equal([(Rpf9Names.Hash("w_test_a_mag"), 1f, finishes[name])], Gta6WeaponMetadata.MagazineElements(edited, own));
            Assert.Equal(Gta6WeaponMetadata.MagazineElements(data, donor), Gta6WeaponMetadata.MagazineElements(edited, donor));
            // Without a model of its own, the donor's magazine at no size; the micro SMG's was its receiver, drawn in the place of the
            // weapon and carried about in a reload (seen in game 2026-12-24).
            var (model, scale, surface) = Assert.Single(Gta6WeaponMetadata.MagazineElements(edited, hidden));
            Assert.Equal((Gta6WeaponMetadata.MagazineModel(data, donor, elements), finishes[name]), (model, surface));
            Assert.InRange(scale, 0, 0.001f);
        }
    }

    [Gta6DataFact]
    public void AWeaponWithoutAMagazineKeepsItsDonorsLoading()
    {
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        uint donor = GtaHash.Joaat("WEAPON_MELEE_BAT"), own = GtaHash.Joaat("WEAPON_TEST_A");
        var data = Gta6WeaponMetadata.Extract(packs, keys, Gta6WeaponMetadata.Files(packs, keys).First(f => f.Weapons.Contains(donor)).Index);

        var edited = Gta6WeaponMetadata.AddWeapons(data, donor, [new("WEAPON_TEST_A", "WEAPONSPEC_TEST_A_DEFAULT", "SLOT_TEST_A", 900, Model: "w_test_a", Magazine: new(5))]);

        Assert.Null(Gta6WeaponMetadata.StandardMagazine(data, donor));
        Assert.Null(Gta6WeaponMetadata.StandardMagazine(edited, own));
        Assert.True(Gta6Pso.Load(edited).ChecksumValid);
    }

    [Fact]
    public void ReadsThePartsAndTheVariantAWeaponComesWith()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"opensix-weapon-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "weapons.meta"), """
                <CWeaponInfoBlob><Infos><Item><Infos>
                  <Item type="CWeaponInfo">
                    <Name>WEAPON_TEST</Name><Model>w_test</Model><Group>GROUP_SMG</Group>
                    <AttachPoints>
                      <Item><AttachBone>WAPClip</AttachBone><Components>
                        <Item><Name>COMPONENT_CLIP_01</Name><Default value="true" /></Item>
                        <Item><Name>COMPONENT_CLIP_02</Name><Default value="false" /></Item>
                      </Components></Item>
                      <Item><AttachBone>WAPScop</AttachBone><Components>
                        <Item><Name>COMPONENT_SIGHTS</Name><Default value="true" /></Item>
                        <Item><Name>COMPONENT_UNKNOWN</Name><Default value="true" /></Item>
                      </Components></Item>
                      <Item><AttachBone>gun_root</AttachBone><Components>
                        <Item><Name>COMPONENT_GOLD</Name><Default value="true" /></Item>
                      </Components></Item>
                    </AttachPoints>
                  </Item>
                </Infos></Item></Infos></CWeaponInfoBlob>
                """);
            File.WriteAllText(Path.Combine(folder, "weaponcomponents.meta"), """
                <CWeaponComponentInfoBlob><Infos>
                  <Item type="CWeaponComponentClipInfo"><Name>COMPONENT_CLIP_01</Name><Model>w_test_mag1</Model><AttachBone>AAPClip</AttachBone></Item>
                  <Item type="CWeaponComponentClipInfo"><Name>COMPONENT_CLIP_02</Name><Model>w_test_mag2</Model><AttachBone>AAPClip</AttachBone></Item>
                  <Item type="CWeaponComponentInfo"><Name>COMPONENT_SIGHTS</Name><Model>w_test_sights</Model><AttachBone>AAPScop</AttachBone></Item>
                  <Item type="CWeaponComponentVariantModelInfo"><Name>COMPONENT_GOLD</Name><Model>w_test_gold</Model><AttachBone>gun_root</AttachBone>
                    <ExtraComponents><Item><ComponentName>COMPONENT_CLIP_01</ComponentName><ComponentModel>w_test_mag1_gold</ComponentModel></Item></ExtraComponents>
                  </Item>
                </Infos></CWeaponComponentInfoBlob>
                """);

            var weapon = Assert.Single(Gta6WeaponSource.Read(folder));

            Assert.Equal("w_test_gold", weapon.VariantModel);
            Assert.Equal([new Gta6WeaponSourcePart("w_test_mag1_gold", "WAPClip", "AAPClip", true),
                new Gta6WeaponSourcePart("w_test_sights", "WAPScop", "AAPScop", false)], weapon.Parts);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void APartHangsFromItsBoneWithTexturesOfItsOwn()
    {
        var gunColour = Colour("skin", 10);
        var gun = Model(Vector3.Zero, "skin", ("Gun_Root", Vector3.Zero), ("WAPClip", new(0.5f, 0, 0.25f)));
        // Named as the gun's texture, with other pixels.
        var magazine = Model(new(0, 0, -0.125f), "skin", ("AAPClip", new(0.125f, 0, 0)));
        var glow = Model(Vector3.Zero, "skin", ("AAPCamo", Vector3.Zero));
        glow.Shaders[0] = new DrawableShader { NameHash = GtaHash.Joaat("emissive"), PresetHash = 9 };
        var sights = Model(Vector3.Zero, "nowhere", ("AAPScop", Vector3.Zero));
        var log = new List<string>();

        var (source, surfaces) = Gta6WeaponModels.Gather([new("gun", gun, [Textures(gunColour)]),
            new("mag", magazine, [Textures(Colour("skin", 200)), Textures(gunColour)], "WAPClip", "AAPClip"),
            new("glow", glow, [Textures(gunColour)], "Gun_Root", "AAPCamo"), new("sights", sights, [Textures(gunColour)], "Gun_Root", "AAPScop"),
            new("copy", Model(Vector3.Zero, "skin", ("AAPScop", Vector3.Zero)), [Textures(Colour("skin", 10))], "Gun_Root", "AAPScop")], "test", log);

        Assert.Equal(2, surfaces.Count);
        Assert.Equal([0, 1, 0], source.Lods[0].Select(g => g.ShaderIndex));
        Assert.Equal(new Vector3(0.375f, 0, 0.125f), source.Lods[0][1].Positions()[0]);
        Assert.Contains(log, line => line.Contains("glow", StringComparison.Ordinal));
        Assert.Contains(log, line => line.Contains("sights", StringComparison.Ordinal));
    }

    static Texture Colour(string name, byte value) => OpenSix.Core.Imaging.TextureEncoder.Encode(name, 1, 1, [value, value, value, 255], TextureFormat.A8R8G8B8, 1);

    static TextureDictionary Textures(Texture texture)
    {
        var dictionary = new TextureDictionary();
        dictionary.Textures.Add(texture);
        return dictionary;
    }

    // A triangle, its first corner at `at`, drawn with `texture`.
    static Drawable Model(Vector3 at, string texture, params (string Name, Vector3 At)[] bones)
    {
        var skeleton = new Skeleton();
        foreach (var (name, position) in bones)
            skeleton.Bones.Add(new Bone(name, 0, -1, Matrix4x4.CreateTranslation(position)) { Global = Matrix4x4.CreateTranslation(position) });
        var vertices = new byte[36];
        foreach (var (corner, i) in new[] { at, at + Vector3.UnitX, at + Vector3.UnitZ }.Select((corner, i) => (corner, i)))
            for (int axis = 0; axis < 3; axis++)
                BitConverter.TryWriteBytes(vertices.AsSpan(i * 12 + axis * 4), corner[axis]);
        var model = new Drawable { Name = "model", Skeleton = skeleton };
        var shader = new DrawableShader { NameHash = 1, PresetHash = 1 };
        shader.Textures[DrawableShader.DiffuseSampler] = texture;
        model.Shaders.Add(shader);
        model.Lods[0].Add(new DrawableGeometry { ShaderIndex = 0, VertexCount = 3, Stride = 12, ComponentFlags = 1, ComponentTypes = 6, Vertices = vertices, Indices = [0, 1, 2] });
        return model;
    }

    [Fact]
    public void AtlasTilesDoNotOverlap()
    {
        var (width, height, tiles) = Gta6WeaponModels.Tiles([2048, 1024, 256, 1024, 512, 100]);

        Assert.All(tiles, tile => Assert.True(tile.X + tile.Side <= width && tile.Y + tile.Side <= height));
        for (int i = 0; i < tiles.Length; i++)
            for (int j = 0; j < i; j++)
                Assert.True(tiles[i].X >= tiles[j].X + tiles[j].Side || tiles[j].X >= tiles[i].X + tiles[i].Side
                    || tiles[i].Y >= tiles[j].Y + tiles[j].Side || tiles[j].Y >= tiles[i].Y + tiles[i].Side, $"{i} and {j}");
    }

    /// <summary>
    /// A magazine that shows a corner of its gun's texture carries that corner: with the whole one it was loaded too late for the
    /// reload that takes it.
    /// </summary>
    [Theory]
    [InlineData(0.5f, 0.75f, 0, 128)]
    [InlineData(0.5f, 0.75f, -2, 128)]
    [InlineData(0.05f, 0.95f, 0, 128)]
    [InlineData(-0.5f, 1.5f, 0, 128)]
    [InlineData(0.5f, 0.75f, 0, 1024)]
    public void ATextureIsCutToThePartAModelShows(float from, float to, int repeat, int side)
    {
        const int Size = 512;
        // Each pixel's colour tells where it lies.
        var pixels = new byte[Size * Size * 4];
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
                new[] { (byte)(x / 2), (byte)(y / 2), (byte)0, (byte)255 }.CopyTo(pixels, (y * Size + x) * 4);
        var whole = OpenSix.Core.Imaging.TextureEncoder.Encode("skin", Size, Size, pixels, TextureFormat.A8R8G8B8, 1);
        Vector2[] shown = [new(from, from), new(to, from), new((from + to) / 2, to)];
        var vertices = new byte[3 * 20];
        for (int v = 0; v < 3; v++)
        {
            BitConverter.TryWriteBytes(vertices.AsSpan(v * 20 + 12), shown[v].X + repeat);
            BitConverter.TryWriteBytes(vertices.AsSpan(v * 20 + 16), shown[v].Y + repeat);
        }
        var model = new Drawable { Name = "model" };
        model.Shaders.Add(new DrawableShader { NameHash = 1, PresetHash = 1 });
        model.Lods[0].Add(new DrawableGeometry { ShaderIndex = 0, VertexCount = 3, Stride = 20, ComponentFlags = 0x41, ComponentTypes = 0x5000006, Vertices = vertices, Indices = [0, 1, 2] });

        var fitted = Gta6WeaponModels.Fitted(model, whole, side);

        Assert.Equal("skin", fitted.Name);
        Assert.Equal(TextureFormat.BC7, fitted.Format);
        Assert.Equal(side < Size ? 128 : Size, fitted.Width);
        Assert.Equal(fitted.Width, fitted.Height);
        var colours = OpenSix.Core.Imaging.BcDecoder.DecodeToBgra(fitted);
        var moved = model.Lods[0][0].TexCoords()!;
        if (to - from > 1)
        {
            Assert.Equal(shown, moved);
            return;
        }
        for (int v = 0; v < 3; v++)
        {
            Vector2 at = moved[v] - (side < Size ? Vector2.Zero : new Vector2(repeat));
            Assert.True(at.X is >= 0 and <= 1 && at.Y is >= 0 and <= 1, $"{at}");
            int pixel = (Math.Min(fitted.Height - 1, (int)(at.Y * fitted.Height)) * fitted.Width + Math.Min(fitted.Width - 1, (int)(at.X * fitted.Width))) * 4;
            Assert.InRange(colours[pixel] - shown[v].X * Size / 2, -4, 4);
            Assert.InRange(colours[pixel + 1] - shown[v].Y * Size / 2, -4, 4);
        }
    }

    // A box of `cells` by `cells` squares a side, a texture's part (u, v up to a quarter) on each, in one geometry a side.
    static Drawable Box(int cells, params (string Name, Vector3 At)[] bones)
    {
        var box = Model(Vector3.Zero, "magazine", bones);
        box.Lods[0].Clear();
        for (int side = 0; side < 6; side++)
        {
            var (axis, sign) = (side / 2, side % 2 * 2 - 1);
            var vertices = new byte[(cells + 1) * (cells + 1) * 32];
            var indices = new List<ushort>();
            for (int row = 0; row <= cells; row++)
                for (int column = 0; column <= cells; column++)
                {
                    int vertex = row * (cells + 1) + column;
                    var at = new Vector3 { [axis] = sign * 0.5f, [(axis + 1) % 3] = (float)column / cells - 0.5f, [(axis + 2) % 3] = (float)row / cells - 0.5f };
                    var normal = new Vector3 { [axis] = sign };
                    float[] values = [at.X, at.Y, at.Z, normal.X, normal.Y, normal.Z, 0.25f * column / cells, 0.25f * row / cells];
                    for (int i = 0; i < values.Length; i++)
                        BitConverter.TryWriteBytes(vertices.AsSpan(vertex * 32 + i * 4), values[i]);
                    if (row == cells || column == cells)
                        continue;
                    ushort a = (ushort)vertex, b = (ushort)(vertex + 1), c = (ushort)(vertex + cells + 1), d = (ushort)(vertex + cells + 2);
                    indices.AddRange(sign > 0 ? [a, b, d, a, d, c] : [a, d, b, a, c, d]);
                }
            box.Lods[0].Add(new DrawableGeometry { ShaderIndex = 0, VertexCount = (cells + 1) * (cells + 1), Stride = 32, ComponentFlags = 0x49,
                ComponentTypes = 0x5006006, Vertices = vertices, Indices = [.. indices], RigidBoneIndex = 0 });
        }
        return box;
    }

    /// <summary>A magazine's levels seen from afar have fewer triangles, in the same outline, with the texture where it was.</summary>
    [Fact]
    public void AReducedPartKeepsItsShapeAndTexture()
    {
        var box = Box(12);

        // Its edges, where its sides' textures meet, stay: 46 triangles a side.
        var reduced = Gta6WeaponModels.Reduced(box, 300);

        Assert.Equal(6, box.Lods[0].Count);
        var geometry = Assert.Single(reduced.Lods[0]);
        Assert.True(geometry.LayoutMatchesStride());
        Assert.InRange(geometry.Indices.Length / 3, 276, 300);
        var (positions, normals, coordinates) = (geometry.Positions(), geometry.Normals()!, geometry.TexCoords()!);
        Assert.Equal((new Vector3(-0.5f), new Vector3(0.5f)), (positions.Aggregate(Vector3.Min), positions.Aggregate(Vector3.Max)));
        float area = 0;
        for (int t = 0; t < geometry.Indices.Length; t += 3)
        {
            var (a, b, c) = (geometry.Indices[t], geometry.Indices[t + 1], geometry.Indices[t + 2]);
            var across = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
            area += across.Length() / 2;
            Assert.True(Vector3.Dot(across, normals[a]) > 0);
        }
        Assert.Equal(6, area, 0.001f);
        for (int v = 0; v < positions.Length; v++)
        {
            int axis = Math.Abs(normals[v].X) > 0.5f ? 0 : Math.Abs(normals[v].Y) > 0.5f ? 1 : 2;
            Assert.Equal(0.25f * (positions[v][(axis + 1) % 3] + 0.5f), coordinates[v].X, 0.0001f);
            Assert.Equal(0.25f * (positions[v][(axis + 2) % 3] + 0.5f), coordinates[v].Y, 0.0001f);
        }
        Assert.Equal(box.Lods[0], Gta6WeaponModels.Reduced(box, 2000).Lods[0]);
    }

    /// <summary>
    /// A magazine is loaded for each new one a hand takes: its texture is compressed and its far file small, as the game's own.
    /// </summary>
    [Gta6DataFact]
    public void AMagazinesFarFileIsSmall()
    {
        const int Size = 512;
        var gun = Model(Vector3.Zero, "skin", ("Gun_Root", Vector3.Zero), ("WAPClip", Vector3.Zero));
        var texture = OpenSix.Core.Imaging.TextureEncoder.Encode("magazine", Size, Size, new byte[Size * Size * 4], TextureFormat.A8R8G8B8, 8);
        var piece = new Gta6WeaponPiece("mag", Box(12, ("AAPClip", Vector3.Zero)), [Textures(texture)], "WAPClip", "AAPClip");
        var donor = new Gta6DonorMagazine(new Vector3(-0.5f), new Vector3(0.5f), Quaternion.Identity);

        var magazine = Gta6WeaponModels.BuildMagazine(Gta6Folder, Rpf9Keys.Load(Rpf9Keys.DefaultFile), gun, piece, "w_test_mag", donor, [])!.Value.Model;

        Assert.Equal((new Vector3(-0.5f), new Vector3(0.5f)), (magazine.Minimum, magazine.Maximum));
        var levels = magazine.Levels.Select(level => Gta6DrawableFile.Load(level.Data, level.Flags, Gta6DrawableFile.DrawableKind).Drawables[0].Model).ToList();
        int[] Triangles(Drawable model) => [.. model.Lods.Where(lod => lod.Count > 0).Select(lod => lod.Sum(g => g.Indices.Length / 3))];
        Assert.Equal([1728], Triangles(levels[0]));
        Assert.Equal(1728, Triangles(levels[1])[0]);
        Assert.InRange(Triangles(levels[1])[1], 12, 800);
        Assert.InRange(Assert.Single(Triangles(levels[2])), 12, 400);
        foreach (var (model, side) in levels.Zip([Size, Size, 128]))
        {
            var embedded = Assert.Single(model.EmbeddedTextures!.Textures);
            Assert.Equal((TextureFormat.BC7, side, side), (embedded.Format, embedded.Width, embedded.Height));
        }
        Assert.True(magazine.Levels[2].Data.Length < magazine.Levels[0].Data.Length / 4);
    }

    // A gun whose sights glow, and its magazine: told of their steps, they are built the same, and stop where the watcher says so.
    [Gta6DataFact]
    public void WatchingAWeaponBeingBuiltChangesNothingOfIt()
    {
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        TextureDictionary[] textures = [Textures(Colour("magazine", 90))];
        var gun = Box(4, ("Gun_Root", Vector3.Zero), ("Gun_GripR", new(0, 0, -0.1f)), ("WAPClip", Vector3.Zero));
        var glow = Box(2, ("AAPScop", Vector3.Zero));
        glow.Shaders[0] = new DrawableShader { NameHash = GtaHash.Joaat("emissive"), PresetHash = 9 };
        var magazine = new Gta6WeaponPiece("mag", Box(3, ("AAPClip", Vector3.Zero)), textures, "WAPClip", "AAPClip");
        var donor = new Gta6DonorMagazine(new Vector3(-0.5f, -0.5f, -0.8f), new Vector3(0.5f, 0.5f, 0.2f), Quaternion.Identity);

        Check(watch => Gta6WeaponModels.Build(Gta6Folder, keys, [new("gun", gun, textures), new("glow", glow, textures, "Gun_Root", "AAPScop")], "w_test", [],
            new Gta6WeaponGrips(new(0, 0, 0.2f), null), watch: watch),
            Gta6PortStep.Read, Gta6PortStep.Trimmed, Gta6PortStep.Coloured, Gta6PortStep.Placed, Gta6PortStep.Finished);
        // Nothing says where the hand holds it, so it stays where it is. Its other half has a texture of its own.
        var half = Box(2, ("AAPScop", Vector3.Zero));
        half.Shaders[0] = new DrawableShader { NameHash = 1, PresetHash = 1, Textures = { [DrawableShader.DiffuseSampler] = "half" } };
        Check(watch => Gta6WeaponModels.Build(Gta6Folder, keys, [new("gun", gun, textures), new("half", half, [Textures(Colour("half", 200))], "Gun_Root", "AAPScop")], "w_test", [], watch: watch),
            Gta6PortStep.Read, Gta6PortStep.Coloured, Gta6PortStep.Finished);
        // Painted by a palette.
        var painted = Box(3, ("Gun_Root", Vector3.Zero));
        painted.Shaders[0] = new DrawableShader { NameHash = 1, PresetHash = 1, Textures = { [DrawableShader.DiffuseSampler] = "magazine", [GtaHash.Joaat("TextureSamplerDiffPal")] = "paint" } };
        var paint = Textures(OpenSix.Core.Imaging.TextureEncoder.Encode("paint", 128, 32, [.. Enumerable.Repeat((byte)77, 128 * 32 * 4)], TextureFormat.A8R8G8B8, 1));
        Check(watch => Gta6WeaponModels.Build(Gta6Folder, keys, [new("painted", painted, [.. textures, paint])], "w_test", [], watch: watch),
            Gta6PortStep.Read, Gta6PortStep.Coloured, Gta6PortStep.Finished);
        Check(watch => Gta6WeaponModels.BuildMagazine(Gta6Folder, keys, gun, magazine, "w_test_mag", donor, [], watch)!.Value.Model,
            Gta6PortStep.Read, Gta6PortStep.Coloured, Gta6PortStep.Placed, Gta6PortStep.Finished);

        // Each level is the one its file is for, in that file's texture: the far one has a smaller one.
        var fine = new Gta6WeaponPiece("mag", Box(16, ("AAPClip", Vector3.Zero)),
            [Textures(OpenSix.Core.Imaging.TextureEncoder.Encode("magazine", 512, 512, [.. Enumerable.Repeat((byte)90, 512 * 512 * 4)], TextureFormat.DXT1, 10))], "WAPClip", "AAPClip");
        Gta6PortStage? finished = null;
        Gta6WeaponModels.BuildMagazine(Gta6Folder, keys, gun, fine, "w_test_mag", donor, [], new(stage => finished = stage));
        var sizes = finished!.Levels.Select(level => level.Lods[0].Sum(geometry => geometry.Indices.Length)).ToList();
        Assert.True(sizes[0] > sizes[1] && sizes[1] > sizes[2], string.Join(", ", sizes));
        var widths = finished.Levels.Select(level => finished.Looks[0].Textures.First(texture => texture.Name == level.Shaders[level.Lods[0][0].ShaderIndex].DiffuseTexture).Width).ToList();
        Assert.Equal(512, widths[0]);
        Assert.InRange(widths[2], 16, 128);

        static void Check(Func<Gta6PortWatch?, Gta6WeaponModel> build, params Gta6PortStep[] steps)
        {
            var stages = new List<Gta6PortStage>();
            var plain = build(null);
            var watched = build(new(stage =>
            {
                stages.Add(stage);
                foreach (var geometry in stage.Levels.SelectMany(level => level.Lods[0]))
                    Array.Clear(geometry.Vertices);
            }));
            Assert.Equal(plain.Levels.Select(level => Convert.ToHexString(level.Data)), watched.Levels.Select(level => Convert.ToHexString(level.Data)));
            Assert.Equal((plain.Minimum, plain.Maximum), (watched.Minimum, watched.Maximum));
            Assert.Equal(steps, stages.Select(stage => stage.Step));
            Assert.Equal(3, stages[^1].Levels.Count);
            Assert.All(stages, stage => Assert.All(stage.Levels, level => Assert.All(level.Lods[0], geometry =>
                Assert.Contains(Assert.Single(stage.Looks).Textures, texture => texture.Name == level.Shaders[geometry.ShaderIndex].DiffuseTexture))));
            foreach (var step in steps)
            {
                var last = Gta6PortStep.Read;
                Assert.Throws<OperationCanceledException>(() => build(new(stage =>
                {
                    last = stage.Step;
                    if (stage.Step == step)
                        throw new OperationCanceledException();
                })));
                Assert.Equal(step, last);
            }
            if (!steps.Contains(Gta6PortStep.Placed))
                return;
            // The whole model slides.
            var moved = new List<Gta6PortStage>();
            build(new(moved.Add));
            var placed = moved.Single(stage => stage.Step == Gta6PortStep.Placed).Moved!;
            Assert.True(placed[0] > 0.01f);
            Assert.All(placed, way => Assert.Equal(placed[0], way, 4));
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void APaletteGivesAGreyTextureItsFirstTintsColours(int scale)
    {
        // Greys of alpha 31 (before the palette), 32, 40, 159 and 255 (past it), over a palette whose first row counts up.
        byte[] alphas = [31, 32, 40, 159, 255];
        var grey = OpenSix.Core.Imaging.TextureEncoder.Encode("grey", 5, 1, alphas.SelectMany(a => new byte[] { 255, 255, 51, a }).ToArray(), TextureFormat.A8R8G8B8, 1);
        int width = 128 * scale, height = 32 * scale;
        var colours = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                colours.AsSpan((y * width + x) * 4, 4).Fill(y / scale == 0 ? (byte)(x / scale) : (byte)200);
        var palette = OpenSix.Core.Imaging.TextureEncoder.Encode("pal", width, height, colours, TextureFormat.A8R8G8B8, 1);

        var painted = Gta6WeaponModels.Painted(grey, palette);

        Assert.Equal(new byte[] { 0, 0, 8, 127, 127 }, Enumerable.Range(0, 5).Select(i => painted[i * 4]));
        Assert.Equal(25, painted[3 * 4 + 2]);
        Assert.All(Enumerable.Range(0, 5), i => Assert.Equal(255, painted[i * 4 + 3]));
    }

    [Gta6DataFact]
    public void TheDecisionTreesTakeAnAddonAsTheyTakeItsDonor()
    {
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        uint donor = GtaHash.Joaat("WEAPON_PISTOL_SERVICE"), addon = GtaHash.Joaat("WEAPON_TEST_A");
        var tree = Gta6WeaponDecisionTrees.Extract(Path.Combine(Gta6Folder, "packs.rpf"), keys, Gta6WeaponDecisionTrees.Paths[0]);

        var (edited, added) = Gta6WeaponDecisionTrees.AddWeapons(tree, [new(addon, donor)]);

        Assert.True(Gta6Pso.Load(edited).ChecksumValid);
        Assert.True(added > 0);
        Assert.Equal(tree.Length + added * 8, edited.Length);
        Assert.True(Gta6WeaponMetadata.FitsChunks(tree, edited));
        var before = Gta6WeaponDecisionTrees.FallbackMaps(tree);
        var after = Gta6WeaponDecisionTrees.FallbackMaps(edited);
        Assert.Equal(before.Count, after.Count);
        for (int i = 0; i < before.Count; i++)
        {
            // Every map keeps its own pairs; one that maps the donor maps the addon the same way.
            Assert.All(before[i], pair => Assert.Equal(pair.Value, after[i][pair.Key]));
            if (before[i].TryGetValue(donor, out uint target))
                Assert.Equal(target, after[i][addon]);
        }
        Assert.Equal(0, Gta6WeaponDecisionTrees.AddWeapons(edited, [new(addon, donor)]).Added);
    }

    [Gta6DataFact]
    public void AnAddonTakesTheBranchItsDonorHasBeforeTheOneItFallsBackTo()
    {
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        uint donor = GtaHash.Joaat("WEAPON_SHOTGUN_AUTO"), pump = GtaHash.Joaat("WEAPON_SHOTGUN_PUMPACTION"), addon = GtaHash.Joaat("WEAPON_TEST_A");
        var tree = Gta6WeaponDecisionTrees.Extract(Path.Combine(Gta6Folder, "packs.rpf"), keys, Gta6WeaponDecisionTrees.Paths[1]);

        // Both nodes send the auto shotgun to the pump action; in one it has a branch of its own, which it takes instead.
        Assert.Equal(2, Gta6WeaponDecisionTrees.FallbackMaps(tree).Count(map => map.GetValueOrDefault(donor) == pump));
        var before = Gta6WeaponDecisionTrees.FallbackMaps(Gta6WeaponDecisionTrees.AddWeapons(tree, [new(addon, donor, ChildFirst: false)]).Data);
        Assert.Equal(2, before.Count(map => map.GetValueOrDefault(addon) == pump));
        var after = Gta6WeaponDecisionTrees.FallbackMaps(Gta6WeaponDecisionTrees.AddWeapons(tree, [new(addon, donor)]).Data);
        Assert.Single(after, map => map.GetValueOrDefault(addon) == donor);
        Assert.Single(after, map => map.GetValueOrDefault(addon) == pump);
    }

    [Gta6DataFact]
    public void ALongGunIsHeldByItsReceiversPistolGrip()
    {
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        uint donor = GtaHash.Joaat("WEAPON_AUTORIFLE_CARBINE");
        var file = Gta6WeaponMetadata.Files(packs, keys).First(f => f.Weapons.Contains(donor));

        var parts = Gta6WeaponMetadata.HeldParts(Gta6WeaponMetadata.Extract(packs, keys, file.Index), donor, Gta6WeaponMetadata.ElementModels(packs, keys));

        Assert.NotNull(parts);
        Assert.Equal(Rpf9Names.Hash("w_ar_duke_01_receiver_01"), parts.Frame);
        Assert.Equal(Rpf9Names.Hash("w_ar_duke_01_pgrip_01"), parts.Grip);
        // The receiver's grip socket and the pistol grip's grip bone, in the receiver's space.
        var grip = Gta6WeaponModels.DonorGrips(Gta6Folder, keys, parts);
        Assert.NotNull(grip);
        Assert.Equal(-0.0636f, grip.Value.Primary.X, 3);
        Assert.Equal(-0.0242f, grip.Value.Primary.Z, 3);
    }

    [Gta6DataFact]
    public void ABatIsHeldByItsOwnGripsNotTheTemplates()
    {
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        uint donor = GtaHash.Joaat("WEAPON_MELEE_BAT");
        var file = Gta6WeaponMetadata.Files(packs, keys).First(f => f.Weapons.Contains(donor));
        var parts = Gta6WeaponMetadata.HeldParts(Gta6WeaponMetadata.Extract(packs, keys, file.Index), donor, Gta6WeaponMetadata.ElementModels(packs, keys));
        Assert.NotNull(parts);
        using var data = Rpf9Archive.Open(Path.Combine(Gta6Folder, "data.rpf"), keys, Rpf9Names.TryLoad(Rpf9Names.DefaultFile));
        using var weapons = data.OpenNested(data.Entries.First(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(Gta6WeaponModels.NestedPath)));
        var entry = weapons.Entries.First(e => e.IsResource && e.NameHash == Rpf9Names.Hash(Gta6WeaponModels.Template + "_hi"));
        byte[] template = weapons.Extract(entry), model = [.. template];
        ulong flags = entry.ResourceFlags!.Value;

        var grips = Gta6WeaponModels.DonorGrips(Gta6Folder, keys, parts);
        Assert.NotNull(grips);
        // The bones alone; the collision that goes with them is AMeleeWeaponsCollisionGoesWithItsGrip's.
        Gta6WeaponModels.MoveGrips(model, flags, grips.Value with { Whole = false });

        // The bat's shaft stands on the origin, one hand above the other; the template's grip is a revolver's, behind it.
        var skeleton = Gta6DrawableFile.Load(model, flags, entry.Flags & 0xFF).Drawables[0].Skeleton!;
        var bones = skeleton.ToSkeleton().Bones;
        foreach (var (name, z) in new[] { ("Wpn_LOC_GripPrimary", 0.0264f), ("Wpn_Anim_GripPrimary", 0.0264f), ("Wpn_LOC_GripSecondary", 0f), ("Wpn_Anim_GripSecondary", 0f) })
        {
            var at = bones[skeleton.IndexOf(GtaHash.Joaat(name))].Global.Translation;
            Assert.Equal(0, at.X, 3);
            Assert.Equal(0, at.Y, 3);
            Assert.Equal(z, at.Z, 3);
        }
        var before = Gta6DrawableFile.Load(template, flags, entry.Flags & 0xFF).Drawables[0].Skeleton!;
        Assert.Equal(-0.0491f, before.Bones[before.IndexOf(GtaHash.Joaat("Wpn_LOC_GripPrimary"))].Translation.X, 3);
        // Nothing but the four bones' places, their bind matrices' and their inverses' changed, and the signature of the pose.
        Assert.InRange(Enumerable.Range(0, model.Length).Count(i => model[i] != template[i]), 1, (2 + 2 + 4) * 12 + 4);
        // Its own signature, not the template's.
        var (stored, computed) = PoseSignatures(model, flags, 0);
        Assert.Equal(stored, computed);
        Assert.NotEqual(PoseSignatures(template, flags, 0).Stored, stored);
    }

    /// <summary>
    /// The collision of a ported melee weapon goes with its grip, and nothing else of the model does; a gun's stays where the
    /// template has it. Left there, the ported bat lay 5 cm outside the fist (seen in game 2026-12-22).
    /// </summary>
    [Gta6DataFact]
    public void AMeleeWeaponsCollisionGoesWithItsGrip()
    {
        foreach (var (weapon, moves) in new[] { ("WEAPON_MELEE_BAT", true), ("WEAPON_PISTOL_SERVICE", false) })
        {
            string packs = Path.Combine(Gta6Folder, "packs.rpf");
            var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
            uint donor = GtaHash.Joaat(weapon);
            var file = Gta6WeaponMetadata.Files(packs, keys).First(f => f.Weapons.Contains(donor));
            var grips = Gta6WeaponModels.DonorGrips(Gta6Folder, keys,
                Gta6WeaponMetadata.HeldParts(Gta6WeaponMetadata.Extract(packs, keys, file.Index), donor, Gta6WeaponMetadata.ElementModels(packs, keys))!)!.Value;
            Assert.Equal(moves, grips.Whole);
            using var data = Rpf9Archive.Open(Path.Combine(Gta6Folder, "data.rpf"), keys, Rpf9Names.TryLoad(Rpf9Names.DefaultFile));
            using var weapons = data.OpenNested(data.Entries.First(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(Gta6WeaponModels.NestedPath)));
            foreach (string level in Gta6WeaponModels.Levels)
            {
                var entry = weapons.Entries.First(e => e.IsResource && e.NameHash == Rpf9Names.Hash(Gta6WeaponModels.Template + level));
                byte[] template = weapons.Extract(entry), without = [.. template], model = [.. template];
                ulong flags = entry.ResourceFlags!.Value;
                Gta6WeaponModels.MoveGrips(without, flags, grips with { Whole = false });

                Gta6WeaponModels.MoveGrips(model, flags, grips);

                var resource = new Gta6Resource(template, flags);
                long bound = resource.PointerAt(0xC8), matrices = resource.PointerAt(bound + 0x78);
                var places = new[] { 0x20L, 0x30, 0x40, 0x50 }.Select(at => bound + at)
                    .Concat(Enumerable.Range(0, resource.U16(bound + 0x98)).Select(part => matrices + part * 0x40 + 0x30)).ToList();
                Assert.Equal(9, places.Count);
                var bones = Gta6DrawableFile.Load(template, flags, entry.Flags & 0xFF).Drawables[0].Skeleton!.ToSkeleton().Bones;
                var shift = moves ? grips.Primary - bones.Single(b => b.Name == "Wpn_LOC_GripPrimary").Global.Translation : default;
                foreach (long at in places)
                    for (int axis = 0; axis < 3; axis++)
                        Assert.Equal(BitConverter.ToSingle(template, (int)at + axis * 4) + shift[axis], BitConverter.ToSingle(model, (int)at + axis * 4), 6);
                for (int i = 0; i < model.Length; i++)
                    if (model[i] != without[i])
                        Assert.Contains(places, at => i >= at && i < at + 12);
                Assert.Equal(moves, !model.AsSpan().SequenceEqual(without));
            }
        }
    }

    /// <summary>
    /// The pose signature of every skeleton among the game's weapon models is what their bones give, and the template with its
    /// grips moved to a donor's has none of theirs.
    /// </summary>
    [Gta6DataFact]
    public void MovedSkeletonsHaveASignatureOfTheirOwn()
    {
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        using var data = Rpf9Archive.Open(Path.Combine(Gta6Folder, "data.rpf"), keys, Rpf9Names.TryLoad(Rpf9Names.DefaultFile));
        using var weapons = data.OpenNested(data.Entries.First(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(Gta6WeaponModels.NestedPath)));
        var stock = new HashSet<uint>();
        // One level of each model: the levels share a skeleton.
        foreach (var entry in weapons.Entries.Where(e => e.IsResource && (e.Flags & 0xFF) is 2 or 3 && !e.Path.Contains("_hi.") && !e.Path.Contains("_mid.")))
        {
            byte[] model = weapons.Extract(entry);
            // A fragment's drawable is at +18.
            long drawable = (entry.Flags & 0xFF) == 3 ? new Gta6Resource(model, entry.ResourceFlags!.Value).PointerAt(0x18) : 0;
            if (new Gta6Resource(model, entry.ResourceFlags!.Value).PointerAt(drawable + 0x18) < 0)
                continue;
            var (stored, computed) = PoseSignatures(model, entry.ResourceFlags!.Value, drawable);
            Assert.True(stored == computed, $"{entry.Path}: {stored:X8}, not {computed:X8}");
            stock.Add(stored);
            AssertSkeletonTables(model, entry.ResourceFlags!.Value, drawable, entry.Path);
        }
        Assert.True(stock.Count > 100, $"only {stock.Count} skeletons");

        var templateEntry = weapons.Entries.First(e => e.IsResource && e.NameHash == Rpf9Names.Hash(Gta6WeaponModels.Template + "_hi"));
        foreach (string donor in new[] { "WEAPON_MELEE_BAT", "WEAPON_PISTOL_SERVICE", "WEAPON_SMG_MICRO", "WEAPON_AUTORIFLE_CARBINE", "WEAPON_SHOTGUN_AUTO" })
        {
            uint hash = GtaHash.Joaat(donor);
            var file = Gta6WeaponMetadata.Files(packs, keys).First(f => f.Weapons.Contains(hash));
            var parts = Gta6WeaponMetadata.HeldParts(Gta6WeaponMetadata.Extract(packs, keys, file.Index), hash, Gta6WeaponMetadata.ElementModels(packs, keys));
            var grips = Gta6WeaponModels.DonorGrips(Gta6Folder, keys, parts!);
            Assert.NotNull(grips);
            byte[] model = weapons.Extract(templateEntry);
            Gta6WeaponModels.MoveGrips(model, templateEntry.ResourceFlags!.Value, grips.Value);
            var (stored, computed) = PoseSignatures(model, templateEntry.ResourceFlags!.Value, 0);
            Assert.Equal(computed, stored);
            Assert.DoesNotContain(stored, stock);
        }
    }

    // The bone map, the name table and the other two signatures a drawable's skeleton stores are what its bones give.
    static void AssertSkeletonTables(byte[] data, ulong flags, long drawable, string name)
    {
        var resource = new Gta6Resource(data, flags);
        long header = resource.PointerAt(drawable + 0x18);
        int slots = checked((int)resource.U32(header + 0x18));
        var bones = resource.Slice(resource.PointerAt(header + 0x28), resource.U16(header + 0x6C) * 0x50L);
        var map = Gta6Skeleton.BoneMap(bones, slots);
        Assert.True(resource.Slice(resource.PointerAt(header + 0x20), slots * 8L).SequenceEqual(map), $"{name}: another bone map");
        Assert.True(resource.U32(header + 0x60) == Gta6Skeleton.Signature(bones), $"{name}: another signature");
        Assert.True(resource.U32(header + 0x64) == Gta6Skeleton.MapSignature(bones, map), $"{name}: another map signature");
        var tree = Gta6BoneNameTree.Build([.. Gta6Skeleton.Read(resource, header).Bones.Select(bone => bone.Name)]);
        Assert.True(resource.Slice(resource.PointerAt(header + 0x48), tree.Length).SequenceEqual(tree), $"{name}: another name table");
    }

    /// <summary>A gun without a magazine of its own has the donor's hidden one hang where it does in the donor; one whose donor has none keeps the template's bones.</summary>
    [Gta6DataFact]
    public void AGunWithoutAMagazineHasAPlaceForItsDonors()
    {
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        var files = Gta6WeaponMetadata.Files(packs, keys);
        var elements = Gta6WeaponMetadata.ElementModels(packs, keys);
        var gun = Model(Vector3.Zero, "skin", ("Gun_Root", Vector3.Zero), ("Gun_GripR", new(-0.1f, 0, -0.05f)));
        foreach (var (name, hangs) in new[] { ("WEAPON_SMG_MICRO", true), ("WEAPON_PISTOL_SERVICE", true), ("WEAPON_MELEE_BAT", false) })
        {
            uint donor = GtaHash.Joaat(name);
            var data = Gta6WeaponMetadata.Extract(packs, keys, files.First(f => f.Weapons.Contains(donor)).Index);
            var grips = Gta6WeaponModels.DonorGrips(Gta6Folder, keys, Gta6WeaponMetadata.HeldParts(data, donor, elements)!)!.Value;
            Assert.True(hangs == grips.Magazine.HasValue, name);

            var body = Gta6WeaponModels.Build(Gta6Folder, keys, [new("gun", gun, [Textures(Colour("skin", 10))])], "w_test", [], grips);

            foreach (var level in body.Levels)
            {
                var bones = Bones(level);
                Assert.Equal((hangs, !hangs), (bones.ContainsKey("WAP_Mag"), bones.ContainsKey("WAP_Frame")));
                if (grips.Magazine is { } place)
                    Assert.True(Vector3.Distance(place, bones["WAP_Mag"]) < 1e-5f, name);
            }
        }
    }

    /// <summary>
    /// A weapon's magazine is a model of its own that lies in it as it did in GTA V: it hangs from a bone of the weapon's model,
    /// and the hand takes it by its origin, as far under its top and turned as the donor's.
    /// </summary>
    [Gta6DataFact]
    public void AMagazineIsAModelOfItsOwn()
    {
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        var gun = Model(Vector3.Zero, "skin", ("Gun_Root", Vector3.Zero), ("Gun_GripR", new(-0.1f, 0, -0.05f)), ("WAPClip", new(0.5f, 0, 0.25f)));
        var piece = new Gta6WeaponPiece("mag", Model(new(0, 0, -1), "magazine", ("AAPClip", Vector3.Zero)), [Textures(Colour("magazine", 200))], "WAPClip", "AAPClip");
        var hand = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f);
        var donor = new Gta6DonorMagazine(new Vector3(-0.25f, -0.01f, -0.5f), new Vector3(0.25f, 0.01f, 0.125f), hand);
        var grips = new Gta6WeaponGrips(new(0.25f, 0, 0), null);
        var log = new List<string>();

        var magazine = Gta6WeaponModels.BuildMagazine(Gta6Folder, keys, gun, piece, "w_test_mag", donor, log);
        Assert.NotNull(magazine);
        var body = Gta6WeaponModels.Build(Gta6Folder, keys, [new("gun", gun, [Textures(Colour("skin", 10))])], "w_test", log, grips, magazine.Value.Hangs);

        // It fills 0.5..1.5 along the gun, its top at 0.25; the donor's is centred on its origin, its top 0.125 above it.
        Assert.Equal(new Vector3(1, 0, 0.125f), magazine.Value.Hangs);
        Assert.Equal(Gta6WeaponModels.MagazineBone, magazine.Value.Model.AttachBone);
        Assert.Equal((new Vector3(-0.5f, 0, -0.875f), new Vector3(0.5f, 0, 0.125f)), (magazine.Value.Model.Minimum, magazine.Value.Model.Maximum));
        var move = grips.Primary - new Vector3(-0.048f, 0, -0.024f);
        for (int level = 0; level < Gta6WeaponModels.Levels.Length; level++)
        {
            var bones = Bones(body.Levels[level]);
            Assert.True(Vector3.Distance(magazine.Value.Hangs + move, bones["WAP_Mag"]) < 1e-5f);
            Assert.True(Vector3.Distance(grips.Primary, bones["Wpn_LOC_GripPrimary"]) < 1e-5f);
            Assert.DoesNotContain("WAP_Frame", bones.Keys);
            bones = Bones(magazine.Value.Model.Levels[level]);
            foreach (string bone in new[] { "AAP_Mag", "Wpn_LOC_Mag", "Wpn_Anim_Mag" })
                Assert.True(bones[bone].Length() < 1e-5f, bone);
            foreach (string bone in new[] { "Wpn_LOC_Mag", "Wpn_Anim_Mag" })
                AssertTurned(magazine.Value.Model.Levels[level], bone, hand);
            Assert.DoesNotContain(bones.Keys, bone => bone.Contains("Grip", StringComparison.Ordinal));
            // Its mesh hangs on its root by the name that has now, as the game's own plain magazines' do.
            foreach (var (model, root) in new[] { (body.Levels[level], "Wpn_Root"), (magazine.Value.Model.Levels[level], "AAP_Mag") })
            {
                var drawable = Gta6DrawableFile.Load(model.Data, model.Flags, Gta6DrawableFile.DrawableKind).Drawables[0];
                foreach (var geometry in drawable.Model.Lods.SelectMany(lod => lod))
                    Assert.Equal(root, drawable.Skeleton!.Bones[geometry.BonePalette.Span[0]].Name);
            }
            foreach (var (data, flags) in new[] { body.Levels[level], magazine.Value.Model.Levels[level] })
            {
                var (stored, computed) = PoseSignatures(data, flags, 0);
                Assert.Equal(computed, stored);
                AssertSkeletonTables(data, flags, 0, "a built model");
            }
        }

        // The bone's own pose, its bind matrix and the inverse of its global one say the same.
        static void AssertTurned((byte[] Data, ulong Flags) level, string name, Quaternion expected)
        {
            var resource = new Gta6Resource(level.Data, level.Flags);
            long header = resource.PointerAt(0x18);
            var skeleton = Gta6Skeleton.Read(resource, header);
            int index = skeleton.IndexOf(GtaHash.Joaat(name));
            var bone = skeleton.ToSkeleton().Bones[index];
            Assert.True(Matrix4x4.Invert(bone.Global, out var inverse));
            var global = Matrix4x4.CreateFromQuaternion(expected);
            foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
            {
                Assert.True(Vector3.Distance(Vector3.TransformNormal(axis, global), Vector3.TransformNormal(axis, bone.Global)) < 1e-5f, name);
                int row = axis == Vector3.UnitX ? 0 : axis == Vector3.UnitY ? 0x10 : 0x20;
                Assert.True(Vector3.Distance(Vector3.TransformNormal(axis, bone.Local), Gta6Resource.ReadVector3(resource.Slice(resource.PointerAt(header + 0x38) + index * 0x40L + row, 12))) < 1e-5f, name);
                Assert.True(Vector3.Distance(Vector3.TransformNormal(axis, inverse), Gta6Resource.ReadVector3(resource.Slice(resource.PointerAt(header + 0x30) + index * 0x40L + row, 12))) < 1e-5f, name);
            }
        }
    }

    // Where the bones of a built model are.
    static Dictionary<string, Vector3> Bones((byte[] Data, ulong Flags) level) =>
        Gta6DrawableFile.Load(level.Data, level.Flags, Gta6DrawableFile.DrawableKind).Drawables[0].Skeleton!.ToSkeleton().Bones.ToDictionary(bone => bone.Name, bone => bone.Global.Translation);

    [Gta6DataFact]
    public void ADonorsMagazineIsFoundWithItsBounds()
    {
        string packs = Path.Combine(Gta6Folder, "packs.rpf");
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        var elements = Gta6WeaponMetadata.ElementModels(packs, keys);
        byte[] archetypes = Gta6WeaponModels.Archetypes(Gta6Folder, keys);
        // The micro SMG's are in a file of shared parts; the bat has none.
        foreach (var (weapon, model) in new[] { ("WEAPON_SHOTGUN_AUTO", "w_sg_kozlov_01_mag_01"), ("WEAPON_PISTOL_SERVICE", null), ("WEAPON_SMG_MICRO", null), ("WEAPON_AUTORIFLE_ASSAULT", null) })
        {
            uint donor = GtaHash.Joaat(weapon);
            var found = Gta6WeaponMetadata.MagazineModel(Gta6WeaponMetadata.Extract(packs, keys, Gta6WeaponMetadata.Files(packs, keys).First(f => f.Weapons.Contains(donor)).Index), donor, elements);
            Assert.NotNull(found);
            if (model != null)
                Assert.Equal(Rpf9Names.Hash(model), found);
            var bounds = Gta6WeaponModels.Bounds(archetypes, found.Value);
            Assert.NotNull(bounds);
            // The bone the hand takes the game's magazines by is not turned.
            Assert.True(MathF.Abs(Gta6WeaponModels.MagazineHand(Gta6Folder, keys, archetypes, found.Value).W) > 0.9999f, weapon);
            Assert.InRange(bounds.Value.Maximum.Z - bounds.Value.Minimum.Z, 0.05f, 0.4f);
        }
        uint bat = GtaHash.Joaat("WEAPON_MELEE_BAT");
        Assert.Null(Gta6WeaponMetadata.MagazineModel(Gta6WeaponMetadata.Extract(packs, keys, Gta6WeaponMetadata.Files(packs, keys).First(f => f.Weapons.Contains(bat)).Index), bat, elements));
    }

    // The pose signature a drawable's skeleton stores, and the one its bones give.
    static (uint Stored, uint Computed) PoseSignatures(byte[] data, ulong flags, long drawable)
    {
        var resource = new Gta6Resource(data, flags);
        long header = resource.PointerAt(drawable + 0x18);
        int count = Gta6Resource.U16(resource.Slice(header + 0x6C, 2));
        return (Gta6Resource.U32(resource.Slice(header + 0x68, 4)), Gta6Skeleton.PoseSignature(resource.Slice(resource.PointerAt(header + 0x28), count * 0x50L)));
    }

    [Gta6DataFact]
    public void TheCatalogTakesAnAddon()
    {
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        string story = Path.Combine(Gta6Folder, Gta6ItemCatalog.Archive);
        if (!File.Exists(story))
            return;
        uint donorSpec = 0x63701876, spec = GtaHash.Joaat("WEAPONSPEC_TEST_A_DEFAULT");
        var (fullName, description) = Gta6ItemCatalog.Labels("WEAPONSPEC_TEST_A_DEFAULT");
        var catalog = Gta6ItemCatalog.Extract(story, keys);
        // The service pistol's standard magazine: parts are items of the catalog as weapons are.
        uint donorMagazine = 0x08AC41C7, magazine = GtaHash.Joaat(Gta6WeaponMetadata.MagazineOf("WEAPON_TEST_A"));
        var (magazineName, magazineDescription) = Gta6ItemCatalog.Labels(Gta6WeaponMetadata.MagazineOf("WEAPON_TEST_A"));

        // A second weapon keeps its donor's magazine, and so its donor's bundle of parts.
        uint plain = GtaHash.Joaat("WEAPONSPEC_TEST_B_DEFAULT");
        var edited = Gta6ItemCatalog.AddItems(catalog, [
            new Gta6CatalogItem(donorSpec, spec, fullName, description, Magazine: new Gta6CatalogMagazine([donorMagazine], magazine)),
            new Gta6CatalogItem(donorSpec, plain, fullName, description),
            new Gta6CatalogItem(donorMagazine, magazine, magazineName, magazineDescription)]);

        Assert.True(Gta6Pso.Load(edited).ChecksumValid);
        Assert.True(Gta6ItemCatalog.Has(edited, spec));
        Assert.True(Gta6ItemCatalog.Has(edited, donorSpec));
        Assert.False(Gta6ItemCatalog.Has(catalog, spec));
        Assert.True(Gta6ItemCatalog.Has(edited, magazine));
        Assert.True(Gta6ItemCatalog.Has(edited, donorMagazine));

        // The weapon comes with the donor's parts, its magazine in the place of the donor's.
        var parts = Gta6ItemCatalog.PartsOf(catalog, donorSpec);
        Assert.Equal(8, parts.Count);
        Assert.Contains(donorMagazine, parts);
        Assert.Equal(parts, Gta6ItemCatalog.PartsOf(edited, donorSpec));
        Assert.Equal(parts, Gta6ItemCatalog.PartsOf(edited, plain));
        Assert.Equal(parts.Select(part => part == donorMagazine ? magazine : part), Gta6ItemCatalog.PartsOf(edited, spec));
        Assert.Throws<InvalidDataException>(() => Gta6ItemCatalog.AddItems(catalog,
            [new Gta6CatalogItem(donorSpec, spec, fullName, description, Magazine: new Gta6CatalogMagazine([magazine], magazine))]));
    }
}
