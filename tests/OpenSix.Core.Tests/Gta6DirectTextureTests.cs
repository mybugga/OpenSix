using System.Globalization;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Packages;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Mods;

namespace OpenSix.Core.Tests;

/// <summary>Texture databases changed without a copy (<see cref="Gta6LooseFile"/>): always the same bytes as a Legacy copy would have.</summary>
public sealed class Gta6DirectTextureTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory("opensix-loose-").FullName;
    readonly string direct, copied;

    static IEnumerable<string> Databases => Gta6TextureBackups.All.Select(Gta6TextureBackups.Database);

    public Gta6DirectTextureTests()
    {
        (direct, copied) = (Game("direct"), Game("copied"));
        foreach (string database in Databases)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Mods(copied), database))!);
            File.Copy(Path.Combine(copied, database), Path.Combine(Mods(copied), database));
        }
        Gta6TestLoader.Put(Mods(copied), Path.Combine(folder, "runner"), "0.8.0");
    }

    public void Dispose() => Directory.Delete(folder, recursive: true);

    static string Mods(string game) => Path.Combine(game, "mods");

    static string Backup(string database) => Gta6ModsPaths.TextureBackup(database, Gta6AddonParts.BeforeAddonsSuffix);

    string Game(string name)
    {
        string game = Path.Combine(folder, name);
        Directory.CreateDirectory(Mods(game));
        foreach (var (database, seed) in Databases.Select((database, seed) => (database, seed)))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(game, database))!);
            File.WriteAllBytes(Path.Combine(game, database), Gta6TextureBackupTests.MadeUp(seed));
        }
        return game;
    }

    static byte[] Read(string path)
    {
        using var file = Gta6LooseFile.OpenRead(path);
        var data = new byte[file.Length];
        file.ReadExactly(data);
        return data;
    }

    // What the plugin makes of the list, for each file in it.
    static Dictionary<string, byte[]> AsThePluginReads(string game)
    {
        var files = new Dictionary<string, byte[]>();
        string list = Path.Combine(Mods(game), Gta6LooseFile.ListFile), name = "";
        foreach (string line in File.Exists(list) ? File.ReadAllLines(list) : [])
        {
            string[] fields = line.Split(' ');
            if (fields[0] == "file")
            {
                name = fields[1];
                files[name] = [];
                using var own = File.OpenRead(Path.Combine(game, name));
                Assert.Equal((own.Length, Gta6LooseFile.MarkOf(own)), (Hex(fields[2]), fields[3]));
                continue;
            }
            Assert.Equal("part", fields[0]);
            byte[] source = File.ReadAllBytes(fields[1] == "-" ? Path.Combine(game, name) : Path.Combine(Mods(game), Gta6LooseFile.PieceFolder, fields[1]));
            files[name] = [.. files[name], .. source.AsSpan(Hex(fields[2]), Hex(fields[3]))];
        }
        return files;

        static int Hex(string text) => int.Parse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    }

    void Both(Action<string> change)
    {
        change(direct);
        change(copied);
        var read = AsThePluginReads(direct);
        foreach (string database in Databases)
        {
            string path = Path.Combine(Mods(copied), database);
            byte[] expected = Read(Gta6LooseFile.Exists(path) ? path : Path.Combine(copied, database));
            Assert.Equal(expected, read.GetValueOrDefault(database) ?? File.ReadAllBytes(Path.Combine(direct, database)));
            if (Gta6LooseFile.IsDirect(Path.Combine(Mods(direct), database)))
                Assert.Equal(expected, Read(Path.Combine(Mods(direct), database)));
            if (Gta6LooseFile.Exists(Path.Combine(Mods(copied), Backup(database))))
                Assert.Equal(Read(Path.Combine(Mods(copied), Backup(database))), Read(Path.Combine(Mods(direct), Backup(database))));
        }
        Assert.DoesNotContain(Directory.EnumerateFiles(Mods(direct), "*", SearchOption.AllDirectories), file => file.EndsWith(".ttpf") || file.EndsWith(Gta6AddonParts.BeforeAddonsSuffix));
        Assert.Empty(Gta6LooseFile.Problems(Mods(direct)));
    }

    void Add(string name, bool keep = true) => Both(game =>
    {
        using var pack = Gta6ModelPack.Open(Gta6TextureBackupTests.Pack(folder, name));
        using var undo = new Gta6ChangeUndo(Mods(game));
        Gta6AddonInstaller.AddTextures(game, Mods(game), [pack], [], default, undo);
        if (keep)
            undo.Keep();
    });

    void Restore() => Both(game =>
    {
        foreach (string database in Databases)
            Gta6TextureBackups.Restore(game, Mods(game), database, []);
        Gta6LooseFile.Collect(Mods(game));
    });

    // Over the game's data, across its edge with the added blocks, and in those.
    static void Paint(string game, int seed)
    {
        foreach (string database in Databases)
            using (var file = Gta6LooseFile.OpenWrite(Path.Combine(Mods(game), database)))
                foreach (long at in new[] { 3000, new FileInfo(Path.Combine(game, database)).Length - 40, file.Length - 90 })
                {
                    var data = new byte[90];
                    new Random(seed).NextBytes(data);
                    file.Position = at;
                    file.Write(data);
                }
    }

    [Fact]
    public void ADatabaseHoldsWhatItsCopyWouldThroughEveryChange()
    {
        Add("a");
        Add("aaa");
        Add("another", keep: false);
        Both(game => Paint(game, 1));
        Both(game => Paint(game, 2));
        Add("another");
        // The mods' data is what was added, and what each time is written anew: the block table and the index.
        Assert.All(Gta6LooseFile.Changed(Mods(direct)), x => Assert.InRange(x.Changed, 1, 40000));
        Assert.Equal(4, Gta6LooseFile.Changed(Mods(direct)).Count);

        Restore();
        Assert.Empty(AsThePluginReads(direct));
        Assert.Empty(Directory.GetFiles(Path.Combine(Mods(direct), Gta6LooseFile.PieceFolder)));
        Add("a");
    }

    [Fact]
    public void WhatWasWrittenOverInPlaceStaysWithoutTheAddedTextures()
    {
        Both(game =>
        {
            foreach (string database in Databases)
            {
                string copy = Gta6ModsArchive.ReadyTextures(game, Mods(game), database);
                using var file = Gta6LooseFile.OpenWrite(copy);
                file.Position = 20000;
                file.Write(new byte[100]);
            }
        });
        Add("a");
        Both(game =>
        {
            foreach (string database in Databases)
                Gta6LooseFile.Delete(Path.Combine(Mods(game), Backup(database)));
            var log = new List<string>();
            Gta6TextureBackups.Recover(game, Mods(game), log, Gta6TextureBackups.All);
            Assert.Equal(4, log.Count);
        });
        Restore();
        Assert.Equal(4, AsThePluginReads(direct).Count);
        // The game's own bytes put back need no piece.
        Both(game =>
        {
            foreach (string database in Databases)
                using (var file = Gta6LooseFile.OpenWrite(Path.Combine(Mods(game), database)))
                {
                    file.Position = 20000;
                    file.Write(File.ReadAllBytes(Path.Combine(game, database)).AsSpan(20000, 100));
                }
            foreach (string database in Databases)
                Gta6LooseFile.Delete(Path.Combine(Mods(game), Backup(database)));
            Gta6LooseFile.Collect(Mods(game));
        });
        Assert.Empty(AsThePluginReads(direct));
        Assert.Empty(Directory.GetFiles(Path.Combine(Mods(direct), Gta6LooseFile.PieceFolder)));
    }

    [Fact]
    public void OnlyLegacyCopiesNeedRoomAndTheyAreUsedOn()
    {
        string pack = Gta6TextureBackupTests.Pack(folder, "a");
        Assert.Empty(Gta6AddonInstaller.Need(Mods(direct), [pack]).Backups);
        Assert.NotEmpty(Gta6AddonInstaller.Need(Mods(copied), [pack]).Backups);

        string database = Databases.First(), copy = Path.Combine(Mods(copied), database);
        Assert.Equal(copy, Gta6ModsArchive.ReadyTextures(copied, Mods(copied), database));
        Assert.False(Gta6LooseFile.IsDirect(copy));
        File.AppendAllText(copy, "another version's");
        Assert.Contains("another version of the game", Assert.Throws<InvalidOperationException>(() => Gta6ModsArchive.ReadyTextures(copied, Mods(copied), database)).Message);
    }

    // A converted folder holds what the copies did, and goes on as one that never had any.
    [Fact]
    public void ConvertedCopiesHoldTheSameAndAreUsedOnWithoutThem()
    {
        Add("a");
        Both(game => Paint(game, 1));
        Add("aaa");
        // The weapons' pictures, with what the UI's database was before them, and one that has nothing of its own.
        string ui = Gta6WeaponPictures.Database, before = Gta6ModsPaths.TextureBackup(ui, Gta6WeaponPictures.BeforeSuffix), same = ui.Replace("ttdb_ui", "ttdb_other");
        byte[] own = Gta6TextureBackupTests.MadeUp(9), pictures = [.. own], other = [.. own];
        pictures.AsSpan(9000, 50).Fill(1);
        other.AsSpan(70000, 60).Fill(2);
        foreach (var (file, data) in new[] { (Path.Combine(copied, ui), own), (Path.Combine(copied, same), own), (Path.Combine(Mods(copied), ui), pictures),
            (Path.Combine(Mods(copied), before), other), (Path.Combine(Mods(copied), same), own) })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, data);
        }
        Gta6TestLoader.Put(Mods(copied), Path.Combine(folder, "runner"), ModsFolder.NeededLoader.ToString());
        var copies = Gta6LegacyCopies.Find(copied, Mods(copied));
        Assert.Equal((6, 11), (copies.Count, copies.Sum(copy => copy.Files.Count)));

        var log = Gta6LegacyCopies.Convert(copied, Mods(copied), Rpf9SyntheticArchive.Keys);

        Assert.DoesNotContain(Directory.EnumerateFiles(Mods(copied), "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(Mods(copied), file)),
            file => !file.StartsWith(Gta6ModsPaths.Legacy, StringComparison.Ordinal) && (file.EndsWith(".ttpf", StringComparison.Ordinal) || file.Contains(".opensix-before", StringComparison.Ordinal) && !file.EndsWith(".json", StringComparison.Ordinal)));
        Both(_ => { });
        Assert.Equal((pictures, other), (Read(Path.Combine(Mods(copied), ui)), Read(Path.Combine(Mods(copied), before))), (a, b) => a.Item1.SequenceEqual(b.Item1) && a.Item2.SequenceEqual(b.Item2));
        Assert.False(Gta6LooseFile.Exists(Path.Combine(Mods(copied), same)));
        Assert.Single(log, line => line.Contains("nothing of its own", StringComparison.Ordinal));
        Assert.Empty(Gta6LooseFile.Problems(Mods(copied)));
        Assert.Equal(pictures, AsThePluginReads(copied)[ui.Replace('\\', '/')]);
        foreach (var copy in Gta6LegacyCopies.Waiting(Mods(copied)))
            Assert.Equal(new FileInfo(Path.Combine(Mods(copied), Gta6ModsPaths.Legacy, copy.Name)).Length, copy.Length);

        Gta6LegacyCopies.DeleteOld(Mods(copied));
        Gta6WeaponPictures.Restore(Mods(copied));
        Assert.Equal(other, Read(Path.Combine(Mods(copied), ui)));
        Gta6LooseFile.Delete(Path.Combine(Mods(copied), ui));
        Add("another");
        Both(game => Paint(game, 3));
        // (What was written over in the game's own textures is listed since, and would stay.)
        Assert.Equal(Databases.Count(), Gta6TextureEdits.Users(Mods(copied)).Count);
        Gta6TextureEdits.Remove(copied, Mods(copied), Gta6TextureEdits.Users(Mods(copied)));
        Restore();
        Assert.Empty(AsThePluginReads(copied));
        Assert.Empty(Directory.GetFiles(Path.Combine(Mods(copied), Gta6LooseFile.PieceFolder)));
    }

    [Fact]
    public void ATextureCopyOfAnotherVersionOrADamagedOneStays()
    {
        string database = Databases.First(), copy = Path.Combine(Mods(copied), database);
        Gta6TestLoader.Put(Mods(copied), Path.Combine(folder, "runner"), ModsFolder.NeededLoader.ToString());
        byte[] updated = Gta6TextureBackupTests.MadeUp(50, filled: 5);
        File.WriteAllBytes(copy, updated);
        string Stays() => Assert.Single(Gta6LegacyCopies.Convert(copied, Mods(copied), Rpf9SyntheticArchive.Keys), line => line.Contains("stays", StringComparison.Ordinal));

        Assert.EndsWith($"{Path.GetFileName(database)} stays a Legacy copy: it is from another version of the game. To do without it, delete it.", Stays());
        Assert.Equal(updated, File.ReadAllBytes(copy));
        foreach (byte[] damaged in new[] { updated[..^300], updated[..10], [] })
        {
            Gta6LegacyCopies.GoBack(copied, Mods(copied));
            File.WriteAllBytes(copy, damaged);
            Assert.Contains("stays a Legacy copy: it is damaged or incomplete.", Stays());
            Assert.Equal(damaged, File.ReadAllBytes(copy));
        }
        File.WriteAllBytes(copy, updated);

        Gta6LegacyCopies.GoBack(copied, Mods(copied));
        string backup = Path.Combine(Mods(copied), Backup(database));
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        File.Copy(copy, backup);
        new Gta6PackageState { Packages = [new() { Id = "gold", Name = "Gold" }, new() { Id = "other", Name = "Other" }] }.Save(Mods(copied));
        Gta6TextureEdit Edit(string name, string? owner) => new(Gta6TextureEdits.DatabaseOf(name), "0x0000000000000001", "", Owner: owner);
        File.WriteAllText(Path.Combine(Mods(copied), Gta6ModsPaths.TextureEdits),
            Gta6TextureEdits.TextOf([Edit(database, Gta6PackageInstaller.Owner("gold")), Edit(database, null), Edit("x.ttpf", Gta6PackageInstaller.Owner("other"))]));
        Assert.Contains("put in again what has data in it: installed peds and clothes, Gold, your own changes.", Stays());
        Assert.Equal(database, Assert.Single(Gta6LegacyCopies.Find(copied, Mods(copied))).Name.Replace('\\', '/'));
    }

    [Fact]
    public void ACopyThatIsWantedTakesTheChangesOver()
    {
        Add("a");
        string database = Databases.First(path => Gta6LooseFile.IsDirect(Path.Combine(Mods(direct), path))), path = Path.Combine(Mods(direct), database);
        byte[] before = Read(path);

        new ModsFolder(direct).CopyToMods(database);

        Assert.False(Gta6LooseFile.IsDirect(path));
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.DoesNotContain(database, AsThePluginReads(direct).Keys);
    }

    [Fact]
    public void AMovedGameFolderTakesItsChangesAlong()
    {
        Add("a");
        string moved = Path.Combine(folder, "elsewhere", "direct");
        Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
        var before = Databases.SelectMany(database => new[] { database, Backup(database) }).ToDictionary(name => name, name => Read(Path.Combine(Mods(direct), name)));

        Directory.Move(direct, moved);

        Assert.Empty(Gta6LooseFile.Problems(Mods(moved)));
        Assert.All(before, x => Assert.Equal(x.Value, Read(Path.Combine(Mods(moved), x.Key))));
    }

    [Fact]
    public void AGameUpdateAndADamagedPieceAreTold()
    {
        Add("a");
        File.WriteAllBytes(Path.Combine(direct, "packs.rpf"), []);
        string database = Databases.First(), copy = Path.Combine(Mods(direct), database);
        Assert.Equal(Path.GetFullPath(copy), Path.GetFullPath(Gta6ModsArchive.LoadedPath(Path.Combine(direct, database))));
        string piece = Directory.GetFiles(Path.Combine(Mods(direct), Gta6LooseFile.PieceFolder))[0];
        byte[] whole = File.ReadAllBytes(piece);
        File.WriteAllBytes(piece, whole[..^1]);
        Assert.Contains("missing or damaged", Assert.Single(Gta6LooseFile.Problems(Mods(direct))));
        File.WriteAllBytes(piece, whole);

        File.AppendAllText(Path.Combine(direct, database), "updated");
        Assert.Equal(Path.Combine(direct, database), Gta6ModsArchive.LoadedPath(Path.Combine(direct, database)));
        Assert.Contains(Gta6LooseFile.Problems(Mods(direct)), problem => problem.Contains("game update"));
        Assert.Contains("game update", Assert.Throws<InvalidDataException>(() => Gta6LooseFile.OpenRead(copy)).Message);
        var log = new List<string>();
        Gta6TextureBackups.Recover(direct, Mods(direct), log, Gta6TextureBackups.All);
        Assert.Single(log);
        Assert.False(Gta6LooseFile.Exists(copy));
        using var pack = Gta6ModelPack.Open(Gta6TextureBackupTests.Pack(folder, "a"));
        var installed = pack.Manifest.Textures.Select(texture => Rpf9Names.Hash($"a__{texture.Name}")).ToHashSet();
        Assert.Contains("none of the textures", Gta6TextureRoom.WhyRebuild(Mods(direct), installed, new HashSet<ulong>(), new HashSet<ulong>()));
        Gta6AddonInstaller.AddTextures(direct, Mods(direct), [pack], [], default);
        Assert.Empty(Gta6LooseFile.Problems(Mods(direct)));
        Assert.Equal(1, Gta6TexturePack.BlocksAdded(Path.Combine(direct, database), copy));
    }
}
