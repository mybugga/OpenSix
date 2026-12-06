using System.IO;
using System.Text.Json;
using OpenSix.Core.Archives;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Crypto;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Packages;

namespace OpenSix.App.Services;

public sealed class LegacyArchiveSession
{
    readonly GameInstallation game;
    readonly string keyFile;
    readonly string namesFile;
    readonly string textNamesFile;
    readonly string audioNamesFile;
    readonly string facialNamesFile;
    readonly string learnedNamesFile;
    readonly object namesLock = new();
    IReadOnlyDictionary<uint, string>? importedNames;
    IReadOnlyList<LegacyArchiveName> learnedNames;
    volatile byte[]? key;
    volatile IReadOnlyDictionary<uint, string>? names;
    volatile IReadOnlyDictionary<uint, string>? textNames;
    volatile IReadOnlyDictionary<uint, string>? audioNames;
    volatile IReadOnlyDictionary<uint, string>? facialNames;
    volatile AwcTrackNames? maxPayneAudioNames;

    public LegacyArchiveSession(GameInstallation game) : this(game, GtaVKeys.DefaultDirectory) { }

    internal LegacyArchiveSession(GameInstallation game, string dataFolder)
    {
        this.game = game;
        string family = game.Kind == GameKind.MaxPayne3 ? "mp3" : "gtaiv";
        keyFile = Path.Combine(dataFolder, family + "_aes_key.dat");
        namesFile = Path.Combine(dataFolder, family + "_names.txt");
        textNamesFile = Path.Combine(dataFolder, family + "_text_keys.txt");
        audioNamesFile = Path.Combine(dataFolder, family + "_audio_tracks.txt");
        facialNamesFile = Path.Combine(dataFolder, family + "_facial_animations.txt");
        learnedNamesFile = Path.Combine(dataFolder, family + "_learned_archive_names.json");
        key = ReadLocal(keyFile, ReadKey);
        importedNames = ReadLocal(namesFile, LegacyArchiveNames.Load);
        learnedNames = ReadLocal(learnedNamesFile, ReadLearnedNames) ?? [];
        RefreshNames();
        textNames = ReadLocal(textNamesFile, GxtNames.Load);
        if (game.Kind == GameKind.MaxPayne3)
            maxPayneAudioNames = ReadLocal(audioNamesFile, AwcTrackNames.Load);
        else
        {
            audioNames = ReadLocal(audioNamesFile, GtaIvAudioNames.Load);
            facialNames = ReadLocal(facialNamesFile, WadFacialNames.Load);
        }
    }

    public bool HasKey => key != null;
    internal GameKind Kind => game.Kind;
    internal string GameFolder => game.Folder;
    internal IReadOnlyDictionary<uint, string>? TextNames => textNames;
    internal IReadOnlyDictionary<uint, string>? AudioTrackNames => audioNames;
    internal AwcTrackNames? MaxPayneAudioNames => maxPayneAudioNames;

    internal string? ResolveAnimationTrackValue(WadTrack track, uint value) => !track.HasEventHashes ? null :
        (track.Usage == 134 ? facialNames : audioNames)?.GetValueOrDefault(value);

    internal AwcContainer ReadMaxPayneAudio(byte[] data)
    {
        var audio = AwcContainer.LoadMaxPayne3(data);
        return maxPayneAudioNames?.UseIn(audio) ?? audio;
    }

    internal void ExportMaxPayneAudio(string descriptorPath, string bank, byte[] data) =>
        AwcOpenFormats.ExportMaxPayne3(descriptorPath, data, id => maxPayneAudioNames?.Resolve(bank, id));

    internal int ImportMaxPayneAudioNames(string path)
    {
        var imported = AwcTrackNames.ImportOpenIv(path, audioNamesFile);
        maxPayneAudioNames = imported;
        return imported.Count;
    }

