using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Packages;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Imaging;
using OpenSix.Core.Mods;
using static OpenSix.Core.Tests.Rpf9SyntheticArchive;

namespace OpenSix.Core.Tests;

/// <summary>
/// Textures replaced in place (<see cref="Gta6TextureEdits"/>): each owner's is listed, the right one shows, and it stays
/// through all that mods do to the databases until it is taken back.
/// </summary>
[Collection(nameof(Gta6PackageInstaller.RunningRunner))]
public sealed class Gta6TextureEditsTests : IDisposable
{
    const ulong Texture = 0x1234;
    const int Size = 64;
    const string Package = "package:some";

    static readonly Dictionary<string, byte[]> Colours = new() { ["red"] = [20, 30, 220], ["green"] = [30, 210, 40], ["blue"] = [230, 60, 20] };

    readonly string folder = Directory.CreateTempSubdirectory("opensix-textures-").FullName;

    string Game => Path.Combine(folder, "game");
    string Mods => Path.Combine(Game, "mods");
    static string[] Databases => [.. Gta6TextureBackups.All.Select(shard => Gta6TextureEdits.DatabaseOf(Gta6TextureBackups.Database(shard)))];
    static string First => Databases[0];

    public Gta6TextureEditsTests()
    {
        Gta6PackageInstaller.RunningRunner = () => null;
        Directory.CreateDirectory(Mods);
        foreach (int shard in Gta6TextureBackups.All)
            MakeDatabase(Databases[shard], Gta6TextureBackupTests.MadeUp(shard, picture: shard));
    }

    public void Dispose()
    {
        Gta6PackageInstaller.RunningRunner = ModsFolder.FindRunningRunner;
        Directory.Delete(folder, recursive: true);
    }

