using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Mods;
using static OpenSix.Core.Tests.Rpf9SyntheticArchive;

namespace OpenSix.Core.Tests;

/// <summary>Mods and the user's changes in a game that was updated since (<see cref="Gta6GameUpdate"/>).</summary>
public sealed class Gta6GameUpdateTests : Gta6MadeUpGame
{
    const string Both = "package:both", Sounds = "package:sounds", Van = "vehicle:van";
    const ulong AudioId = 0xA100000000000007;

    string Audio => Path.Combine(Mods, "audio.rpf");

    public override void Dispose()
    {
        AppDataFolder.Instead.Value = null;
        base.Dispose();
    }

    // Two archives with changes of the user's, of a package in both, of one in the second alone, and of an installed vehicle.
    void MakeChanged(bool inACopy = false)
    {
        MakeGame();
        if (inACopy)
            File.Copy(Path.Combine(Game, "data.rpf"), Archive);
        File.WriteAllBytes(Path.Combine(Game, "audio.rpf"), Build(AudioId, EveryKind("sounds")));
        foreach (string archive in new[] { Archive, Audio })
        {
            Gta6ModsArchive.Ready(Game, Mods, Path.GetFileName(archive), Keys);
            Gta6ModsEdits.Replace(Mods, archive, [0], Data(400, 1), Keys);
            Gta6ModsEdits.Replace(Mods, archive, [1], Data(400, 2), Keys, owner: Both, layer: Rpf9ManifestLayer.Packages);
        }
        Gta6ModsEdits.Replace(Mods, Audio, [2], Data(400, 3), Keys, owner: Sounds, layer: Rpf9ManifestLayer.Packages);
        using var data = Open(Archive, asLoaded: false);
        Rpf9Manifest.Write(Mods, Rpf9ManifestLayer.Vehicles, Van, [Gta6StoredEntry.Of(data, data.Entries[3], Data(700, 4)).AppendTo(Archive, 0).Redirect]);
    }

    string?[] ChangedBy(string archive) => [.. Contents(archive, asLoaded: true).Values.Take(4).Select(file => file.ChangedBy)];

    [Fact]
    public void ModsAreLetGoOnlyWhereTheGameChanged()
    {
        MakeChanged();
        Assert.Equal([Gta6ModsEdits.Owner, Both, null, Van], ChangedBy(Archive));
        Assert.Equal([Gta6ModsEdits.Owner, Both, Sounds, null], ChangedBy(Audio));
        Assert.Empty(Gta6GameUpdate.ModsOut(Game, Mods, Keys).Names);
        Assert.Empty(Gta6ModsLayout.Prepare(Mods));

        MakeGame(version: 2);

        // The mod loader leaves out every list that has something in the other version.
        Assert.Equal([null, null, null, null], ChangedBy(Archive));
        Assert.Equal([null, null, Sounds, null], ChangedBy(Audio));
        Assert.Equal(["installed vehicles", "a mod package"], Gta6GameUpdate.ModsOut(Game, Mods, Keys).Names);
        Assert.Empty(Gta6ModsLayout.PrepareToRead(Mods));
        Assert.Equal([null, null, Sounds, null], ChangedBy(Audio));

        Assert.Equal(
        [
            "data.rpf: the game has another version of it now (an update?). Out of the game until they are installed again: installed vehicles, a mod package.",
            $"data.rpf: the game has another version of it now (an update?). 1 file(s) that you changed wait to be put in again: {Gta6ModsEdits.Users(Mods)[0].Name}.",
        ], Gta6ModsLayout.Prepare(Mods));

        Assert.Equal([null, null, null, null], ChangedBy(Archive));
        Assert.Equal([Gta6ModsEdits.Owner, Both, Sounds, null], ChangedBy(Audio));
        Assert.Equal(["installed vehicles", "a mod package"], Gta6GameUpdate.ModsOut(Game, Mods, Keys).Names);
        Assert.Empty(Rpf9Manifest.Find(Mods, Van)!.Lines);
        Assert.Empty(Rpf9Overlay.Problems(Archive));
        Assert.Empty(Gta6ModsRewind.Validate(Mods, Keys, [Archive, Audio]));
        Assert.Equal(File.ReadAllBytes(Path.Combine(Game, "data.rpf")), ReadAll(Archive));
        Assert.Empty(Gta6ModsLayout.Prepare(Mods));
    }

