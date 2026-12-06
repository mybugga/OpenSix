using System.Text;

namespace OpenSix.Core.Archives.Legacy;

public sealed record LegacyArchiveName(string ArchiveName, uint Hash, string Name);

/// <summary>Filename lookup for hashed RPF3 entries, including GTA IV's archive-specific names.</summary>
public static class LegacyArchiveNames
{
    static readonly UTF8Encoding utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    sealed class NameIndex : Dictionary<uint, string>
    {
        public Dictionary<string, Dictionary<uint, string>> Archives { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public static IReadOnlyDictionary<uint, string> ImportOpenIv(string openIvExe, string outputPath) =>
        OpenIvArchiveNameList.Import(openIvExe, "IV", outputPath, ReadNames);

    public static IReadOnlyDictionary<uint, string> Load(string path) => OpenIvArchiveNameList.Load(path, ReadNames);

    public static uint GetEntryHash(string name) => LegacyRpfWriter.GetRpf3Hash(name);

    public static IReadOnlyDictionary<uint, string>? WithLearnedNames(IReadOnlyDictionary<uint, string>? names,
        IReadOnlyList<LegacyArchiveName> aliases)
    {
        if (aliases.Count == 0)
            return names;
        var merged = new NameIndex();
        if (names != null)
            foreach (var (hash, name) in names)
                merged.Add(hash, name);
        if (names is NameIndex index)
            foreach (var (archive, scoped) in index.Archives)
                merged.Archives.Add(archive, new Dictionary<uint, string>(scoped));
        foreach (var alias in aliases)
        {
            if (!LegacyArchive.IsSafePath(alias.ArchiveName, componentOnly: true) ||
                !LegacyArchive.IsSafePath(alias.Name, componentOnly: true) || GetEntryHash(alias.Name) != alias.Hash)
                continue;
            string archive = Path.GetFileNameWithoutExtension(alias.ArchiveName);
            if (!merged.Archives.TryGetValue(archive, out var scoped))
                merged.Archives.Add(archive, scoped = []);
            scoped[alias.Hash] = alias.Name;
        }
        return merged;
    }

    public static int CountNames(IReadOnlyDictionary<uint, string> names) =>
        names.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count() +
        (names is NameIndex index ? index.Archives.Values.Sum(archive => archive.Count) : 0);

    internal static string? Resolve(IReadOnlyDictionary<uint, string>? names, string archiveName, uint hash)
    {
        if (names is NameIndex index && index.Archives.TryGetValue(Path.GetFileNameWithoutExtension(archiveName), out var scoped) &&
            scoped.TryGetValue(hash, out string? name))
            return name;
        return names?.GetValueOrDefault(hash);
    }

    static NameIndex ReadNames(Stream source)
    {
        using var reader = new StreamReader(source, utf8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var names = new NameIndex();
        try
        {
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                int separator = line.IndexOf('\\');
                if (separator > 0 && separator == line.LastIndexOf('\\'))
                {
                    string archive = line[..separator].Trim();
                    string name = line[(separator + 1)..].Trim();
                    if (!LegacyArchive.IsSafePath(archive, componentOnly: true) || !LegacyArchive.IsSafePath(name, componentOnly: false))
                        continue;
                    if (!names.Archives.TryGetValue(archive, out var scoped))
                        names.Archives.Add(archive, scoped = []);
                    scoped.TryAdd(GetEntryHash(name), name);
                }
                else
                {
                    string name = line.Trim().Replace('\\', '/');
                    if (name.StartsWith('#') || !LegacyArchive.IsSafePath(name, componentOnly: false))
                        continue;
                    names.TryAdd(GetEntryHash(name), name);
                    names.TryAdd(GetEntryHash(Path.GetFileName(name)), name);
                }
            }
        }
        catch (DecoderFallbackException e)
        {
            throw new InvalidDataException("The GTA IV archive name dictionary contains invalid text.", e);
        }
        return names;
    }
}
