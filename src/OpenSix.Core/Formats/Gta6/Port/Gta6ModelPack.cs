using System.IO.Compression;
using System.Text.Json;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>A built part entry: the donor entry it takes the place of (archive under packs/base/models, entry name).</summary>
public sealed record Gta6PackPart(string Archive, string Entry, string File, ulong Flags, uint Kind, int Vertices, int Triangles);

/// <summary>
/// A texture the model brings, as BGRA pixels (encoded for the texture databases at install, so the format and shard match
/// the game it goes into). <paramref name="Archive"/> is the metaped archive whose texture registry lists it.
/// </summary>
public sealed record Gta6PackTexture(string Name, string File, int Width, int Height, bool Normal, uint Colour, string Archive);

/// <summary>
/// What a donor part's kit states name once the model is in: its colour texture, its normal map (a texture of the pack,
/// or null for the legacy peds' one) and its material map.
/// </summary>
public sealed record Gta6PackKitPart(string Part, string Albedo, string? Normal, Gta6PortMaterial Material);

public sealed class Gta6PackManifest
{
    public const int CurrentFormat = 1;
    public int Format { get; set; } = CurrentFormat;
    public string Name { get; set; } = "";
    public string Donor { get; set; } = "";
    public Gta6PortOptions Options { get; set; } = new();
    public List<Gta6PackPart> Parts { get; set; } = [];
    public List<Gta6PackTexture> Textures { get; set; } = [];
    public List<Gta6PackKitPart> Kit { get; set; } = [];
}

/// <summary>
/// An addon model as one file (<c>&lt;name&gt;.o6ped</c>), the way GTA V mods ship a dlc.rpf: a zip of
/// <c>manifest.json</c>, <c>parts/*.zdd</c> and <c>textures/*.bgra</c>. <see cref="Gta6AddonInstaller"/> puts packs into
/// a game's mods folder and takes them out again.
/// </summary>
public sealed class Gta6ModelPack : IDisposable
{
    public const string Extension = ".o6ped";
    const string ManifestEntry = "manifest.json";

    readonly ZipArchive zip;

    public Gta6PackManifest Manifest { get; }
    public string Path { get; }

    Gta6ModelPack(string path, ZipArchive zip, Gta6PackManifest manifest)
    {
        Path = path;
        this.zip = zip;
        Manifest = manifest;
    }

    public static Gta6ModelPack Open(string path)
    {
        var zip = ZipFile.OpenRead(path);
        try
        {
            using var stream = (zip.GetEntry(ManifestEntry) ?? throw new InvalidDataException($"{path} is not a model pack (no {ManifestEntry}).")).Open();
            var manifest = JsonSerializer.Deserialize<Gta6PackManifest>(stream, Gta6PortOptions.Json)
                ?? throw new InvalidDataException($"{path} has an empty manifest.");
            if (manifest.Format > Gta6PackManifest.CurrentFormat)
                throw new NotSupportedException($"{System.IO.Path.GetFileName(path)} needs a newer OpenSix (pack format {manifest.Format}).");
            return new Gta6ModelPack(path, zip, manifest);
        }
        catch
        {
            zip.Dispose();
            throw;
        }
    }

    public byte[] Read(string file)
    {
        using var stream = (zip.GetEntry(file) ?? throw new InvalidDataException($"{System.IO.Path.GetFileName(Path)} has no {file}.")).Open();
        var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    /// <summary>Writes a pack: the manifest and the files it names (path in the pack -> bytes).</summary>
    public static void Write(string path, Gta6PackManifest manifest, IReadOnlyDictionary<string, byte[]> files)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        string temp = path + ".tmp";
        using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
        {
            using (var stream = zip.CreateEntry(ManifestEntry).Open())
                JsonSerializer.Serialize(stream, manifest, Gta6PortOptions.Json);
            foreach (var (name, bytes) in files)
            {
                using var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
                stream.Write(bytes);
            }
        }
        File.Move(temp, path, overwrite: true);
    }

    public void Dispose() => zip.Dispose();
}
