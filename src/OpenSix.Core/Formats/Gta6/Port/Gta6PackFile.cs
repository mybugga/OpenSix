using System.IO.Compression;
using System.Text.Json;
using OpenSix.Core.Packages;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// The file prop and weapon packs are (<see cref="Gta6ObjectPack"/>, <see cref="Gta6WeaponPack"/>): a zip of <c>manifest.json</c>
/// and the files it names. A pack comes from someone else, so its zip is checked before anything in it is used.
/// </summary>
static class Gta6PackFile
{
    const string ManifestEntry = "manifest.json";

    public static void Write<T>(string path, T manifest, IReadOnlyDictionary<string, byte[]> files)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temporary = path + ".tmp";
        using (var zip = ZipFile.Open(temporary, ZipArchiveMode.Create))
        {
            using (var stream = zip.CreateEntry(ManifestEntry).Open())
                JsonSerializer.Serialize(stream, manifest, Gta6PortOptions.Json);
            foreach (var (name, data) in files)
            {
                using var stream = zip.CreateEntry(name, GrowsTooMuch(data) ? CompressionLevel.NoCompression : CompressionLevel.Optimal).Open();
                stream.Write(data);
            }
        }
        File.Move(temporary, path, overwrite: true);
    }

    // A model with plain textures packs so well that reading it back would take it for a zip bomb.
    static bool GrowsTooMuch(byte[] data)
    {
        if (data.Length < ZipSafety.RatioFloor)
            return false;
        using var packed = new MemoryStream();
        using (var deflate = new DeflateStream(packed, CompressionLevel.Optimal, leaveOpen: true))
            deflate.Write(data);
        return data.Length > (long)ZipSafety.MaxRatio * packed.Length / 2;
    }

    /// <summary>The pack's manifest, and with <paramref name="withFiles"/> its other files by their names in it.</summary>
    public static (T Manifest, IReadOnlyDictionary<string, byte[]> Files) Read<T>(string path, string what, bool withFiles = true)
    {
        using var stream = File.OpenRead(path);
        ZipSafety.ValidateStructure(stream);
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        ZipSafety.ValidateEntries(zip);
        string file = Path.GetFileName(path);
        var entry = zip.GetEntry(ManifestEntry) ?? throw new InvalidDataException($"{file} is not a {what} pack (no {ManifestEntry}).");
        T manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<T>(ZipSafety.Read(entry), Gta6PortOptions.Json) ?? throw new InvalidDataException($"{file} has an empty manifest.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException($"{file} has a damaged manifest: {error.Message}", error);
        }
        return (manifest, withFiles ? zip.Entries.Where(e => e != entry && !e.FullName.EndsWith('/')).ToDictionary(e => e.FullName, ZipSafety.Read) : new Dictionary<string, byte[]>());
    }

    public static byte[] Take(IReadOnlyDictionary<string, byte[]> files, string pack, string name) =>
        files.GetValueOrDefault(name) ?? throw new InvalidDataException($"{Path.GetFileName(pack)} has no {name}.");

    public static void RequireFormat(int format, int known, string pack)
    {
        if (format > known)
            throw new NotSupportedException($"{Path.GetFileName(pack)} needs a newer OpenSix (pack format {format}).");
    }

    /// <summary>Whether an array of a manifest has a point's three numbers.</summary>
    public static bool IsPoint(float[]? values) => values is { Length: 3 } && values.All(float.IsFinite);
}
