using System.Text;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Archives;

/// <summary>
/// AWC track names from OpenIV's local list (Max Payne 3 or GTA V), indexed by container when the list supplies a scope.
/// </summary>
public sealed class AwcTrackNames
{
    readonly Dictionary<uint, string?> global = [];
    readonly Dictionary<string, Dictionary<uint, string?>> banks = new(StringComparer.OrdinalIgnoreCase);

    AwcTrackNames() { }

    public int Count => global.Values.Count(name => name != null) +
        banks.Values.Sum(bank => bank.Values.Count(name => name != null));

    public static AwcTrackNames ImportOpenIv(string openIvExe, string outputPath) =>
        OpenIvArchiveNameList.Import(openIvExe, "Payne", outputPath, Read, "AudioTracks");

    /// <summary>Imports GTA V's track names from the user's OpenIV 4.1 build 1502 (Games\Five\strings\AudioTracks.dat).</summary>
    public static AwcTrackNames ImportOpenIvFive(string openIvExe, string outputPath) =>
        OpenIvArchiveNameList.Import(openIvExe, "Five", outputPath, Read, "AudioTracks");

    public static AwcTrackNames Load(string path) => OpenIvArchiveNameList.Load(path, Read);

    public string? Resolve(string fileName, uint id)
    {
        string stem = Path.GetFileNameWithoutExtension(fileName);
        if (banks.TryGetValue(stem, out var names) && names.TryGetValue(id, out var name))
            return name;
        return global.GetValueOrDefault(id);
    }

    public AwcContainer UseIn(AwcContainer audio) => audio.WithTrackNames(Resolve);

    static AwcTrackNames Read(Stream input)
    {
        var index = new AwcTrackNames();
        using var reader = new StreamReader(input, new UTF8Encoding(false, true), leaveOpen: true);
        try
        {
            while (reader.ReadLine() is { } row)
            {
                string name = row.Trim();
                if (name.Length == 0 || name[0] == '#' || name.Any(char.IsControl))
                    continue;
                int separator = name.IndexOf('\\');
                if (separator < 0)
                    Add(index.global, name);
                else if (separator > 0 && separator == name.LastIndexOf('\\') && separator < name.Length - 1)
                {
                    string bank = name[..separator];
                    if (!index.banks.TryGetValue(bank, out var scoped))
                        index.banks.Add(bank, scoped = []);
                    Add(scoped, name[(separator + 1)..]);
                }
            }
        }
        catch (DecoderFallbackException error)
        {
            throw new InvalidDataException("The audio track dictionary contains invalid text.", error);
        }
        if (index.Count == 0)
            throw new InvalidDataException("The audio track dictionary contains no names.");
        return index;
    }

    static void Add(Dictionary<uint, string?> index, string name)
    {
        uint id = GtaHash.AwcStreamId(name);
        if (!index.TryAdd(id, name) && !string.Equals(index[id], name, StringComparison.OrdinalIgnoreCase))
            index[id] = null;
    }
}
