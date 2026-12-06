using System.Text;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Archives.Rpf8;

/// <summary>Imports the archive name list from the user's local OpenIV installation.</summary>
public static class Rpf8Names
{
    // The directory ID is not associated with any file, so it can index names before extension reconstruction.
    internal const byte StemExtensionId = 0xFE;
    static readonly UTF8Encoding utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    sealed class NameIndex : Dictionary<(uint, byte), string>
    {
        public Dictionary<string, Dictionary<uint, string>> Archives { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Decodes build 1502's local RDR2 dictionary and writes a replaceable local cache.</summary>
    public static IReadOnlyDictionary<(uint, byte), string> ImportOpenIv(string openIvExe, string outputPath) =>
        OpenIvArchiveNameList.Import(openIvExe, "RDR3", outputPath, ReadNames);

    public static IReadOnlyDictionary<(uint, byte), string> Load(string path) => OpenIvArchiveNameList.Load(path, ReadNames);

    /// <summary>Imports per-archive text lists named after their RPF8 archive, without changing the OpenIV cache.</summary>
    public static (IReadOnlyDictionary<(uint, byte), string> Names, int Added) ImportArchiveLists(
        IEnumerable<string> paths, string outputPath)
    {
        string target = Path.GetFullPath(outputPath);
        var names = new NameIndex();
        if (File.Exists(target))
        {
            try
            {
                AddNames(names, Load(target));
            }
            catch (InvalidDataException)
            {
                // Valid imported lists can replace an unreadable supplemental cache.
            }
        }

        int added = 0;
        foreach (string path in paths)
        {
            string scope = Path.GetFileNameWithoutExtension(path);
            if (Rpf8Archive.IsArchiveName(scope))
                scope = Path.GetFileNameWithoutExtension(scope);
            if (scope.Length == 0 || scope.Any(c => char.IsControl(c) || c is '/' or '\\'))
                throw new InvalidDataException("The name list's file name must match an archive basename.");
            var incoming = OpenIvArchiveNameList.Load(path, stream => ReadNames(stream, scope));
            added += AddNames(names, incoming);
        }
        if (added > 0)
            SaveNames(target, names);
        return (names, added);
    }

    public static IReadOnlyDictionary<(uint, byte), string>? Combine(
        IReadOnlyDictionary<(uint, byte), string>? primary, IReadOnlyDictionary<(uint, byte), string>? supplemental)
    {
        if (primary == null || supplemental == null)
            return primary ?? supplemental;
        var names = new NameIndex();
        AddNames(names, primary);
        AddNames(names, supplemental);
        return names;
    }

    static int AddNames(NameIndex destination, IReadOnlyDictionary<(uint, byte), string> source)
    {
        int added = 0;
        foreach (var (id, path) in source)
            if (destination.TryAdd(id, path))
                added++;
        if (source is NameIndex index)
            foreach (var (scope, entries) in index.Archives)
            {
                var target = ScopedNames(destination, scope);
                foreach (var (hash, path) in entries)
                    if (target.TryAdd(hash, path))
                        added++;
            }
        return added;
    }

    static void SaveNames(string target, NameIndex names)
    {
        string folder = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(folder);
        string temporary = Path.Combine(folder, $".rdr2-names-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var writer = new StreamWriter(output, utf8, leaveOpen: true))
                {
                    foreach (string path in names.Values)
                        writer.WriteLine(path);
                    foreach (var (scope, paths) in names.Archives)
                        foreach (string path in paths.Values)
                            writer.WriteLine($"{scope}\\{path}");
                }
                if (output.Length > OpenIvArchiveNameList.DecodedSizeLimit)
                    throw new InvalidDataException("The combined RDR2 name lists exceed the local dictionary size limit.");
            }
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public static IReadOnlyDictionary<uint, string> ImportOpenIvTextKeys(string openIvExe, string outputPath) =>
        OpenIvArchiveNameList.Import(openIvExe, "RDR3", outputPath, ReadTextKeys, "TextKeys");

    public static IReadOnlyDictionary<uint, string> LoadTextKeys(string path) => OpenIvArchiveNameList.Load(path, ReadTextKeys);

    static IReadOnlyDictionary<uint, string> ReadTextKeys(Stream stream)
    {
        using var reader = new StreamReader(stream, utf8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var labels = new Dictionary<uint, string>();
        try
        {
            while (reader.ReadLine() is { } line)
            {
                string label = line.Trim();
                if (label.Length != 0 && label[0] != '#')
                    labels.TryAdd(GtaHash.Joaat(label), label);
            }
        }
        catch (DecoderFallbackException error)
        {
            throw new InvalidDataException("The RDR2 text label dictionary contains invalid text.", error);
        }
        return labels;
    }

    internal static string? Resolve(IReadOnlyDictionary<(uint, byte), string>? names, string archiveName, Rpf8Entry entry)
    {
        if (names == null)
            return null;
        if (names.TryGetValue((entry.Hash, entry.ExtensionId), out string? exact))
            return exact;

        string? stem = null;
        if (names is NameIndex index && index.Archives.Count != 0 &&
            index.Archives.TryGetValue(Path.GetFileNameWithoutExtension(archiveName), out var scoped))
            scoped.TryGetValue(entry.Hash, out stem);
        stem ??= names.GetValueOrDefault((entry.Hash, StemExtensionId));
        if (stem == null || entry.ExtensionId == 0xFF)
            return stem;
        return $"{stem}.{Rpf8Archive.Extension(entry.ExtensionId) ?? $"ext{entry.ExtensionId:X2}"}";
    }

    static NameIndex ReadNames(Stream stream) => ReadNames(stream, null);

    static NameIndex ReadNames(Stream stream, string? defaultScope)
    {
        using var reader = new StreamReader(stream, utf8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var names = new NameIndex();
        string? line;
        try
        {
            while ((line = reader.ReadLine()) != null)
            {
                if (defaultScope != null)
                {
                    string path = line.Trim().Replace('\\', '/');
                    if (IsSafePath(path))
                        ScopedNames(names, defaultScope).TryAdd(GtaHash.Joaat(path), path);
                    continue;
                }
                // A single backslash separates an archive-specific container from its entry name.
                int separator = line.IndexOf('\\');
                if (separator > 0 && separator == line.LastIndexOf('\\'))
                {
                    string archive = line[..separator].Trim();
                    string path = line[(separator + 1)..].Trim();
                    if (archive.Length == 0 || !IsSafePath(path))
                        continue;
                    ScopedNames(names, archive).TryAdd(GtaHash.Joaat(path), path);
                }
                else
                {
                    string path = line.Trim().Replace('\\', '/');
                    if (IsSafePath(path))
                        names.TryAdd((GtaHash.Joaat(path), StemExtensionId), path);
                }
            }
        }
        catch (DecoderFallbackException e)
        {
            throw new InvalidDataException("The RDR2 name dictionary contains invalid text.", e);
        }
        if (names.Count == 0 && names.Archives.Count == 0)
            throw new InvalidDataException("The RDR2 name dictionary contains no valid archive paths.");
        return names;
    }

    static Dictionary<uint, string> ScopedNames(NameIndex names, string scope)
    {
        if (!names.Archives.TryGetValue(scope, out var scoped))
            names.Archives.Add(scope, scoped = []);
        return scoped;
    }

    static bool IsSafePath(string path) => path.Length != 0 && path[0] != '#' &&
        !path.Any(c => char.IsControl(c) || "<>:\"|?*".Contains(c)) &&
        !path.Split('/').Any(part => part.Length == 0 || part.EndsWith('.') || part.EndsWith(' '));
}
