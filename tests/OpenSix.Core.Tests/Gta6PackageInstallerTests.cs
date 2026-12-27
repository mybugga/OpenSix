using System.Text;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Packages;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Tests;

[Collection(nameof(Gta6PackageInstaller.RunningRunner))]
public class Gta6PackageInstallerTests : IDisposable
{
    static Rpf9Keys Keys => Rpf9ArchiveTests.Synthetic.Value;
    static readonly string EntryA = $"0x{Rpf9Names.Hash("data/a.xml"):X16}", EntryB = $"0x{Rpf9Names.Hash("data/b.xml"):X16}";
    const string OtherId = "6b29fc40-ca47-1067-b31d-00dd010662da";

    readonly string root = Directory.CreateTempSubdirectory("opensix-package-test-").FullName;
    string Game => Path.Combine(root, "game");
    string Mods => Path.Combine(Game, "mods");
    string Asi => Path.Combine(Game, "asi");
    string DataCopy => Path.Combine(Mods, "data.rpf");

    public Gta6PackageInstallerTests()
    {
        // None of these installs goes into the game being played, if one is.
        Gta6PackageInstaller.RunningRunner = () => null;
        Directory.CreateDirectory(Game);
        File.WriteAllBytes(Path.Combine(Game, "data.rpf"), Gta6PackageUndoTests.TwoFiles());
    }

