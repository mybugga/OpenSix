using System.Globalization;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6.Port;
using static OpenSix.Core.Tests.Rpf9SyntheticArchive;

namespace OpenSix.Core.Tests;

/// <summary>A game folder with a made-up archive that has every kind of file, its mods folder, and what the game would read of them.</summary>
public abstract class Gta6MadeUpGame : IDisposable
{
    private protected const ulong TopId = 0xA100000000000001, NestedId = 0xA100000000000002, FarId = 0xA100000000000003;
    private protected const ulong Pages = 0x0000100000002000, GrownPages = 0x0004000000028000;
    private protected const uint Kind = 0x31;

    private protected readonly string root = Directory.CreateTempSubdirectory("opensix-mods-archive-").FullName;
    private protected string Game => Path.Combine(root, "game");
    private protected string Mods => Path.Combine(Game, "mods");
    private protected string Archive => Path.Combine(Mods, "data.rpf");

    protected Gta6MadeUpGame() => Directory.CreateDirectory(Mods);

    public virtual void Dispose()
    {
        Directory.Delete(root, recursive: true);
        GC.SuppressFinalize(this);
    }

    // Half of it random, so that it is stored in some room.
    private protected static byte[] Data(int length, int seed)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data.AsSpan(0, length / 2));
        return data;
    }

    static Func<int, Entry>[] Kinds(string folder) =>
    [
        seed => Plain($"{folder}/plain", Data(300, seed)), seed => Plain($"{folder}/plain secret", Data(301, seed), encrypted: true),
        seed => Deflated($"{folder}/deflated", Data(3000, seed)), seed => Deflated($"{folder}/deflated secret", Data(3001, seed), encrypted: true),
        seed => Chunked($"{folder}/chunked", Data(70000, seed)), seed => Chunked($"{folder}/chunked secret", Data(70001, seed), encrypted: true),
        seed => Chunked($"{folder}/stored", Data(70002, seed), compressed: false), seed => Chunked($"{folder}/stored secret", Data(70003, seed), compressed: false, encrypted: true),
        seed => Resource($"{folder}/resource", Data(0x3000, seed), Pages, Kind), seed => Resource($"{folder}/resource secret", Data(0x3000, seed), Pages, Kind, encrypted: true),
    ];

    private protected static Entry[] EveryKind(string folder) => [.. Kinds(folder).Select((make, i) => make(i + 1))];

    // The same files with other data that takes exactly the same room, so that the archive's table is the same.
    private protected static Entry[] EveryKindChanged(string folder) => [.. Kinds(folder).Zip(EveryKind(folder), (make, own) => Enumerable.Range(100, 5000).Select(make)
        .First(other => other.Stored.Length == own.Stored.Length && (other.Items ?? []).SequenceEqual(own.Items ?? [])))];

    // The game's archive with every kind of file, and an archive with every kind of file in it.
    private protected byte[] MakeGame(int version = 1)
    {
        byte[] archive = Build(TopId, [.. EveryKind("top"), Nested("inner", NestedId, EveryKind("nested"))], version: version);
        File.WriteAllBytes(Path.Combine(Game, "data.rpf"), archive);
        return archive;
    }

    private protected static Rpf9Archive Open(string path, bool asLoaded) => Rpf9Archive.Open(path, Keys, null, asLoaded ? Gta6ModsArchive.ChangesFor(path) : null);

    // Every file of an archive and of those in it, by where it is.
    private protected static Dictionary<string, (string Data, string? ChangedBy)> Contents(string path, bool asLoaded)
    {
        var contents = new Dictionary<string, (string, string?)>();
        using var archive = Open(path, asLoaded);
        foreach (var entry in archive.Entries)
            if (entry.IsArchive)
            {
                using var nested = archive.OpenNested(entry);
                foreach (var file in nested.Entries)
                    contents[$"{entry.Index} {file.Index}"] = (Convert.ToHexString(nested.Extract(file)), file.ChangedBy);
            }
            else
                contents[$"{entry.Index}"] = (Convert.ToHexString(archive.Extract(entry)), entry.ChangedBy);
        return contents;
    }

    // The archive as the lists have the plugin give it to the game: its data, what they lay behind it, its trailer.
    private protected byte[] AsThePluginReads()
    {
        byte[] own = File.ReadAllBytes(Path.Combine(Game, "data.rpf"));
        long dataEnd = Rpf9Redirect.DataEnd(Path.Combine(Game, "data.rpf"));
        var data = new SortedDictionary<long, byte[]>();
        foreach (string line in Rpf9Manifest.Read(Mods).SelectMany(file => File.ReadAllLines(file.Path)))
        {
            string[] fields = line.Split(' ');
            if (fields is ["archive" or "data", not "data.rpf", ..])
                continue;
            string Source() => fields[4] == "-" ? Path.Combine(Game, "data.rpf") : Path.Combine(Mods, "opensix", fields[4]);
            if (fields[0] == "archive")
                Assert.Equal((own.LongLength, Mark()), (Hex(fields[2]), fields[3]));
            else if (fields[0] == "source")
                Assert.Equal(new FileInfo(Path.Combine(Mods, "opensix", fields[1])).Length, Hex(fields[2]));
            else if (fields[0] == "data")
                data[Hex(fields[2])] = File.ReadAllBytes(Source()).AsSpan((int)Hex(fields[5]), (int)Hex(fields[3])).ToArray();
        }
        var seen = new List<byte>(own.Take((int)dataEnd));
        foreach (var (place, piece) in data)
        {
            Assert.InRange(place, seen.Count, long.MaxValue);
            seen.AddRange(new byte[place - seen.Count]);
            seen.AddRange(piece);
        }
        return [.. seen, .. own.Skip((int)dataEnd)];

        static long Hex(string text) => long.Parse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    }

    string Mark()
    {
        using var archive = File.OpenRead(Path.Combine(Game, "data.rpf"));
        return Rpf9Overlay.MarkOf(archive);
    }

    private protected static byte[] ReadAll(string path)
    {
        using var file = Rpf9Overlay.OpenRead(path);
        var data = new byte[file.Length];
        file.ReadExactly(data);
        return data;
    }

    // The game's own contents of a file.
    private protected byte[] Extract(int[] location)
    {
        using var game = Open(Path.Combine(Game, "data.rpf"), asLoaded: false);
        if (location.Length == 1)
            return game.Extract(game.Entries[location[0]]);
        using var nested = game.OpenNested(game.Entries[location[0]]);
        return nested.Extract(nested.Entries[location[1]]);
    }

    private protected static int IndexOf(Rpf9Archive archive, string path) => archive.Entries.Single(entry => entry.NameHash == Rpf9Names.Hash(path)).Index;
}
