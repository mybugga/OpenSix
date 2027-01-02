using System.Text.Json;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;

namespace OpenSix.Core.Tests;

/// <summary>Whole vehicle installs into a mods folder with small copies of the game's archives, which are only read.</summary>
public sealed class Gta6VehicleInstallTests : IDisposable
{
    static string Game => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6InstallFactAttribute : FactAttribute
    {
        public Gta6InstallFactAttribute()
        {
            if (!OperatingSystem.IsWindows() || !Gta6VehicleInstaller.Archives.All(name => File.Exists(Path.Combine(Game, name)))
                || !File.Exists(Path.Combine(Game, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI files or its executable are not available.";
        }
    }

    readonly string root = Directory.CreateTempSubdirectory("opensix-vehicles-").FullName;
    readonly Lazy<Rpf9Keys> keys = new(() => Rpf9Keys.FindInExecutable(Path.Combine(Game, Rpf9Keys.ExecutableName))!);

    public void Dispose() => Directory.Delete(root, recursive: true);

    // Donor and class: a pickup and a bus, between them with all an install can be asked for.
    static readonly (string Name, string Donor, string Class)[] Vehicles = [("testtruck", "contender", "cars_pickup"), ("testbus", "bus2", "bus")];

    // A pack with its donor's own bodies.
    string Pack(string name, string donor, string vehicleClass)
    {
        using var levels = Rpf9Archive.Open(Path.Combine(Game, "levels.rpf"), keys.Value);
        using var archive = levels.OpenNested(levels.Entries.First(e => e.NameHash == Rpf9Names.Hash(Gta6VehiclePort.NestedPath(vehicleClass))));
        var pack = new Gta6VehiclePackManifest { Name = name, Donor = donor, Class = vehicleClass, DisplayName = "Test " + name, MakeName = "Maker" };
        var files = new Dictionary<string, byte[]>();
        foreach (string body in new[] { donor, donor + "_hi", donor + "_mid" })
        {
            var entry = archive.Entries.First(e => e.IsResource && e.NameHash == Rpf9Names.Hash(body));
            pack.Entries.Add(new Gta6VehiclePackEntry(body, body + ".bin", entry.ResourceFlags!.Value, entry.Flags & 0xFF));
            files[body + ".bin"] = archive.Extract(entry);
        }
        if (donor == "contender")
            (pack.OwnWheels, pack.Size, pack.Shift, pack.SirenMounts) = (true, 1.1f, [0, 0.1f, 0], ["contender_siren_mount"]);
        else
            (pack.SeatMove, pack.LampMoves) = ([0.4f, -1, 0.4f], new() { ["headlight_l"] = [0.1f, 0, 0] });
        string file = Path.Combine(root, name + Gta6VehiclePackManifest.Extension);
        pack.Write(file, files);
        return file;
    }

    // What an install of both leaves in the mods folder's lists.
    List<string> Install(string name, IReadOnlyList<string> packs)
    {
        string mods = Path.Combine(root, name);
        Directory.CreateDirectory(mods);
        void Copy(string archive, string[] whole) => Gta6SparseCopy.Make(Path.Combine(Game, archive), Path.Combine(mods, archive), keys.Value, whole);
        Copy("levels.rpf", [.. Vehicles.Select(v => Gta6VehiclePort.NestedPath(v.Class))]);
        Copy("packs.rpf", [Gta6VehicleMetadata.NestedPath, Gta6VehicleSeats.NestedPath]);
        using (var data = Rpf9Archive.Open(Path.Combine(Game, "data.rpf"), keys.Value))
            Copy("data.rpf", [Gta6VehicleHandling.EntryPath, .. Gta6TextDatabase.LanguageArchives(data).Select(l => l.Path)]);
        foreach (string pack in packs)
            Assert.DoesNotContain(Gta6VehicleInstaller.Install(pack, Game, mods, keys.Value), line => line.Contains("WARNING", StringComparison.Ordinal));
        Assert.Empty(Gta6ModsRewind.Validate(mods, keys.Value, Directory.GetFiles(mods, "*.rpf")));
        return Lines(mods);
    }

    // The game's own comet7 crashed it with a Supra's body in its place, which every setup up to 0.10.3 had put there
    // without being asked (2027-01-01).
    [Theory]
    [InlineData(null, false)]
    [InlineData("""{"version":1,"donorRedirect":true,"vehicles":[{"name":"supra","donor":"comet7","class":"cars_sport","file":"supra.o6veh"}]}""", false)]
    [InlineData("""{"version":2,"donorRedirect":true,"vehicles":[]}""", true)]
    public void ADonorIsReplacedOnlyWhenAskedFor(string? saved, bool replaced)
    {
        string file = Path.Combine(root, Gta6VehicleInstaller.StateFile);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        if (saved is not null)
            File.WriteAllText(file, saved);
        var state = Gta6VehicleInstaller.Load(root);
        Assert.Equal((2, replaced), (state.Version, state.DonorRedirect));
        Assert.Equal(saved?.Contains("comet7", StringComparison.Ordinal) == true ? 1 : 0, state.Vehicles.Count);
    }

    // Only the app makes the list of file names; the command line had a vehicle class's registry, a donor's metadata and
    // the names themselves not found without it (2026-12-24).
    [Gta6InstallFact]
    public void AVehicleInstallNeedsNoNameList()
    {
        var packs = Vehicles.Select(v => Pack(v.Name, v.Donor, v.Class)).ToList();
        List<string> without;
        try
        {
            AppDataFolder.Instead.Value = Directory.CreateDirectory(Path.Combine(root, "empty")).FullName;
            Assert.Equal(0, Rpf9Names.Shared().Count);
            without = Install("without", packs);
        }
        finally
        {
            AppDataFolder.Instead.Value = null;
        }
        // (Four of metadata each: three copies of the donor's files and the vehicleinfo. Two of the 13 languages' texts take labels.)
        Assert.Equal(
        [
            "items:catalog: redirect 4", "vehicle:handling: redirect 1", "vehicle:meta-manifest: redirect 1", "vehicle:meta:testbus: add 4", "vehicle:meta:testtruck: add 4",
            "vehicle:registry:bus: redirect 1", "vehicle:registry:cars_pickup: redirect 1", "vehicle:seats: redirect 2", "vehicle:slot-lists: redirect 1",
            "vehicle:testbus: add 3", "vehicle:testtruck: add 3", "vehicle:text: redirect 2",
        ], without.GroupBy(line => string.Join(' ', line.Split(' ')[..2])).Select(lines => $"{lines.Key} {lines.Count()}").Order(StringComparer.Ordinal));
        if (Rpf9Names.Shared().Count > 0)
            Assert.Equal(Install("with", packs), without);

        // Both out at once leaves what one after the other does, also when an earlier try was stopped once one was off the list.
        string mods = Path.Combine(root, "without");
        var state = Gta6VehicleInstaller.Load(mods);
        state.Vehicles.RemoveAt(0);
        File.WriteAllText(Path.Combine(mods, Gta6VehicleInstaller.StateFile), JsonSerializer.Serialize(state, Gta6PortOptions.Json));
        var left = Uninstall("without", names => Gta6VehicleInstaller.Uninstall(names, Game, mods, keys.Value));
        Assert.DoesNotContain(left, line => line.StartsWith("vehicle:test", StringComparison.Ordinal) || line.StartsWith("vehicle:registry:", StringComparison.Ordinal));
        if (Rpf9Names.Shared().Count > 0)
            Assert.Equal(Uninstall("with", names => names.SelectMany(name => Gta6VehicleInstaller.Uninstall(name, Game, Path.Combine(root, "with"), keys.Value))), left);
    }

    List<string> Uninstall(string name, Func<IReadOnlyList<string>, IEnumerable<string>> uninstall)
    {
        string mods = Path.Combine(root, name);
        string[] names = [.. Vehicles.Select(v => v.Name)];
        var log = uninstall(names).ToList();
        Assert.All(names, vehicle => Assert.Contains($"{vehicle} uninstalled.", log));
        Assert.Empty(Gta6VehicleInstaller.Load(mods).Vehicles);
        Assert.Empty(Directory.GetFiles(Path.Combine(mods, Gta6AddonInstaller.PacksFolder)));
        Assert.Empty(Gta6ModsRewind.Validate(mods, keys.Value, Directory.GetFiles(mods, "*.rpf")));
        return Lines(mods);
    }

    static List<string> Lines(string mods) =>
        [.. Rpf9Manifest.Read(mods).OrderBy(file => file.Owner, StringComparer.Ordinal).SelectMany(file => file.Lines.Select(line => $"{file.Owner}: {line}"))];
}
