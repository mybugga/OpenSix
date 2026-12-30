using System.Buffers.Binary;
using System.IO.Compression;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

/// <summary>The item catalog the addon weapons and vehicles share, and the step that installs it.</summary>
public class Gta6ItemCatalogTests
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

    // The root's maps of items and of texts, and the service pistol's spec and magazine and the Contender's item in them.
    const int ItemsAt = 0x50, TextsAt = 0x108;
    const uint Pistol = 0x63701876, PistolMagazine = 0x08AC41C7, Contender = 0xC79273DF;
    // The record flag (0x100, above the 40 bits of the data's place) of a file stored as one raw deflate stream.
    const uint RawDeflate = 0x10000;
    const uint ShortName = 0x73186832, ShortName2 = 0x1E32A1BB;

    static readonly Lazy<byte[]> Stock = new(() => Gta6ItemCatalog.Extract(Path.Combine(Gta6Folder, Gta6ItemCatalog.Archive), Rpf9Keys.Load(Rpf9Keys.DefaultFile)));

    static readonly Gta6CatalogItem Car = new(Contender, GtaHash.Joaat("testcar"), Model: "testcar/0a1b2c3d");

    // A gun with a magazine and pictures of its own, one that has its donor's, and the magazine.
    static List<Gta6CatalogItem> Weapons()
    {
        string magazine = Gta6WeaponMetadata.MagazineOf("WEAPON_TEST_A");
        return
        [
            Item("WEAPONSPEC_TEST_A_DEFAULT", Pistol) with
            {
                Magazine = new Gta6CatalogMagazine([PistolMagazine], GtaHash.Joaat(magazine)), Pictures = Gta6WeaponPictures.NamesOf("WEAPONSPEC_TEST_A_DEFAULT"),
            },
            Item("WEAPONSPEC_TEST_B_DEFAULT", Pistol),
            Item(magazine, PistolMagazine),
        ];

        static Gta6CatalogItem Item(string name, uint donor)
        {
            var (fullName, description) = Gta6ItemCatalog.Labels(name);
            return new Gta6CatalogItem(donor, GtaHash.Joaat(name), fullName, description);
        }
    }

    [Gta6DataFact]
    public void AVehiclesItemIsItsDonorsWithItsOwnNameAndModel()
    {
        var stock = Gta6Pso.Load(Stock.Value);
        var edited = Gta6Pso.Load(Gta6ItemCatalog.AddItems(Stock.Value, [Car]));

        foreach (int map in new[] { ItemsAt, TextsAt })
        {
            var (before, after) = (Pairs(stock, map), Pairs(edited, map));
            Assert.Equal(before.Keys.Append(Car.Key).Order(), after.Keys);
            Assert.All(before, pair => Assert.Equal(pair.Value, after[pair.Key]));
        }
        // The item: the donor's but for its key and its model, which it names by two hashes.
        var type = Gta6ItemMaps.ValueType(stock, ItemsAt);
        var (donor, own) = (Pairs(stock, ItemsAt)[Contender], Pairs(edited, ItemsAt)[Car.Key]);
        var changed = type.Members.Where(m => !donor.AsSpan(Gta6ItemMaps.ValueAt + m.Offset, stock.SizeOf(m)).SequenceEqual(own.AsSpan(Gta6ItemMaps.ValueAt + m.Offset, stock.SizeOf(m))))
            .Select(m => m.NameHash).Order();
        Assert.Equal(new[] { GtaHash.Joaat("key"), GtaHash.Joaat("model"), 0xA56A5DFC }.Order(), changed);
        Assert.Equal((Rpf9Names.Hash(Car.Model!), GtaHash.Joaat(Car.Model!)), Gta6ItemCatalog.ModelOf(Gta6ItemCatalog.AddItems(Stock.Value, [Car]), Car.Key));
        // Its texts: only its short name is its own.
        var texts = Texts(stock, Contender);
        Assert.Contains(texts, text => text.Kind == ShortName);
        Assert.Contains(texts, text => text.Kind == ShortName2);
        Assert.Equal(texts.Select(text => text.Kind is ShortName or ShortName2 ? (text.Kind, $"{Car.Key:X8}") : text), Texts(edited, Car.Key));
    }

    [Gta6DataFact]
    public void TheGameNamesAModelByTwoHashesOfOneName() =>
        Assert.Equal((Rpf9Names.Hash("cmn_stwheel_lr_12"), GtaHash.Joaat("cmn_stwheel_lr_12")), Gta6ItemCatalog.ModelOf(Stock.Value, 0x0014E145));

    [Gta6DataFact]
    public void AVehicleLeavesTheWeaponsItemsAsTheyAre()
    {
        var weapons = Weapons();
        byte[] alone = Gta6ItemCatalog.AddItems(Stock.Value, weapons), shared = Gta6ItemCatalog.AddItems(Stock.Value, [.. weapons, Car]);
        var (before, after) = (Gta6Pso.Load(alone), Gta6Pso.Load(shared));

        foreach (var weapon in weapons)
        {
            foreach (int map in new[] { ItemsAt, TextsAt })
                Assert.Equal(Pairs(before, map)[weapon.Key], Pairs(after, map)[weapon.Key]);
            Assert.Equal(Texts(before, weapon.Key), Texts(after, weapon.Key));
        }
        Assert.Equal(Gta6ItemCatalog.PartsOf(alone, weapons[0].Key), Gta6ItemCatalog.PartsOf(shared, weapons[0].Key));
        Assert.Contains(weapons[0].Magazine!.Own, Gta6ItemCatalog.PartsOf(shared, weapons[0].Key));
        var specs = weapons.Select(weapon => weapon.Key).ToHashSet();
        Assert.Equal(Gta6ItemCatalog.Pictures(alone, specs)[weapons[0].Key], Gta6ItemCatalog.Pictures(shared, specs)[weapons[0].Key]);
        // And the other way round.
        Assert.Equal(Texts(Gta6Pso.Load(Gta6ItemCatalog.AddItems(Stock.Value, [Car])), Car.Key), Texts(after, Car.Key));
    }

    [Gta6DataFact]
    public void TheStepMakesTheCatalogAnewForWhatIsInstalled()
    {
        string root = Directory.CreateTempSubdirectory("opensix-items-").FullName, game = Path.Combine(root, "game"), mods = Path.Combine(root, "mods");
        try
        {
            var keys = Rpf9ArchiveTests.Synthetic.Value;
            string story = Path.Combine(game, Gta6ItemCatalog.Archive), copy = Path.Combine(mods, Gta6ItemCatalog.Archive);
            Directory.CreateDirectory(Path.GetDirectoryName(story)!);
            Directory.CreateDirectory(mods);
            // (The tables hold the hashes of paths without their extensions.)
            var deflated = new MemoryStream();
            using (var deflate = new DeflateStream(deflated, CompressionLevel.Fastest, leaveOpen: true))
                deflate.Write(Stock.Value);
            byte[] nested = Rpf9ArchiveTests.BuildArchive(2, 0xA1A1A1A1A1A1A1A1, new Rpf9ArchiveTests.Payload(deflated.ToArray(), Stock.Value.Length, RawDeflate, Path.ChangeExtension(Gta6ItemCatalog.FilePath, null)));
            File.WriteAllBytes(story, Rpf9ArchiveTests.BuildArchive(6, 0xB2B2B2B2B2B2B2B2, new Rpf9ArchiveTests.Payload(nested, nested.Length, 0, Path.ChangeExtension(Gta6ItemCatalog.NestedPath, null))));
            byte[] untouched = File.ReadAllBytes(story);

            // Nothing installed: the story pack isn't touched.
            Gta6ItemInstaller.Rebuild(game, mods, keys);
            Assert.False(Rpf9Overlay.Exists(copy));

            var weapons = Weapons();
            byte[] weaponsOnly = Gta6ItemCatalog.AddItems(Stock.Value, weapons);
            Gta6ItemInstaller.Rebuild(game, mods, keys, weapons);
            Assert.Equal(weaponsOnly, Installed());
            Assert.False(File.Exists(copy));
            long length = Rpf9Overlay.LengthOf(copy);

            // The catalog under the weapon installer's name, as before the vehicles had items: taken over, not kept beside.
            string line = Rpf9Manifest.Find(mods, Gta6ItemInstaller.Owner)!.Lines.Single();
            Rpf9Manifest.Remove(mods, Gta6ItemInstaller.Owner);
            Rpf9Manifest.Write(mods, Rpf9ManifestLayer.Weapons, "weapon:catalog", [new Rpf9ManifestSection("weapon:catalog", [line])]);
            Gta6ItemInstaller.Rebuild(game, mods, keys, [.. weapons, Car]);
            Assert.Equal(Gta6ItemCatalog.AddItems(Stock.Value, [.. weapons, Car]), Installed());

            // The vehicle gone again: the weapons' as they were, in as much room.
            Gta6ItemInstaller.Rebuild(game, mods, keys, weapons);
            Assert.Equal(weaponsOnly, Installed());
            Assert.Equal(length, Rpf9Overlay.LengthOf(copy));

            // An older OpenSix wrote the weapons' catalog again, its data behind the shared one's: both go, one is left.
            Rpf9Manifest.Write(mods, Rpf9ManifestLayer.Weapons, "weapon:catalog",
                [Gta6AddonParts.RedirectNestedFile(copy, keys, Gta6ItemCatalog.NestedPath, Gta6ItemCatalog.FilePath, Stock.Value).Redirect]);
            Assert.Equal(2, Rpf9Manifest.Read(mods).Count);
            Assert.True(Rpf9Overlay.LengthOf(copy) > length);
            Gta6ItemInstaller.Rebuild(game, mods, keys, weapons);
            Assert.Equal(weaponsOnly, Installed());
            Assert.Equal(length, Rpf9Overlay.LengthOf(copy));

            // An item that can't be made leaves what is installed.
            Assert.Throws<InvalidDataException>(() => Gta6ItemInstaller.Rebuild(game, mods, keys, [new Gta6CatalogItem(1, 2)]));
            Assert.Equal(weaponsOnly, Installed());

            Gta6ItemInstaller.Rebuild(game, mods, keys, []);
            Assert.Empty(Rpf9Manifest.Read(mods));
            Assert.Equal(untouched, File.ReadAllBytes(story));

            // The catalog the one line in the mods folder leads to.
            byte[] Installed()
            {
                var file = Assert.Single(Rpf9Manifest.Read(mods));
                Assert.Equal((Gta6ItemInstaller.Owner, "27-items~catalog.txt"), (file.Owner, Path.GetFileName(file.Path)));
                Assert.Empty(Gta6ModsRewind.Validate(mods, keys, [copy]));
                var range = Rpf9PayloadRange.Of(Assert.Single(file.Lines))!;
                using var stored = Rpf9Overlay.OpenRead(copy);
                stored.Position = Gta6ModsRewind.NestedStarts(copy, keys)[range.ArchiveId] + range.Offset;
                using var inflate = new DeflateStream(stored, CompressionMode.Decompress);
                var data = new MemoryStream();
                inflate.CopyTo(data);
                return data.ToArray();
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheWeaponsOldCatalogBecomesTheSharedOne(bool both)
    {
        string mods = Directory.CreateTempSubdirectory("opensix-mods-").FullName;
        try
        {
            string Line(int recordAt) => new Rpf9Redirect(0xA1A1A1A1A1A1A1A1, recordAt, -1, new byte[20], 0, []).ToLine();
            Rpf9Manifest.Write(mods, Rpf9ManifestLayer.Weapons, "weapon:catalog", [new Rpf9ManifestSection("weapon:catalog", [Line(0x100)])]);
            Rpf9Manifest.Write(mods, Rpf9ManifestLayer.Weapons, "weapon:meta", [new Rpf9ManifestSection("weapon:meta", [Line(0x200)])]);
            // An older OpenSix that ran after this one wrote its own again.
            if (both)
                Rpf9Manifest.Write(mods, Rpf9ManifestLayer.Items, Gta6ItemInstaller.Owner, [new Rpf9ManifestSection(Gta6ItemInstaller.Owner, [Line(0x300)])]);

            Gta6ItemInstaller.TakeOver(mods);
            Gta6ItemInstaller.TakeOver(mods);

            Assert.Equal(["weapon:meta", Gta6ItemInstaller.Owner], Rpf9Manifest.Read(mods).Select(file => file.Owner));
            Assert.Equal(Line(both ? 0x300 : 0x100), Rpf9Manifest.Find(mods, Gta6ItemInstaller.Owner)!.Lines.Single());
        }
        finally
        {
            Directory.Delete(mods, recursive: true);
        }
    }

    // A map's pairs by their keys, in the file's order.
    static Dictionary<uint, byte[]> Pairs(Gta6Pso pso, int at)
    {
        var (_, pairs, _, size) = Gta6ItemMaps.Map(pso, at);
        return pairs.Chunk(size).ToDictionary(pair => BinaryPrimitives.ReadUInt32LittleEndian(pair));
    }

    // An item's texts: each kind and its labels.
    static List<(uint Kind, string Labels)> Texts(Gta6Pso pso, uint key)
    {
        var list = Pairs(pso, TextsAt)[key].AsSpan(Gta6ItemMaps.ValueAt + 8);
        var texts = new List<(uint, string)>();
        foreach (var kind in Rows(list, 0x18).Chunk(0x18))
            texts.Add((BinaryPrimitives.ReadUInt32LittleEndian(kind), string.Join(" ",
                Rows(kind.AsSpan(8), 4).Chunk(4).Select(label => $"{BinaryPrimitives.ReadUInt32LittleEndian(label):X8}"))));
        return texts;

        byte[] Rows(ReadOnlySpan<byte> array, int size)
        {
            int count = BinaryPrimitives.ReadUInt16LittleEndian(array[8..]);
            return count > 0 && pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(array)) is { } at ? pso.Block(at.Block).Slice(at.Offset, count * size).ToArray() : [];
        }
    }
}
