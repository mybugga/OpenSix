using System.Globalization;
using System.Text;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Archives;

public sealed record IvPlacementHit(string SourcePath, PlacementMatch Placement);
public sealed record IvModelDefinition(string SourcePath, string Section, int LineNumber, string ModelName, string Text)
{
    public IReadOnlyList<string> TextureDictionaries { get; init; } = [];
}
public sealed record IvPlacementResults(IReadOnlyList<IvPlacementHit> Locations, IReadOnlyList<IvModelDefinition> Definitions,
    IReadOnlyList<string> Models);

public static partial class ArchiveSearch
{
    static readonly string[] IvModelExtensions = [".wdr", ".wdd", ".wft"];

    public static bool IsIvPlacementModel(string name) => IvModelExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

    public static bool TryParseIvPlacementQuery(string text, bool searchByHash, out uint hash)
    {
        text = text.Trim();
        hash = 0;
        if (text.Length == 0)
            return false;
        if (!searchByHash)
        {
            string name = Path.GetFileNameWithoutExtension(text);
            if (name.Length == 0)
                return false;
            hash = GtaHash.JoaatUtf16(name);
            return true;
        }
        if (text[0] == '$')
            return uint.TryParse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out hash);
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return uint.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out hash);
        if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ||
            value is < int.MinValue or > uint.MaxValue)
            return false;
        hash = unchecked((uint)value);
        return true;
    }

    /// <summary>Searches game-root WPL placements and loose IDE definitions by exact GTA IV model hash.</summary>
    public static IvPlacementResults SearchIvPlacements(string gameFolder, uint hash, Func<string, LegacyArchive> open,
        CancellationToken cancel, Action<string, Exception>? onError = null)
    {
        var locations = new List<IvPlacementHit>();
        var definitions = new List<IvModelDefinition>();
        var models = new List<string>();

        ScanDisk(gameFolder, SearchArea.Everywhere, file =>
        {
            if (LegacyArchive.IsArchiveName(file.Name))
                VisitArchive(file.FullName, () => open(file.FullName));
            else if (HasExtension(file.Name, ".wpl"))
                Read(file.FullName, () => AddPlacements(file.FullName, File.ReadAllBytes(file.FullName)));
            else if (HasExtension(file.Name, ".ide"))
                Read(file.FullName, () => ReadIde(file.FullName));
            else
                LearnModelSource(file.FullName, file.Name);
        }, _ => { }, cancel);
        return new IvPlacementResults(locations.AsReadOnly(), definitions.AsReadOnly(), models.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());

        void VisitArchive(string path, Func<LegacyArchive> openArchive) => Read(path, () =>
        {
            using var archive = openArchive();
            foreach (var entry in archive.Entries)
            {
                cancel.ThrowIfCancellationRequested();
                if (entry.IsDirectory)
                    continue;
                string fullPath = Path.Combine(path, entry.Path.Replace('/', Path.DirectorySeparatorChar));
                if (entry.IsArchive)
                    VisitArchive(fullPath, () => archive.OpenNested(entry));
                else if (!entry.IsResource && HasExtension(entry.Path, ".wpl"))
                    Read(fullPath, () => AddPlacements(fullPath, archive.Extract(entry)));
                else
                    LearnModelSource(fullPath, entry.Path);
            }
        });

        void AddPlacements(string path, byte[] bytes)
        {
            foreach (var match in PlacementFile.FindIvPlacements(bytes, hash, cancel))
                locations.Add(new IvPlacementHit(path, match));
        }

        void LearnModelSource(string path, string name)
        {
            if (IsIvPlacementModel(name) && GtaHash.JoaatUtf16(Path.GetFileNameWithoutExtension(name)) == hash)
                models.Add(path);
        }

        void ReadIde(string path)
        {
            using var input = new StreamReader(path, Encoding.Latin1, detectEncodingFromByteOrderMarks: true);
            var matches = new List<(IvModelDefinition Definition, string? Texture)>();
            var textureParents = new List<(string Child, string Parent)>();
            int lineNo = 0;
            string? section = null;
            while (input.ReadLine() is { } line)
            {
                cancel.ThrowIfCancellationRequested();
                lineNo++;
                int comment = line.IndexOf('#');
                string data = (comment < 0 ? line : line[..comment]).Trim();
                if (data.Length == 0)
                    continue;
                int comma = data.IndexOf(',');
                if (comma < 0)
                {
                    section = data.ToLowerInvariant() is "objs" or "tobj" or "anim" or "tanm" or "cars" or "txdp" ? data : null;
                    continue;
                }
                if (section == null)
                    continue;
                if (section.Equals("txdp", StringComparison.OrdinalIgnoreCase))
                {
                    var fields = data.Split(',', StringSplitOptions.TrimEntries);
                    if (fields is [var child, var parent] && IvIdeAssetName(child) is { } childName &&
                        IvIdeAssetName(parent) is { } parentName)
                        textureParents.Add((childName, parentName));
                    continue;
                }
                string name = data[..comma].Trim().Trim('"');
                if (GtaHash.JoaatUtf16(name) == hash)
                {
                    var fields = data.Split(',', StringSplitOptions.TrimEntries);
                    matches.Add((new IvModelDefinition(path, section, lineNo, name, line.Trim()), IvIdeAssetName(fields[1])));
                    AddDictionarySource(path, section, fields);
                }
            }
            foreach (var (definition, texture) in matches)
            {
                if (texture == null)
                    definitions.Add(definition);
                else
                    definitions.Add(definition with
                    {
                        TextureDictionaries = textureParents
                            .Where(pair => pair.Child.Equals(texture, StringComparison.OrdinalIgnoreCase))
                            .Select(pair => pair.Parent).Prepend(texture).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                    });
            }
        }

        void AddDictionarySource(string idePath, string section, string[] fields)
        {
            int field = (section.ToLowerInvariant(), fields.Length) switch
            {
                ("objs", 15) => 14,
                ("objs", 16) or ("tobj", 17 or 18) => 15,
                ("anim", 17) or ("tanm", 18) => 16,
                _ => -1,
            };
            if (field < 0)
                return;
            if (IvIdeAssetName(fields[field]) is not { } dictionary)
                return;

            string archivePath = Path.ChangeExtension(idePath, ".img");
            if (!File.Exists(archivePath))
                return;
            Read(archivePath, () =>
            {
                using var archive = open(archivePath);
                string fileName = dictionary + ".wdd";
                var entry = archive.Entries.FirstOrDefault(item => !item.IsDirectory && !item.IsArchive &&
                    item.Path.Equals(fileName, StringComparison.OrdinalIgnoreCase));
                if (entry != null)
                    models.Add(Path.Combine(archivePath, entry.Path));
            });
        }

        void Read(string path, Action action)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                action();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
                InvalidOperationException or NotSupportedException or OverflowException)
            {
                onError?.Invoke(path, error);
            }
        }
    }

    static string? IvIdeAssetName(string field)
    {
        string name = field.Trim('"');
        return name.Length == 0 || name.Equals("null", StringComparison.OrdinalIgnoreCase) ||
            name.IndexOfAny(['/', '\\', ':', '\0']) >= 0 ? null : name;
    }

    static bool HasExtension(string name, string extension) => name.EndsWith(extension, StringComparison.OrdinalIgnoreCase);
}
