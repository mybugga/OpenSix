using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Packages;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Mods;

namespace OpenSix.Core.Tests;

/// <summary>Which mod loader a package needs, that it notes it, and what an install says of one that is missing or older.</summary>
[Collection(nameof(Gta6PackageInstaller.RunningRunner))]
public class Gta6LoaderNeedsTests : IDisposable
{
    static Rpf9Keys Keys => Rpf9ArchiveTests.Synthetic.Value;
    static readonly byte[] Plugin = Encoding.ASCII.GetBytes("MZ a plugin"), Script = Encoding.ASCII.GetBytes("MZ a script\0ScriptHookVI.dll\0");
    static readonly Gta6PackageReplaceItem Replaced = new("data.rpf", $"0x{Rpf9Names.Hash("data/a.xml"):X16}", "content/a.xml");
    static readonly Gta6PackageAsiItem Asi = new("content/a.asi");

    readonly string root = Directory.CreateTempSubdirectory("opensix-loader-needs-").FullName;
    string Game => Path.Combine(root, "game");
    string Mods => Path.Combine(Game, ModsFolder.FolderName);
    string Runner => Path.Combine(root, "runner");

    public Gta6LoaderNeedsTests()
    {
        Gta6PackageInstaller.RunningRunner = () => null;
        Directory.CreateDirectory(Game);
        File.WriteAllBytes(Path.Combine(Game, "data.rpf"), Gta6PackageUndoTests.TwoFiles());
    }

    public void Dispose()
    {
        Gta6PackageInstaller.RunningRunner = ModsFolder.FindRunningRunner;
        Directory.Delete(root, recursive: true);
    }

    string FileOf(string name, byte[] data)
    {
        string path = Path.Combine(root, "files", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
        return path;
    }

    // A package of these items, with the same data in each of its files.
    string Package(byte[] data, string? asksFor, params Gta6ModPackageItem[] items)
    {
        var manifest = Gta6ModPackageTests.Manifest(items);
        manifest.MinModLoader = asksFor;
        string package = Path.Combine(root, "package" + Gta6ModPackage.Extension);
        Gta6ModPackageWriter.Write(package, manifest, items.SelectMany(item => item.PackageFiles()).ToDictionary(file => file, file => FileOf(Path.GetFileName(file), data)));
        return package;
    }

    Gta6PackageCheck Check(string file)
    {
        using var package = Gta6ModPackage.Open(file);
        return Gta6PackageInstaller.Check(package, Game, Mods, Keys);
    }

    void Install(string file)
    {
        using var package = Gta6ModPackage.Open(file);
        Gta6PackageInstaller.Install(package, Game, Mods, Keys);
    }

    public static readonly TheoryData<string, string> Kinds = new()
    {
        { """{ "type": "ped", "file": "content/a.o6ped" }""", "0.5.0" },
        { """{ "type": "ped", "file": "content/a.o6ped", "clothes": true }""", "0.7.0" },
        { """{ "type": "vehicle", "file": "content/a.o6veh" }""", "0.7.0" },
        { """{ "type": "prop", "file": "content/a.o6prop" }""", "0.7.0" },
        { """{ "type": "weapon", "file": "content/a.o6weapon" }""", "0.7.0" },
        { """{ "type": "animation", "dictionary": "a", "file": "content/a.zcd", "flags": 1 }""", "0.5.0" },
        { """{ "type": "animation", "dictionary": "a", "file": "content/a.zcd", "flags": 1, "scene": "content/a.txt" }""", "0.8.0" },
        { """{ "type": "particles", "dictionary": "a", "file": "content/a.zpt", "flags": 1 }""", "0.7.0" },
        { """{ "type": "asset", "manifest": "content/a.json" }""", "0.7.0" },
        { """{ "type": "sounds", "banks": ["content/a.awc"], "soundModule": "content/a.rel", "donor": "b" }""", "0.7.0" },
        { """{ "type": "replace", "archive": "data.rpf", "path": "a.xml", "file": "content/a.xml" }""", "0.5.0" },
        { """{ "type": "texture", "pack": "data/ttdb/a.ttpf", "texture": "a", "file": "content/a.png" }""", "0.3.0" },
        { """{ "type": "asi", "file": "content/a.asi" }""", "0.3.0" },
        // Written by hand, and not finished.
        { """{ "type": "ped" }""", "0.5.0" },
        { """{ "type": "asi" }""", "0.3.0" },
    };

    [Theory]
    [MemberData(nameof(Kinds))]
    public void EveryKindOfItemNeedsTheLoaderThatFirstHadWhatItUses(string json, string version)
    {
        var item = JsonSerializer.Deserialize<Gta6ModPackageItem>(json, Gta6PortOptions.Json)!;

        var need = Gta6LoaderNeeds.Of([item], _ => null)!;

        Assert.Equal(version, need.Version.ToString());
        Assert.Same(item, need.Item);
    }

    [Fact]
    public void NoKindOfItemIsForgotten() =>
        Assert.Equal(Gta6ModPackageItem.Types.Select(type => type.Name).Order(), Kinds.Select(row => (string)JsonNode.Parse((string)row[0])!["type"]!).Distinct().Order());

    [Fact]
    public void WhatIsInTheFilesCountsToo()
    {
        string clothes = Path.Combine(root, "clothes.o6ped");
        using (var zip = ZipFile.Open(clothes, ZipArchiveMode.Create))
        using (var stream = zip.CreateEntry("manifest.json").Open())
            JsonSerializer.Serialize(stream, new Gta6PackManifest { Name = "shirt", Garments = [new("part", "Shirt", "top", "male", "donor", null, [])] }, Gta6PortOptions.Json);
        string plugin = FileOf("a.asi", Plugin), script = FileOf("b.asi", Script);

        Version? Of(Gta6ModPackageItem item, string file) => Gta6LoaderNeeds.Of([item], _ => file)?.Version;

        Assert.Equal(new Version(0, 7, 0), Of(new Gta6PackagePedItem("content/a.o6ped"), clothes));
        Assert.Equal(new Version(0, 5, 0), Of(new Gta6PackagePedItem("content/a.o6ped"), plugin));
        Assert.Equal(new Version(0, 3, 0), Of(Asi, plugin));
        Assert.Equal(new Version(0, 7, 0), Of(Asi, script));
        Assert.Null(Gta6LoaderNeeds.Of([], _ => null));
    }

    [Fact]
    public void MoreParticlesThanAnOlderLoaderHasRoomForNeedTheOneThatMakesIt()
    {
        static IReadOnlyList<Gta6ModPackageItem> Effects(int count) => [Replaced, .. Enumerable.Range(1, count).Select(i => new Gta6PackageParticlesItem($"fx_{i}", $"content/{i}.zpt", 1))];

        Assert.Equal(new Version(0, 7, 0), Gta6LoaderNeeds.Of(Effects(14), _ => null)!.Version);
        var need = Gta6LoaderNeeds.Of(Effects(15), _ => null)!;
        Assert.Equal((new Version(0, 9, 0), 15), (need.Version, need.Together));
        Assert.Equal("particle effects fx_1", need.Item.Describe());
    }

    [Theory]
    [InlineData(null, "0.5.0")]
    [InlineData("0.4.0", "0.5.0")]
    [InlineData("0.9", "0.9.0")]
    [InlineData("1.2.3", "1.2.3")]
    public void APackageNotesTheLoaderItNeeds(string? asksFor, string noted)
    {
        using var package = Gta6ModPackage.Open(Package(Plugin, asksFor, Asi, Replaced));

        Assert.Equal(noted, package.Manifest.MinModLoader);
        Assert.Equal(noted, Gta6LoaderNeeds.Of(package)!.ToString());
    }

    [Fact]
    public void APackageWithoutTheNoteHasItWorkedOut()
    {
        string file = Package(Script, null, Asi);
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Update))
        {
            JsonObject manifest;
            using (var stream = zip.GetEntry("package.json")!.Open())
                manifest = JsonNode.Parse(stream)!.AsObject();
            Assert.True(manifest.Remove("minModLoader"));
            zip.GetEntry("package.json")!.Delete();
            using var changed = new StreamWriter(zip.CreateEntry("package.json").Open());
            changed.Write(manifest.ToJsonString());
        }
        using var package = Gta6ModPackage.Open(file);

