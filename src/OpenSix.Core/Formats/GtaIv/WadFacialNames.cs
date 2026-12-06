using System.Text;
using OpenSix.Core.Archives;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.GtaIv;

/// <summary>Optional names for the full 32-bit facial animation hashes stored in a WAD.</summary>
public static class WadFacialNames
{
    public static IReadOnlyDictionary<uint, string> ImportOpenIv(string openIvExe, string outputPath) =>
        OpenIvArchiveNameList.Import(openIvExe, "IV", outputPath, Read, "FacialAnimations");

    public static IReadOnlyDictionary<uint, string> Load(string path) => OpenIvArchiveNameList.Load(path, Read);

    static IReadOnlyDictionary<uint, string> Read(Stream input)
    {
        var names = new Dictionary<uint, string>();
        var collisions = new HashSet<uint>();
        using var reader = new StreamReader(input, new UTF8Encoding(false, true), leaveOpen: true);
        try
        {
            while (reader.ReadLine() is { } line)
            {
                string value = line.Trim();
                if (value.Length == 0 || value.StartsWith('#') || value.Any(char.IsControl))
                    continue;
                uint hash = GtaHash.JoaatUtf16(value);
                if (!names.TryAdd(hash, value) && !names[hash].Equals(value, StringComparison.OrdinalIgnoreCase))
                    collisions.Add(hash);
            }
        }
        catch (DecoderFallbackException error)
        {
            throw new InvalidDataException("The GTA IV facial animation list contains invalid text.", error);
        }
        foreach (uint hash in collisions)
            names.Remove(hash);
        return names;
    }
}