    public void Dispose()
    {
        Gta6PackageInstaller.RunningRunner = OpenSix.Core.Mods.ModsFolder.FindRunningRunner;
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public void NothingIsInstalledWhileTheGameRuns()
    {
        Gta6PackageInstaller.RunningRunner = () => Path.Combine(root, "runner");
        using var package = Gta6ModPackage.Open(Saberpack());

        Assert.Contains("The game is running: close it, then try again.", Gta6PackageInstaller.Check(package, Game, Mods, Keys).Problems);
        Assert.Throws<InvalidOperationException>(() => Gta6PackageInstaller.Install(package, Game, Mods, Keys));
        Assert.False(File.Exists(Path.Combine(Mods, Gta6ModsPaths.PackageState)));
    }

    static byte[] Data(int length, int seed)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    // A package of these items, its files' contents given by name (each written under content/).
    string Package(string name, Gta6ModPackageManifest manifest, params (string File, byte[] Data)[] files)
    {
        string source = Path.Combine(root, "sources", name);
        var map = new Dictionary<string, string>();
        foreach (var (file, data) in files)
        {
            string path = Path.Combine(source, file.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, data);
            map[file] = path;
        }
        string package = Path.Combine(root, name + Gta6ModPackage.Extension);
        Gta6ModPackageWriter.Write(package, manifest, map);
        return package;
    }

    static readonly byte[] Saber = Encoding.ASCII.GetBytes("MZ saber plugin"), SaberIni = Encoding.ASCII.GetBytes("[saber]\r\ncolour=blue\r\n");

    // Two replacements and an ASI plugin with its .ini.
    string Saberpack(string version = "1.0") => Package("saber" + version, Version(Gta6ModPackageTests.Manifest(
            new Gta6PackageReplaceItem("data.rpf", EntryA, "content/a.xml"),
            new Gta6PackageReplaceItem("data.rpf", EntryB, "content/b.xml"),
            new Gta6PackageAsiItem("content/saber.asi", ["content/saber.ini"])), version),
        ("content/a.xml", Data(200, 1)), ("content/b.xml", Data(300, 2)), ("content/saber.asi", Saber), ("content/saber.ini", SaberIni));

    static Gta6ModPackageManifest Version(Gta6ModPackageManifest manifest, string version)
    {
        manifest.Version = version;
        return manifest;
    }

    IReadOnlyList<string> Install(string file, CancellationToken cancellation = default)
    {
        using var package = Gta6ModPackage.Open(file);
        return Gta6PackageInstaller.Install(package, Game, Mods, Keys, cancellation: cancellation);
    }

    void AssertNothingLeft(long stockEnd)
    {
        Assert.Empty(Gta6PackageInstaller.List(Mods));
        Assert.Empty(Rpf9Manifest.Read(Mods));
        Assert.Empty(Gta6ModsEdits.Load(Mods));
        Assert.Empty(Directory.Exists(Asi) ? Directory.GetFiles(Asi) : []);
        Assert.Empty(Directory.GetFiles(Path.Combine(Mods, Gta6ModsPaths.PackageFiles)));
        Assert.Empty(Gta6ModsRewind.Validate(Mods, Keys, [DataCopy]));
        // Cut back to where the package's data started (appends start on a 4 KB boundary).
        Assert.InRange(Rpf9Redirect.DataEnd(DataCopy), stockEnd, (stockEnd + 0xFFF) & ~0xFFFL);
    }

    [Fact]
    public void APackageInstallsAndUninstallsCompletely()
    {
        var log = Install(Saberpack());

        var installed = Assert.Single(Gta6PackageInstaller.List(Mods));
        Assert.True(installed.Complete);
        Assert.Equal("1.0", installed.Version);
        Assert.Equal(["replace", "replace", "asi", "asi"], installed.Records.Select(r => r.Type));
        Assert.True(File.Exists(Path.Combine(Mods, installed.File)));
        string owner = Gta6PackageInstaller.Owner(installed.Id);
        Assert.StartsWith("50-", Path.GetFileName(Rpf9Manifest.Find(Mods, owner)!.Path), StringComparison.Ordinal);
        Assert.Equal(2, Gta6ModsEdits.Load(Mods).Count(edit => edit.Owner == owner));
        Assert.Equal(Saber, File.ReadAllBytes(Path.Combine(Asi, "saber.asi")));
        Assert.Equal(SaberIni, File.ReadAllBytes(Path.Combine(Asi, "saber.ini")));
        Assert.Empty(Gta6ModsRewind.Validate(Mods, Keys, [DataCopy]));
        Assert.Contains(log, line => line.Contains("installed", StringComparison.Ordinal));
        long stockEnd = Rpf9Redirect.DataEnd(Path.Combine(Game, "data.rpf"));

        Gta6PackageInstaller.Uninstall("Test package", Game, Mods, Keys);

        AssertNothingLeft(stockEnd);
        Assert.False(Directory.Exists(Path.Combine(Mods, Gta6ModsPaths.PackageBackups, installed.Id)));
    }

    [Fact]
    public void AFailureMidInstallTakesOutWhatWasInstalled()
    {
        Directory.CreateDirectory(Asi);
        File.WriteAllText(Path.Combine(Asi, "saber.ini"), "another mod's");
        long stockEnd = Rpf9Redirect.DataEnd(Path.Combine(Game, "data.rpf"));

        var error = Assert.Throws<Gta6PackageException>(() => Install(Saberpack()));

        Assert.Contains("saber.ini is there already", error.Message, StringComparison.Ordinal);
        Assert.Contains(error.Log, line => line.Contains("Taking out", StringComparison.Ordinal));
        Assert.Equal("another mod's", File.ReadAllText(Path.Combine(Asi, "saber.ini")));
        File.Delete(Path.Combine(Asi, "saber.ini"));
        AssertNothingLeft(stockEnd);
    }

    [Fact]
    public void ACancelledInstallTakesOutWhatWasInstalled()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => Install(Saberpack(), cancel.Token));
        Assert.Empty(Gta6PackageInstaller.List(Mods));
        Assert.Empty(Directory.GetFiles(Path.Combine(Mods, Gta6ModsPaths.PackageFiles)));
    }

    [Fact]
    public void ANewerVersionReplacesTheInstalledOne()
    {
        Install(Saberpack());
        string v2 = Package("saber2", Version(Gta6ModPackageTests.Manifest(
                new Gta6PackageReplaceItem("data.rpf", EntryB, "content/b.xml"),
                new Gta6PackageAsiItem("content/saber2.asi")), "2.0"),
            ("content/b.xml", Data(500, 3)), ("content/saber2.asi", Saber));

        var log = Install(v2);

        Assert.Contains(log, line => line.Contains("Test package 1.0 is installed: it comes out first", StringComparison.Ordinal));
        var installed = Assert.Single(Gta6PackageInstaller.List(Mods));
        Assert.Equal("2.0", installed.Version);
        Assert.Equal(["replace", "asi"], installed.Records.Select(r => r.Type));
        Assert.Equal(["saber2.asi"], Directory.GetFiles(Asi).Select(Path.GetFileName));
        var edit = Assert.Single(Gta6ModsEdits.Load(Mods));
        Assert.Equal(EntryB, installed.Records[0].Name);
        Assert.Equal(Data(500, 3), File.ReadAllBytes(Path.Combine(Mods, edit.Data)));
        Assert.Empty(Gta6ModsRewind.Validate(Mods, Keys, [DataCopy]));
        Assert.Single(Directory.GetFiles(Path.Combine(Mods, Gta6ModsPaths.PackageFiles)));
    }

    [Fact]
    public void AnAsiFileTheUserChangedIsKept()
    {
        Install(Saberpack());
        File.WriteAllText(Path.Combine(Asi, "saber.ini"), "[saber]\r\ncolour=red\r\n");

        // Reinstalling keeps the user's settings.
        var log = Install(Saberpack());
        Assert.Contains(log, line => line.Contains("saber.ini: your changed copy", StringComparison.Ordinal));
        Assert.Equal(["replace", "replace", "asi"], Gta6PackageInstaller.List(Mods).Single().Records.Select(r => r.Type));

        var uninstall = Gta6PackageInstaller.Uninstall("Test package", Game, Mods, Keys);

        Assert.Equal(["saber.ini"], Directory.GetFiles(Asi).Select(Path.GetFileName));
        Assert.Contains("colour=red", File.ReadAllText(Path.Combine(Asi, "saber.ini")), StringComparison.Ordinal);
        Assert.Empty(Gta6PackageInstaller.List(Mods));

        // An edit made after the install is kept on uninstall too, and said so.
        File.Delete(Path.Combine(Asi, "saber.ini"));
        Install(Saberpack());
        File.WriteAllBytes(Path.Combine(Asi, "saber.asi"), [1, 2, 3]);
        uninstall = Gta6PackageInstaller.Uninstall("Test package", Game, Mods, Keys);
        Assert.Contains(uninstall, line => line.Contains("saber.asi was changed since the package added it: kept", StringComparison.Ordinal));
        Assert.Equal(["saber.asi"], Directory.GetFiles(Asi).Select(Path.GetFileName));
    }

    [Fact]
    public void SoundsAndAssetItemsNeedANewerOpenSix()
    {
        string file = Package("sounds", Gta6ModPackageTests.Manifest(new Gta6PackageSoundsItem(["content/saber.awc"], "content/saber.rel", "alarms")),
            ("content/saber.awc", [1]), ("content/saber.rel", [2]));
        using var package = Gta6ModPackage.Open(file);

        var check = Gta6PackageInstaller.Check(package, Game, Mods, Keys);

        Assert.False(check.CanInstall);
        Assert.Contains("This package needs a newer OpenSix (sounds items are not supported yet).", check.Problems);
        Assert.Throws<InvalidDataException>(() => Gta6PackageInstaller.Install(package, Game, Mods, Keys));
        Assert.False(File.Exists(Path.Combine(Mods, Gta6ModsPaths.PackageState)));
    }

    [Fact]
    public void TheCheckSaysWhatTheInstallWouldMeet()
    {
        // The user's own edit of entry A, an ASI file of another mod, and a replacement of an archive the game hasn't.
        Gta6ModsWriter.ModsCopy(Path.Combine(Game, "data.rpf"), Game);
        Gta6ModsEdits.Replace(Mods, DataCopy, [0], Data(64, 9), Keys);
        Directory.CreateDirectory(Asi);
        File.WriteAllText(Path.Combine(Asi, "saber.asi"), "other");
        var manifest = Gta6ModPackageTests.Manifest(
            new Gta6PackageReplaceItem("data.rpf", EntryA, "content/a.xml"),
            new Gta6PackageReplaceItem("missing.rpf", EntryA, "content/a.xml"),
            new Gta6PackageReplaceItem("data.rpf", "data/none.xml", "content/a.xml"),
            new Gta6PackageAsiItem("content/saber.asi"));
        manifest.GameBuild = "9.9.9.9";
        File.WriteAllText(Path.Combine(Game, "MicrosoftGame.Config"), """<?xml version="1.0"?><Game><Identity Name="x" Version="1.0.2.1" /></Game>""");
        using var package = Gta6ModPackage.Open(Package("checked", manifest, ("content/a.xml", Data(10, 1)), ("content/saber.asi", Saber)));

        var check = Gta6PackageInstaller.Check(package, Game, Mods, Keys);

        Assert.Contains(check.Warnings, w => w.Contains($"data.rpf/{EntryA} is changed by edits too", StringComparison.Ordinal));
        Assert.Contains(check.Warnings, w => w.Contains("1 ASI plugin(s)", StringComparison.Ordinal));
        Assert.Contains(check.Warnings, w => w.Contains("game version 9.9.9.9; yours is 1.0.2.1", StringComparison.Ordinal));
        Assert.Contains(check.Problems, p => p.Contains("The game has no missing.rpf", StringComparison.Ordinal));
        Assert.Contains(check.Problems, p => p.StartsWith("data.rpf/data/none.xml:", StringComparison.Ordinal));
        Assert.Contains(check.Problems, p => p.Contains("asi\\saber.asi is there already", StringComparison.Ordinal));
        Assert.Null(check.Installed);
        Assert.False(check.ModsSupportMissing);
    }

    [Fact]
    public void AnUpdatesOwnFilesAreNotInTheWayOfItsCheck()
    {
        Install(Saberpack());
        using var package = Gta6ModPackage.Open(Saberpack("1.1"));

        var check = Gta6PackageInstaller.Check(package, Game, Mods, Keys);

        Assert.True(check.CanInstall, string.Join(Environment.NewLine, check.Problems));
        Assert.Equal("1.0", check.Installed?.Version);
        Assert.DoesNotContain(check.Warnings, w => w.Contains("changed by", StringComparison.Ordinal));
    }

    // An animation dictionary, with what is given as its scene file.
    string Dance(string? scene, string version = "1.0")
    {
        const ulong Flags = 0x0000010000000200;
        string nested = Gta6PackageUndoTests.MakeAnim(Path.Combine(Game, "anim.rpf"));
        var item = new Gta6PackageAnimationItem("my_dance", "content/my_dance.zcd", Flags, [new("dance", "Dance")], nested, scene == null ? null : "content/my_dance.txt");
        return Package("dance" + version, Version(Gta6ModPackageTests.Manifest(item), version),
            [("content/my_dance.zcd", Data(0x300, 4)), .. scene == null ? [] : new[] { ("content/my_dance.txt", Encoding.UTF8.GetBytes(scene)) }]);
    }

    [Fact]
    public void AScenesFileIsPutInPlaceAndGoesWithThePackage()
    {
        const string Scene = "scene 2 my_dance 30 61\nped ped1 dance player_story000_01 stands 0 0 0 0\n";
        string path = Gta6SceneFile.PathOf(Mods, "my_dance");

        Install(Dance(Scene));
        Assert.Equal(Scene, File.ReadAllText(path));

        // A package from before scenes has none, and leaves none of an earlier one.
        Install(Dance(null, "1.1"));
        Assert.False(File.Exists(path));
        Assert.Equal(["my_dance"], Gta6AnimationImporter.Installed(Mods));

        Install(Dance(Scene, "1.2"));
        Gta6PackageInstaller.Uninstall("Test package", Game, Mods, Keys);
        Assert.False(File.Exists(path));
        Assert.Empty(Gta6AnimationImporter.Installed(Mods));
    }

    [Theory]
    [InlineData("scene 2 other_dance 30 61\n", "is not made for it")]
    [InlineData("hello", "is not made for it")]
    [InlineData("scene 3 my_dance 30 61\n", "newer OpenSix")]
    public void ASceneThatIsNotTheDictionarysIsRefused(string scene, string says)
    {
        using var package = Gta6ModPackage.Open(Dance(scene));
        Assert.Contains(Gta6PackageInstaller.Check(package, Game, Mods, Keys).Problems, problem => problem.Contains(says, StringComparison.Ordinal));
        Assert.Contains(says, Assert.Throws<Gta6PackageException>(() => Gta6PackageInstaller.Install(package, Game, Mods, Keys)).Message, StringComparison.Ordinal);
        Assert.Empty(Gta6AnimationImporter.Installed(Mods));
    }

    [Gta6GameFact]
    public void ATextureItemIsPutBackOnUninstall()
    {
        string relative = Path.Combine("data", "ttdb", "ui", "platform.ttpf"), stock = Path.Combine(Game, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(stock)!);
        File.Copy(Path.Combine(Gta6GameFactAttribute.Folder, relative), stock);
        var texture = Gta6PackageUndoTests.ReplaceableTexture(stock);
        byte[] image = PngCodec.Write(Enumerable.Repeat(new byte[] { 30, 90, 200, 255 }, texture.Width * texture.Height).SelectMany(p => p).ToArray(),
            texture.Width, texture.Height);
        string file = Package("texture", Gta6ModPackageTests.Manifest(new Gta6PackageTextureItem("data/ttdb/ui/platform.ttpf", $"0x{texture.Hash:X16}", "content/sign.png")),
            ("content/sign.png", image));

        Install(file);

        string copy = Path.Combine(Mods, relative);
        Assert.NotEqual(File.ReadAllBytes(stock), File.ReadAllBytes(copy));
        Assert.Single(Directory.GetFiles(Path.Combine(Mods, Gta6ModsPaths.PackageBackups), "*.bin", SearchOption.AllDirectories));
        // A second package can't take the same texture while the first has it.
        string other = Package("texture2", WithId(Gta6ModPackageTests.Manifest(new Gta6PackageTextureItem("data/ttdb/ui/platform.ttpf", $"0x{texture.Hash:X16}", "content/sign.png")), OtherId),
            ("content/sign.png", image));
        using (var second = Gta6ModPackage.Open(other))
            Assert.Contains(Gta6PackageInstaller.Check(second, Game, Mods, null).Problems, p => p.Contains("is replaced by Test package already", StringComparison.Ordinal));

        Gta6PackageInstaller.Uninstall("Test package", Game, Mods, null);

        Assert.Equal(File.ReadAllBytes(stock), File.ReadAllBytes(copy));
        Assert.Empty(Directory.GetFiles(Path.Combine(Mods, Gta6ModsPaths.PackageBackups), "*.bin", SearchOption.AllDirectories));

        // Also when the user has deleted the backups folder: from the game's own file then (found 2026-12-23).
        Install(file);
        Assert.NotEqual(File.ReadAllBytes(stock), File.ReadAllBytes(copy));
        Directory.Delete(Path.Combine(Mods, Gta6ModsPaths.Backups), recursive: true);
        Gta6PackageInstaller.Uninstall("Test package", Game, Mods, null);
        Assert.Equal(File.ReadAllBytes(stock), File.ReadAllBytes(copy));
    }

    static Gta6ModPackageManifest WithId(Gta6ModPackageManifest manifest, string id)
    {
        manifest.Id = id;
        return manifest;
    }

    // The real game is only read: the mods folder is a scratch one (packs.rpf, the ped texture databases and data.rpf are
    // copied into it, about 10 GB; with a vehicle or props, levels.rpf too, about 75 GB more; with a weapon, story000.rpf, 20 GB).
    [Gta6PackageGameFact]
    public void APedVehicleAndReplacementPackageGoesInAndOutOfTheRealGame()
    {
        string game = Gta6GameFactAttribute.Folder, mods = Gta6PackageGameFactAttribute.Mods ?? Path.Combine(root, "mods");
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        var names = Rpf9Names.TryLoad(Rpf9Names.DefaultFile);
        // (In a mods folder that is there already, a file of an archive it surely has.)
        string archive = Gta6PackageGameFactAttribute.Mods == null ? "data.rpf" : "packs.rpf";
        string baton = Gta6PackageGameFactAttribute.Mods == null ? "models/weapons.rpf/w_me_baton_01.zft" : AModelIn(Path.Combine(game, archive), keys, names);
        byte[] batonData;
        ulong batonFlags;
        using (var found = Gta6ArchivePath.Open(Path.Combine([game, archive, .. baton.Split('/')]), keys, names))
            (batonData, batonFlags) = (found.Extract(), found.Entry.ResourceFlags!.Value);
        var before = Installed(mods);
        string[] problemsBefore = Directory.Exists(mods) ? [.. Gta6ModsRewind.Validate(mods, keys, Directory.GetFiles(mods, "*.rpf"))] : [];
        Assert.Empty(problemsBefore);
        var items = new List<Gta6ModPackageItem> { new Gta6PackageReplaceItem(archive, baton, "content/baton.zft") };
        var files = new List<(string, byte[])> { ("content/baton.zft", batonData) };
        if (Gta6PackageGameFactAttribute.Ped is { } ped)
        {
            items.Add(new Gta6PackagePedItem("content/ped.o6ped"));
            files.Add(("content/ped.o6ped", File.ReadAllBytes(ped)));
        }
        if (Gta6PackageGameFactAttribute.Vehicle is { } vehicle)
        {
            items.Add(new Gta6PackageVehicleItem("content/vehicle.o6veh"));
            files.Add(("content/vehicle.o6veh", File.ReadAllBytes(vehicle)));
        }
        if (Gta6PackageGameFactAttribute.Prop is { } prop)
        {
            items.Add(new Gta6PackagePropItem("content/prop.o6prop"));
            files.Add(("content/prop.o6prop", File.ReadAllBytes(prop)));
        }
        if (Gta6PackageGameFactAttribute.Weapon is { } weapon)
        {
            items.Add(new Gta6PackageWeaponItem("content/weapon.o6weapon"));
            files.Add(("content/weapon.o6weapon", File.ReadAllBytes(weapon)));
        }
        using var package = Gta6ModPackage.Open(Package("real", Gta6ModPackageTests.Manifest([.. items]), [.. files]));

        var check = Gta6PackageInstaller.Check(package, game, mods, keys);
        Assert.DoesNotContain(check.Problems, p => !check.ModsSupportMissing || !p.Contains("mods support", StringComparison.Ordinal));
        Gta6PackageInstaller.Install(package, game, mods, keys);

        var installed = Assert.Single(Gta6PackageInstaller.List(mods), p => !before.Contains("package " + p.Id));
        Assert.True(installed.Complete);
        var models = installed.Records.Where(r => r.Type is "ped" or "vehicle" or "prop" or "weapon").Select(r => $"{r.Type} {r.Name}").ToList();
        Assert.Equal(items.Select(item => item.Type).Except(["replace"]), models.Select(model => model.Split(' ')[0]).Distinct());
        Assert.All(models, model => Assert.DoesNotContain(model, before));
        Assert.Subset(Installed(mods), models.ToHashSet());
        Assert.Equal(batonFlags, Gta6ModsEdits.Load(mods).Single(e => e.Owner == Gta6PackageInstaller.Owner(installed.Id)).Flags);
        var archives = Directory.GetFiles(mods, "*.rpf");
        Assert.Empty(Gta6ModsRewind.Validate(mods, keys, archives));

        Gta6PackageInstaller.Uninstall(installed.Id, game, mods, keys);

        Assert.Equal(before, Installed(mods));
        Assert.DoesNotContain(Rpf9Manifest.Read(mods), file => file.Owner.StartsWith(Gta6PackageInstaller.OwnerPrefix, StringComparison.Ordinal));
        Assert.Empty(Gta6ModsRewind.Validate(mods, keys, archives));
    }

    // What a mods folder has installed: a line for each package, ped, vehicle, edit and owner of redirects.
    static SortedSet<string> Installed(string mods) => !Directory.Exists(mods) ? [] : new(
    [
        .. Gta6PackageInstaller.List(mods).Select(p => "package " + p.Id),
        .. Gta6AddonInstaller.Load(mods).Packs.Select(p => "ped " + p.Name),
        .. Gta6VehicleInstaller.Load(mods).Vehicles.Select(v => "vehicle " + v.Name),
        .. Gta6ObjectPort.Load(mods).Objects.Select(o => "prop " + o.Name),
        .. Gta6WeaponPort.Load(mods).Weapons.Select(w => "weapon " + w.Name),
        .. new[] { Gta6ModsPaths.ObjectModels, Gta6ModsPaths.WeaponModels }.Select(kept => Path.Combine(mods, kept)).Where(Directory.Exists)
            .SelectMany(kept => Directory.EnumerateFileSystemEntries(kept)).Select(kept => "kept " + Path.GetFileName(kept)),
        .. Gta6ModsEdits.Load(mods).Select(e => $"edit {e.Owner} {e.Archive}/{e.Name}"),
        .. Rpf9Manifest.Read(mods).Select(file => "redirects " + file.Owner),
    ], StringComparer.Ordinal);

    // A resource file in one of an archive's archives, as a path in it.
    static string AModelIn(string path, Rpf9Keys keys, Rpf9Names? names)
    {
        using var top = Rpf9Archive.Open(path, keys, names);
        foreach (var entry in top.Entries.Where(e => e.IsArchive && e.Path != null))
        {
            using var nested = top.OpenNested(entry);
            if (nested.Entries.FirstOrDefault(e => e.ResourceFlags != null && e.Path?.EndsWith(".zft", StringComparison.Ordinal) == true) is { } model)
                return $"{entry.Path}/{model.Path}";
        }
        throw new InvalidDataException($"{path} has no named model in an archive of its own.");
    }
}