    // One of the archives has got a copy since from an older OpenSix, which knows nothing of what is changed without one: the one
    // that was updated too, or the other.
    [Theory]
    [InlineData("data.rpf")]
    [InlineData("audio.rpf")]
    public void WhatWasForAnotherVersionStaysOutOfACopyThatIsConverted(string copied)
    {
        const string older = "package:older";
        MakeChanged();
        MakeGame(version: 2);
        string copy = Path.Combine(Mods, copied);
        File.Copy(Path.Combine(Game, copied), copy);
        using (var archive = Open(copy, asLoaded: false))
        {
            string line = Gta6StoredEntry.Of(archive, archive.Entries[3], Data(20000, 5)).AppendTo(copy, 0).Redirect.ToLine();
            File.WriteAllText(Path.Combine(Rpf9Manifest.FolderOf(Mods), Rpf9Manifest.FileName(Rpf9ManifestLayer.Packages, older)), $"# owner {older}\n{line}\n");
        }
        Assert.StartsWith(copied + ": there is a full copy", Assert.Throws<InvalidOperationException>(() => Gta6ModsLayout.Prepare(Mods)).Message, StringComparison.Ordinal);

        var log = Gta6LegacyCopies.Convert(Game, Mods, Keys);

        Assert.StartsWith("data.rpf: the game has another version of it now (an update?). Out of the game until they are installed again: installed vehicles", log[0], StringComparison.Ordinal);
        Assert.Equal([null, null, null, copied == "data.rpf" ? older : null], ChangedBy(Archive));
        Assert.Equal([Gta6ModsEdits.Owner, Both, Sounds, copied == "audio.rpf" ? older : null], ChangedBy(Audio));
        Assert.Empty(Gta6ModsLayout.Prepare(Mods));
        Assert.Empty(Gta6ModsRewind.Validate(Mods, Keys, [Archive, Audio]));
        Assert.Equal(2, Gta6GameUpdate.PutBack(Game, Mods, Keys).Files.PutIn.Count);
        Assert.Equal([Gta6ModsEdits.Owner, Both, null, copied == "data.rpf" ? older : null], ChangedBy(Archive));
        var (data, audio) = (Contents(Archive, asLoaded: true), Contents(Audio, asLoaded: true));
        Assert.Equal(new[] { Data(400, 1), Data(400, 2), Data(400, 1), Data(400, 2), Data(400, 3), Data(20000, 5) }.Select(Convert.ToHexString),
            new[] { data["0"], data["1"], audio["0"], audio["1"], audio["2"], (copied == "data.rpf" ? data : audio)["3"] }.Select(file => file.Data));
    }

