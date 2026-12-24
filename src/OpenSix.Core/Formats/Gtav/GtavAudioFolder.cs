using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Crypto;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>
/// The audio of a GTA V installation (Legacy or Enhanced): its metadata (<c>update\update.rpf\x64\audio\config</c> and
/// <c>x64\audio</c> of every DLC pack's <c>dlc.rpf</c>, the packs first, newest first; the oldest ten packs are in
/// <c>x64w.rpf\dlcpacks</c>) and its waves. A wave container
/// <c>PACK\name</c> (the name a simple sound's container joaat is made from, as the sounds files' name tables list it) is
/// <c>name.awc</c> in the folder <c>x64\audio\sfx\PACK</c> of a DLC pack's <c>dlc.rpf</c>, or in the archive
/// <c>x64\audio\sfx\PACK.rpf</c> of update.rpf, a DLC pack or the game folder.
/// </summary>
public sealed class GtavAudioFolder : IDisposable
{
    readonly string folder;
    readonly GtaVKeys? keys;
    readonly List<Rpf7Archive> open = [];
    readonly List<(string Name, Rpf7Archive Archive)> packs = [];
    readonly Dictionary<string, Rpf7Archive?> sfx = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<uint, string> containers = [];
    readonly Dictionary<uint, Dictionary<uint, AwcTrack>?> banks = [];
    readonly Dictionary<(uint, uint), (short[], int)?> decoded = [];
    Rpf7Archive? update;

    GtavAudioFolder(string folder, GtaVKeys? keys)
    {
        this.folder = folder;
        this.keys = keys;
    }

    /// <summary>The metadata files, DLC packs' first.</summary>
    public List<GtavAudioRel> Metadata { get; } = [];

    /// <summary>True for a folder holding a GTA V installation's update archive.</summary>
    public static bool IsGtav(string folder) => File.Exists(Path.Combine(folder, "update", "update.rpf"));

