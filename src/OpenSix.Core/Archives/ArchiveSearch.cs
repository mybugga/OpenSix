using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Archives.Rpf8;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Crypto;

namespace OpenSix.Core.Archives;

public sealed record SearchHit(string FullPath, string Name, bool IsFolder, long Size)
{
    public bool InArchive { get; init; }
    public bool InConsoleRpf7 { get; init; }
    public IReadOnlyList<AudioSearchTrack> AudioTracks { get; init; } = [];
}

public readonly record struct AudioSearchTrack(uint Id, string Name);

public enum SearchArea
{
    Everywhere,
    GameFolderOnly,
    ModsFolderOnly,
}

/// <summary>Finds files and folders by name across a game folder and every archive in it, including nested ones.</summary>
public static partial class ArchiveSearch
{
    public const string ModsFolderName = "mods";

    /// <summary>Valid OpenIV wildcard masks match the whole name. Other queries use a case-insensitive substring.</summary>
    public static Func<string, bool> CreateMatcher(string pattern)
    {
        pattern = pattern.Trim();
        if ((pattern.Contains('*') || pattern.Contains('?')) && ArchiveNameMask.Parse(pattern) is { } mask)
            return mask.Matches;
        return name => name.Contains(pattern, StringComparison.OrdinalIgnoreCase);
    }

    public static void Run(string gameFolder, SearchArea area, Func<string, bool> match, GtaVKeys? keys,
        Action<SearchHit> onHit, Action<string>? onProgress, CancellationToken cancel)
        => RunRpf7(gameFolder, area, match, path => Rpf7Archive.Open(path, keys), onHit, onProgress, cancel);

    public static void RunRpf7(string path, SearchArea area, Func<string, bool> match, Func<string, Rpf7Archive> open,
        Action<SearchHit> onHit, Action<string>? onProgress, CancellationToken cancel, Action<string, Exception>? onArchiveError = null) =>
        ScanRpf7(path, area, match, open, onHit, onProgress, cancel, audio: null, onArchiveError);

    public static void RunRpf8(string gameFolder, SearchArea area, Func<string, bool> match,
        Func<string, Rpf8Archive> open, Action<SearchHit> onHit, Action<string>? onProgress, CancellationToken cancel,
        Action<string, Exception>? onArchiveError = null, string? hashQuery = null)
    {
        var alias = Rpf8HashAlias.Parse(hashQuery.AsSpan().Trim());
        RunFlatArchiveSearch(gameFolder, area, match, Rpf8Archive.IsArchiveName, open,
            archive => archive.Entries.Select(entry => new FlatEntry<Rpf8Archive>(entry.Path, entry.Size, false,
                entry.IsArchive && !entry.IsResource ? () => archive.OpenNested(entry) : null, alias?.Matches(entry) == true)),
            onHit, onProgress, cancel, onArchiveError);
    }

    public static void RunLegacy(string gameFolder, SearchArea area, Func<string, bool> match,
        Func<string, LegacyArchive> open, Action<SearchHit> onHit, Action<string>? onProgress, CancellationToken cancel,
        Action<string, Exception>? onArchiveError = null) =>
        RunFlatArchiveSearch(gameFolder, area, match, LegacyArchive.IsArchiveName, open,
            archive => archive.Entries.Select(entry => new FlatEntry<LegacyArchive>(entry.Path, entry.Size, entry.IsDirectory,
                entry.IsArchive && !entry.IsResource ? () => archive.OpenNested(entry) : null)),
            onHit, onProgress, cancel, onArchiveError);

    /// <summary>Searches GTA VI archives, whose entries are named as the browser lists them (unnamed ones by offset).</summary>
    public static void RunRpf9(string gameFolder, SearchArea area, Func<string, bool> match,
        Func<string, Rpf9Archive> open, Action<SearchHit> onHit, Action<string>? onProgress, CancellationToken cancel,
        Action<string, Exception>? onArchiveError = null) =>
        RunFlatArchiveSearch(gameFolder, area, match, Rpf9Archive.IsArchiveName, open,
            archive => archive.Entries.Select(entry => new FlatEntry<Rpf9Archive>(entry.Path, entry.Size, false,
                entry.IsArchive ? () => archive.OpenNested(entry) : null)),
            onHit, onProgress, cancel, onArchiveError);