/// <summary>
/// The real-game package test: the game files and keys, a model pack (<c>OPENSIX_GTA6_PACKAGE_PED</c>, else the first in the
/// game's mods\opensix\packs) and <c>OPENSIX_GTA6_PACKAGE_TEST=1</c>, as it copies some 10 GB. <c>OPENSIX_GTA6_PACKAGE_VEHICLE</c>
/// adds a vehicle pack, and then <c>OPENSIX_GTA6_PACKAGE_PED=none</c> leaves the ped out. <c>OPENSIX_GTA6_PACKAGE_MODS</c> names a copy of a mods folder to work in, which then has to look as
/// before again (it is written to: never the one the game uses).
/// </summary>
sealed class Gta6PackageGameFactAttribute : FactAttribute
{
    public static string? Ped => Environment.GetEnvironmentVariable("OPENSIX_GTA6_PACKAGE_PED") is { Length: > 0 } path ? path == "none" ? null : path
        : Directory.Exists(Packs) ? Directory.EnumerateFiles(Packs, "*" + Gta6ModelPack.Extension).Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault() : null;

    public static string? Vehicle => Environment.GetEnvironmentVariable("OPENSIX_GTA6_PACKAGE_VEHICLE") is { Length: > 0 } path ? path : null;

    public static string? Prop => Environment.GetEnvironmentVariable("OPENSIX_GTA6_PACKAGE_PROP") is { Length: > 0 } path ? path : null;