    /// <summary>A GTA V install in one of the usual places (Epic, Rockstar, Steam), Legacy first since its archives are the PC ones.</summary>
    public static string? FindInstalled()
    {
        var roots = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.RootDirectory.FullName);
        string[] places = [@"Epic Games\Grand Theft Auto V Legacy", @"Epic Games\GTAV", @"Program Files\Epic Games\GTAV",
            @"Program Files\Rockstar Games\Grand Theft Auto V", @"Program Files (x86)\Steam\steamapps\common\Grand Theft Auto V",
            @"SteamLibrary\steamapps\common\Grand Theft Auto V"];
        return roots.SelectMany(root => places.Select(place => Path.Combine(root, place)))
            .FirstOrDefault(folder => IsGtav(folder) && Directory.EnumerateFiles(folder, "x64*.rpf").Any());
    }

    public static GtavAudioFolder Open(string folder, GtaVKeys? keys)
    {
        if (!IsGtav(folder))
            throw new DirectoryNotFoundException($"{folder} is not a GTA V folder (it has no update\\update.rpf).");
        var audio = new GtavAudioFolder(folder, keys);
        try
        {
            foreach (string dlcpacks in new[] { Path.Combine(folder, "update", "x64", "dlcpacks"), Path.Combine(folder, "x64", "dlcpacks") }
                .Where(Directory.Exists))
                foreach (string pack in Directory.EnumerateDirectories(dlcpacks).OrderDescending(StringComparer.OrdinalIgnoreCase))
                    if (File.Exists(Path.Combine(pack, "dlc.rpf")) && audio.Archive(Path.Combine(pack, "dlc.rpf")) is { } dlc)
                        audio.TakePack(Path.GetFileName(pack), dlc);
            audio.TakeOldPacks();
            audio.update = audio.Archive(Path.Combine(folder, "update", "update.rpf"));
            if (audio.update != null)
                audio.TakeMetadata(audio.update, @"x64\audio\config\");
            foreach (var rel in audio.Metadata)
                audio.TakeNames(rel);
        }
        catch
        {
            audio.Dispose();
            throw;
        }
        return audio;
    }

    /// <summary>Puts a mod's metadata before the game's, so its objects are found first.</summary>
    public void Prefer(GtavAudioRel rel)
    {
        Metadata.Insert(0, rel);
        TakeNames(rel);
    }

    /// <summary>A wave's samples (mono or the first channel) and rate, or null when it isn't found.</summary>
    public (short[] Samples, int Rate)? Wave(uint container, uint id)
    {
        id &= 0x1FFFFFFF;
        if (decoded.TryGetValue((container, id), out var known))
            return known;
        (short[], int)? found = null;
        if (Bank(container) is { } tracks && tracks.TryGetValue(id, out var track) && track.CanDecode)
            found = (track.Decode(), track.SampleRate);
        return decoded[(container, id)] = found;
    }

    /// <summary>The name of a container joaat, as the metadata lists it; null for one no metadata names.</summary>
    public string? ContainerName(uint container) => containers.GetValueOrDefault(container);

    public void Dispose()
    {
        foreach (var archive in open)
            archive.Dispose();
        open.Clear();
    }

    Dictionary<uint, AwcTrack>? Bank(uint container)
    {
        if (banks.TryGetValue(container, out var known))
            return known;
        Dictionary<uint, AwcTrack>? tracks = null;
        if (ContainerName(container) is { } name && name.Split('\\') is [var pack, var bank] && BankFile(pack, bank) is var (archive, file))
        {
            try
            {
                tracks = AwcContainer.Load(archive.Extract(file), keys?.AwcKey).Tracks.GroupBy(t => t.Id & 0x1FFFFFFF).ToDictionary(g => g.Key, g => g.First());
            }
            catch (Exception error) when (error is InvalidDataException or NotSupportedException)
            {
            }
        }
        return banks[container] = tracks;
    }

    (Rpf7Archive, Rpf7File)? BankFile(string pack, string bank)
    {
        string inFolder = $@"x64\audio\sfx\{pack}\{bank}.awc";
        foreach (var archive in packs.Select(p => p.Archive).Prepend(update).OfType<Rpf7Archive>())
            if (archive.Entries.OfType<Rpf7File>().FirstOrDefault(e => string.Equals(e.Path, inFolder, StringComparison.OrdinalIgnoreCase)) is { } loose)
                return (archive, loose);
        return Sfx(pack) is { } sfxArchive && sfxArchive.Entries.OfType<Rpf7File>()
            .FirstOrDefault(e => string.Equals(e.Name, bank + ".awc", StringComparison.OrdinalIgnoreCase)) is { } file ? (sfxArchive, file) : null;
    }

    // The wave pack PACK's archive: x64\audio\sfx\PACK.rpf of update.rpf, a DLC pack or the game folder.
    Rpf7Archive? Sfx(string pack)
    {
        if (sfx.TryGetValue(pack, out var known))
            return known;
        string inside = $@"x64\audio\sfx\{pack}.rpf";
        Rpf7Archive? found = null;
        foreach (var archive in packs.Select(p => p.Archive).Prepend(update).OfType<Rpf7Archive>())
            if (archive.Entries.OfType<Rpf7BinaryFile>().FirstOrDefault(e => string.Equals(e.Path, inside, StringComparison.OrdinalIgnoreCase)) is { } nested)
            {
                found = archive.OpenNested(nested);
                open.Add(found);
                break;
            }
        string loose = Path.Combine(folder, inside);
        if (found == null && File.Exists(loose))
            found = Archive(loose);
        return sfx[pack] = found;
    }

    void TakePack(string name, Rpf7Archive dlc)
    {
        packs.Add((name, dlc));
        TakeMetadata(dlc, @"x64\audio\");
    }

    void TakeOldPacks()
    {
        string path = Path.Combine(folder, "x64w.rpf");
        if (!File.Exists(path) || Archive(path) is not { } old)
            return;
        foreach (var file in old.Entries.OfType<Rpf7BinaryFile>().Where(e => e.Path.StartsWith(@"dlcpacks\", StringComparison.OrdinalIgnoreCase)
            && e.Name.Equals("dlc.rpf", StringComparison.OrdinalIgnoreCase)).OrderByDescending(e => e.Path, StringComparer.OrdinalIgnoreCase))
        {
            var dlc = old.OpenNested(file);
            open.Add(dlc);
            TakePack(file.Path.Split('\\')[1], dlc);
        }
    }

    void TakeNames(GtavAudioRel rel)
    {
        foreach (string name in rel.Names)
            containers.TryAdd(GtaHash.Joaat(name.Replace('\\', '/')), name);
    }

    void TakeMetadata(Rpf7Archive archive, string prefix)
    {
        foreach (var file in archive.Entries.OfType<Rpf7File>().Where(e => e.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && (e.Name.EndsWith(".dat151.rel", StringComparison.OrdinalIgnoreCase) || e.Name.EndsWith(".dat54.rel", StringComparison.OrdinalIgnoreCase))))
        {
            try
            {
                Metadata.Add(GtavAudioRel.Load(archive.Extract(file)));
            }
            catch (InvalidDataException)
            {
            }
        }
    }

    Rpf7Archive? Archive(string path)
    {
        try
        {
            var archive = Rpf7Archive.Open(path, keys);
            open.Add(archive);
            return archive;
        }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException or IOException)
        {
            return null;
        }
    }
}
