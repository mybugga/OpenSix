using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Packages;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Tests;

/// <summary>Prop and weapon packs, and mod packages that carry them or clothes.</summary>
[Collection(nameof(Gta6PackageInstaller.RunningRunner))]
public sealed class Gta6ContentPackTests : IDisposable
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6DataFactAttribute : FactAttribute
    {
        public Gta6DataFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "levels.rpf")) || !File.Exists(Rpf9Keys.DefaultFile))
                Skip = "GTA VI and its keys are not here.";
        }
    }

    readonly string root = Directory.CreateTempSubdirectory("opensix-content-pack-").FullName;
    string Mods => Path.Combine(root, "mods");
    string FileIn(string name) => Path.Combine(root, name);

    public Gta6ContentPackTests() => Gta6PackageInstaller.RunningRunner = () => null;

    public void Dispose()
    {
        Gta6PackageInstaller.RunningRunner = OpenSix.Core.Mods.ModsFolder.FindRunningRunner;
        Directory.Delete(root, recursive: true);
    }

    static Gta6ObjectAddon Prop(string name, string? replaces = null) => new()
    {
        Name = name, Replaces = replaces, Source = "statues.rar", Flags = 1, Minimum = [-1, -1, 0], Maximum = [1, 1, 2], DrawDistance = 80, Movable = true,
    };

    static Gta6WeaponAddon Weapon(string name = "WEAPON_TEST", string donor = "WEAPON_PISTOL_SERVICE") => new()
    {
        Name = name, Donor = donor, DisplayName = "Test gun", Group = "GROUP_PISTOL", Source = "gun.rar", Stats = new Gta6WeaponStats(Damage: 30), DonorsBranch = true,
    };

    string Raw(string name, object manifest)
    {
        Gta6PackFile.Write(FileIn(name), manifest, new Dictionary<string, byte[]>());
        return FileIn(name);
    }

    void State(string file, object state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Mods, file))!);
        File.WriteAllText(Path.Combine(Mods, file), JsonSerializer.Serialize(state, Gta6PortOptions.Json));
    }

    [Fact]
    public void APropPackListsWhatWasPorted()
    {
        Gta6ObjectPack.Write(FileIn("statues.o6prop"), [(Prop("statue"), [1, 2, 3]), (Prop("bench_o6", "game_bench"), [4])]);

        var listed = Gta6ObjectPack.List(FileIn("statues.o6prop"));
        Assert.Equal([("statue", null, true), ("bench_o6", "game_bench", true)], listed.Select(o => (o.Name, o.Replaces, o.Movable)));
        Assert.Equal([1f, 1, 2], listed[0].Maximum);
        // What is in it isn't a model.
        Assert.ThrowsAny<Exception>(() => Gta6ObjectPack.Read(FileIn("statues.o6prop")));
    }

    // A pack's names become names of files in the mods folder.
    [Theory]
    [InlineData(@"..\..\evil")]
    [InlineData("a/b")]
    [InlineData("c:evil")]
    [InlineData("")]
    [InlineData("statue\n")]
    public void NamesThatLeadElsewhereAreRefused(string name)
    {
        Assert.Throws<InvalidDataException>(() => Gta6ObjectPack.List(Raw("a.o6prop", new Gta6ObjectPack { Objects = [Prop(name)] })));
        Assert.Throws<InvalidDataException>(() => Gta6ObjectPack.List(Raw("b.o6prop", new Gta6ObjectPack { Objects = [Prop("fine", name)] })));
        Assert.Throws<InvalidDataException>(() => Gta6WeaponPack.List(Raw("a.o6weapon", new Gta6WeaponPack { Weapons = [Weapon("WEAPON_" + name)] })));
        Assert.Throws<InvalidDataException>(() => Gta6WeaponPack.List(Raw("b.o6weapon", new Gta6WeaponPack { Weapons = [Weapon(donor: "WEAPON_" + name)] })));
        var model = Weapon();
        (model.Model, model.ModelFlags, model.ModelMinimum, model.ModelMaximum) = (name, [1, 1, 1], [0, 0, 0], [1, 1, 1]);
        Assert.Throws<InvalidDataException>(() => Gta6WeaponPack.List(Raw("c.o6weapon", new Gta6WeaponPack { Weapons = [model] })));
        model.Model = "w_test";
        Assert.Single(Gta6WeaponPack.List(Raw("d.o6weapon", new Gta6WeaponPack { Weapons = [model] })));
        model.ModelFlags = [1];
        Assert.Throws<InvalidDataException>(() => Gta6WeaponPack.List(Raw("e.o6weapon", new Gta6WeaponPack { Weapons = [model] })));
    }

    [Fact]
    public void PacksThatAreNoneOrNewerAreRefused()
    {
        Assert.Throws<InvalidDataException>(() => Gta6ObjectPack.List(Raw("empty.o6prop", new Gta6ObjectPack())));
        Assert.Throws<InvalidDataException>(() => Gta6WeaponPack.List(Raw("empty.o6weapon", new Gta6WeaponPack())));
        Assert.Contains("newer OpenSix", Assert.Throws<NotSupportedException>(() => Gta6ObjectPack.List(Raw("new.o6prop", new Gta6ObjectPack { Format = 9, Objects = [Prop("a")] }))).Message);
        Assert.Contains("newer OpenSix", Assert.Throws<NotSupportedException>(() => Gta6WeaponPack.List(Raw("new.o6weapon", new Gta6WeaponPack { Format = 9, Weapons = [Weapon()] }))).Message);
        using (var zip = ZipFile.Open(FileIn("other.o6prop"), ZipArchiveMode.Create))
            zip.CreateEntry("readme.txt");
        Assert.Contains("not a prop pack", Assert.Throws<InvalidDataException>(() => Gta6ObjectPack.List(FileIn("other.o6prop"))).Message);
    }

    // A plain texture packs a thousand times smaller, which reading refuses as a zip bomb.
    [Fact]
    public void AModelThatPacksVeryWellCanBeReadBack()
    {
        Gta6PackFile.Write(FileIn("plain.o6prop"), new Gta6ObjectPack { Objects = [Prop("plain")] }, new Dictionary<string, byte[]> { ["models/plain.zdr"] = new byte[4 << 20] });
        Assert.Equal(4 << 20, Gta6PackFile.Read<Gta6ObjectPack>(FileIn("plain.o6prop"), "prop").Files["models/plain.zdr"].Length);
    }

    // A gunshot not given for it would be GTA V's: whatever lies in the weapon's folder, only its models and pictures are packed.
    [Fact]
    public void AWeaponPackHasOnlyTheWeaponsModelsAndPictures()
    {
        var weapon = Weapon();
        (weapon.Model, weapon.ModelFlags, weapon.ModelMinimum, weapon.ModelMaximum, weapon.Pictures) = ("w_test", [1, 1, 1], [0, 0, 0], [1, 1, 1], true);
        string folder = Directory.CreateDirectory(Path.Combine(root, "built", weapon.Name)).FullName;
        string[] own = ["w_test_hi.zdr", "w_test_mid.zdr", "w_test.zdr", .. Gta6WeaponPictures.Files];
        foreach (string file in own.Append("o6w_test.awc"))
            File.WriteAllBytes(Path.Combine(folder, file), [1]);

        Gta6WeaponPack.Write(FileIn("gun.o6weapon"), [weapon], Path.Combine(root, "built"));

        using var zip = ZipFile.OpenRead(FileIn("gun.o6weapon"));
        Assert.Equal(own.Select(file => $"{weapon.Name}/{file}").Append("manifest.json").Order(), zip.Entries.Select(entry => entry.FullName).Order());
        Assert.Equal(30, Gta6WeaponPack.List(FileIn("gun.o6weapon"))[0].Stats!.Damage);
    }

    // One shot of a 440 Hz tone at 22 kHz in stereo, a quarter as loud as it could be, with half a second of silence after it.
    static byte[] Tone()
    {
        var samples = Enumerable.Range(0, 22050 / 10).Select(i => (short)(8000 * Math.Sin(2 * Math.PI * 440 * i / 22050))).Concat(new short[22050 / 2]).ToArray();
        using var file = new MemoryStream();
        AwcWaveWriter.Write(file, 22050, [samples, samples], AwcPlaybackMode.Multichannel);
        return file.ToArray();
    }

    [Fact]
    public void AGunshotGivenAsAWaveIsTrimmedAndAsLoudAsGtaVs()
    {
        var shot = Gta6WeaponSounds.OwnShot(Tone());
        Assert.Equal((48000, 1), (shot.Rate, shot.Channels));
        Assert.InRange(shot.Frames, 4700, 4810);
        Assert.InRange(shot.Samples.Max(sample => Math.Abs((int)sample)), 29000, 29200);

        var again = Gta6WeaponSounds.OwnShot(Gta6WeaponSounds.Wave(shot));
        Assert.Equal((shot.Rate, shot.Channels, shot.Frames), (again.Rate, again.Channels, again.Frames));
        Assert.All(shot.Samples.Zip(again.Samples), pair => Assert.InRange(pair.First - pair.Second, -2, 2));

        Assert.Throws<InvalidDataException>(() => Gta6WeaponSounds.OwnShot(Gta6WeaponSounds.Wave(new Gta6Sound(new short[4800], 48000, 1))));
    }

    [Fact]
    public void AWeaponPackBringsTheGunshotGivenForIt()
    {
        var weapon = Weapon();
        weapon.OwnShot = true;
        string folder = Directory.CreateDirectory(Path.Combine(root, "built", weapon.Name)).FullName;
        File.WriteAllBytes(Path.Combine(folder, Gta6WeaponSounds.ShotFile), Tone());

        Gta6WeaponPack.Write(FileIn("gun.o6weapon"), [weapon], Path.Combine(root, "built"));

        var (addon, files) = Assert.Single(Gta6WeaponPack.Read(FileIn("gun.o6weapon")));
        Assert.True(addon.OwnShot);
        Assert.Equal(Tone(), files[Gta6WeaponSounds.ShotFile]);
        Assert.Contains(Gta6WeaponSounds.ShotFile, Assert.Throws<InvalidDataException>(() => Gta6WeaponPack.Read(Raw("without.o6weapon", new Gta6WeaponPack { Weapons = [weapon] }))).Message);
    }

    string Package(params (Gta6ModPackageItem Item, string File)[] items)
    {
        string path = FileIn("mod.o6mod");
        Gta6ModPackageWriter.Write(path, Gta6ModPackageTests.Manifest([.. items.Select(i => i.Item)]), items.ToDictionary(i => i.Item.PackageFiles().Single(), i => i.File));
        return path;
    }

    [Fact]
    public void APackageCarriesClothesPropsAndWeapons()
    {
        Gta6ModelPack.Write(FileIn("shirt.o6ped"), new Gta6PackManifest { Name = "shirt" }, new Dictionary<string, byte[]>());
        string prop = Raw("a.o6prop", new Gta6ObjectPack { Objects = [Prop("statue")] }), weapon = Raw("a.o6weapon", new Gta6WeaponPack { Weapons = [Weapon()] });
        using var package = Gta6ModPackage.Open(Package((new Gta6PackageWeaponItem("content/a.o6weapon"), weapon), (new Gta6PackagePropItem("content/a.o6prop"), prop),
            (new Gta6PackagePedItem("content/shirt.o6ped", true), FileIn("shirt.o6ped")), (new Gta6PackagePedItem("content/ped.o6ped"), FileIn("shirt.o6ped"))));

        Assert.Equal(["weapon content/a.o6weapon", "props content/a.o6prop", "clothes content/shirt.o6ped", "ped content/ped.o6ped"], package.Manifest.Items.Select(item => item.Describe()));
        Assert.Equal(["weapon", "prop", "ped", "ped"], package.Manifest.Items.Select(item => item.Type));
        // A ped's row is written as before clothes had a mark.
        using var json = JsonDocument.Parse(package.Read("package.json"));
        Assert.Equal([true, false], json.RootElement.GetProperty("items").EnumerateArray().Skip(2).Select(item => item.TryGetProperty("clothes", out _)));
        Assert.NotEmpty(new Gta6PackagePropItem("content/a.o6weapon").Problems());
        Assert.NotEmpty(new Gta6PackageWeaponItem("content/a.o6prop").Problems());
    }

    // Uninstalling the package would take the other mod's out with its own.
    [Fact]
    public void AnotherModsPropOrWeaponIsNotReplaced()
    {
        State(Gta6ModsPaths.ObjectState, new Gta6ObjectAddonState { Objects = [Prop("statue"), Prop("mine", "game_bench")] });
        State(Gta6ModsPaths.WeaponState, new Gta6WeaponAddonState { Weapons = [Weapon()] });
        string before = File.ReadAllText(Path.Combine(Mods, Gta6ModsPaths.ObjectState));
        string props = Raw("a.o6prop", new Gta6ObjectPack { Objects = [Prop("statue"), Prop("theirs", "game_bench")] });
        string weapon = Raw("a.o6weapon", new Gta6WeaponPack { Weapons = [Weapon("weapon_test")] });
        using var package = Gta6ModPackage.Open(Package((new Gta6PackagePropItem("content/a.o6prop"), props), (new Gta6PackageWeaponItem("content/a.o6weapon"), weapon)));

        var problems = Gta6PackageInstaller.Check(package, root, Mods, Rpf9ArchiveTests.Synthetic.Value).Problems;
        Assert.Contains(problems, p => p.StartsWith("A prop named statue is installed already (from statues.rar)", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("game_bench is replaced already, by mine", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("A weapon named WEAPON_TEST (\"Test gun\") is installed already", StringComparison.Ordinal));

        Assert.Contains("statue is installed already", Assert.Throws<Gta6PackageException>(() =>
            Gta6PackageInstaller.Install(package, root, Mods, Rpf9ArchiveTests.Synthetic.Value)).Message);
        Assert.Equal(before, File.ReadAllText(Path.Combine(Mods, Gta6ModsPaths.ObjectState)));
        Assert.Empty(Gta6PackageInstaller.List(Mods));
    }

    [Fact]
    public void ClothesInPlaceOfTheSameGarmentAreWarnedAbout()
    {
        Gta6PackManifest Shirt(string name, string? replaces) => new() { Name = name, Garments = [new("part", "Shirt", "top", "male", "donor", replaces, [])] };
        Gta6ModelPack.Write(Path.Combine(root, "theirs.o6ped"), Shirt("theirs", "game_shirt"), new Dictionary<string, byte[]>());
        Directory.CreateDirectory(Path.Combine(Mods, Gta6ModsPaths.Packs));
        Gta6ModelPack.Write(Path.Combine(Mods, Gta6ModsPaths.Packs, "mine.o6ped"), Shirt("mine", "game_shirt"), new Dictionary<string, byte[]>());
        State(Gta6ModsPaths.PedState, new Gta6AddonState { Packs = [new("mine", "", Path.Combine(Gta6ModsPaths.Packs, "mine.o6ped"))] });
        // Looked at for the room its copy needs.
        File.WriteAllBytes(FileIn("packs.rpf"), [0]);
        using var package = Gta6ModPackage.Open(Package((new Gta6PackagePedItem("content/theirs.o6ped", true), FileIn("theirs.o6ped"))));

        Assert.Contains(Gta6PackageInstaller.Check(package, root, Mods, Rpf9ArchiveTests.Synthetic.Value).Warnings,
            w => w == "theirs and mine, which is installed, are both worn in place of the game's game_shirt: the one installed last shows.");
    }

    // ------------------------------------------------------------------ with the game's files

    static (Gta6ObjectAddon Addon, byte[] Data) Slab(string name, Rpf9Keys keys)
    {
        Vector3[] corners = [new(0, 0, 0), new(1, 0, 0), new(0, 1, 0), new(1, 1, 0)];
        var drawable = new Drawable();
        drawable.Shaders.Add(new DrawableShader());
        drawable.Lods[0].Add(new DrawableGeometry
        {
            ShaderIndex = 0, VertexCount = 4, Stride = 12, ComponentFlags = 1, ComponentTypes = 6,
            Vertices = MemoryMarshal.AsBytes(corners.AsSpan()).ToArray(), Indices = [0, 1, 2, 1, 3, 2],
        });
        var built = Gta6ObjectModel.Build(name, drawable, null, _ => null, Gta6ObjectDonors.Load(Gta6Folder, keys), []);
        var addon = Prop(name);
        addon.Flags = built.Flags;
        return (addon, built.Data);
    }

    [Gta6DataFact]
    public void ABuiltPropComesBackFromItsPackUnchanged()
    {
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        var slab = Slab("o6_test_slab", keys);
        Gta6ObjectPack.Write(FileIn("slab.o6prop"), [slab]);

        var read = Assert.Single(Gta6ObjectPack.Read(FileIn("slab.o6prop")));
        Assert.Equal(slab.Data, read.Data);
        Assert.Equal(slab.Addon.Flags, read.Addon.Flags);
        Assert.Null(Gta6ObjectPort.Refusal([FileIn("slab.o6prop")], Gta6Folder, Mods, keys, []));
        Assert.Contains("Two props are named", Gta6ObjectPort.Refusal([FileIn("slab.o6prop"), FileIn("slab.o6prop")], Gta6Folder, Mods, keys, []));
        string stock = Raw("stock.o6prop", new Gta6ObjectPack { Objects = [Prop("prop_am_bench_int_08a")] });
        Assert.Contains("The game has a prop prop_am_bench_int_08a", Gta6ObjectPort.Refusal([stock], Gta6Folder, Mods, keys, []));
        string missing = Raw("missing.o6prop", new Gta6ObjectPack { Objects = [Prop("a", "no_such_prop")] });
        Assert.Contains("no_such_prop", Gta6ObjectPort.Refusal([missing], Gta6Folder, Mods, keys, []));
    }

    // Its model is built for the weapon it was made from, so it goes on no other.
    [Gta6DataFact]
    public void APackedWeaponGoesOnItsOwnDonorOrIsRefused()
    {
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        string Pack(string name, Gta6WeaponAddon weapon) => Raw(name, new Gta6WeaponPack { Weapons = [weapon] });
        string? Refusal(string pack, params string[] leaving) => Gta6WeaponPort.Refusal([pack], Gta6Folder, Mods, keys, leaving);

        Assert.Null(Refusal(Pack("fine.o6weapon", Weapon())));
        Assert.Contains("already has", Refusal(Pack("stock.o6weapon", Weapon("WEAPON_PISTOL_SERVICE"))));
        Assert.Contains("no weapon WEAPON_NONE", Refusal(Pack("donor.o6weapon", Weapon(donor: "WEAPON_NONE"))));

        // As many as its donor's file takes, and one more.
        var installed = new List<Gta6WeaponAddon>();
        string? refusal = null;
        for (int i = 0; i < 200 && refusal == null; i++)
        {
            refusal = Refusal(Pack($"{i}.o6weapon", Weapon($"WEAPON_TEST_{i}")));
            if (refusal == null)
            {
                installed.Add(Weapon($"WEAPON_TEST_{i}"));
                State(Gta6ModsPaths.WeaponState, new Gta6WeaponAddonState { Weapons = installed });
            }
        }
        Assert.NotEmpty(installed);
        Assert.Contains("no room left in the weapon files of WEAPON_PISTOL_SERVICE", refusal);
    }
}
