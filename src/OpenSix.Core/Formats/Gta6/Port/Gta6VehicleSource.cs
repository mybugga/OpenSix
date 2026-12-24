using System.IO.Compression;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Crypto;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// A GTA V vehicle mod as the vehicle porter takes it: a .yft or a folder as they are, or a <c>dlc.rpf</c>, .zip, .rar,
/// .7z or .oiv (of the files, or of a dlc.rpf) with its models, texture dictionaries and .meta files extracted into one folder, so the
/// mod's vehicles.meta sits beside the model as in a folder mod. A DLC's tuning parts (<c>vehiclemods</c>) are left out.
/// </summary>
public static class Gta6VehicleSource
{
    static readonly string[] Extensions = [".yft", ".ytd", ".meta"];

    /// <summary>Whether <paramref name="path"/> is a mod the porter extracts first (a dlc.rpf, .zip, .rar, .7z or .oiv).</summary>
    public static bool IsPackaged(string path) => File.Exists(path) && (Gta6ModArchive.IsArchive(path) || Rpf7Archive.IsArchiveName(path));

    /// <summary>The folder to port from: <paramref name="source"/> itself, or the packaged mod extracted under <paramref name="work"/>.</summary>
    public static string Prepare(string source, string work, GtaVKeys? gtavKeys = null, Action<string>? log = null)
    {
        if (!IsPackaged(source))
            return source;
        string into = Path.Combine(Path.GetFullPath(work), "source");
        if (Directory.Exists(into))
            Directory.Delete(into, recursive: true);
        Directory.CreateDirectory(into);
        if (Gta6ModArchive.IsZip(source))
            ExtractZip(source, into, gtavKeys);
        else if (Gta6ModArchive.IsArchive(source))
            Gta6ModArchive.Unpacked(source, folder => ExtractFolder(folder, into, gtavKeys));
        else
            ExtractArchive(source, into, gtavKeys);
        // The files keep the time of the mod they came from, so an earlier Blender export of it is used again.
        var time = File.GetLastWriteTimeUtc(source);
        foreach (string file in Directory.GetFiles(into))
            File.SetLastWriteTimeUtc(file, time);
        var yfts = Directory.GetFiles(into, "*.yft").Select(Path.GetFileName).OfType<string>().ToList();
        if (yfts.Count == 0)
            throw new FileNotFoundException($"{Path.GetFileName(source)} holds no vehicle model (.yft).");
        var models = Bodies(yfts) is { Count: > 0 } bodies ? bodies : yfts.Select(Path.GetFileNameWithoutExtension).OfType<string>().ToList();
        log?.Invoke($"{Path.GetFileName(source)}: {Directory.GetFiles(into).Length} files extracted; vehicle(s): {string.Join(", ", models)}");
        return into;
    }

    /// <summary>The name of the vehicle a mod holds (its <c>_hi</c> model's, less <c>_hi</c>), read without extracting its models.</summary>
    public static string? ModelName(string source, GtaVKeys? gtavKeys = null)
    {
        if (!IsPackaged(source))
            return Path.GetFileNameWithoutExtension(Gta6VehiclePort.FindModel(source)).Replace("_hi", "", StringComparison.OrdinalIgnoreCase);
        var names = new List<string>();
        if (Gta6ModArchive.IsArchive(source))
        {
            var files = Gta6ModArchive.Names(source);
            names.AddRange(files.Where(name => name.EndsWith(".yft", StringComparison.OrdinalIgnoreCase)).Select(Path.GetFileName).OfType<string>());
            if (names.Count == 0 && files.Any(Rpf7Archive.IsArchiveName))
                Gta6ModArchive.Unpacked(source, folder =>
                {
                    foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(Rpf7Archive.IsArchiveName))
                        names.AddRange(ModelsIn(file, gtavKeys));
                });
        }
        else
            names.AddRange(ModelsIn(source, gtavKeys));
        return Bodies(names).FirstOrDefault() ?? names.Select(Path.GetFileNameWithoutExtension).FirstOrDefault();
    }

    /// <summary>
    /// The vehicles among these .yft names that have a detailed <c>_hi</c> body, by name (less <c>_hi</c>): those with
    /// their plain model beside it first. A tuning part rarely has one.
    /// </summary>
    public static IReadOnlyList<string> Bodies(IEnumerable<string> yftNames)
    {
        var stems = yftNames.Select(Path.GetFileNameWithoutExtension).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return stems.Where(stem => stem.EndsWith("_hi", StringComparison.OrdinalIgnoreCase)).Select(stem => stem[..^3])
            .OrderBy(body => stems.Contains(body) ? 0 : 1).ThenBy(body => body, StringComparer.OrdinalIgnoreCase).ToList();
    }

    static List<string> ModelsIn(string file, GtaVKeys? keys)
    {
        using var archive = Rpf7Archive.Open(file, keys);
        return [.. ArchiveModels(archive)];
    }

    static IEnumerable<string> ArchiveModels(Rpf7Archive archive)
    {
        foreach (var entry in archive.Entries.OfType<Rpf7File>())
        {
            if (IsTuning(entry.Path))
                continue;
            if (entry is Rpf7BinaryFile nestedFile && Rpf7Archive.IsArchiveName(entry.Name))
            {
                using var nested = archive.OpenNested(nestedFile);
                foreach (string name in ArchiveModels(nested).ToList())
                    yield return name;
            }
            else if (entry.Name.EndsWith(".yft", StringComparison.OrdinalIgnoreCase))
                yield return entry.Name;
        }
    }

    static void ExtractArchive(string file, string into, GtaVKeys? keys)
    {
        using var archive = Rpf7Archive.Open(file, keys);
        Extract(archive, into);
    }

    static void Extract(Rpf7Archive archive, string into)
    {
        foreach (var entry in archive.Entries.OfType<Rpf7File>())
        {
            if (IsTuning(entry.Path))
                continue;
            if (entry is Rpf7BinaryFile nestedFile && Rpf7Archive.IsArchiveName(entry.Name))
            {
                using var nested = archive.OpenNested(nestedFile);
                Extract(nested, into);
            }
            else if (Wanted(entry.Name))
                File.WriteAllBytes(Path.Combine(into, entry.Name), archive.Extract(entry));
        }
    }

    static void ExtractFolder(string folder, string into, GtaVKeys? keys)
    {
        foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            string name = Path.GetFileName(file);
            if (IsTuning(Path.GetRelativePath(folder, file)))
                continue;
            if (Rpf7Archive.IsArchiveName(name))
                ExtractArchive(file, into, keys);
            else if (Wanted(name))
                File.Copy(file, Path.Combine(into, name), overwrite: true);
        }
    }

    static void ExtractZip(string file, string into, GtaVKeys? keys)
    {
        using var zip = ZipFile.OpenRead(file);
        foreach (var entry in zip.Entries)
        {
            if (entry.Name.Length == 0 || IsTuning(entry.FullName))
                continue;
            if (Rpf7Archive.IsArchiveName(entry.Name))
            {
                string archive = Path.Combine(into, "_" + entry.Name);
                entry.ExtractToFile(archive, overwrite: true);
                try
                {
                    ExtractArchive(archive, into, keys);
                }
                finally
                {
                    File.Delete(archive);
                }
            }
            else if (Wanted(entry.Name))
                entry.ExtractToFile(Path.Combine(into, entry.Name), overwrite: true);
        }
    }

    static bool Wanted(string name) => Extensions.Contains(Path.GetExtension(name).ToLowerInvariant());

    static bool IsTuning(string path) => path.Replace('/', '\\').Contains("vehiclemods\\", StringComparison.OrdinalIgnoreCase);
}
