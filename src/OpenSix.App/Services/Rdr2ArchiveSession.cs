using System.IO;
using OpenSix.Core.Archives.Rpf8;
using OpenSix.Core.Formats.Rdr2;
using OpenSix.Core.Resources;

namespace OpenSix.App.Services;

public sealed class Rdr2ArchiveSession
{
    static string DefaultNamesFile => Path.Combine(Path.GetDirectoryName(Rpf8Keys.DefaultFile)!, "rdr2-names.txt");

    readonly string gameFolder;
    readonly string? oodleLibrary;
    readonly string keysFile;
    readonly string namesFile;
    readonly string userNamesFile;
    readonly string labelsFile;
    readonly string audioNamesFile;
    volatile ArchiveData data;

    sealed record ArchiveData(Rpf8Keys? Keys, ArchiveNames Names,
        IReadOnlyDictionary<uint, string>? TextKeys, Rdr2AudioTrackNames? AudioNames);

    sealed class ArchiveNames(IReadOnlyDictionary<(uint, byte), string>? reference, IReadOnlyDictionary<(uint, byte), string>? user)
    {
        public IReadOnlyDictionary<(uint, byte), string>? Reference { get; } = reference;
        public IReadOnlyDictionary<(uint, byte), string>? User { get; } = user;
        public IReadOnlyDictionary<(uint, byte), string>? Combined { get; } = Rpf8Names.Combine(reference, user);
    }

    public Rdr2ArchiveSession(string gameFolder) : this(gameFolder, Rpf8Keys.DefaultFile, DefaultNamesFile) { }

    internal Rdr2ArchiveSession(string gameFolder, string keysFile, string namesFile)
    {
        this.gameFolder = gameFolder;
        this.keysFile = keysFile;
        this.namesFile = namesFile;
        string listsFolder = Path.GetDirectoryName(Path.GetFullPath(namesFile))!;
        userNamesFile = Path.Combine(listsFolder, "rdr2-user-names.txt");
        labelsFile = Path.Combine(listsFolder, "rdr2-text-keys.txt");
        audioNamesFile = Path.Combine(listsFolder, "rdr2-audio-tracks.txt");
        string stockOodle = Path.Combine(gameFolder, "oo2core_5_win64.dll");
        oodleLibrary = File.Exists(stockOodle) ? stockOodle :
            Directory.EnumerateFiles(gameFolder, "oo2core_*_win64.dll").Order().FirstOrDefault();
        var names = new ArchiveNames(ReadLocal(namesFile, Rpf8Names.Load), ReadLocal(userNamesFile, Rpf8Names.Load));
        data = new ArchiveData(ReadLocal(keysFile, Rpf8Keys.Load), names,
            ReadLocal(labelsFile, Rpf8Names.LoadTextKeys), ReadLocal(audioNamesFile, Rdr2AudioTrackNames.Load));
    }

    public bool HasKeys => data.Keys != null;

    internal Rdr2AudioTrackNames? AudioTrackNames => data.AudioNames;

    public Rpf8Archive Open(string path)
    {
        var current = data;
        return Rpf8Archive.Open(path, current.Keys, oodleLibrary, current.Names.Combined);
    }

    internal Rsc8Resource ReadResource(byte[] resource) => Rsc8Resource.Load(resource, data.Keys, oodleLibrary);

    internal void CopyResourceSegments(Stream resource, Stream virtualOutput, Stream physicalOutput, Stream combinedOutput) =>
        Rsc8Resource.CopySegments(resource, virtualOutput, physicalOutput, combinedOutput, data.Keys, oodleLibrary);

    internal string ReadLanguageTable(byte[] resource) => LoadLanguageTable(resource).ToText(TextLabel);

    internal YldbFile LoadLanguageTable(byte[] resource) => YldbFile.Load(Rsc8Resource.Load(resource, data.Keys, oodleLibrary));

    /// <summary>The imported OpenIV name of a text label, or null.</summary>
    internal string? TextLabel(uint hash) => data.TextKeys?.GetValueOrDefault(hash);

    /// <summary>The installation's Oodle library, which compresses rebuilt resources as the stock files are.</summary>
    internal string? OodleLibrary => oodleLibrary;

    internal int ImportNames(IEnumerable<string> files)
    {
        var (names, added) = Rpf8Names.ImportArchiveLists(files, userNamesFile);
        data = data with { Names = new ArchiveNames(data.Names.Reference, names) };
        return added;
    }

    internal string? ImportKeys(string selected)
    {
        bool fromOpenIv = Path.GetExtension(selected).Equals(".exe", StringComparison.OrdinalIgnoreCase);
        var keys = fromOpenIv
            ? Rpf8KeyImport.ImportOpenIv(selected, Path.Combine(gameFolder, "RDR2.exe"))
            : Rpf8Keys.Load(selected);
        if (data.Keys is { } installed)
        {
            try
            {
                keys = installed.Merge(keys);
            }
            catch (InvalidDataException)
            {
                // A validated replacement can repair an incompatible or corrupt existing store.
            }
        }
        Validate(keys);
        keys.Save(keysFile);
        data = data with { Keys = keys };
        if (!fromOpenIv)
            return null;
        var issues = new List<string>();
        ImportList(() => data = data with { Names = new ArchiveNames(Rpf8Names.ImportOpenIv(selected, namesFile), data.Names.User) });
        ImportList(() => data = data with { TextKeys = Rpf8Names.ImportOpenIvTextKeys(selected, labelsFile) });
        ImportList(() => data = data with { AudioNames = Rdr2AudioTrackNames.ImportOpenIv(selected, audioNamesFile) });
        return issues.Count == 0 ? null : string.Join(" ", issues);

        void ImportList(Action import)
        {
            try
            {
                import();
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                issues.Add(e.Message);
            }
        }
    }

    void Validate(Rpf8Keys keys)
    {
        bool foundEncryptedArchive = false;
        foreach (string path in Directory.EnumerateFiles(gameFolder, "*.rpf"))
        {
            try
            {
                using var archive = Rpf8Archive.Open(path, keys);
                if (archive.EncryptionTag != 0xFF)
                    return;
            }
            catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
            {
                if (e is InvalidDataException or InvalidOperationException)
                    foundEncryptedArchive |= Rpf8Archive.HasMagic(path);
            }
        }
        if (foundEncryptedArchive)
            throw new InvalidDataException("The selected keys did not open any encrypted RPF8 archives in this installation.");
    }

    static T? ReadLocal<T>(string path, Func<string, T> read) where T : class
    {
        try
        {
            return File.Exists(path) ? read(path) : null;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
