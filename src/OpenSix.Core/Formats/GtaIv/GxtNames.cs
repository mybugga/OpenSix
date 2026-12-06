using System.Text;
using OpenSix.Core.Archives;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.GtaIv;

/// <summary>Optional text labels imported from the user's OpenIV installation.</summary>
public static class GxtNames
{
    public static IReadOnlyDictionary<uint, string> ImportOpenIv(string openIvExe, string outputPath) =>
        OpenIvArchiveNameList.Import(openIvExe, "IV", outputPath, Read, listName: "TextKeys");

    /// <summary>GTA V's text labels from the user's OpenIV (Games\Five\strings\TextKeys.dat).</summary>
    public static IReadOnlyDictionary<uint, string> ImportFiveOpenIv(string openIvExe, string outputPath) =>
        OpenIvArchiveNameList.Import(openIvExe, "Five", outputPath, Read, listName: "TextKeys");

    public static IReadOnlyDictionary<uint, string> ImportMaxPayneOpenIv(string openIvExe, string outputPath) =>
        OpenIvArchiveNameList.Import(openIvExe, "Payne", outputPath, Read, listName: "TextKeys");

    public static IReadOnlyDictionary<uint, string> Load(string path) => OpenIvArchiveNameList.Load(path, Read);

    static Dictionary<uint, string> Read(Stream source)
    {
        using var reader = new StreamReader(source, new UTF8Encoding(false, throwOnInvalidBytes: true),
            detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var names = new Dictionary<uint, string>();
        try
        {
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                string label = line.Trim();
                if (label.Length != 0 && !label.StartsWith('#'))
                    names.TryAdd(GtaHash.Joaat(label), label);
            }
        }
        catch (DecoderFallbackException e)
        {
            throw new InvalidDataException("The GXT text label list contains invalid text.", e);
        }
        return names;
    }
}