    void MakeDatabase(string database, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Game, database))!);
        File.WriteAllBytes(Path.Combine(Game, database), data);
    }

    // Legacy copies of every database, as OpenSix before 0.10 made them.
    void MakeCopies()
    {
        foreach (string database in Databases)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Mods, database))!);
            File.Copy(Path.Combine(Game, database), Path.Combine(Mods, database));
        }
    }

    static byte[] Picture(string colour) => [.. Enumerable.Range(0, Size * Size).SelectMany(_ => (byte[])[.. Colours[colour], 255])];

    int[] Replace(string database, string colour, string owner = Gta6ModsEdits.Owner, Rpf9ManifestLayer layer = Rpf9ManifestLayer.Edits, ulong texture = Texture) =>
        Gta6TextureEdits.Replace(Game, Mods, database, texture, Picture(colour), Size, Size, owner, layer);

    int[] ReplaceAsAPackage(string database, string colour) => Replace(database, colour, Package, Rpf9ManifestLayer.Packages);

    string Loaded(string database) => Path.Combine(Mods, database) is var path && Gta6LooseFile.Exists(path) ? path : Path.Combine(Game, database);

    byte[] Read(string database)
    {
        using var file = Gta6LooseFile.OpenRead(Loaded(database));
        var data = new byte[file.Length];
        file.ReadExactly(data);
        return data;
    }

    byte[] Stock(string database) => File.ReadAllBytes(Path.Combine(Game, database));

    // The colour a texture has as the game loads it: one of those above, or its own.
    string? Shown(string database, ulong texture = Texture)
    {
        var pack = Gta6TexturePack.Open(Loaded(database));
        if (pack.Find(texture) is not { } entry)
            return null;
        byte[] pixels = BcDecoder.DecodeToBgra(pack.ReadTexture(entry, "texture", out _));
        return Colours.FirstOrDefault(colour => Enumerable.Range(0, Size * Size).All(i => Enumerable.Range(0, 3).All(c => Math.Abs(pixels[i * 4 + c] - colour.Value[c]) < 8))).Key ?? "its own";
    }

    // Installs only the textures of clothes: one in every database.
    void AddClothes(string name)
    {
        using var pack = Gta6ModelPack.Open(Gta6TextureBackupTests.Pack(folder, name));
        Gta6AddonInstaller.AddTextures(Game, Mods, [pack], [], default);
    }

    void TakeClothesOut()
    {
        foreach (int shard in Gta6TextureBackups.All)
            Gta6TextureBackups.Restore(Game, Mods, Gta6TextureBackups.Database(shard), []);
        Gta6TextureEdits.Collect(Mods);
    }

    void RemoveAll() => Assert.Empty(Gta6TextureEdits.Remove(Game, Mods, Gta6TextureEdits.Load(Mods)));

    void AssertNothingLeft()
    {
        Assert.All(Databases, database => Assert.Equal(Stock(database), Read(database)));
        Assert.All(Databases, database => Assert.False(Gta6LooseFile.Exists(Path.Combine(Mods, database))));
        Assert.Empty(Gta6TextureEdits.Load(Mods));
        Assert.False(File.Exists(Path.Combine(Mods, Gta6ModsPaths.TextureEdits)));
        foreach (string data in new[] { Gta6ModsPaths.TextureEditData, Gta6LooseFile.PieceFolder })
            Assert.True(!Directory.Exists(Path.Combine(Mods, data)) || Directory.GetFiles(Path.Combine(Mods, data)).Length == 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADatabaseIsListedAndShownAsTheGameLoadsIt(bool copied)
    {
        File.WriteAllBytes(Path.Combine(Game, "packs.rpf"), []);
        if (copied)
            MakeCopies();
        string own = Path.Combine(Game, First), changed = Path.Combine(Mods, First), listed = copied ? changed : own;
        string Shown(bool withMods) => new Gta6TextureDatabase(Game, withMods).Find(Texture)!.Value.Pack.Path;
        Assert.Null(Gta6TextureEdits.IsChangedByUser(listed));
        Assert.Equal(listed, Shown(withMods: true));

        ReplaceAsAPackage(First, "blue");
        Assert.Equal(copied ? null : false, Gta6TextureEdits.IsChangedByUser(listed));
        Replace(First, "red");
        Assert.True(Gta6TextureEdits.IsChangedByUser(listed));
        Assert.Equal(copied ? null : true, Gta6TextureEdits.IsChangedByUser(own));
        Assert.Null(Gta6TextureEdits.IsChangedByUser(Path.Combine(Game, Databases[1])));
        Assert.Equal((changed, own), (Shown(withMods: true), Shown(withMods: false)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ATextureIsReplacedListedAndTakenBack(bool copied)
    {
        if (copied)
            MakeCopies();
        byte[] stock = Stock(First);

        Replace("data/ttdb/peds/ttdb_peds_0_3.ttpf", "red");

        Assert.Equal("red", Shown(First));
        Assert.Equal(copied, File.Exists(Path.Combine(Mods, First)));
        Assert.Equal(stock, Stock(First));
        Assert.Equal(stock.Length, Read(First).Length);
        var edit = Assert.Single(Gta6TextureEdits.Users(Mods));
        Assert.Equal((First, "0x0000000000001234", Texture, null, null, null), (edit.Database, edit.Texture, edit.Hash, edit.Owner, edit.Layer, edit.Before));
        Assert.Equal(Picture("red"), PngCodec.Read(File.ReadAllBytes(Path.Combine(Mods, edit.Image!))).Bgra);
        Assert.InRange(edit.Made!.Value, DateTime.Now.AddMinutes(-5), DateTime.Now);

        // Again, and another one.
        Replace(First, "green");
        Replace(Databases[1], "blue");
        Assert.Equal(["green", "blue", "its own", "its own"], Databases.Select(database => Shown(database)));
        Assert.Equal(2, Gta6TextureEdits.Load(Mods).Count);
        Assert.Equal(4, Directory.GetFiles(Path.Combine(Mods, Gta6ModsPaths.TextureEditData)).Length);

        Gta6TextureEdits.Remove(Game, Mods, Gta6TextureEdits.Users(Mods).First(change => change.Database == First));
        Assert.Equal(["its own", "blue"], Databases.Take(2).Select(database => Shown(database)));
        RemoveAll();
        foreach (string database in Databases.Skip(2))
            Gta6LooseFile.Delete(Path.Combine(Mods, database));
        AssertNothingLeft();
        Assert.False(copied && Directory.Exists(Path.Combine(Mods, "data", "ttdb", "peds")) && Directory.GetFiles(Path.Combine(Mods, "data", "ttdb", "peds")).Length > 0);
    }

    // It has the files that the changed parts lie in open for as long as it runs.
    [Fact]
    public void OneIsTakenBackAndReplacedAgainWhileTheGameRuns()
    {
        Replace(First, "red");
        string[] pieces = Directory.GetFiles(Path.Combine(Mods, Gta6LooseFile.PieceFolder));
        var open = pieces.Select(piece => File.Open(piece, FileMode.Open, FileAccess.Read, FileShare.Read)).ToList();

        Gta6TextureEdits.Remove(Game, Mods, Assert.Single(Gta6TextureEdits.Users(Mods)));
        Assert.Equal("its own", Shown(First));
        Replace(First, "red");
        Assert.Equal("red", Shown(First));
        Assert.Equal(pieces, Directory.GetFiles(Path.Combine(Mods, Gta6LooseFile.PieceFolder)));

        open.ForEach(piece => piece.Dispose());
        RemoveAll();
        AssertNothingLeft();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheUsersTextureShowsOverAModsAndTheModsOnceItIsTakenBack(bool usersFirst)
    {
        ReplaceAsAPackage(First, "red");
        byte[] mods = Read(First);
        Gta6TextureEdits.RemoveOwner(Game, Mods, Package);
        AssertNothingLeft();

        if (usersFirst)
            Replace(First, "green");
        ReplaceAsAPackage(First, "red");
        if (!usersFirst)
            Replace(First, "green");

        Assert.Equal("green", Shown(First));
        Assert.Equal(new HashSet<string> { Gta6ModsEdits.Owner, Package }, Gta6TextureEdits.Owners(Mods));
        // (A mod has its picture itself.)
        Assert.Equal(1, Gta6TextureEdits.Load(Mods).Count(edit => edit.Image != null));
        // Two mods: the later one's.
        Replace(First, "blue", "package:other", Rpf9ManifestLayer.Packages);
        Assert.Equal("green", Shown(First));

        Gta6TextureEdits.Remove(Game, Mods, Gta6TextureEdits.Users(Mods));
        Assert.Equal("blue", Shown(First));
        Gta6TextureEdits.RemoveOwner(Game, Mods, "package:other");
        Assert.Equal(mods, Read(First));
        Gta6TextureEdits.RemoveOwner(Game, Mods, Package);
        AssertNothingLeft();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReplacedTexturesStayWhenClothesComeAndGo(bool copied)
    {
        if (copied)
            MakeCopies();
        foreach (string database in Databases)
            Replace(database, "red");
        ReplaceAsAPackage(First, "blue");

        AddClothes("a");
        Assert.All(Databases, database => Assert.Equal("red", Shown(database)));
        Assert.All(Databases, database => Assert.Equal(2, Gta6TexturePack.Open(Loaded(database)).Hashes.Count));
        // Beside them, and through more of them.
        foreach (string database in Databases.Skip(1))
            Replace(database, "green");
        AddClothes("another");
        Assert.Equal(["red", "green", "green", "green"], Databases.Select(database => Shown(database)));
        // Without what the databases were before the clothes, which is made again.
        Directory.Delete(Path.Combine(Mods, Gta6ModsPaths.Backups), recursive: true);
        Gta6LooseFile.Collect(Mods);
        Gta6TextureBackups.Recover(Game, Mods, [], Gta6TextureBackups.All);
        TakeClothesOut();

        Assert.Equal(["red", "green", "green", "green"], Databases.Select(database => Shown(database)));
        Assert.All(Databases, database => Assert.Equal(Stock(database).Length, Read(database).Length));
        Gta6TextureEdits.Remove(Game, Mods, Gta6TextureEdits.Users(Mods));
        Assert.Equal(["blue", "its own", "its own", "its own"], Databases.Select(database => Shown(database)));
        Gta6TextureEdits.RemoveOwner(Game, Mods, Package);
        Assert.All(Databases, database => Assert.Equal(Stock(database), Read(database)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ATextureThatWasTakenBackDoesNotComeWithTheNextClothes(bool copied)
    {
        if (copied)
            MakeCopies();
        Replace(First, "red");
        ReplaceAsAPackage(Databases[1], "blue");
        AddClothes("a");

        RemoveAll();
        Assert.Equal(["its own", "its own"], Databases.Take(2).Select(database => Shown(database)));
        TakeClothesOut();
        Assert.All(Databases, database => Assert.Equal(Stock(database), Read(database)));
        AddClothes("another");
        Assert.Equal(["its own", "its own"], Databases.Take(2).Select(database => Shown(database)));
    }

    // What clothes bring can be replaced too. It waits while they are out.
    [Fact]
    public void ATextureThatAModAddedIsReplacedWhereverThatIs()
    {
        AddClothes("a");
        byte[] before = Read(First);
        ulong added = Gta6TexturePack.Open(Loaded(First)).Hashes.Single(hash => hash != Texture);
        Replace(First, "red", texture: added);
        Assert.Equal(("red", "its own"), (Shown(First, added), Shown(First)));
        Assert.NotNull(Gta6TextureEdits.Load(Mods).Single().Before);
        // The clothes' own again.
        RemoveAll();
        Assert.Equal(before, Read(First));

        Replace(First, "red", texture: added);
        ReplaceAsAPackage(First, "blue");
        TakeClothesOut();
        Assert.Equal((null, "blue"), (Shown(First, added), Shown(First)));
        Assert.Equal(2, Gta6TextureEdits.Load(Mods).Count);
        AddClothes("another");
        Assert.Null(Shown(First, added));
        AddClothes("a");
        Assert.Equal(("red", "blue"), (Shown(First, added), Shown(First)));

        TakeClothesOut();
        AddClothes("a");
        RemoveAll();
        Assert.Equal(before, Read(First));
    }

    [Fact]
    public void OneThatCantBeWrittenChangesNothing()
    {
        // (A black texture takes hardly any room, and gives a picture none.)
        MakeDatabase(First, Gta6TextureBackupTests.MadeUp(1));
        var picture = new byte[Size * Size * 4];
        new Random(1).NextBytes(picture);
        Assert.Throws<Gta6TextureDoesNotFitException>(() => Gta6TextureEdits.Replace(Game, Mods, First, Texture, picture, Size, Size));
        AssertNothingLeft();
        Assert.Throws<InvalidOperationException>(() => Replace(First, "red", texture: 5));
        AssertNothingLeft();

        // What was replaced before stays.
        Replace(Databases[1], "red");
        ReplaceAsAPackage(Databases[1], "blue");
        byte[] before = Read(Databases[1]);
        string list = File.ReadAllText(Path.Combine(Mods, Gta6ModsPaths.TextureEdits));
        Assert.Throws<NotSupportedException>(() => Gta6TextureEdits.Change<int>(Game, Mods, Databases[1], Texture, path =>
        {
            Gta6TexturePack.ReplaceTexture(path, Texture, Picture("green"), Size, Size);
            throw new NotSupportedException();
        }, null, Package, Rpf9ManifestLayer.Packages));
        Assert.Equal(before, Read(Databases[1]));
        Assert.Equal(list, File.ReadAllText(Path.Combine(Mods, Gta6ModsPaths.TextureEdits)));
        Gta6TextureEdits.Remove(Game, Mods, Gta6TextureEdits.Users(Mods));
        Assert.Equal("blue", Shown(Databases[1]));
    }

    // The pictures' database is put back to what it was before them, and filled again, each time weapons come or go.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReplacedTextureStaysWhenWeaponsBringTheirPictures(bool before)
    {
        string database = Gta6WeaponPictures.Database, backup = Gta6ModsPaths.TextureBackup(Mods, database, Gta6WeaponPictures.BeforeSuffix);
        MakeDatabase(database, Gta6TextureBackupTests.MadeUp(9, picture: 9));
        if (before)
            Replace(database, "red");
        string path = Gta6ModsArchive.ReadyTextures(Game, Mods, database);
        if (before)
            Gta6LooseFile.Copy(path, backup);
        else
            File.WriteAllBytes(backup, []);
        Gta6TexturePack.AddTextures(path, [(77, Picture("blue"), Size, Size)]);
        Replace(database, "green");
        Assert.Equal(("green", "blue"), (Shown(database), Shown(database, 77)));

        Rebuild();
        Assert.Equal(("green", null), (Shown(database), Shown(database, 77)));
        Rebuild();
        Assert.Equal("green", Shown(database));
        RemoveAll();
        Rebuild();
        Assert.Equal(Stock(database), Read(database));

        void Rebuild() => Gta6WeaponPort.RebuildPictures(Game, Mods, Rpf9SyntheticArchive.Keys, new Gta6WeaponAddonState(), [], []);
    }

    // Before 0.10 an imported ped and packages noted their textures in lists of their own, and nothing noted the user's.
    [Fact]
    public void WhatAnOlderOpenSixNotedIsTakenOver()
    {
        MakeCopies();
        string[] hashes = [.. Databases.Select((database, i) =>
        {
            string path = Path.Combine(Mods, database);
            Gta6TexturePack.ReplaceTexture(path, Texture, Picture(i == 3 ? "green" : "red"), Size, Size);
            var (offset, length) = Gta6TexturePack.Open(path).StoredRange(Texture);
            return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path).AsSpan((int)offset, (int)length)));
        })];
        File.WriteAllBytes(Path.Combine(Game, "packs.rpf"), Gta6PackageUndoTests.TwoFiles());
        const string id = "11111111-2222-3333-4444-555555555555";
        new Gta6ImportManifest
        {
            Slots =
            [
                new("packs.rpf", 10, 20, "metapeds_t/a.zdd"), new(Gta6ImportManifest.Normalize(Databases[0]), 1000, 20, "face texture 0x0000000000001234"),
                new(Gta6ImportManifest.Normalize(Databases[0]), 2000, 20, "face texture 0x0000000000001234"), new(Gta6ImportManifest.Normalize(Databases[1]), 1000, 20, "addon albedo 0x0000000000001234"),
                new("data/ttdb/gone.ttpf", 1000, 20, "iris texture 0x0000000000001234"),
            ],
        }.Save(Mods);
        string Record(int database, string hash) => $$"""{ "type": "texture", "name": "0x0000000000001234", "file": {{System.Text.Json.JsonSerializer.Serialize(Databases[database])}}, "offset": 1000, "backup": "opensix\\backups\\packages\\{{id}}\\0.bin", "sha256": "{{hash}}" }""";
        File.WriteAllText(Path.Combine(Mods, Gta6ModsPaths.PackageState), $$"""
            { "packages": [ { "id": "{{id}}", "name": "Some", "version": "1", "author": "", "installed": "2026-12-20T00:00:00", "file": "", "items": ["a", "b"], "complete": true,
              "records": [ {{Record(2, hashes[2])}}, {{Record(3, hashes[2])}} ] } ] }
            """);
        string kept = Path.Combine(Mods, Gta6ModsPaths.Backups, "packages", id, "0.bin"), shift = Gta6ModsPaths.TextureBackup(Mods, First, ".opensix-addons");
        foreach (string old in new[] { kept, shift })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(old)!);
            File.WriteAllText(old, "0 0");
        }

        Gta6ModsLayout.Prepare(Mods);

        string owner = "package:" + id;
        Assert.Equal([(Databases[0], Gta6PedImporter.Owner), (Databases[1], Gta6AddonParts.PaintOwner), (Databases[2], owner), (Databases[3], Gta6ModsEdits.LegacyOwner)],
            Gta6TextureEdits.Load(Mods).Select(edit => (edit.Database, edit.Owner!)));
        Assert.All(Gta6TextureEdits.Load(Mods), edit => Assert.NotNull(edit.Original));
        Assert.Equal("packs.rpf", Assert.Single(Gta6ImportManifest.Load(Mods).Slots).File);
        Assert.False(File.Exists(kept));
        Assert.False(File.Exists(shift));
        Assert.All(Databases.Take(3), database => Assert.Equal("red", Shown(database)));
        // Once only.
        string[] lists = [.. new[] { Gta6ModsPaths.TextureEdits, Gta6ModsPaths.PackageState, Gta6ModsPaths.PedImport }.Select(name => File.ReadAllText(Path.Combine(Mods, name)))];
        Gta6ModsLayout.Prepare(Mods);
        Assert.Equal(lists, new[] { Gta6ModsPaths.TextureEdits, Gta6ModsPaths.PackageState, Gta6ModsPaths.PedImport }.Select(name => File.ReadAllText(Path.Combine(Mods, name))));

        // The one that the user changed since stays when the package goes.
        var log = Gta6PackageInstaller.Uninstall(id, Game, Mods, null);
        Assert.Contains(log, line => line.StartsWith($"Texture 0x0000000000001234 of {Databases[3]} was changed since", StringComparison.Ordinal));
        Assert.Equal(["red", "red", "its own", "green"], Databases.Select(database => Shown(database)));
        Assert.Equal(Databases[3], Assert.Single(Gta6TextureEdits.Users(Mods)).Database);
        RemoveAll();
        AssertNothingLeft();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AConvertedCopysTexturesAreListed(bool clothes)
    {
        MakeCopies();
        if (clothes)
            AddClothes("a");
        Gta6TexturePack.ReplaceTexture(Path.Combine(Mods, Databases[0]), Texture, Picture("red"), Size, Size);
        Replace(Databases[1], "green");
        var before = Databases.ToDictionary(database => database, Read);

        var log = Gta6LegacyCopies.Convert(Game, Mods, Rpf9SyntheticArchive.Keys);

        Assert.All(before, x => Assert.Equal(x.Value, Read(x.Key)));
        Assert.All(Databases, database => Assert.False(File.Exists(Path.Combine(Mods, database))));
        Assert.Contains($"{Databases[0]}: 1 texture(s) were changed inside the copy, and stay changed: 0x0000000000001234.", log);
        Assert.Equal([(Databases[1], null), (Databases[0], Gta6ModsEdits.LegacyOwner)], Gta6TextureEdits.Users(Mods).Select(edit => (edit.Database, edit.Owner)));
        Gta6LegacyCopies.GoBack(Game, Mods);
        Assert.Single(Gta6TextureEdits.Users(Mods));
        Assert.All(before, x => Assert.Equal(x.Value, File.ReadAllBytes(Path.Combine(Mods, x.Key))));

        Gta6LegacyCopies.Convert(Game, Mods, Rpf9SyntheticArchive.Keys);
        RemoveAll();
        Assert.Equal(["its own", "its own"], Databases.Take(2).Select(database => Shown(database)));
        if (!clothes)
            Assert.All(Databases, database => Assert.Equal(Stock(database), Read(database)));
    }

    // An older OpenSix makes copies of the databases, and knows nothing of what is changed without them.
    [Fact]
    public void WhatCopiesWerePutOverWaitsOnceTheyAreConverted()
    {
        AddClothes("a");
        Replace(Databases[0], "red");
        Replace(Databases[1], "red");
        ReplaceAsAPackage(Databases[2], "red");
        var before = Databases.ToDictionary(database => database, Read);
        string list = File.ReadAllText(Path.Combine(Mods, Gta6ModsPaths.TextureEdits));
        MakeCopies();
        Gta6TexturePack.ReplaceTexture(Path.Combine(Mods, Databases[1]), Texture, Picture("green"), Size, Size);
        Assert.StartsWith(Databases[0] + ", ", Assert.Throws<InvalidOperationException>(() => Replace(Databases[3], "blue")).Message, StringComparison.Ordinal);

        var log = Gta6LegacyCopies.Convert(Game, Mods, Rpf9SyntheticArchive.Keys);

        Assert.Equal(["its own", "green", "its own", "its own"], Databases.Take(4).Select(database => Shown(database)));
        Assert.Equal([(Databases[0], null, true), (Databases[1], null, true), (Databases[2], Package, true), (Databases[1], Gta6ModsEdits.LegacyOwner, false)],
            Gta6TextureEdits.Load(Mods).Select(edit => (edit.Database, edit.Owner, edit.Waits)));
        Assert.All(Databases.Take(3), database => Assert.Contains($"{database}: 1 texture(s) that were changed before aren't in the copy, and wait to be put in again: 0x0000000000001234.", log));
        Assert.All(Databases, database => Assert.Contains($"{database}: textures that mods had added before aren't in the copy. Install one of those mods again, which brings back all of its kind.", log));
        Gta6LegacyCopies.GoBack(Game, Mods);
        Assert.Equal(list, File.ReadAllText(Path.Combine(Mods, Gta6ModsPaths.TextureEdits)));
        foreach (string database in Databases)
            File.Delete(Path.Combine(Mods, database));
        Assert.All(before, x => Assert.Equal(x.Value, Read(x.Key)));

        // All of it comes back as the log says.
        MakeCopies();
        Gta6LegacyCopies.Convert(Game, Mods, Rpf9SyntheticArchive.Keys);
        Assert.Equal(3, Gta6GameUpdate.PutBack(Game, Mods, Rpf9SyntheticArchive.Keys).Textures.Count);
        Assert.Equal(["red", "red", "red", "its own"], Databases.Take(4).Select(database => Shown(database)));
        AddClothes("a");
        Assert.All(before, x => Assert.Equal(x.Value, Read(x.Key)));
    }

    [Fact]
    public void ThereIsNoGoingBackToADatabaseOfAnotherVersion()
    {
        MakeCopies();
        Replace(First, "red");
        Gta6LegacyCopies.Convert(Game, Mods, Rpf9SyntheticArchive.Keys);
        byte[] stock = Stock(Databases[1]);
        MakeDatabase(Databases[1], Gta6TextureBackupTests.MadeUp(30, filled: 50));

        Assert.Contains(Databases[1], Assert.Throws<InvalidOperationException>(() => Gta6LegacyCopies.GoBack(Game, Mods)).Message);

        MakeDatabase(Databases[1], stock);
        Gta6LegacyCopies.GoBack(Game, Mods);
        Assert.All(Databases, database => Assert.True(File.Exists(Path.Combine(Mods, database))));
    }

    void Update(int database, bool changed = true) =>
        MakeDatabase(Databases[database], Gta6TextureBackupTests.MadeUp(20 + database, picture: changed ? 20 + database : database, filled: 50));

    // Clothes have textures in some of the databases only, and once the last are out in none.
    [Fact]
    public void OnesOwnTexturesComeBackWithWhateverIsDoneToTheDatabases()
    {
        foreach (string database in Databases.Skip(1))
            Replace(database, "red");
        for (int i = 0; i < Databases.Length; i++)
            Update(i);
        var log = new List<string>();

        Gta6TextureBackups.Recover(Game, Mods, log, 0);

        Assert.Equal(["its own", "red", "red", "red"], Databases.Select(database => Shown(database)));
        Assert.Equal((3, 0), (log.Count, Gta6GameUpdate.Waiting(Mods)));
        RemoveAll();
        AssertNothingLeft();
    }

    // Stopped once the old version's changes are gone, and once some are in the new one.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnesThatWaitDoSoUntilTheyAreInAgain(bool begun)
    {
        Replace(First, "red");
        ReplaceAsAPackage(Databases[1], "green");
        Update(0);
        Update(1, changed: false);
        Assert.Equal(1, Gta6GameUpdate.Waiting(Mods));

        foreach (string database in Databases.Take(2))
        {
            Assert.True(Gta6TextureBackups.DropOutdated(Mods, database));
            if (begun)
                Gta6LooseFile.Begin(Mods, database, Path.Combine(Game, database));
        }

        Assert.Equal((1, 1), (Gta6GameUpdate.Waiting(Mods), Gta6GameUpdate.ModsOut(Game, Mods, Keys).Names.Count));
        var (putIn, log) = Gta6TextureEdits.Renew(Game, Mods);
        Assert.Equal((2, 0), (putIn.Count, log.Count));
        Assert.Equal(["red", "green"], Databases.Take(2).Select(database => Shown(database)));
        Assert.Equal((0, 0), (Gta6GameUpdate.Waiting(Mods), Gta6GameUpdate.ModsOut(Game, Mods, Keys).Names.Count));
    }

    [Fact]
    public void OnesInADeletedCopyWaitToGoInAgain()
    {
        MakeCopies();
        Replace(First, "red");
        ReplaceAsAPackage(Databases[1], "green");
        foreach (string database in Databases)
            File.Delete(Path.Combine(Mods, database));

        Assert.Equal((1, 1), (Gta6GameUpdate.Waiting(Mods), Gta6GameUpdate.ModsOut(Game, Mods, Keys).Names.Count));
        Assert.DoesNotContain(Gta6TextureEdits.Load(Mods), edit => edit.Waits);
        // A new one takes the place of the user's, and leaves the package's waiting.
        Replace(First, "blue");
        Assert.Equal((0, 1), (Gta6GameUpdate.Waiting(Mods), Gta6GameUpdate.ModsOut(Game, Mods, Keys).Names.Count));

        Assert.Single(Gta6GameUpdate.PutBack(Game, Mods, Keys).Textures);

        Assert.Equal(["blue", "green"], Databases.Take(2).Select(database => Shown(database)));
        Assert.Empty(Gta6GameUpdate.ModsOut(Game, Mods, Keys).Names);
        RemoveAll();
        AssertNothingLeft();
    }

    // One texture is the same in the new version, one isn't, and of a mod's no picture is kept.
    [Fact]
    public void AfterAGameUpdateTheTexturesGoInAgain()
    {
        foreach (string database in Databases)
            Replace(database, "red");
        ReplaceAsAPackage(Databases[2], "blue");
        Gta6TextureEdits.Remove(Game, Mods, Gta6TextureEdits.Users(Mods).Where(edit => edit.Database == Databases[2]).ToList());
        AddClothes("a");
        string state = Path.Combine(Mods, Gta6AddonInstaller.StateFile);
        Directory.CreateDirectory(Path.GetDirectoryName(state)!);
        File.WriteAllText(state, JsonSerializer.Serialize(new Gta6AddonState { Packs = [new("a", "", "a.o6ped")] }, Gta6PortOptions.Json));
        for (int i = 0; i < Databases.Length; i++)
            Update(i, changed: i > 0);
        Assert.All(Databases, database => Assert.True(Gta6LooseFile.IsOutdated(Path.Combine(Mods, database))));

        var (putIn, log) = Gta6TextureEdits.Renew(Game, Mods);

        Assert.Equal(["red", "red", "its own", "red"], Databases.Select(database => Shown(database)));
        Assert.Equal([Databases[0], Databases[1], Databases[3]], putIn.Select(edit => edit.Database));
        Assert.Contains("Install that again.", Assert.Single(log));
        Assert.Equal(4, Gta6TextureEdits.Load(Mods).Count);
        Assert.Empty(Gta6LooseFile.Problems(Mods));
        // The mod's is out until that is installed again, and so are the clothes' textures.
        Assert.Equal((0, 2), (Gta6GameUpdate.Waiting(Mods), Gta6GameUpdate.ModsOut(Game, Mods, Keys).Names.Count));
        AddClothes("a");
        ReplaceAsAPackage(Databases[2], "green");
        Assert.Equal((0, 0), (Gta6GameUpdate.Waiting(Mods), Gta6GameUpdate.ModsOut(Game, Mods, Keys).Names.Count));
        Assert.Equal(["red", "red", "green", "red"], Databases.Select(database => Shown(database)));
        TakeClothesOut();
        RemoveAll();
        Assert.All(Databases, database => Assert.Equal(Stock(database), Read(database)));
    }

    // Its table tells a version from another of the same size: while everything lies where it did, the changes stay in.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADatabaseCanBeAnotherAtTheSameSize(bool isMoved)
    {
        Replace(First, "red");
        byte[] updated = Stock(First);
        const int inABlock = 5000;
        updated[isMoved ? 16 + BinaryPrimitives.ReadInt32LittleEndian(updated.AsSpan(4)) * 8 - 1 : inABlock] ^= 1;
        MakeDatabase(First, updated);

        Assert.Equal((isMoved ? 1 : 0, isMoved), (Gta6GameUpdate.Waiting(Mods), Gta6LooseFile.IsOutdated(Path.Combine(Mods, First))));

        Gta6TextureEdits.Renew(Game, Mods);

        Assert.Equal((0, "red"), (Gta6GameUpdate.Waiting(Mods), Shown(First)));
        Assert.Contains(updated.AsSpan(inABlock - 100, 200).ToArray(), Read(First));
        RemoveAll();
        Assert.Equal(updated, Read(First));
    }

    [Fact]
    public void AfterAGameUpdateWhatAModAddedWaitsForThatMod()
    {
        AddClothes("a");
        ulong added = Gta6TexturePack.Open(Loaded(First)).Hashes.Single(hash => hash != Texture);
        Replace(First, "red", texture: added);
        Update(0);

        Assert.Contains("comes back with that", Assert.Single(Gta6TextureEdits.Renew(Game, Mods).Log));

        Assert.Equal((null, 1), (Shown(First, added), Gta6GameUpdate.Waiting(Mods)));
        AddClothes("a");
        Assert.Equal(("red", 0), (Shown(First, added), Gta6GameUpdate.Waiting(Mods)));
    }

    [Fact]
    public void OneThatTheGameNoLongerHasWaitsUntilItIsTakenBack()
    {
        Replace(First, "red");
        // (The name of its only texture.)
        byte[] other = Gta6TextureBackupTests.MadeUp(20, filled: 50);
        BinaryPrimitives.WriteUInt64LittleEndian(other.AsSpan(512 + 32), Texture + 1);
        MakeDatabase(First, other);

        var (putIn, log) = Gta6TextureEdits.Renew(Game, Mods);

        Assert.Empty(putIn);
        Assert.Contains("no such texture any more", Assert.Single(log));
        Assert.Equal(1, Gta6GameUpdate.Waiting(Mods));
        RemoveAll();
        AssertNothingLeft();
    }

    [Fact]
    public void OneThatNoLongerFitsIsInNobodysWay()
    {
        ReplaceAsAPackage(First, "red");
        Update(0);
        Gta6TextureEdits.Renew(Game, Mods);
        Assert.Equal(("its own", 1), (Shown(First), Gta6GameUpdate.ModsOut(Game, Mods, Keys).Names.Count));

        Replace(First, "green", "another", Rpf9ManifestLayer.Base);

        Assert.Equal(("green", 1), (Shown(First), Gta6GameUpdate.ModsOut(Game, Mods, Keys).Names.Count));
        Assert.Equal("another", Gta6TextureEdits.ChangedBy(Mods, First, Texture));
        ReplaceAsAPackage(First, "blue");
        Assert.Equal(("blue", 0), (Shown(First), Gta6GameUpdate.ModsOut(Game, Mods, Keys).Names.Count));
    }

    // It would be listed among mods' textures that nothing uses otherwise.
    [Fact]
    public void WithTheLastOneThatWaitsItsDatabaseGoes()
    {
        Replace(First, "red");
        Update(0);

        RemoveAll();

        AssertNothingLeft();
        Assert.Empty(Gta6LooseFile.Problems(Mods));
    }

    [Fact]
    public void WeaponsHaveNoPicturesInAnotherVersionsDatabase()
    {
        MakeDatabase(Gta6WeaponPictures.Database, Gta6TextureBackupTests.MadeUp(5, picture: 5));
        Replace(Gta6WeaponPictures.Database, "red");
        Assert.Equal([Texture], Gta6WeaponPictures.Installed(Mods));

        MakeDatabase(Gta6WeaponPictures.Database, Gta6TextureBackupTests.MadeUp(25, filled: 50));

        Assert.Empty(Gta6WeaponPictures.Installed(Mods));
    }

    [Fact]
    public void ACopyThatCantBeMadeLeavesTheChangesInTheGame()
    {
        Replace(First, "red");
        string copy = Path.Combine(Mods, First);
        Directory.CreateDirectory(copy);

        Assert.ThrowsAny<Exception>(() => new ModsFolder(Game).CopyToMods(First));

        Assert.Equal("red", Shown(First));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(copy)!));
        Directory.Delete(copy);
        new ModsFolder(Game).CopyToMods(First);
        Assert.True(File.Exists(copy));
        Assert.Equal("red", Shown(First));
    }
}
