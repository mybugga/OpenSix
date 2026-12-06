using System.Text;
using OpenSix.Core.Archives;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Rdr2;

/// <summary>Resolves PC RDR2 AWC track IDs using a local track name list.</summary>
public sealed class Rdr2AudioTrackNames
{
    readonly Dictionary<uint, string?> names = [];
    readonly Dictionary<string, Dictionary<uint, string?>> banks = new(StringComparer.OrdinalIgnoreCase);

    Rdr2AudioTrackNames() { }

    public static Rdr2AudioTrackNames ImportOpenIv(string openIvExe, string outputPath) =>
        OpenIvArchiveNameList.Import(openIvExe, "RDR3", outputPath, Read, "AudioTracks");

    public static Rdr2AudioTrackNames Load(string path) => OpenIvArchiveNameList.Load(path, Read);

    public string? Resolve(string bankName, uint id)
    {
        string stem = Path.GetFileNameWithoutExtension(bankName);
        if (banks.TryGetValue(stem, out var scoped) && scoped.TryGetValue(id, out string? name))
            return name;
        return names.GetValueOrDefault(id);
    }

    static Rdr2AudioTrackNames Read(Stream stream)
    {
        var index = new Rdr2AudioTrackNames();
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), leaveOpen: true);
        try
        {
            while (reader.ReadLine() is { } row)
            {
                string name = row.Trim();
                if (name.Length == 0 || name[0] == '#' || name.Any(char.IsControl))
                    continue;
                int separator = name.IndexOf('\\');
                if (separator > 0 && separator == name.LastIndexOf('\\') && separator < name.Length - 1)
                {
                    string bank = name[..separator];
                    if (!index.banks.TryGetValue(bank, out var scoped))
                        index.banks.Add(bank, scoped = []);
                    Add(scoped, name[(separator + 1)..]);
                }
                else if (separator < 0)
                    Add(index.names, name);
            }
        }
        catch (DecoderFallbackException error)
        {
            throw new InvalidDataException("The RDR2 audio track dictionary contains invalid text.", error);
        }
        if (index.names.Count == 0 && index.banks.Count == 0)
            throw new InvalidDataException("The RDR2 audio track dictionary contains no names.");
        return index;
    }

    static void Add(Dictionary<uint, string?> names, string name)
    {
        uint id = GtaHash.AwcStreamId(name);
        if (!names.TryAdd(id, name) && !string.Equals(names[id], name, StringComparison.OrdinalIgnoreCase))
            names[id] = null;
    }
}
