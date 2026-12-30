using System.Text;
using System.Text.Json;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Packages;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Mods;

namespace OpenSix.Core.Tests;

/// <summary>How many addon particle dictionaries the game takes: with the plugin that makes room for them, and with one from before that.</summary>
[Collection(nameof(Gta6PackageInstaller.RunningRunner))]
public class Gta6ParticleRoomTests : IDisposable
{
    const ulong ParticlesId = 0xCC980EC68C7F31FD;

    readonly string root = Directory.CreateTempSubdirectory("opensix-particle-room-").FullName;
    string Game => Path.Combine(root, "game");
    string Mods => Path.Combine(Game, ModsFolder.FolderName);

    public Gta6ParticleRoomTests() => Gta6PackageInstaller.RunningRunner = () => null;

    public void Dispose()
    {
        Gta6PackageInstaller.RunningRunner = ModsFolder.FindRunningRunner;
        Directory.Delete(root, recursive: true);
    }

    // As many entries as the game's own archive of particle dictionaries has.
    static readonly Rpf9Header Table = new(0, 0, 0, ParticlesId, 0, 0, 0, 0, EntryCount: 147, 0, 0, 0);

    static string[] Names(int count, string prefix = "fx") => [.. Enumerable.Range(1, count).Select(i => $"{prefix}_{i}")];

    // The mods folder adds these dictionaries, as Gta6ParticleInstaller.Install leaves it.
    void Installed(string[] names)
    {
        foreach (string name in names)
            Rpf9Manifest.Write(Mods, Rpf9ManifestLayer.AssetAddons, Gta6ParticleInstaller.GroupPrefix + name, [new Rpf9ManifestSection(Gta6AssetAddons.Group,
                [new Rpf9Addition(ParticlesId, 2, [], [(Rpf9Addition.NameColumn, BitConverter.GetBytes(Rpf9Names.Hash(name)))]).ToLine()])]);
        string catalog = Gta6ModsPaths.In(Mods, Gta6ModsPaths.AssetCatalog);
        Directory.CreateDirectory(Path.GetDirectoryName(catalog)!);
        File.WriteAllText(catalog, JsonSerializer.Serialize(new { particles = names.Select(name => new { dictionary = name, effect = name, label = name }) }));
    }

    // OpenSix's plugin beside the runner, as it is installed from the app.
    void Plugin(bool makesRoom, string version = "")
    {
        string shipped = Path.Combine(root, "shipped.dll"), runner = Directory.CreateDirectory(Path.Combine(root, "runner")).FullName;
        File.WriteAllBytes(shipped, [.. Encoding.Unicode.GetBytes($"opensix-redirects.txt\0{version}\0"), .. makesRoom ? "PtFxAssetStore"u8 : ""u8]);
        new ModsFolder(Game) { LoadedByRunner = true, RunnerFolder = runner }.InstallRunnerPlugin(shipped);
    }

    Gta6ParticleRefusal? Refusal(string[] adding, params string[] leaving) => Gta6ParticleInstaller.Refusal(Table, Mods, adding, leaving);