    public static string? Weapon => Environment.GetEnvironmentVariable("OPENSIX_GTA6_PACKAGE_WEAPON") is { Length: > 0 } path ? path : null;

    public static string? Mods => Environment.GetEnvironmentVariable("OPENSIX_GTA6_PACKAGE_MODS") is { Length: > 0 } path ? path : null;

    static string Packs => Path.Combine(Gta6GameFactAttribute.Folder, "mods", Gta6ModsPaths.Packs);

    public Gta6PackageGameFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("OPENSIX_GTA6_PACKAGE_TEST") != "1")
            Skip = "Set OPENSIX_GTA6_PACKAGE_TEST=1 to run it: it copies some 10 GB of the game into a scratch mods folder.";
        else if (!File.Exists(Path.Combine(Gta6GameFactAttribute.Folder, "packs.rpf")) || !File.Exists(Rpf9Keys.DefaultFile))
            Skip = "The GTA VI Xbox Series files or OpenSix's GTA VI keys are not available.";
        else if (Ped is { } ped ? !File.Exists(ped) : (Vehicle ?? Prop ?? Weapon) == null)
            Skip = "No model pack (.o6ped) to install: set OPENSIX_GTA6_PACKAGE_PED.";
        else if (Mods is { } mods && Path.GetFullPath(mods).StartsWith(Path.GetFullPath(Gta6GameFactAttribute.Folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            Skip = "OPENSIX_GTA6_PACKAGE_MODS is inside the game's own folder: name a copy.";
    }
}