    internal int ImportMaxPayneTextNames(string path)
    {
        string source = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "Games", "Payne", "strings", "TextKeys.dat");
        if (!File.Exists(source))
            return 0;
        try
        {
            var imported = GxtNames.ImportMaxPayneOpenIv(path, textNamesFile);
            textNames = imported;
            return imported.Count;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.WriteLine($"Max Payne 3 text labels could not be imported. {error.Message}");
            return 0;
        }
    }

    internal ScoScript ReadScript(byte[] data) => ScoScript.Load(data, key);

    internal string? FindPlacementName(uint hash) => names?.GetValueOrDefault(hash);

    public LegacyArchive Open(string path) => LegacyArchive.Open(path, key, names);

    internal (T Value, string? NameCacheError) Update<T>(string path, Func<LegacyArchiveEditPath, T> action)
    {
        LegacyArchiveName[] addedNames = [];
        T value = LegacyArchiveEditPath.Update(path, key, names, edit =>
        {
            T result = action(edit);
            addedNames = edit.LearnedNames.ToArray();
            return result;
        });
        return (value, RememberNames(addedNames));
    }

    internal void Rebuild(string path) => LegacyArchiveEditPath.Rebuild(path, key, names);

    internal void Create(string path, LegacyArchiveFormat format) => LegacyArchiveEditPath.Create(path, format, key);

    internal OivInstallResult InstallPackage(OivPackage package, string gameId, OivContentSection section, Action<string> log)
    {
        var installer = new OivLegacyInstaller(package, game.Folder, gameId, section, key, names, log);
        var result = installer.Install();
        if (RememberNames(installer.LearnedNames.ToArray()) is { } error)
            log($"Could not save the archive names learned during installation. {error}");
        return result;
    }

    internal bool DiscoverKey(CancellationToken cancellationToken)
    {
        byte[]? found = game.Kind == GameKind.MaxPayne3
            ? LegacyArchiveKeys.FindMaxPayne3(game.ExecutablePath, cancellationToken)
            : LegacyArchiveKeys.FindGtaIv(game.ExecutablePath, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (found == null)
            return false;
        key = found;
        return true;
    }

    internal void ImportKey(string path)
    {
        byte[] imported = ReadKey(path);
        WriteLocal(keyFile, temp => File.WriteAllBytes(temp, imported));
        key = imported;
    }

    internal int ImportNames(string path)
    {
        var imported = ReadNames(path);
        if (imported.Count == 0)
            throw new InvalidDataException("The archive filename list is empty.");
        WriteLocal(namesFile, temp => File.WriteAllLines(temp, imported.Values.Distinct(StringComparer.OrdinalIgnoreCase)));
        SetImportedNames(imported);
        return imported.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count();
    }

    internal int ImportOpenIvNames(string path)
    {
        if (game.Kind == GameKind.MaxPayne3)
            throw new InvalidDataException("This OpenIV filename list is for GTA IV and Episodes from Liberty City.");
        var imported = LegacyArchiveNames.ImportOpenIv(path, namesFile);
        SetImportedNames(imported);
        string source = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "Games", "IV", "strings");
        ImportOptional("TextKeys.dat", "text labels", () => textNames = GxtNames.ImportOpenIv(path, textNamesFile));
        ImportOptional("AudioTracks.dat", "audio track names", () => audioNames = GtaIvAudioNames.ImportOpenIv(path, audioNamesFile));
        ImportOptional("FacialAnimations.dat", "facial animation names", () => facialNames = WadFacialNames.ImportOpenIv(path, facialNamesFile));
        return LegacyArchiveNames.CountNames(imported);

        void ImportOptional(string fileName, string kind, Action import)
        {
            if (!File.Exists(Path.Combine(source, fileName)))
                return;
            try
            {
                import();
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.WriteLine($"GTA IV {kind} could not be imported. {e.Message}");
            }
        }
    }

    void SetImportedNames(IReadOnlyDictionary<uint, string> imported)
    {
        lock (namesLock)
        {
            importedNames = imported;
            RefreshNames();
        }
    }

    void RefreshNames() => names = learnedNames.Count == 0
        ? importedNames
        : LegacyArchiveNames.WithLearnedNames(importedNames, learnedNames);

    string? RememberNames(LegacyArchiveName[] additions)
    {
        if (additions.Length == 0)
            return null;

        lock (namesLock)
        {
            learnedNames = learnedNames.Concat(additions)
                .GroupBy(entry => (entry.ArchiveName.ToUpperInvariant(), entry.Hash)).Select(group => group.Last()).ToArray();
            RefreshNames();
            try
            {
                WriteLocal(learnedNamesFile, temp => File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(learnedNames)));
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return e.Message;
            }
        }
    }

    static LegacyArchiveName[] ReadLearnedNames(string path)
    {
        using var input = File.OpenRead(path);
        return JsonSerializer.Deserialize<LegacyArchiveName[]>(input)?.Where(entry =>
            entry != null && !string.IsNullOrWhiteSpace(entry.ArchiveName) && !string.IsNullOrWhiteSpace(entry.Name) &&
            LegacyArchiveNames.GetEntryHash(entry.Name) == entry.Hash).ToArray() ?? [];
    }

    byte[] ReadKey(string path) => game.Kind == GameKind.MaxPayne3
        ? LegacyArchiveKeys.LoadMaxPayne3(path)
        : LegacyArchiveKeys.LoadGtaIv(path);

    static Dictionary<uint, string> ReadNames(string path)
    {
        char[] invalid = ['<', '>', ':', '"', '|', '?', '*'];
        var result = new Dictionary<uint, string>();
        foreach (string line in File.ReadLines(path))
        {
            string name = line.Trim().Replace('\\', '/');
            if (name.Length == 0 || name.StartsWith('#') || name.Any(c => char.IsControl(c) || invalid.Contains(c)) ||
                name.Split('/').Any(part => part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ')))
                continue;
            result.TryAdd(LegacyArchiveNames.GetEntryHash(name), name);
            result.TryAdd(LegacyArchiveNames.GetEntryHash(Path.GetFileName(name)), name);
        }
        return result;
    }

    static T? ReadLocal<T>(string path, Func<string, T> read) where T : class
    {
        try
        {
            return File.Exists(path) ? read(path) : null;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    static void WriteLocal(string path, Action<string> write)
    {
        string folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        string temp = Path.Combine(folder, $".legacy-archive-{Guid.NewGuid():N}.tmp");
        try
        {
            write(temp);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