    [Fact]
    public void AnInterruptedLetGoIsFinished()
    {
        MakeChanged();
        MakeGame(version: 2);
        string other = Path.Combine(root, "other", "mods");
        foreach (string file in Directory.EnumerateFiles(Mods, "*", SearchOption.AllDirectories))
        {
            string copy = Path.Combine(other, Path.GetRelativePath(Mods, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }
        foreach (string archive in new[] { "data.rpf", "audio.rpf" })
            File.Copy(Path.Combine(Game, archive), Path.Combine(root, "other", archive));

        Gta6ModsEdits.Wait(other);
        Rpf9Manifest.Empty(Rpf9Manifest.Find(other, Van)!, "stopped here");

        Assert.Equal(Gta6ModsLayout.Prepare(Mods), Gta6ModsLayout.Prepare(other));
        Assert.Equal(Files(Mods), Files(other));

        // (But for what the empty list says, and where the game is.)
        static List<(string, string)> Files(string mods) => [.. Directory.EnumerateFiles(mods, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(file => (Path.GetRelativePath(mods, file), file.Contains(@"\direct\", StringComparison.Ordinal) || file.Contains("van", StringComparison.Ordinal) ? "" : Convert.ToHexString(File.ReadAllBytes(file))))];
    }

    // The game's archive with its files elsewhere: others before them, in another order, one of them changed and one gone.
    void MakeUpdated() => File.WriteAllBytes(Path.Combine(Game, "data.rpf"), Build(TopId,
        [Plain("top/new", Data(200000, 1)), Nested("inner", NestedId, [Plain("nested/new", Data(91, 1)), .. EveryKind("nested").Reverse()]),
            .. EveryKind("top").Where(file => file.Path != "top/chunked").Select(file => file.Path == "top/deflated" ? Deflated("top/deflated", Data(3500, 77)) : file).Reverse()], version: 2));

    int[] Find(string path, bool nested = false)
    {
        using var game = Open(Path.Combine(Game, "data.rpf"), asLoaded: false);
        if (!nested)
            return [IndexOf(game, "top/" + path)];
        using var inner = game.OpenNested(game.Entries[IndexOf(game, "inner")]);
        return [IndexOf(game, "inner"), IndexOf(inner, "nested/" + path)];
    }

    [Fact]
    public void ChangedFilesAreFoundByNameAndPutInAgain()
    {
        MakeGame();
        Gta6ModsArchive.Ready(Game, Mods, "data.rpf", Keys);
        (int[] Location, byte[] Data, ulong? Flags)[] own = [(Find("plain"), Data(700, 1), null), (Find("resource", nested: true), Data(0x68000, 2), GrownPages),
            (Find("chunked secret", nested: true), Data(90000, 3), null), (Find("deflated"), Data(800, 4), null), (Find("chunked"), Data(900, 5), null)];
        var made = Gta6ModsEdits.Replace(Mods, Archive, [.. own.Select(file => new Gta6NewContents(file.Location, file.Data, file.Flags))], Keys);
        Assert.Equal(0, Gta6GameUpdate.Waiting(Mods));

        MakeUpdated();
        Assert.Equal(5, Gta6GameUpdate.Waiting(Mods));
        var stock = Contents(Path.Combine(Game, "data.rpf"), asLoaded: false);

        var result = Gta6GameUpdate.PutBack(Game, Mods, Keys).Files;

        Assert.Equal((3, made[3].Path, made[4].Path), (result.PutIn.Count, Assert.Single(result.Changed).Path, Assert.Single(result.Lost).Path));
        Assert.Equal(2, Gta6GameUpdate.Waiting(Mods));
        Dictionary<string, (string, string?)> Expected(params IEnumerable<(int[] Location, byte[] Data)> changed)
        {
            var files = new Dictionary<string, (string, string?)>(stock);
            foreach (var (location, data) in changed)
                files[string.Join(' ', location)] = (Convert.ToHexString(data), Gta6ModsEdits.Owner);
            return files;
        }
        (int[], byte[])[] back = [(Find("plain"), own[0].Data), (Find("resource", nested: true), own[1].Data), (Find("chunked secret", nested: true), own[2].Data)];
        Assert.Equal(Expected(back), Contents(Archive, asLoaded: true));
        Assert.Equal(AsThePluginReads(), ReadAll(Archive));
        Assert.Equal(made.Take(3).Select(edit => (edit.Path, edit.Original, edit.Made)), result.PutIn.Select(edit => (edit.Path, edit.Original, edit.Made)));
        Assert.Equal(5, Directory.GetFiles(Path.Combine(Mods, Gta6ModsEdits.DataFolder)).Length);

        // The one that the update changed too goes in when the user wants that; there is no place for the other.
        result = Gta6GameUpdate.PutBack(Game, Mods, Keys, result.Changed).Files;
        Assert.Equal((1, 0, 1), (result.PutIn.Count, result.Changed.Count, result.Lost.Count));
        Assert.Equal(Expected([.. back, (Find("deflated"), own[3].Data)]), Contents(Archive, asLoaded: true));
        Assert.NotEqual(made[3].Original, result.PutIn[0].Original);
        Gta6ModsEdits.Remove(Mods, [.. Gta6ModsEdits.Users(Mods)]);
        Assert.Equal(stock, Contents(Archive, asLoaded: true));
        Assert.Equal((0, 0), (Gta6GameUpdate.Waiting(Mods), Directory.GetFiles(Path.Combine(Mods, Gta6ModsEdits.DataFolder)).Length));
    }

    // What is left would be read in the new version where it was in the old one.
    [Fact]
    public void OneThatWaitsIsTakenBackAndTheOthersStillWait()
    {
        MakeGame();
        Gta6ModsArchive.Ready(Game, Mods, "data.rpf", Keys);
        Gta6ModsEdits.Replace(Mods, Archive, [.. new[] { "plain", "deflated", "chunked" }.Select((file, i) => new Gta6NewContents(Find(file, nested: true), Data(700 + i, i)))], Keys);
        MakeUpdated();
        var stock = Contents(Path.Combine(Game, "data.rpf"), asLoaded: false);

        Gta6ModsEdits.Remove(Mods, Gta6ModsEdits.Users(Mods)[0]);

        Assert.Empty(Rpf9Manifest.Read(Mods));
        Assert.Equal(stock, Contents(Archive, asLoaded: true));
        Assert.Equal(2, Gta6GameUpdate.Waiting(Mods));
        Assert.Equal(2, Gta6GameUpdate.PutBack(Game, Mods, Keys).Files.PutIn.Count);
        stock[string.Join(' ', Find("deflated", nested: true))] = (Convert.ToHexString(Data(701, 1)), Gta6ModsEdits.Owner);
        stock[string.Join(' ', Find("chunked", nested: true))] = (Convert.ToHexString(Data(702, 2)), Gta6ModsEdits.Owner);
        Assert.Equal(stock, Contents(Archive, asLoaded: true));
    }

    // The mod loader still goes by the lists of what was in it. Somebody may only have it somewhere else for a while.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhatWasInADeletedCopyIsOutUntilItIsPutInAgain(bool isUpdated)
    {
        MakeChanged(inACopy: true);
        const string dev = "own files";
        using (var data = Open(Archive, asLoaded: false))
        using (var nested = data.OpenNested(data.Entries[IndexOf(data, "inner")]))
            Rpf9Manifest.Write(Mods, Rpf9ManifestLayer.Dev, dev, [Instead(data, 5, 4), Instead(nested, 9, 8)]);
        string[] all = ["installed vehicles", "a mod package"];
        void ExpectOut(string[] mods, int own)
        {
            Assert.Equal(mods, Gta6GameUpdate.ModsOut(Game, Mods, Keys).Names);
            Assert.Equal(own, Gta6GameUpdate.Waiting(Mods));
        }
        SortedDictionary<string, string> Files() => new(Directory.EnumerateFiles(Mods, "*", SearchOption.AllDirectories).ToDictionary(file => file, file => Convert.ToHexString(File.ReadAllBytes(file))));
        var before = Files();
        byte[] copy = File.ReadAllBytes(Archive);
        ExpectOut([], 0);

        File.Delete(Archive);
        ExpectOut(all, 1);
        Assert.Empty(Gta6ModsLayout.Prepare(Mods));
        File.WriteAllBytes(Archive, copy);
        ExpectOut([], 0);
        Assert.Equal(before, Files());

        File.Delete(Archive);
        if (isUpdated)
        {
            MakeUpdated();
            // (Where the mods' data was is something of the game's now.)
            Assert.InRange(copy.LongLength, 0, Rpf9Redirect.DataEnd(Path.Combine(Game, "data.rpf")));
        }
        var stock = Contents(Path.Combine(Game, "data.rpf"), asLoaded: false);
        // (The files of the game's own that a list names are elsewhere then, too.)
        ExpectOut(isUpdated ? [all[0], dev, all[1]] : all, 1);

        // The first new change puts them out of its way.
        Gta6ModsEdits.Replace(Mods, Gta6ModsArchive.Ready(Game, Mods, "data.rpf", Keys), Find("stored"), Data(500, 6), Keys);
        Rpf9Manifest.Remove(Mods, dev);
        void Expect(params IEnumerable<(string File, int Length, int Seed, string Owner)> changed)
        {
            var files = new Dictionary<string, (string, string?)>(stock);
            foreach (var (file, length, seed, owner) in changed)
                files[$"{Find(file)[0]}"] = (Convert.ToHexString(Data(length, seed)), owner);
            Assert.Equal(files, Contents(Archive, asLoaded: true));
            Assert.Equal(AsThePluginReads(), ReadAll(Archive));
            Assert.Equal([Gta6ModsEdits.Owner, Both, Sounds, null], ChangedBy(Audio));
            Assert.Empty(Gta6ModsRewind.Validate(Mods, Keys, [Archive, Audio]));
        }
        Expect(("stored", 500, 6, Gta6ModsEdits.Owner));
        ExpectOut(all, 1);

        Assert.Equal(2, Gta6GameUpdate.PutBack(Game, Mods, Keys).Files.PutIn.Count);

        (string, int, int, string)[] back = [("stored", 500, 6, Gta6ModsEdits.Owner), ("plain", 400, 1, Gta6ModsEdits.Owner), ("plain secret", 400, 2, Both)];
        Expect(back);
        ExpectOut(all[..1], 0);
        using (var data = Open(Archive, asLoaded: false))
            Rpf9Manifest.Write(Mods, Rpf9ManifestLayer.Vehicles, Van, [Gta6StoredEntry.Of(data, data.Entries[Find("deflated secret")[0]], Data(700, 4)).AppendTo(Archive, 0).Redirect]);
        Expect([.. back, ("deflated secret", 700, 4, Van)]);
        // (Nor does another copy of the archive that somebody keeps there change that.)
        File.Copy(Path.Combine(Game, "data.rpf"), Path.Combine(Game, "data - before.rpf"));
        ExpectOut([], 0);

        static Rpf9Redirect Instead(Rpf9Archive archive, int file, int other) => archive.RedirectTo(archive.Entries[file]) with { Record = archive.RedirectTo(archive.Entries[other]).Record };
    }

    // Only a file's place and name were noted then, or for one without a name where its data was.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ChangesOfOlderVersionsInADeletedCopyAreFoundAsWell(bool isUpdated)
    {
        MakeGame();
        File.Copy(Path.Combine(Game, "data.rpf"), Archive);
        var made = Gta6ModsEdits.Replace(Mods, Archive, [new(Find("plain"), Data(700, 1)), new(Find("resource", nested: true), Data(0x68000, 2), GrownPages), new(Find("stored", nested: true), Data(800, 3))], Keys);
        string[] names = ["top/plain", "nested/resource", made[2].Name];
        File.WriteAllText(Path.Combine(Mods, Gta6ModsEdits.ListName), Gta6ModsEdits.TextOf(made.Zip(names, (edit, name) => edit with { Name = name, Path = null, Original = null, Made = null })));
        File.Delete(Archive);
        if (isUpdated)
            MakeUpdated();
        var stock = Contents(Path.Combine(Game, "data.rpf"), asLoaded: false);

        // Whether the game's own were changed since can't be told.
        var result = Gta6GameUpdate.PutBack(Game, Mods, Keys).Files;
        Assert.Equal((0, isUpdated ? 2 : 3, isUpdated ? 1 : 0), (result.PutIn.Count, result.Changed.Count, result.Lost.Count));
        Assert.Empty(Rpf9Manifest.Read(Mods));
        result = Gta6GameUpdate.PutBack(Game, Mods, Keys, result.Changed).Files;

        (int[] Location, byte[] Data)[] expected = [(Find("plain"), Data(700, 1)), (Find("resource", nested: true), Data(0x68000, 2)), (Find("stored", nested: true), Data(800, 3))];
        foreach (var (location, data) in isUpdated ? expected[..2] : expected)
            stock[string.Join(' ', location)] = (Convert.ToHexString(data), Gta6ModsEdits.Owner);
        Assert.Equal(stock, Contents(Archive, asLoaded: true));
        Assert.All(result.PutIn, edit => Assert.NotNull(edit.Path));
        Assert.Equal(isUpdated ? 1 : 0, Gta6GameUpdate.Waiting(Mods));
    }

    [Fact]
    public void ANewChangeTakesThePlaceOfAnOlderVersionsInADeletedCopy()
    {
        MakeGame();
        File.Copy(Path.Combine(Game, "data.rpf"), Archive);
        var made = Gta6ModsEdits.Replace(Mods, Archive, [new([0], Data(700, 1)), new([1], Data(700, 2))], Keys);
        File.WriteAllText(Path.Combine(Mods, Gta6ModsEdits.ListName), Gta6ModsEdits.TextOf(made.Select(edit => edit with { Path = null, Original = null, Made = null })));
        File.Delete(Archive);

        var newer = Gta6ModsEdits.Replace(Mods, Gta6ModsArchive.Ready(Game, Mods, "data.rpf", Keys), [0], Data(500, 3), Keys);

        Assert.Equal([made[1].Data, newer.Data], Gta6ModsEdits.Load(Mods).Select(edit => edit.Data));
        Assert.Equal(1, Gta6GameUpdate.Waiting(Mods));
    }

    // With an old mod loader nothing goes in, so what waits is left as it is.
    [Fact]
    public void WithAnOldLoaderADeletedCopyChangesNothing()
    {
        MakeChanged(inACopy: true);
        File.Delete(Archive);
        var lists = Rpf9Manifest.AllLines(Mods).ToList();
        Gta6TestLoader.Put(Mods, Path.Combine(root, "runner"), "0.9.1");

        Assert.Throws<Gta6LoaderException>(() => Gta6GameUpdate.PutBack(Game, Mods, Keys));

        Assert.Equal(lists, Rpf9Manifest.AllLines(Mods));
        Assert.DoesNotContain(Gta6ModsEdits.Load(Mods), edit => edit.Waits);
    }

    // Names are found in the background: a file has none at first, and one the next time.
    [Fact]
    public void AnOlderChangeOfAFileNeverComesBackOverANewerOne()
    {
        const string holder = "found/later.rpf", name = "found/later/too.bin";
        AppDataFolder.Instead.Value = Path.Combine(root, "data");
        void MakeGame(int version) => File.WriteAllBytes(Path.Combine(Game, "data.rpf"),
            Build(TopId, [Plain("top/before", Data(100 * version, version)), Nested(holder, NestedId, Plain(name, Data(300, 1)), Plain("found/another", Data(300, 2)))], version: version));
        Gta6ModsEdit Replace(int seed)
        {
            int[] location;
            using (var game = Open(Path.Combine(Game, "data.rpf"), asLoaded: false))
            using (var nested = game.OpenNested(game.Entries[IndexOf(game, holder)]))
                location = [IndexOf(game, holder), IndexOf(nested, name)];
            return Gta6ModsEdits.Replace(Mods, Gta6ModsArchive.Ready(Game, Mods, "data.rpf", Keys), location, Data(500, seed), Keys);
        }
        MakeGame(1);
        var older = Replace(3);
        var names = new Rpf9Names();
        names.Add(name);
        names.Add(holder);
        names.Save(Rpf9Names.DefaultFile);
        MakeGame(2);

        var newer = Replace(4);

        Assert.NotEqual(older.Path, newer.Path);
        Assert.Equal([newer.Data], Gta6ModsEdits.Load(Mods).Select(edit => edit.Data));
        Assert.Empty(Gta6GameUpdate.PutBack(Game, Mods, Keys).Files.PutIn);
        Assert.Equal(Data(500, 4), File.ReadAllBytes(Path.Combine(Mods, newer.Data)));
    }

    [Fact]
    public void AnArchiveThatTheGameNoLongerHasIsInNobodysWay()
    {
        MakeChanged();
        File.Delete(Path.Combine(Game, "audio.rpf"));
        Assert.Equal(["a mod package"], Gta6GameUpdate.ModsOut(Game, Mods, Keys).Names);

        Assert.All(Gta6ModsLayout.Prepare(Mods), line => Assert.StartsWith("audio.rpf: the game has another version of it now, or none", line));

        Assert.Equal([Gta6ModsEdits.Owner, Both, null, Van], ChangedBy(Archive));
        Gta6ModsEdits.Replace(Mods, Archive, [4], Data(400, 5), Keys);
        Assert.Equal(1, Gta6GameUpdate.Waiting(Mods));
        Assert.Equal("audio.rpf", Gta6GameUpdate.PutBack(Game, Mods, Keys).Files.Lost.First().Archive);
        Gta6ModsEdits.Remove(Mods, [.. Gta6ModsEdits.Users(Mods)]);
        Assert.Equal([null, Both, null, Van], ChangedBy(Archive));
        Assert.Equal(0, Gta6GameUpdate.Waiting(Mods));
    }

    [Fact]
    public void AModsFilesArePutInTogetherOrNotAtAll()
    {
        MakeGame();
        Gta6ModsArchive.Ready(Game, Mods, "data.rpf", Keys);
        void Install(string owner, params string[] files) => Gta6ModsEdits.Replace(Mods, Archive, [.. files.Select((file, i) => new Gta6NewContents(Find(file), Data(600 + i, i)))], Keys, owner, Rpf9ManifestLayer.Packages);
        Install(Both, "plain", "deflated");
        Install(Sounds, "plain", "stored");

        MakeUpdated();
        var result = Gta6GameUpdate.PutBack(Game, Mods, Keys).Files;

        Assert.Equal((2, 1, 0), (result.PutIn.Count, result.Changed.Count, result.Lost.Count));
        Assert.All(result.PutIn, edit => Assert.Equal(Sounds, edit.Owner));
        Assert.Null(Rpf9Manifest.Find(Mods, Both));
        Assert.Equal(2, Rpf9Manifest.Find(Mods, Sounds)!.Lines.Count());
        Assert.Equal((0, 1), (Gta6GameUpdate.Waiting(Mods), Gta6GameUpdate.ModsOut(Game, Mods, Keys).Names.Count));
        Assert.Empty(Gta6ModsRewind.Validate(Mods, Keys, [Archive]));
    }

    // It would hold the mods' data where their lists look for it, in another version than they are for.
    [Fact]
    public void ACopyMadeAfterAnUpdateHasNothingOfTheMods()
    {
        MakeChanged();
        byte[] updated = MakeGame(version: 2);

        new ModsFolder(Game).CopyToMods("data.rpf");

        Assert.Equal(updated, File.ReadAllBytes(Archive));
        Assert.Equal([null, null, null, null], ChangedBy(Archive));
        Assert.DoesNotContain(Rpf9Manifest.AllLines(Mods), line => line.Contains($"{TopId:X16}", StringComparison.Ordinal));
        Assert.Equal([Gta6ModsEdits.Owner, Both, Sounds, null], ChangedBy(Audio));
    }

    [Fact]
    public void AnimationsComeBackOneByOne()
    {
        string game = Path.Combine(Game, "anim.rpf"), nested = Gta6PackageUndoTests.MakeAnim(game);
        byte[] dances = Data(0x300, 1), walks = Data(0x300, 2);
        void Install(string name, byte[] data)
        {
            Gta6ModsArchive.Ready(Game, Mods, "anim.rpf", Keys);
            Gta6AnimationImporter.Install(Mods, Keys, name, data, 0x0000010000000200, [("spin", "Spin")], nested);
        }
        Install("my_dances", dances);
        Install("my_walks", walks);
        using (var file = File.OpenWrite(game))
            file.SetLength(file.Length + 4096);

        Install("my_walks", walks);

        Assert.Empty(Rpf9Manifest.Find(Mods, "anim my_dances")!.Lines);
        Assert.Single(Rpf9Manifest.Find(Mods, "anim my_walks")!.Lines);
        Assert.Equal(["installed animations"], Gta6GameUpdate.ModsOut(Game, Mods, Keys).Names);
        Install("my_dances", dances);
        Assert.Empty(Gta6GameUpdate.ModsOut(Game, Mods, Keys).Names);
        Assert.Empty(Gta6ModsRewind.Validate(Mods, Keys, [Path.Combine(Mods, "anim.rpf")]));

        using (var file = File.OpenWrite(game))
            file.SetLength(file.Length + 4096);
        Gta6AnimationImporter.Uninstall(Mods, Keys, "my_dances");
        Gta6AnimationImporter.Uninstall(Mods, Keys, "my_walks");
        Assert.Empty(Rpf9Manifest.Read(Mods));
        Assert.Empty(Directory.GetFiles(Path.Combine(Mods, Rpf9Overlay.PieceFolder)));
    }
}
