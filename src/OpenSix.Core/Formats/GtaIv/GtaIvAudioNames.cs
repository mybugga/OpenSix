using System.Text;
using OpenSix.Core.Archives;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.GtaIv;

/// <summary>Full 32-bit GTA IV and EFLC track names from a local dictionary.</summary>
public static class GtaIvAudioNames
{
    sealed class NameIndex : Dictionary<uint, string>
    {
        public Dictionary<string, Dictionary<uint, string>> Banks { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public static IReadOnlyDictionary<uint, string> ImportOpenIv(string openIvExe, string outputPath) =>
        OpenIvArchiveNameList.Import(openIvExe, "IV", outputPath, Read, listName: "AudioTracks");

    public static IReadOnlyDictionary<uint, string> Load(string path) => OpenIvArchiveNameList.Load(path, Read);

    internal static string? Resolve(IReadOnlyDictionary<uint, string>? names, string bank, uint id)
    {
        if (names is NameIndex index && index.Banks.TryGetValue(bank, out var scoped) && scoped.TryGetValue(id, out string? name))
            return name;
        return names?.GetValueOrDefault(id);
    }

    static IReadOnlyDictionary<uint, string> Read(Stream input)
    {
        var names = new NameIndex();
        using var reader = new StreamReader(input, new UTF8Encoding(false, true), leaveOpen: true);
        try
        {
            while (reader.ReadLine() is { } row)
            {
                string name = row.Trim();
                if (name.Length == 0 || name[0] == '#' || name.Any(char.IsControl))
                    continue;
                int separator = name.IndexOf('\\');
                if (separator > 0 && separator < name.Length - 1 && separator == name.LastIndexOf('\\'))
                {
                    string bank = name[..separator];
                    string track = name[(separator + 1)..];
                    if (!names.Banks.TryGetValue(bank, out var scoped))
                        names.Banks.Add(bank, scoped = []);
                    scoped.TryAdd(GtaHash.JoaatUtf16(track), track);
                }
                else
                    names.TryAdd(GtaHash.JoaatUtf16(name), name);
            }
        }
        catch (DecoderFallbackException error)
        {
            throw new InvalidDataException("The GTA IV audio name dictionary contains invalid text.", error);
        }
        if (names.Count == 0 && names.Banks.Count == 0)
            throw new InvalidDataException("The GTA IV audio name dictionary is empty.");
        return names;
    }
}
