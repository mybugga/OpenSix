using System.Buffers.Binary;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Hashing;
using OpenSix.Core.Mods;

namespace OpenSix.Core.Tests;

/// <summary>What the addon vehicles' items cost in the story mode's shops.</summary>
public class Gta6ItemPricesTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6DataFactAttribute : FactAttribute
    {
        public Gta6DataFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, Gta6ItemCatalog.Archive)) || !File.Exists(Rpf9Keys.DefaultFile))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    // The maps of what is bought with an item, of its costs, of the workshops' and of their modifiers.
    const int Offers = 0x10, Costs = 0x28, Workshops = 0x58, Modifiers = 0xB8;
    static readonly int[] Maps = [Offers, Costs, Workshops, Modifiers];
    // contender's item, jet2's, which costs nothing to register, and lazer's, which has no costs at all.
    const uint Contender = 0xC79273DF, Jet = 0x76A6C58C, Lazer = 0x97F01789;

    static readonly Lazy<byte[]> Stock = new(() => Gta6ItemMaps.Extract(Path.Combine(Gta6Folder, Gta6ItemCatalog.Archive),
        Rpf9Keys.Load(Rpf9Keys.DefaultFile), Gta6ItemPrices.NestedPath, Gta6ItemPrices.FilePath));

    static Gta6CatalogItem Car(string name, uint donor) => new(donor, GtaHash.Joaat(name), Model: name);

    [Gta6DataFact]
    public void AVehicleCostsWhatItsDonorDoes()
    {
        var cars = new[] { Car("testcar", Contender), Car("testjet", Jet), Car("testlazer", Lazer) };
        byte[] data = Gta6ItemPrices.AddItems(Stock.Value, cars);
        var (stock, edited) = (Gta6Pso.Load(Stock.Value), Gta6Pso.Load(data));

        foreach (int map in Maps)
        {
            var (before, after) = (Pairs(stock, map), Pairs(edited, map));
            // The game's own stay as they are, and each vehicle is where its donor is.
            Assert.All(before, pair => Assert.Equal(pair.Value, after[pair.Key]));
            Assert.Equal(before.Keys.Concat(cars.Where(car => before.ContainsKey(car.Donor)).Select(car => car.Key)).Order(), after.Keys);
            // It is its donor's but for the key, and an offer for its list, which names the item again.
            foreach (var car in cars.Where(car => before.ContainsKey(car.Donor)))
            {
                var (donor, own) = (before[car.Donor], after[car.Key]);
                Assert.Equal(car.Key, BinaryPrimitives.ReadUInt32LittleEndian(own));
                Assert.DoesNotContain(Words(own), word => word == car.Donor);
                Assert.Equal(Words(donor).Count(word => word == car.Donor), Words(own).Count(word => word == car.Key));
                if (map == Offers)
                    Assert.Equal(Words(Offered(stock, donor)).Select(word => word == car.Donor ? car.Key : word), Words(Offered(edited, own)));
                else
                    Assert.Equal(Words(donor).Select(word => word == car.Donor ? car.Key : word), Words(own));
            }
        }
        Assert.All(cars, car => Assert.Equal(car.Key, Words(Offered(edited, Pairs(edited, Offers)[car.Key]))[0]));
        Assert.Equal([true, false, false], cars.Select(car => Pairs(edited, Costs).ContainsKey(car.Key) && Gta6ItemPrices.Registrable(data).Contains(car.Key)));
        Assert.DoesNotContain(cars[2].Key, Pairs(edited, Costs).Keys);
    }

    [Gta6DataFact]
    public void OnlySomeVehiclesCostSomethingToRegister()
    {
        var registrable = Gta6ItemPrices.Registrable(Stock.Value);
        Assert.Contains(Contender, registrable);
        Assert.DoesNotContain(Jet, registrable);
        Assert.DoesNotContain(Lazer, registrable);
        // bus2 and buffalo6 have two specs, one of which costs something.
        Assert.Equal([false, true, true, false], new[] { 0x4B124547u, 0x7A190FE3u, 0xA6818353u, 0x58D8A5ABu }.Select(registrable.Contains));
    }

    [Gta6DataFact]
    public void VehiclesAloneDoWithoutTheirItemsWhenTheLoaderIsOld()
    {
        string root = Directory.CreateTempSubdirectory("opensix-prices-").FullName, game = Path.Combine(root, "game"), mods = Path.Combine(game, "mods");
        try
        {
            var keys = Rpf9ArchiveTests.Synthetic.Value;
            string story = Path.Combine(game, Gta6ItemCatalog.Archive), copy = Path.Combine(mods, Gta6ItemCatalog.Archive);
            Directory.CreateDirectory(Path.GetDirectoryName(story)!);
            Directory.CreateDirectory(mods);
            byte[] catalog = Gta6ItemCatalog.Extract(Path.Combine(Gta6Folder, Gta6ItemCatalog.Archive), Rpf9Keys.Load(Rpf9Keys.DefaultFile));
            Rpf9ArchiveTests.Payload[] payloads =
            [
                Gta6ItemUnlocksTests.Nested(0xA1A1A1A1A1A1A1A1, Gta6ItemCatalog.NestedPath, Gta6ItemCatalog.FilePath, catalog),
                Gta6ItemUnlocksTests.Nested(0xC3C3C3C3C3C3C3C3, Gta6ItemPrices.NestedPath, Gta6ItemPrices.FilePath, Stock.Value),
                .. Gta6ItemUnlocksTests.Stored(0xD4D4D4D4D4D4D4D4),
            ];
            File.WriteAllBytes(story, Rpf9ArchiveTests.BuildArchive(6, 0xB2B2B2B2B2B2B2B2, payloads));
            var (fullName, description) = Gta6ItemCatalog.Labels("WEAPONSPEC_TEST_DEFAULT");
            Gta6CatalogItem[] none = [], cars = [Car("testcar", Contender)], weapons = [new(0x63701876, GtaHash.Joaat("WEAPONSPEC_TEST_DEFAULT"), fullName, description)];
            List<string> Rebuild(Gta6CatalogItem[] guns, Gta6CatalogItem[] vehicles) => Gta6ItemInstaller.Rebuild(game, mods, keys, guns, vehicles);
            int Lines() => Rpf9Manifest.Find(mods, Gta6ItemInstaller.Owner)?.Lines.Count() ?? 0;

            // With an old mod loader a vehicle does without its items, and what to do for them is said. A weapon can't.
            string runner = Path.Combine(root, "runner");
            Gta6TestLoader.Put(mods, runner, "0.9.0");
            string said = Assert.Single(Rebuild(none, cars));
            Assert.Contains("yours is 0.9.0. Update it first.", said);
            Assert.Contains("gta6 vehicle-shops", said);
            Assert.False(Rpf9Overlay.Exists(copy));
            Assert.Equal(0, Lines());
            Assert.Throws<Gta6LoaderException>(() => Rebuild(weapons, cars));
            Assert.False(Rpf9Overlay.Exists(copy));

            // With the one that is needed: the catalog, the prices, the list of unlocks and the awards.
            Gta6TestLoader.Put(mods, runner, "0.10.0");
            Rebuild(weapons, cars);
            Assert.False(File.Exists(copy));
            Assert.Equal(4, Lines());
            Assert.Empty(Gta6ModsRewind.Validate(mods, keys, [copy]));
            // They stay when the weapon goes, and a weapon alone has no prices or unlocks.
            Rebuild(none, cars);
            Assert.Equal(4, Lines());
            Rebuild(weapons, none);
            Assert.Equal(1, Lines());
            Rebuild(none, none);
            Assert.Equal(0, Lines());

            // An older tool's own catalog beside the shared one is said and taken out.
            Rebuild(weapons, cars);
            string older = Gta6WeaponPort.OwnerPrefix + "catalog";
            Rpf9Manifest.Write(mods, Rpf9ManifestLayer.Weapons, older, [new Rpf9ManifestSection(older, [Rpf9Manifest.Find(mods, Gta6ItemInstaller.Owner)!.Lines.First()])]);
            Assert.True(Gta6ItemInstaller.IsOutdated(mods));
            Assert.Contains(Rebuild(weapons, cars), line => line.StartsWith("An older OpenSix tool", StringComparison.Ordinal));
            Assert.False(Gta6ItemInstaller.IsOutdated(mods));
            Assert.Null(Rpf9Manifest.Find(mods, older));
            Assert.Equal(4, Lines());
            Assert.DoesNotContain(Rebuild(weapons, cars), line => line.StartsWith("An older OpenSix tool", StringComparison.Ordinal));

            // The awards can't be read: the list of unlocks doesn't go in without them, what was installed stays.
            string installed = File.ReadAllText(Rpf9Manifest.Find(mods, Gta6ItemInstaller.Owner)!.Path);
            byte[] pack = File.ReadAllBytes(story);
            File.WriteAllBytes(story, Rpf9ArchiveTests.BuildArchive(6, 0xB2B2B2B2B2B2B2B2, [.. payloads.SkipLast(1)]));
            Assert.Throws<InvalidDataException>(() => Rebuild(weapons, [.. cars, Car("testcar2", Contender)]));
            Assert.Equal(installed, File.ReadAllText(Rpf9Manifest.Find(mods, Gta6ItemInstaller.Owner)!.Path));
            File.WriteAllBytes(story, pack);

            // A Legacy copy deleted by hand, and an old mod loader: nothing is left that points into it.
            new ModsFolder(game) { LoadedByRunner = true }.CopyToMods(Gta6ItemCatalog.Archive);
            Gta6TestLoader.Put(mods, runner, "0.9.0");
            Rebuild(none, cars);
            Assert.Equal(4, Lines());
            File.Delete(copy);
            Rebuild(none, cars);
            Assert.Equal(0, Lines());
            Assert.False(Rpf9Overlay.Exists(copy));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Gta6DataFact]
    public void EveryNamedVehicleGetsItsDonorsItemAndABrokenOneOnlyALine()
    {
        string mods = Directory.CreateTempSubdirectory("opensix-items-").FullName;
        try
        {
            var state = new Gta6VehicleAddonState();
            void Install(string name, string donor, string displayName)
            {
                state.Vehicles.Add(new Gta6InstalledVehicle(name, donor, "cars_pickup", name + Gta6VehiclePackManifest.Extension));
                new Gta6VehiclePackManifest { Name = name, Donor = donor, DisplayName = displayName }.Write(
                    Path.Combine(mods, name + Gta6VehiclePackManifest.Extension), new Dictionary<string, byte[]>());
            }
            Install("sierra25", "contender", "Sierra 2500HD");
            // Its first spec costs nothing to register, its second does.
            Install("c2bus", "bus2", "Saf-T-Liner");
            Install("f22a", "lazer", "F-22A Raptor");
            Install("plain", "contender", "");
            Install("lost", "nosuchvehicle", "Lost");
            Install("broken", "contender", "Broken");
            File.WriteAllBytes(Path.Combine(mods, "broken" + Gta6VehiclePackManifest.Extension), [1, 2, 3]);
            string file = Path.Combine(mods, Gta6ModsPaths.VehicleState);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(state, Gta6PortOptions.Json));

            var log = new List<string>();
            var items = Gta6VehicleInstaller.CatalogItems(Gta6Folder, mods, Rpf9Keys.Load(Rpf9Keys.DefaultFile), log);

            Assert.Equal([(Contender, GtaHash.Joaat("sierra25"), "sierra25/f7a3be22"), (0x7A190FE3u, GtaHash.Joaat("c2bus"), "c2bus/a5f3f945"), (Lazer, GtaHash.Joaat("f22a"), "f22a/dd5cc823")],
                items.Select(item => (item.Donor, item.Key, item.Model!)));
            Assert.Equal(["broken", "lost"], log.Select(line => line.Split(' ')[0]).Order());

            // Item files that can't be read leave out all vehicles, but don't stop the weapons' install.
            log.Clear();
            Assert.Empty(Gta6VehicleInstaller.CatalogItems(mods, mods, Rpf9Keys.Load(Rpf9Keys.DefaultFile), log));
            Assert.StartsWith("The addon vehicles can't be registered", Assert.Single(log, line => !line.StartsWith("broken", StringComparison.Ordinal)));
        }
        finally
        {
            Directory.Delete(mods, recursive: true);
        }
    }

    static uint[] Words(byte[] bytes) => [.. Enumerable.Range(0, bytes.Length / 4).Select(i => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i * 4)))];

    // A map's pairs by their keys, in the file's order.
    static Dictionary<uint, byte[]> Pairs(Gta6Pso pso, int at)
    {
        var (_, pairs, _, size) = Gta6ItemMaps.Map(pso, at);
        return pairs.Chunk(size).ToDictionary(pair => BinaryPrimitives.ReadUInt32LittleEndian(pair));
    }

    // The elements of an offer's list.
    static byte[] Offered(Gta6Pso pso, byte[] pair)
    {
        var list = pair.AsSpan(Gta6ItemMaps.ValueAt + 0x18);
        var at = pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(list))!.Value;
        return pso.Block(at.Block).Slice(at.Offset, BinaryPrimitives.ReadUInt16LittleEndian(list[8..]) * pso.Struct(pso.Blocks[at.Block - 1].TypeHash)!.Size).ToArray();
    }
}