        Assert.Null(package.Manifest.MinModLoader);
        Assert.Equal(new Version(0, 7, 0), Gta6LoaderNeeds.Of(package));
    }

    [Fact]
    public void ANoteThatIsNoVersionIsAProblem()
    {
        var manifest = Gta6ModPackageTests.Manifest(Asi);
        Assert.Empty(manifest.Validate());

        manifest.MinModLoader = "newest";

        Assert.Equal("minModLoader is \"newest\", not a version (0.10.0).", Assert.Single(manifest.Validate()));
    }

    // Changing the game's files without copies of them needs this OpenSix's own, whatever the package asks for.
    [Theory]
    [InlineData(null, null, "and none is installed for this game. Install it first.", false)]
    [InlineData("0.9.0", null, "This needs OpenSix's mod loader 0.10.0; yours is 0.9.0. Update it first.", false)]
    [InlineData("0.10.0", null, null, false)]
    [InlineData("0.10.0", "0.11.0", "0.11.0, which comes with a newer OpenSix: this one has 0.10.0. Update OpenSix first.", true)]
    [InlineData(null, "0.11.0", "0.11.0, which comes with a newer OpenSix: this one has 0.10.0. Update OpenSix first.", true)]
    [InlineData("0.11.0", "0.11.0", null, false)]
    [InlineData("1.0.0", null, null, false)]
    public void TheCheckComparesItWithTheLoaderThatIsThere(string? installed, string? asksFor, string? problem, bool newerOpenSix)
    {
        Gta6TestLoader.Put(Mods, Runner, installed);

        var check = Check(Package(Plugin, asksFor, Replaced, Asi));

        Assert.Equal(asksFor ?? "0.10.0", check.NeededLoader!.ToString());
        Assert.Equal(problem == null, check.CanInstall);
        Assert.Equal(installed, problem == null ? installed : check.Loader!.Installed?.ToString());
        Assert.Equal(newerOpenSix, check.NeedsNewerOpenSix);
        if (problem != null)
            Assert.Contains(problem, Assert.Single(check.Problems), StringComparison.Ordinal);
    }

    [Fact]
    public void ALegacyCopyDoesWithTheLoaderTheItemsNeed()
    {
        Gta6TestLoader.Put(Mods, Runner, "0.6.0");
        File.Copy(Path.Combine(Game, "data.rpf"), Path.Combine(Mods, "data.rpf"));

        Assert.True(Check(Package(Plugin, null, Replaced, Asi)).CanInstall);
        var check = Check(Package(Script, null, Replaced, Asi));
        Assert.Equal("0.7.0", check.NeededLoader!.ToString());
        Assert.Equal("This needs OpenSix's mod loader 0.7.0; yours is 0.6.0. Update it first.", Assert.Single(check.Problems));
    }

    [Fact]
    public void APluginAloneNeedsALoaderToo()
    {
        string plugin = Package(Plugin, null, Asi);
        Gta6TestLoader.Put(Mods, Runner, null);
        Assert.Null(Assert.Throws<Gta6LoaderException>(() => Install(plugin)).Installed);
        Assert.False(Directory.Exists(Path.Combine(Game, "asi")));

        Gta6TestLoader.Put(Mods, Runner, "0.6.0");
        Install(plugin);
        Assert.True(File.Exists(Path.Combine(Game, "asi", "a.asi")));

        // The version of it with a script finds the older one still installed when it can't go in.
        Assert.Equal(new Version(0, 7, 0), Assert.Throws<Gta6LoaderException>(() => Install(Package(Script, null, Asi))).Needed);
        Assert.Equal(Plugin, File.ReadAllBytes(Path.Combine(Game, "asi", "a.asi")));
        Assert.Single(Gta6PackageInstaller.List(Mods));
    }

    [Fact]
    public void WithTheLoaderUpdatedThePackageGoesIn()
    {
        string package = Package(Plugin, null, Replaced, Asi), shipped = FileOf(ModsFolder.RunnerPluginFile, Encoding.Unicode.GetBytes($"opensix-redirects.txt\0OpenSix mod loader {ModsFolder.LoaderVersion}\0"));
        Gta6TestLoader.Put(Mods, Runner, "0.8.0");
        var need = Check(package).Loader!;
        Assert.Equal((ModsFolder.NeededLoader, new Version(0, 8, 0)), (need.Needed, need.Installed));

        new ModsFolder(Game) { LoadedByRunner = true, RunnerFolder = Runner }.InstallRunnerPlugin(shipped);

        Assert.True(Check(package).CanInstall);
        Install(package);
        Assert.Equal(["data.rpf"], Rpf9Manifest.Read(Mods).SelectMany(file => file.Archives));
    }

    // The mods folder names the one it was last read by, and none while it is new.
    [Fact]
    public void ALoaderThatTheModsFolderDoesntKnowOfIsFound()
    {
        string newer = Path.Combine(root, "newer runner");
        Gta6TestLoader.Put(Mods, newer, ModsFolder.LoaderVersion.ToString());
        Gta6TestLoader.Put(Mods, Runner, "0.8.0");
        Gta6TestLoader.Put(Mods, Path.Combine(root, "older runner"), "0.7.0");
        using var package = Gta6ModPackage.Open(Package(Plugin, null, Replaced, Asi));
        Gta6PackageCheck With(string runner) => Gta6PackageInstaller.Check(package, new ModsFolder(Game) { LoadedByRunner = true, RunnerFolder = runner }, Keys);

        Assert.Equal(new Version(0, 8, 0), With(Runner).Loader!.Installed);
        Assert.Equal(Runner, ModsFolder.RecordedRunner(Mods));

        Assert.True(With(newer).CanInstall);
        Assert.Equal(newer, ModsFolder.RecordedRunner(Mods));
    }

    [Fact]
    public void WhatIsWrongWithTheLoaderIsSaidBesideARunningGame()
    {
        Gta6TestLoader.Put(Mods, Runner, "0.8.0");
        Gta6PackageInstaller.RunningRunner = () => Runner;

        var check = Check(Package(Plugin, null, Replaced));

        Assert.Equal(2, check.Problems.Count);
        Assert.Equal(ModsFolder.NeededLoader, check.Loader!.Needed);
    }

    [Fact]
    public void ThePluginsAreBuiltWithTheVersionThisOpenSixKnows()
    {
        string build = File.ReadAllText(Path.Combine(Repository.Folder, "plugins", "CMakeLists.txt"));

        Assert.Equal(ModsFolder.LoaderVersion.ToString(), Regex.Match(build, @"set\(OPENSIX_LOADER_VERSION ""(?<version>[\d.]+)""\)").Groups["version"].Value);
        Assert.True(ModsFolder.NeededLoader <= ModsFolder.LoaderVersion);
    }
}