    readonly record struct FlatEntry<TArchive>(string Path, long Size, bool IsDirectory, Func<TArchive>? OpenNested,
        bool MatchesAlias = false);

    static void RunFlatArchiveSearch<TArchive>(string gameFolder, SearchArea area, Func<string, bool> match,
        Func<string, bool> isArchiveName, Func<string, TArchive> open, Func<TArchive, IEnumerable<FlatEntry<TArchive>>> entries,
        Action<SearchHit> onHit, Action<string>? onProgress, CancellationToken cancel, Action<string, Exception>? onArchiveError)
        where TArchive : IDisposable
    {
        if (File.Exists(gameFolder))
        {
            if (area != SearchArea.ModsFolderOnly)
                VisitFile(new FileInfo(gameFolder));
        }
        else
            ScanDisk(gameFolder, area, VisitFile, folder =>
            {
                if (match(folder.Name))
                    onHit(new SearchHit(folder.FullName, folder.Name, true, 0));
            }, cancel);

        void VisitFile(FileInfo file)
        {
            cancel.ThrowIfCancellationRequested();
            if (match(file.Name))
                onHit(new SearchHit(file.FullName, file.Name, false, file.Length));
            if (isArchiveName(file.Name))
                VisitArchive(file.FullName, () => open(file.FullName));
        }

        void VisitArchive(string path, Func<TArchive> openArchive)
        {
            cancel.ThrowIfCancellationRequested();
            onProgress?.Invoke(path);
            TArchive archive;
            try
            {
                archive = openArchive();
            }
            catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or
                NotSupportedException or OverflowException)
            {
                onArchiveError?.Invoke(path, e);
                return;
            }

            using (archive)
            {
                var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in entries(archive))
                {
                    cancel.ThrowIfCancellationRequested();
                    string[] parts = entry.Path.Split('/');
                    string fullPath = path;
                    int folderCount = entry.IsDirectory ? parts.Length : parts.Length - 1;
                    for (int i = 0; i < folderCount; i++)
                    {
                        fullPath = Path.Combine(fullPath, parts[i]);
                        if (folders.Add(fullPath) && match(parts[i]))
                            onHit(new SearchHit(fullPath, parts[i], true, 0) { InArchive = true });
                    }
                    if (entry.IsDirectory)
                        continue;
                    string name = parts[^1];
                    fullPath = Path.Combine(fullPath, name);
                    if (match(name) || entry.MatchesAlias)
                        onHit(new SearchHit(fullPath, name, false, entry.Size) { InArchive = true });
                    if (entry.OpenNested != null)
                        VisitArchive(fullPath, entry.OpenNested);
                }
            }
        }
    }

    public static void RunAudioTracks(string gameFolder, SearchArea area, Func<string, bool> match, GtaVKeys? keys,
        Action<SearchHit> onHit, Action<string>? onProgress, CancellationToken cancel, IEnumerable<string> knownNames) =>
        RunRpf7AudioTracks(gameFolder, area, match, path => Rpf7Archive.Open(path, keys), keys?.AwcKey, onHit, onProgress, cancel, knownNames);

    public static void RunRpf7AudioTracks(string path, SearchArea area, Func<string, bool> match, Func<string, Rpf7Archive> open,
        byte[]? awcKey, Action<SearchHit> onHit, Action<string>? onProgress, CancellationToken cancel, IEnumerable<string> knownNames,
        Action<string, Exception>? onLocationError = null)
    {
        var audio = new AudioSearchScan(cancel, awcKey, onLocationError);
        audio.AddNames(knownNames);
        if (area == SearchArea.ModsFolderOnly)
            ReadBaseAudioNames(path, open, audio, cancel);
        ScanRpf7(path, area, match, open, onHit, onProgress, cancel, audio, onLocationError);
        audio.Publish(match, onHit);
    }

    static void ReadBaseAudioNames(string gameFolder, Func<string, Rpf7Archive> open, AudioSearchScan audio, CancellationToken cancel)
    {
        string path = Path.Combine(gameFolder, "x64", "audio", "audio_rel.rpf");
        if (!File.Exists(path))
            return;
        try
        {
            using var archive = open(path);
            foreach (var file in archive.Entries.OfType<Rpf7BinaryFile>())
            {
                cancel.ThrowIfCancellationRequested();
                if (AudioSearchScan.IsNameSource(file.Name))
                    audio.Visit(archive, file, Path.Combine(path, file.Path));
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
        }
    }

    static void ScanRpf7(string path, SearchArea area, Func<string, bool> match, Func<string, Rpf7Archive> open,
        Action<SearchHit> onHit, Action<string>? onProgress, CancellationToken cancel, AudioSearchScan? audio,
        Action<string, Exception>? onArchiveError)
    {
        if (File.Exists(path))
        {
            VisitFile(new FileInfo(path));
            return;
        }
        ScanDisk(path, area, VisitFile, folder =>
        {
            if (audio == null && match(folder.Name))
                onHit(new SearchHit(folder.FullName, folder.Name, true, 0));
        }, cancel);

        void VisitFile(FileInfo file)
        {
            cancel.ThrowIfCancellationRequested();
            if (audio != null)
                audio.Visit(file);
            else if (match(file.Name))
                onHit(new SearchHit(file.FullName, file.Name, false, file.Length));
            if (Rpf7Archive.IsArchiveName(file.Name))
            {
                onProgress?.Invoke(file.FullName);
                try
                {
                    using var archive = open(file.FullName);
                    WalkArchive(archive, file.FullName, match, onHit, onProgress, cancel, audio, onArchiveError);
                }
                catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException
                    or NotSupportedException or OverflowException)
                {
                    onArchiveError?.Invoke(file.FullName, e);
                }
            }
        }
    }

    static void ScanDisk(string gameFolder, SearchArea area, Action<FileInfo> visitFile, Action<DirectoryInfo> visitFolder,
        CancellationToken cancel)
    {
        string mods = Path.Combine(gameFolder, ModsFolderName);
        string start = area == SearchArea.ModsFolderOnly ? mods : gameFolder;
        if (!Directory.Exists(start))
            return;
        WalkDisk(new DirectoryInfo(start), area == SearchArea.GameFolderOnly ? mods : null, visitFile, visitFolder, cancel);
    }

    static void WalkDisk(DirectoryInfo dir, string? skip, Action<FileInfo> visitFile, Action<DirectoryInfo> visitFolder,
        CancellationToken cancel)
    {
        IEnumerable<FileSystemInfo> entries;
        try
        {
            entries = dir.EnumerateFileSystemInfos().ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }
        foreach (var entry in entries)
        {
            cancel.ThrowIfCancellationRequested();
            if (entry is DirectoryInfo sub)
            {
                if (skip != null && string.Equals(sub.FullName, skip, StringComparison.OrdinalIgnoreCase))
                    continue;
                visitFolder(sub);
                WalkDisk(sub, skip, visitFile, visitFolder, cancel);
            }
            else if (entry is FileInfo file)
                visitFile(file);
        }
    }

    static void WalkArchive(Rpf7Archive archive, string archivePath, Func<string, bool> match,
        Action<SearchHit> onHit, Action<string>? onProgress, CancellationToken cancel, AudioSearchScan? audio,
        Action<string, Exception>? onArchiveError)
    {
        bool console = archive.Platform != Rpf7Platform.Pc;
        foreach (var entry in archive.Entries)
        {
            cancel.ThrowIfCancellationRequested();
            if (entry.Parent == null)
                continue;
            string full = archivePath + "\\" + entry.Path;
            if (audio != null)
            {
                if (entry is Rpf7BinaryFile binary)
                    audio.Visit(archive, binary, full);
            }
            else if (match(entry.Name))
            {
                long size = entry switch
                {
                    Rpf7BinaryFile b => b.UncompressedSize,
                    Rpf7ResourceFile r => archive.GetStoredLength(r),
                    _ => 0,
                };
                onHit(new SearchHit(full, entry.Name, entry is Rpf7Directory, size) { InArchive = true, InConsoleRpf7 = console });
            }
            if (entry is Rpf7BinaryFile nested && Rpf7Archive.IsArchiveName(nested.Name))
            {
                onProgress?.Invoke(full);
                try
                {
                    using var inner = archive.OpenNested(nested);
                    WalkArchive(inner, full, match, onHit, onProgress, cancel, audio, onArchiveError);
                }
                catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException
                    or NotSupportedException or OverflowException)
                {
                    onArchiveError?.Invoke(full, error);
                }
            }
        }
    }
}
