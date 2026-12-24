using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.Core.Tests;

/// <summary>Entries added through archives kept open, against opening the file for each as before.</summary>
public class Gta6NestedArchivesTests
{
    const string First = "base/first.rpf", Second = "base/second.rpf";

    static Rpf9ArchiveTests.Payload Entry(string path, byte value) =>
        new([.. Enumerable.Repeat(value, 48)], 48, Path: path, Chunks: new byte[16]);

    static byte[] Game()
    {
        byte[] first = Rpf9ArchiveTests.BuildArchive(3, 0x1111, Entry("one", 0x11), Entry("two", 0x22), Entry("three", 0x33));
        byte[] second = Rpf9ArchiveTests.BuildArchive(2, 0x2222, Entry("four", 0x44), Entry("one", 0x55));
        return Rpf9ArchiveTests.BuildArchive(3, 0x3333, new Rpf9ArchiveTests.Payload(first, first.Length, Path: First, Chunks: []),
            new Rpf9ArchiveTests.Payload(second, second.Length, Path: Second, Chunks: []));
    }

    static byte[] Data(int seed, int length)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    // The two archives and their entries in turn, from 16 bytes to more than 1 MB (16-byte units, as page flags give them).
    static readonly (string Nested, string Template, string Name, int Length, bool Joaat)[] Added =
    [
        (First, "one", "own_a", 16, false), (Second, "four", "own_a", 4096, true), (First, "three", "own_b", 70_000, true),
        (First, "one", "own_c", 48, false), (Second, "one", "own_d", 1_200_000, false), (First, "two", "own_e", 336, true),
    ];

    static Rpf9Addition Add(Gta6NestedArchives archives, int i)
    {
        var (nested, template, name, length, joaat) = Added[i];
        return Gta6AddonParts.AddEntry(archives, nested, a => a.Entries.FirstOrDefault(e => e.NameHash == Rpf9Names.Hash(template)),
            name, Data(i, length), (ulong)length, 111, joaat);
    }

    static void InFiles(Action<string, string> test)
    {
        string folder = Directory.CreateTempSubdirectory("opensix-nested").FullName;
        try
        {
            var (kept, each) = (Path.Combine(folder, "kept.rpf"), Path.Combine(folder, "each.rpf"));
            foreach (string file in new[] { kept, each })
                File.WriteAllBytes(file, Game());
            test(kept, each);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void EntriesAddedThroughOpenArchivesAreTheSame() => InFiles((kept, each) =>
    {
        var keys = Rpf9ArchiveTests.Synthetic.Value;
        var lines = new List<string>();
        using (var archives = new Gta6NestedArchives(kept, keys))
            lines.AddRange(Enumerable.Range(0, Added.Length).Select(i => Add(archives, i).ToLine()));
        var expected = new List<string>();
        for (int i = 0; i < Added.Length; i++)
            using (var archives = new Gta6NestedArchives(each, keys))
                expected.Add(Add(archives, i).ToLine());

        Assert.Equal(expected, lines);
        Assert.Equal(File.ReadAllBytes(each), File.ReadAllBytes(kept));
        Assert.True(new FileInfo(kept).Length > Game().Length + Added.Sum(a => a.Length));
    });

    // What is appended is in no table (the plugin adds it at run time), so an archive opened before the append must answer
    // as one opened after it: for a name added twice, for a template redirected meanwhile, and for one of the size it had.
    [Fact]
    public void AnArchiveOpenedBeforeTheAppendsAnswersAsOneOpenedAfter() => InFiles((kept, each) =>
    {
        var keys = Rpf9ArchiveTests.Synthetic.Value;
        static Rpf9Entry? One(Rpf9Archive archive) => archive.Entries.FirstOrDefault(e => e.NameHash == Rpf9Names.Hash("one"));
        static Rpf9Addition Own(Gta6NestedArchives archives, int seed) =>
            Gta6AddonParts.AddEntry(archives, First, One, "own", Data(seed, 70_000), 70_000, 111, joaat: true);
        List<string> Lines(string file, Func<int, Rpf9Addition> add)
        {
            var lines = new List<string> { add(1).ToLine(), add(2).ToLine() };
            lines.Add(Gta6AddonParts.RedirectEntry(file, keys, First, One, Data(3, 200_000), 200_000, 111).Redirect.ToLine());
            lines.Add(add(4).ToLine());
            return lines;
        }

        using var archives = new Gta6NestedArchives(kept, keys);
        var before = archives.Open(First);
        var lines = Lines(kept, seed => Own(archives, seed));
        var expected = Lines(each, seed =>
        {
            using var fresh = new Gta6NestedArchives(each, keys);
            return Own(fresh, seed);
        });
        Assert.Equal(expected, lines);
        Assert.Equal(4, lines.Distinct().Count());
        Assert.Equal(File.ReadAllBytes(each), File.ReadAllBytes(kept));

        using var later = new Gta6NestedArchives(kept, keys);
        var after = later.Open(First);
        Assert.Same(before, archives.Open(First));
        Assert.Equal(after.Start, before.Start);
        Assert.Equal(after.Names.Order(), before.Names.Order());
        Assert.Equal(after.Archive.DecryptedTable(), before.Archive.DecryptedTable());
        Assert.Equal(after.Archive.Entries.Count, before.Archive.Entries.Count);
        foreach (var (now, old) in after.Archive.Entries.Zip(before.Archive.Entries))
        {
            Assert.Equal((now.Index, now.NameHash, now.Offset, now.StoredSize, now.Size, now.Compression, now.RecordAt),
                (old.Index, old.NameHash, old.Offset, old.StoredSize, old.Size, old.Compression, old.RecordAt));
            Assert.Equal(after.Archive.Extract(now), before.Archive.Extract(old));
        }
    });

    [Fact]
    public void ANameInUseOrAnArchiveThatIsNotThereIsRefusedAndNothingWritten() => InFiles((kept, _) =>
    {
        var keys = Rpf9ArchiveTests.Synthetic.Value;
        using var archives = new Gta6NestedArchives(kept, keys);
        var data = Data(1, 64);
        Rpf9Entry? One(Rpf9Archive archive) => archive.Entries.FirstOrDefault(e => e.NameHash == Rpf9Names.Hash("one"));

        Assert.Throws<InvalidOperationException>(() => Gta6AddonParts.AddEntry(archives, First, One, "two", data, 64, 111));
        Assert.Throws<InvalidDataException>(() => Gta6AddonParts.AddEntry(archives, "base/third.rpf", One, "own", data, 64, 111));
        Assert.Throws<InvalidDataException>(() => Gta6AddonParts.AddEntry(archives, First, _ => null, "own", data, 64, 111));
        Assert.Equal(Game(), File.ReadAllBytes(kept));
    });
}
