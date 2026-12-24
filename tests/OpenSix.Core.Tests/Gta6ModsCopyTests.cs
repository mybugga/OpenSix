using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6.Port;

namespace OpenSix.Core.Tests;

/// <summary>The mods folder's copies of the game's archives: named before they are made, and only when all of them fit.</summary>
public sealed class Gta6ModsCopyTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory("opensix-copies-").FullName;

    string Game => Path.Combine(folder, "game");
    string Mods => Path.Combine(Game, "mods");

    public Gta6ModsCopyTests()
    {
        Directory.CreateDirectory(Mods);
        File.WriteAllBytes(Path.Combine(Game, "levels.rpf"), new byte[3 << 20]);
        File.WriteAllBytes(Path.Combine(Game, "data.rpf"), new byte[2 << 20]);
    }

    public void Dispose() => Directory.Delete(folder, recursive: true);

    [Fact]
    public void OnlyCopiesStillToBeMadeCount()
    {
        Assert.Equal([("levels.rpf", 3L << 20), ("data.rpf", 2L << 20)], Gta6ModsWriter.Missing(Game, Mods, "levels.rpf", "data.rpf", "LEVELS.rpf"));
        File.WriteAllBytes(Path.Combine(Mods, "levels.rpf"), []);
        Assert.Equal([("data.rpf", 2L << 20)], Gta6ModsWriter.Missing(Game, Mods, "levels.rpf", "data.rpf"));
    }

    [Fact]
    public void AllCopiesTogetherMustFit()
    {
        var need = new Gta6SpaceNeed([("levels.rpf", 70L << 30), ("data.rpf", 1L << 30)], Working: 2L << 30);
        long needed = (73L << 30) + (256L << 20);
        Assert.Null(Gta6ModsWriter.NoRoom(need, needed, 'X'));
        Assert.NotNull(Gta6ModsWriter.NoRoom(need, needed - 1, 'X'));
        string? problem = Gta6ModsWriter.NoRoom(need with { Working = 3L << 28 }, 7L << 30, 'X');
        Assert.Contains($"on drive X: {72:N1} GB needed, {7:N1} GB free", problem);
        Assert.Contains($"levels.rpf ({70:N1} GB), data.rpf ({1:N1} GB)", problem);
        Assert.Null(Gta6ModsWriter.NoRoom(new Gta6SpaceNeed([("levels.rpf", 1)]), 1L << 30, 'X'));
    }

    [Fact]
    public void APackNeedsItsTextureDatabasesTwiceAndRoomToWriteOne()
    {
        string pack = PackOf("shirt", 1);
        long packed = 2 * new FileInfo(pack).Length;
        string[] databases = [.. Enumerable.Range(0, 4).Select(Database)];
        string used = databases[Shard("shirt__colour0")];
        string Backup(string database) => Gta6ModsPaths.TextureBackup(database, ".opensix-before-addons");
        void Has(long working, params string[] names)
        {
            var need = Gta6AddonInstaller.Need(Game, Mods, [pack]);
            Assert.Equal(names, need.Copies.Select(copy => copy.Name));
            Assert.Equal(working + packed, need.Working);
        }
        Has(1L << 20, "packs.rpf", used, Backup(used));
        // Before there is a pack: all it may need.
        Assert.Equal(["packs.rpf", .. databases, .. databases.Select(Backup)], Gta6AddonInstaller.Need(Game, Mods).Copies.Select(copy => copy.Name));
        Assert.Equal(["mods"], Directory.GetDirectories(Game).Select(Path.GetFileName).Except(["data"]));
        Assert.Empty(Directory.GetFileSystemEntries(Mods));

        Write(Path.Combine(Mods, "packs.rpf"), 5);
        Write(Path.Combine(Mods, used), 3);
        Has(3L << 20, Backup(used));
        Write(Path.Combine(Mods, Backup(used)), 1);
        Has(3L << 20);
    }

    [Fact]
    public void APackIsRefusedBeforeAnythingIsWrittenWhenTheDriveIsSmall()
    {
        string pack = PackOf("shirt", 1);
        // Room for packs.rpf and the spare, not for the texture databases.
        var others = Gta6ModsWriter.FreeSpace;
        Gta6ModsWriter.FreeSpace = mods => mods.StartsWith(folder, StringComparison.OrdinalIgnoreCase) ? 262L << 20 : others(mods);
        try
        {
            var error = Assert.Throws<IOException>(() => Gta6AddonInstaller.Install(pack, Game, Mods, null!));
            Assert.Contains("needed, 262 MB free.", error.Message);
            Assert.Contains($"on drive {Path.GetPathRoot(folder)![..2]}", error.Message);
            Assert.Contains("Nothing was copied.", error.Message);
            Assert.Contains($"a backup of ttdb_peds_{Shard("shirt__colour0")}_3.ttpf (1 MB)", error.Message);
            Assert.DoesNotContain(Directory.GetFiles(Mods, "*", SearchOption.AllDirectories), file => file.EndsWith(".rpf") || file.EndsWith(".ttpf") || file.EndsWith(".o6ped"));
            Assert.Contains("Not enough free space", Gta6ModsWriter.Plan(Mods, Gta6AddonInstaller.Need(Game, Mods, [pack])));
        }
        finally
        {
            Gta6ModsWriter.FreeSpace = others;
        }
    }

    static string Database(int shard) => $"data/ttdb/peds/ttdb_peds_{shard}_3.ttpf";

    static int Shard(string texture) => (int)(Rpf9Names.Hash(texture) % 4);

    static void Write(string file, int megabytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, new byte[megabytes << 20]);
    }

    // A clothing pack with some textures, beside the game, which gets the archives such a pack goes in.
    string PackOf(string name, int textures)
    {
        Write(Path.Combine(Game, "packs.rpf"), 5);
        for (int shard = 0; shard < 4; shard++)
            Write(Path.Combine(Game, Database(shard)), 1);
        string file = Path.Combine(folder, name + Gta6ModelPack.Extension);
        Gta6ModelPack.Write(file, new Gta6PackManifest
        {
            Name = name,
            Textures = [.. Enumerable.Range(0, textures).Select(i => new Gta6PackTexture($"colour{i}", $"textures/{i}.bgra", 4, 4, false, 0, "metapeds_uppr"))],
            Garments = [new Gta6PackGarment("part", "Shirt", "top", "male", "donor", null, [])],
        }, new Dictionary<string, byte[]>());
        return file;
    }

    [Fact]
    public void ThePlanNamesWhatAnInstallCopies()
    {
        string[] plan = Gta6ModsWriter.Plan(Game, Mods, "levels.rpf", "data.rpf").Split('\n');
        Assert.Matches(@"first copies 5 MB .* free on drive [A-Za-z]\)\.$", plan[0]);
        Assert.Equal("Copied: levels.rpf (3 MB), data.rpf (2 MB).", plan[1]);
        Assert.Empty(Directory.GetFiles(Mods));
        File.WriteAllBytes(Path.Combine(Mods, "levels.rpf"), []);
        Assert.Contains("copies none", Gta6ModsWriter.Plan(Game, Mods, "levels.rpf"));
    }

    [Fact]
    public void ACopyIsNamedBeforeItIsMade()
    {
        string copy = Path.Combine(Mods, "levels.rpf");
        var told = new List<string>();
        void Tell(string line)
        {
            // Other tests may copy at the same time.
            if (line.StartsWith("Copying levels.rpf (3 MB)", StringComparison.Ordinal))
                told.Add($"{line[..18]} {File.Exists(copy)}");
        }
        Gta6ModsWriter.Copying += Tell;
        try
        {
            var log = new List<string>();
            Assert.Equal(copy, Gta6VehicleInstaller.ModsCopy(Game, Mods, "levels.rpf", log));
            Gta6VehicleInstaller.ModsCopy(Game, Mods, "levels.rpf", log);
            Assert.Empty(log);
        }
        finally
        {
            Gta6ModsWriter.Copying -= Tell;
        }
        Assert.Equal(["Copying levels.rpf False"], told);
        Assert.Equal(3 << 20, new FileInfo(copy).Length);
        Assert.Equal(["levels.rpf"], Directory.GetFiles(Mods).Select(Path.GetFileName));
    }
}
