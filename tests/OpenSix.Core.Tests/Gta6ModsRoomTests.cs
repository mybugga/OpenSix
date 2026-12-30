using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6.Port;

namespace OpenSix.Core.Tests;

/// <summary>Installs that don't fit on the mods folder's drive are refused before anything is written.</summary>
public sealed class Gta6ModsRoomTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory("opensix-room-").FullName;

    string Game => Path.Combine(folder, "game");
    string Mods => Path.Combine(Game, "mods");

    public Gta6ModsRoomTests() => Directory.CreateDirectory(Mods);

    public void Dispose() => Directory.Delete(folder, recursive: true);

    [Fact]
    public void AllOfItTogetherMustFit()
    {
        var need = new Gta6SpaceNeed([("a.ttpf.bak", 70L << 30), ("b.ttpf.bak", 1L << 30)], Working: 2L << 30);
        long needed = (73L << 30) + (256L << 20);
        Assert.Null(Gta6ModsRoom.Problem(need, needed, 'X'));
        Assert.NotNull(Gta6ModsRoom.Problem(need, needed - 1, 'X'));
        string? problem = Gta6ModsRoom.Problem(need with { Working = 3L << 28 }, 7L << 30, 'X');
        Assert.Contains($"on drive X: {72:N1} GB needed, {7:N1} GB free", problem);
        Assert.Contains($"a.ttpf ({70:N1} GB), b.ttpf ({1:N1} GB) has to be backed up first", problem);
        Assert.Null(Gta6ModsRoom.Problem(Mods, new Gta6SpaceNeed([])));
    }

    [Fact]
    public void OnlyTextureDatabasesWithALegacyCopyAreBackedUp()
    {
        string pack = PackOf("shirt", 1);
        long packed = 2 * new FileInfo(pack).Length;
        string used = Database(Shard("shirt__colour0")), backup = Gta6ModsPaths.TextureBackup(used, ".opensix-before-addons");
        void Has(long working, params string[] names)
        {
            var need = Gta6AddonInstaller.Need(Mods, [pack]);
            Assert.Equal(names, need.Backups.Select(copy => copy.Name));
            Assert.Equal(working + packed, need.Working);
        }
        Has(0);
        Assert.Empty(Directory.GetFileSystemEntries(Mods));

        Write(Path.Combine(Mods, used), 3);
        Has(3L << 20, backup);
        Write(Path.Combine(Mods, backup), 1);
        Has(3L << 20);
    }

    [Fact]
    public void APackIsRefusedBeforeAnythingIsWrittenWhenTheDriveIsSmall()
    {
        string pack = PackOf("shirt", 1);
        for (int shard = 0; shard < 4; shard++)
            Write(Path.Combine(Mods, Database(shard)), 1);
        // Room for the spare, not for the texture database's backup.
        var others = Gta6ModsRoom.FreeSpace;
        Gta6ModsRoom.FreeSpace = mods => mods.StartsWith(folder, StringComparison.OrdinalIgnoreCase) ? 256L << 20 : others(mods);
        try
        {
            var error = Assert.Throws<IOException>(() => Gta6AddonInstaller.Install(pack, Game, Mods, null!));
            Assert.Contains("needed, 256 MB free.", error.Message);
            Assert.Contains($"on drive {Path.GetPathRoot(folder)![..2]}", error.Message);
            Assert.Contains($"ttdb_peds_{Shard("shirt__colour0")}_3.ttpf (1 MB)", error.Message);
            Assert.Equal(4, Directory.GetFiles(Mods, "*", SearchOption.AllDirectories).Length);
            Assert.Equal(error.Message, Gta6AddonInstaller.Problem(Mods, [pack]));
        }
        finally
        {
            Gta6ModsRoom.FreeSpace = others;
        }
    }

    static string Database(int shard) => $"data/ttdb/peds/ttdb_peds_{shard}_3.ttpf";

    static int Shard(string texture) => (int)(Rpf9Names.Hash(texture) % 4);

    static void Write(string file, int megabytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, new byte[megabytes << 20]);
    }

    // A clothing pack with some textures, beside the game, which gets the files such a pack changes.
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
}
