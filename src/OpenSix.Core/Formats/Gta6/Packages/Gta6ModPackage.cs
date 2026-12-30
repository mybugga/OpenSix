using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Packages;

namespace OpenSix.Core.Formats.Gta6.Packages;

/// <summary>
/// A GTA VI mod package (<c>&lt;name&gt;.o6mod</c>), the way GTA V mods ship an .oiv: a zip of <c>package.json</c>
/// (<see cref="Gta6ModPackageManifest"/>), an optional <c>icon.png</c> and <c>licence.txt</c>, and the items' files under
/// <c>content/</c>. Opening checks the zip as an .oiv's is checked (<see cref="ZipSafety"/>) and refuses unsafe entry names,
/// zip bombs, a newer format and item types this OpenSix doesn't know. <see cref="Gta6PackageInstaller"/> installs it.
/// </summary>
public sealed class Gta6ModPackage : IDisposable
{
    public const string Extension = ".o6mod";
    public const string ManifestEntry = "package.json", IconEntry = "icon.png", LicenceEntry = "licence.txt", ContentFolder = "content/";

    ZipArchive? zip;
    Dictionary<string, ZipArchiveEntry> entries;
    string? temporary;

    public string Path { get; }
    public Gta6ModPackageManifest Manifest { get; }
    public byte[]? Icon { get; }
    public string? Licence { get; }

    /// <summary>Every file of the package, with forward slashes.</summary>
    public IReadOnlyCollection<string> Files => entries.Keys;

    Gta6ModPackage(string path, ZipArchive zip, Dictionary<string, ZipArchiveEntry> entries, Gta6ModPackageManifest manifest)
    {
        Path = path;
        this.zip = zip;
        this.entries = entries;
        Manifest = manifest;
        Icon = Has(IconEntry) ? Read(IconEntry) : null;
        Licence = Has(LicenceEntry) ? OivPackage.DecodeText(Read(LicenceEntry)) : null;
    }

    public static Gta6ModPackage Open(string path)
    {
        string name = System.IO.Path.GetFileName(path);
        var (zip, entries) = OpenZip(path);
        try
        {
            var manifestEntry = entries.GetValueOrDefault(ManifestEntry) ?? throw new InvalidDataException($"{name} is not a mod package (no {ManifestEntry}).");
            var manifest = ReadManifest(ZipSafety.Read(manifestEntry), name);
            return new Gta6ModPackage(path, zip, entries, manifest);
        }
        catch
        {
            zip.Dispose();
            throw;
        }
    }

    static (ZipArchive Zip, Dictionary<string, ZipArchiveEntry> Entries) OpenZip(string path)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        ZipArchive? zip = null;
        try
        {
            ZipSafety.ValidateStructure(stream);
            stream.Position = 0;
            zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false, Encoding.UTF8);
            ZipSafety.ValidateEntries(zip);
            return (zip, zip.Entries.Where(e => !e.FullName.EndsWith('/') && !e.FullName.EndsWith('\\'))
                .ToDictionary(e => e.FullName.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception error)
        {
            if (zip != null)
                zip.Dispose();
            else
                stream.Dispose();
            if (error is InvalidDataException or UnsafeZipException)
                throw new InvalidDataException($"{System.IO.Path.GetFileName(path)} is not a package OpenSix can open safely: {error.Message}.", error);
            throw;
        }
    }

    /// <summary>Lets go of the file, so that it can be written; it is opened again when something of it is read.</summary>
    internal void LetGo()
    {
        zip?.Dispose();
        zip = null;
    }

    /// <summary>
    /// Reads a manifest: a newer format is refused before anything else is read (its items may mean something else), then
    /// any item type this OpenSix doesn't know.
    /// </summary>
    public static Gta6ModPackageManifest ReadManifest(byte[] json, string name)
    {
        JsonObject root;
        try
        {
            root = JsonNode.Parse(json, new JsonNodeOptions { PropertyNameCaseInsensitive = true }) as JsonObject
                ?? throw new InvalidDataException($"{name}: {ManifestEntry} is not a JSON object.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException($"{name}: {ManifestEntry} is not valid JSON ({error.Message}).", error);
        }
        if (root["format"] is JsonValue format && format.TryGetValue(out int number) && number > Gta6ModPackageManifest.CurrentFormat)
            throw new NotSupportedException($"{name} needs a newer OpenSix (package format {number}; this one reads {Gta6ModPackageManifest.CurrentFormat}).");
        foreach (var item in root["items"] as JsonArray ?? [])
        {
            string? type = item is JsonObject obj && obj.FirstOrDefault(p => p.Key.Equals("type", StringComparison.OrdinalIgnoreCase)).Value is JsonValue value
                && value.TryGetValue(out string? text) ? text : null;
            if (!Gta6ModPackageItem.Types.Any(t => string.Equals(t.Name, type, StringComparison.OrdinalIgnoreCase)))
                throw new NotSupportedException(type == null
                    ? $"{name} has an item without a type."
                    : $"{name} has an item of type \"{type}\", which this OpenSix doesn't know: it needs a newer OpenSix.");
        }
        try
        {
            return root.Deserialize<Gta6ModPackageManifest>(Gta6PortOptions.Json) ?? throw new InvalidDataException($"{name} has an empty {ManifestEntry}.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException($"{name}: {ManifestEntry} is not a valid package manifest ({error.Message}).", error);
        }
    }

    public bool Has(string file) => entries.ContainsKey(file.Replace('\\', '/'));

    /// <summary>A file of the package, as bytes.</summary>
    public byte[] Read(string file) => ZipSafety.Read(Entry(file));

    /// <summary>
    /// A file of the package as a file on disk (the installers read packs and images from files), under a folder of this
    /// package's own that goes when it is disposed. Keeps the file's name.
    /// </summary>
    public string Extract(string file)
    {
        var entry = Entry(file);
        temporary ??= Directory.CreateTempSubdirectory("opensix-o6mod-").FullName;
        string target = System.IO.Path.Combine(temporary, entry.FullName.Replace('/', System.IO.Path.DirectorySeparatorChar));
        if (File.Exists(target))
            return target;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
        ZipSafety.Extract(entry, target);
        return target;
    }

    /// <summary>The same, or null when the package doesn't have it.</summary>
    public string? ExtractIfThere(string file) => Has(file) ? Extract(file) : null;

    ZipArchiveEntry Entry(string file)
    {
        if (zip == null)
            (zip, entries) = OpenZip(Path);
        return entries.GetValueOrDefault(file.Replace('\\', '/')) ?? throw new InvalidDataException($"{System.IO.Path.GetFileName(Path)} has no {file}.");
    }

    public void Dispose()
    {
        LetGo();
        if (temporary != null && Directory.Exists(temporary))
            Directory.Delete(temporary, recursive: true);
        temporary = null;
    }
}
