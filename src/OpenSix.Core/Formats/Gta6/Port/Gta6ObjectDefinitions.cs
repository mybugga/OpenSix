using System.Security.Cryptography;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// Finds the archetypes of props in all of the game's metadata. The game defines many props more than once: in the metadata
/// of the prop's own archive and again in that of the districts and interiors that place it. An added object must not have a
/// name the game defines anywhere: a definition that unloads while an object is made from it crashes the game.
/// Reading all of it takes about a minute, so the names are kept in <see cref="DefaultFile"/> until the game's archives change.
/// </summary>
static class Gta6ObjectDefinitions
{
    const int Workers = 4;
    // The first line of the kept names; another version is read anew.
    const string Version = "OpenSix GTA VI archetype names 2";

    public static string DefaultFile => Path.Combine(AppDataFolder.Path, "Names", "gta6-archetypes.bin");

    /// <summary>Every metadata file (.ztyp) with an archetype of one of <paramref name="names"/>, and the ones it has.</summary>
    public static IReadOnlyList<(string File, IReadOnlyList<string> Names)> Find(string gameFolder, Rpf9Keys keys, IEnumerable<string> names, string? kept = null)
    {
        var wanted = names.Distinct().ToList();
        var byName = wanted.ToDictionary(GtaHash.Joaat);
        var byLongName = wanted.ToDictionary(name => Rpf9Names.Hash(name));
        var found = new List<(string, IReadOnlyList<string>)>();
        foreach (var (file, archetypes) in Load(gameFolder, keys, kept ?? DefaultFile))
        {
            var defined = new HashSet<string>();
            foreach (var (name, longName) in archetypes)
            {
                if (byName.TryGetValue(name, out string? own))
                    defined.Add(own);
                if (byLongName.TryGetValue(longName, out own))
                    defined.Add(own);
            }
            if (defined.Count > 0)
                found.Add((file, [.. defined]));
        }
        return found;
    }

    static List<(string File, (uint Name, ulong LongName)[] Archetypes)> Load(string gameFolder, Rpf9Keys keys, string kept)
    {
        var archives = Directory.GetFiles(gameFolder, "*.rpf").Order(StringComparer.OrdinalIgnoreCase).ToList();
        string source = Source(archives);
        if (Kept(kept, source) is { } known)
            return known;
        var paths = Rpf9Names.Shared();
        var read = new List<(string File, (uint, ulong)[])>[Workers];
        // An archive reads through one stream, so each worker opens its own.
        Parallel.For(0, Workers, new ParallelOptions { MaxDegreeOfParallelism = Workers }, worker =>
            read[worker] = [.. archives.SelectMany(file => Read(file, keys, paths, worker))]);
        var all = read.SelectMany(list => list).OrderBy(d => d.File, StringComparer.Ordinal).ToList();
        Keep(kept, source, all);
        return all;
    }

    /// <summary>What names are read from: these archives, each with the size and time it has now.</summary>
    internal static string Source(IEnumerable<string> archives) => string.Join('\n', archives.Select(file => new FileInfo(file))
        .Select(info => $"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}").Prepend(Version));

    // The worker's share of an archive file's nested archives.
    static List<(string File, (uint, ulong)[])> Read(string file, Rpf9Keys keys, Rpf9Names? paths, int worker)
    {
        var result = new List<(string, (uint, ulong)[])>();
        using var top = Rpf9Archive.Open(file, keys, paths);
        foreach (var nested in top.Entries.Where(e => e.IsArchive).Where((_, index) => index % Workers == worker))
        {
            using var archive = top.OpenNested(nested);
            foreach (var entry in archive.Entries.Where(e => e.IsResource && e.Flags == Gta6AssetAddons.ArchetypeKind))
                result.Add(($"{Path.GetFileName(file)}/{nested.Path}/{entry.Path}", Gta6PropArchetype.Names(archive.Extract(entry), entry.ResourceFlags!.Value)));
        }
        return result;
    }

    /// <summary>The names kept in <paramref name="file"/>; null when there are none, they are of other archives, or the file is damaged.</summary>
    internal static List<(string File, (uint Name, ulong LongName)[] Archetypes)>? Kept(string file, string source)
    {
        byte[] data;
        try
        {
            data = File.ReadAllBytes(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        int length = data.Length - SHA256.HashSizeInBytes;
        if (length <= 0 || !SHA256.HashData(data.AsSpan(0, length)).AsSpan().SequenceEqual(data.AsSpan(length)))
            return null;
        using var reader = new BinaryReader(new MemoryStream(data, 0, length));
        if (reader.ReadString() != source)
            return null;
        var all = new List<(string, (uint, ulong)[])>();
        for (int left = reader.ReadInt32(); left > 0; left--)
        {
            string name = reader.ReadString();
            var archetypes = new (uint, ulong)[reader.ReadInt32()];
            for (int i = 0; i < archetypes.Length; i++)
                archetypes[i] = (reader.ReadUInt32(), reader.ReadUInt64());
            all.Add((name, archetypes));
        }
        return all;
    }

    /// <summary>
    /// Keeps the names, with their hash behind them. Written beside its place first, so that a run cut short leaves no half list;
    /// without it the next run reads the game again.
    /// </summary>
    internal static void Keep(string file, string source, List<(string File, (uint Name, ulong LongName)[] Archetypes)> all)
    {
        string unfinished = $"{file}.{Environment.ProcessId}.tmp";
        var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        writer.Write(source);
        writer.Write(all.Count);
        foreach (var (name, archetypes) in all)
        {
            writer.Write(name);
            writer.Write(archetypes.Length);
            foreach (var (hash, longHash) in archetypes)
            {
                writer.Write(hash);
                writer.Write(longHash);
            }
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(unfinished, [.. data.ToArray(), .. SHA256.HashData(data.ToArray())]);
            File.Move(unfinished, file, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }
}