    [Fact]
    public void AnOlderPluginHasRoomForFourteen()
    {
        Plugin(makesRoom: false);
        Installed(Names(13));

        Assert.Null(Refusal(["new_1"]));
        var refusal = Refusal(["new_1", "new_2"]);
        Assert.Equal(new Version(0, 9, 0), refusal!.Loader);
        Assert.StartsWith("With 15 added particle dictionaries the game would stop while it starts", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("your mod loader has room for 14. Update it to 0.9.0 or newer in OpenSix", refusal.Message, StringComparison.Ordinal);
        Assert.EndsWith("take some out first (installed: fx_1, fx_2, fx_3, fx_4, fx_5, fx_6, fx_7, fx_8, fx_9, fx_10, fx_11, fx_12 and 1 more).",
            refusal.Message, StringComparison.Ordinal);
        // One that is there already takes its own place, and those of a package's earlier version leave first.
        Assert.Null(Refusal(["new_1", "fx_13"]));
        Assert.Null(Refusal(["new_1", "new_2", "new_3"], "fx_1", "fx_2"));
        Assert.EndsWith("(installed: fx_3, fx_4, fx_5, fx_6, fx_7, fx_8, fx_9, fx_10, fx_11, fx_12, fx_13).",
            Refusal(Names(4, "new"), "fx_1", "fx_2")!.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheArchiveHasRoomForAHundredAndSeven(bool makesRoom)
    {
        // Without a plugin beside a known runner, the one that comes will be this OpenSix's.
        if (makesRoom)
            Plugin(makesRoom);
        Installed(Names(106));

        Assert.Null(Refusal(["new_1"]));
        var refusal = Refusal(["new_1", "new_2"]);
        Assert.Null(refusal!.Loader);
        Assert.Equal("The game's archive has room for 107 added particle dictionaries, and there would be 108: take some out first " +
            "(installed: fx_1, fx_2, fx_3, fx_4, fx_5, fx_6, fx_7, fx_8, fx_9, fx_10, fx_11, fx_12 and 94 more).", refusal.Message);
    }

    // Stopped when the lines of two were gone and the list wasn't written yet.
    [Fact]
    public void AnInterruptedUninstallLeavesNoneOnTheList()
    {
        Installed(Names(5));
        var package = new Gta6InstalledPackage { Id = Guid.NewGuid().ToString("D"), Name = "Effects", Version = "1", Records = [.. Names(4).Select(name => new Gta6PackageRecord("particles", name))] };
        var state = new Gta6PackageState();
        state.Packages.Add(package);
        state.Save(Mods);
        Rpf9Manifest.Remove(Mods, new HashSet<string> { Gta6ParticleInstaller.GroupPrefix + "fx_1", Gta6ParticleInstaller.GroupPrefix + "fx_2" });

        Gta6PackageInstaller.Uninstall("Effects", Game, Mods, Rpf9ArchiveTests.Synthetic.Value);

        Assert.Equal(["fx_5"], Gta6ParticleInstaller.List(Mods).Select(effect => effect.Dictionary));
        Assert.Equal([Gta6ParticleInstaller.GroupPrefix + "fx_5"], Rpf9Manifest.Read(Mods).Select(file => file.Owner));

        // One that another tool adds under the same name stays on it.
        Gta6ParticleInstaller.Unlist(Mods, ["fx_5"]);
        Assert.Single(Gta6ParticleInstaller.List(Mods));
    }

    [Fact]
    public void AnotherProgramsXInputIsNoOldPlugin()
    {
        Plugin(makesRoom: false);
        Installed(Names(20));
        Assert.NotNull(Refusal(["new_1"]));

        File.WriteAllBytes(Path.Combine(root, "runner", ModsFolder.RunnerPluginFile), [1, 2, 3]);

        Assert.Null(Refusal(["new_1"]));
    }

    [Fact]
    public void APackagesCheckOffersTheNewerPlugin()
    {
        byte[] particles = Rpf9ArchiveTests.BuildArchive(2, ParticlesId, new Rpf9ArchiveTests.Payload([1, 2, 3, 4], 4, 0));
        Directory.CreateDirectory(Game);
        File.WriteAllBytes(Path.Combine(Game, "data.rpf"), Rpf9ArchiveTests.BuildArchive(6, 0x1122334455667788,
            new Rpf9ArchiveTests.Payload(particles, particles.Length, 0, Path: Gta6ParticleInstaller.ArchivePath)));
        Plugin(makesRoom: false);
        Installed(Names(13));
        string copy = Path.Combine(Mods, "data.rpf");
        File.Copy(Path.Combine(Game, "data.rpf"), copy);
        string effect = Path.Combine(root, "effect.zpt"), file = Path.Combine(root, "effects" + Gta6ModPackage.Extension);
        File.WriteAllBytes(effect, [1]);
        Gta6ModPackageWriter.Write(file, Gta6ModPackageTests.Manifest([.. Names(2, "new").Select(name => new Gta6PackageParticlesItem(name, $"content/{name}.zpt", 1))]),
            Names(2, "new").ToDictionary(name => $"content/{name}.zpt", _ => effect));
        using var package = Gta6ModPackage.Open(file);

        var check = Gta6PackageInstaller.Check(package, Game, Mods, Rpf9ArchiveTests.Synthetic.Value);
        Assert.StartsWith("With 15 added particle dictionaries", Assert.Single(check.Problems), StringComparison.Ordinal);
        Assert.Equal(new Version(0, 9, 0), check.Loader!.Needed);

        // Without the Legacy copy it needs a newer one still, and that is what is said.
        File.Delete(copy);
        check = Gta6PackageInstaller.Check(package, Game, Mods, Rpf9ArchiveTests.Synthetic.Value);
        Assert.StartsWith("This needs OpenSix's mod loader", Assert.Single(check.Problems), StringComparison.Ordinal);
        Assert.Equal(ModsFolder.NeededLoader, check.Loader!.Needed);

        Plugin(makesRoom: true, $"OpenSix mod loader {ModsFolder.NeededLoader}");
        check = Gta6PackageInstaller.Check(package, Game, Mods, Rpf9ArchiveTests.Synthetic.Value);
        Assert.Empty(check.Problems);
        Assert.Null(check.Loader);
    }

    [Gta6GameFact]
    public void TheGamesOwnArchiveHasThatRoom()
    {
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6GameFactAttribute.Folder, Rpf9Keys.ExecutableName))!;

        Assert.Null(Gta6ParticleInstaller.Refusal(Gta6GameFactAttribute.Folder, Mods, keys, Names(107)));
        Assert.StartsWith("The game's archive has room for 107 added particle dictionaries, and there would be 108",
            Gta6ParticleInstaller.Refusal(Gta6GameFactAttribute.Folder, Mods, keys, Names(108))!.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => Gta6ParticleInstaller.RequireRoom(Gta6GameFactAttribute.Folder, Mods, keys, Names(108)));
    }
}
