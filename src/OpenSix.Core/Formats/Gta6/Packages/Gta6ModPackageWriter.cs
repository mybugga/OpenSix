using System.IO.Compression;
using System.Text.Json;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Packages;

namespace OpenSix.Core.Formats.Gta6.Packages;

/// <summary>
/// Writes mod packages (<see cref="Gta6ModPackage"/>): from a manifest and its files, or from a package project, a folder
/// laid out as the package is (<c>package.json</c>, <c>icon.png</c>, <c>licence.txt</c>, <c>content/...</c>), which the
/// builder saves and <c>opensix gta6 package-build</c> reads.
/// </summary>
public static class Gta6ModPackageWriter
{
    // Files that are zips already (packs) or compressed media are stored as they are.
    static readonly string[] StoredExtensions = [Gta6ModelPack.Extension, Gta6VehiclePackManifest.Extension,
        Gta6ObjectPack.Extension, Gta6WeaponPack.Extension, ".png", ".zip"];

    /// <summary>
    /// Writes a package: the manifest and the files it names (path in the package -> file on disk), plus <c>icon.png</c> and
    /// <c>licence.txt</c> when given. Refuses a manifest with problems (<see cref="Gta6ModPackageManifest.Validate"/>) and
    /// files past the sizes a package may hold, and notes in it the mod loader its items need (<see cref="Gta6LoaderNeeds"/>).
    /// Written beside the target first and moved over it.
    /// </summary>
    public static void Write(string path, Gta6ModPackageManifest manifest, IReadOnlyDictionary<string, string> files)
    {
        var named = files.ToDictionary(f => f.Key.Replace('\\', '/'), f => f.Value, StringComparer.OrdinalIgnoreCase);
        var problems = manifest.Validate(named.ContainsKey);
        if (problems.Count > 0)
            throw new InvalidDataException("The package can't be written:" + Environment.NewLine + string.Join(Environment.NewLine, problems));
        foreach (var (name, source) in named)
        {
            if (!ZipSafety.IsSafeName(name) || name.Equals(Gta6ModPackage.ManifestEntry, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"\"{name}\" can't be a file of a package.");
            if (new FileInfo(source).Length > ZipSafety.MaxEntrySize)
                throw new InvalidDataException($"{source} is over {ZipSafety.MaxEntrySize >> 30} GB, more than a package may hold in one file.");
        }
        if (named.Values.Sum(source => new FileInfo(source).Length) > ZipSafety.MaxTotalSize)
            throw new InvalidDataException($"The files are over {ZipSafety.MaxTotalSize >> 30} GB together, more than a package may hold.");

        manifest.MinModLoader = Gta6LoaderNeeds.Of(manifest, named.GetValueOrDefault)?.ToString();
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        string temporary = path + ".tmp";
        using (var zip = ZipFile.Open(temporary, ZipArchiveMode.Create))
        {
            using (var stream = zip.CreateEntry(Gta6ModPackage.ManifestEntry).Open())
                JsonSerializer.Serialize(stream, manifest, Gta6PortOptions.Json);
            foreach (var (name, source) in named.OrderBy(f => f.Key, StringComparer.Ordinal))
                zip.CreateEntryFromFile(source, name, StoredExtensions.Contains(System.IO.Path.GetExtension(name), StringComparer.OrdinalIgnoreCase)
                    ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
        }
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>
    /// Builds a package from a project's <c>package.json</c>: the files its items name, and the icon and licence beside it
    /// when there are, all from the project folder at their package paths.
    /// </summary>
    public static Gta6ModPackageManifest Build(string projectManifest, string output)
    {
        string folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(projectManifest))!;
        var manifest = Gta6ModPackage.ReadManifest(File.ReadAllBytes(projectManifest), System.IO.Path.GetFileName(projectManifest));
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in manifest.Items.SelectMany(item => item.PackageFiles()).Append(Gta6ModPackage.IconEntry).Append(Gta6ModPackage.LicenceEntry))
            if (!string.IsNullOrWhiteSpace(file) && ZipSafety.IsSafeName(file) && System.IO.Path.Combine(folder, file) is var source && File.Exists(source))
                files[file] = source;
        Write(output, manifest, files);
        return manifest;
    }
}
