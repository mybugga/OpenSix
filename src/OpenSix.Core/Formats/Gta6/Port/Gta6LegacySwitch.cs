using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// The last step of a conversion (<see cref="Gta6LegacyCopies"/>), and the way back: nothing but moves within the mods folder,
/// each of which happens whole or not at all. What is there goes to the same path under <see cref="Gta6ModsPaths.Legacy"/>, and
/// what was made for it under <see cref="Gta6ModsPaths.LegacyNew"/> takes its place. The lists that the game's reads are
/// redirected by are the first to go and the last to come: a game started in between runs without mods, and never reads data
/// that isn't theirs. The step is noted before it begins (<see cref="Gta6ModsPaths.LegacyState"/>), so one that was interrupted
/// is finished the next time the folder is used (<see cref="Recover"/>).
/// </summary>
static class Gta6LegacySwitch
{
    /// <param name="Name">A file, or the folder of the lists, relative to the mods folder.</param>
    /// <param name="HadOld">Whether it was there before.</param>
    /// <param name="HasNew">Whether it is there after.</param>
    internal sealed record Item(string Name, bool HadOld, bool HasNew);

    /// <param name="Items">What is moved, in order: the lists first.</param>
    /// <param name="GoesBack">Whether the old files are coming back, instead of the new ones in.</param>
    /// <param name="After">The mods folder as it was once the new files were in (<see cref="Fingerprint"/>).</param>
    internal sealed record Record(DateTime Made, List<Item> Items, bool GoesBack = false, bool IsDone = false, string After = "");

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Moves a file or a folder; replaced by tests, which stop in between.</summary>
    internal static Action<string, string> Move { get; set; } = WholeFile.Move;

    // Where a file of the mods folder is kept after a conversion.
    static string OldOf(string mods, Item item) => Path.Combine(mods, Gta6ModsPaths.Legacy, item.Name);

    static string NewOf(string mods, Item item) => Path.Combine(mods, Gta6ModsPaths.LegacyNew, item.Name);

    internal static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    /// <summary>The conversion that is under way, or whose old copies are kept; null for none.</summary>
    internal static Record? Load(string mods)
    {
        string path = Path.Combine(mods, Gta6ModsPaths.LegacyState);
        return File.Exists(path) ? JsonSerializer.Deserialize<Record>(File.ReadAllText(path), Json) : null;
    }

    static void Save(string mods, Record record) => WholeFile.Write(Path.Combine(mods, Gta6ModsPaths.LegacyState), JsonSerializer.Serialize(record, Json));

    /// <summary>Keeps every other OpenSix from changing the mods folder until it is let go of.</summary>
    internal static FileStream Lock(string mods)
    {
        string file = Path.Combine(mods, Gta6ModsPaths.LegacyLock);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        try
        {
            return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new IOException("The Legacy mods folder is being converted. Wait until that is done.", error);
        }
    }

    /// <summary>Puts what was made in the old files' place. When it can't, everything is as it was.</summary>
    internal static void Start(string mods, IEnumerable<Item> items)
    {
        var record = new Record(DateTime.Now, [.. items]);
        Save(mods, record);
        try
        {
            GoForward(mods, record);
        }
        catch
        {
            GoBack(mods, record);
            throw;
        }
    }

    static void GoForward(string mods, Record record)
    {
        foreach (var item in record.Items.Where(item => item.HadOld && !Exists(OldOf(mods, item))))
            Move(Path.Combine(mods, item.Name), OldOf(mods, item));
        foreach (var item in record.Items.AsEnumerable().Reverse().Where(item => item.HasNew && Exists(NewOf(mods, item))))
            Move(NewOf(mods, item), Path.Combine(mods, item.Name));
        Gta6LooseFile.WriteList(mods);
        Save(mods, record with { IsDone = true, After = Fingerprint(mods) });
        DeleteNew(mods);
        DeleteEmptyAbove(mods, record.Items.Where(item => !item.HasNew));
    }

    /// <summary>Puts the old files back in the place of what was made for them.</summary>
    internal static void GoBack(string mods, Record record)
    {
        Save(mods, record with { GoesBack = true, IsDone = false });
        foreach (var item in record.Items.Where(item => item.HasNew && (!item.HadOld || Exists(OldOf(mods, item)))))
            Delete(Path.Combine(mods, item.Name));
        foreach (var item in record.Items.AsEnumerable().Reverse().Where(item => item.HadOld && Exists(OldOf(mods, item))))
            Move(OldOf(mods, item), Path.Combine(mods, item.Name));
        Gta6LooseFile.WriteList(mods);
        File.Delete(Path.Combine(mods, Gta6ModsPaths.LegacyState));
        CleanUp(mods);
        DeleteEmptyAbove(mods, record.Items.Where(item => !item.HadOld));
    }

    /// <summary>The copies among the old files that are still there.</summary>
    internal static IEnumerable<(string Name, string Path)> OldCopies(string mods, Record record) =>
        record.Items.Where(item => item.Name != Rpf9Manifest.Folder && !item.Name.StartsWith(Gta6ModsPaths.State + @"\", StringComparison.OrdinalIgnoreCase))
            .Select(item => (item.Name, Path: OldOf(mods, item))).Where(old => File.Exists(old.Path));

    /// <summary>Whether all of the old files are still there.</summary>
    internal static bool IsWhole(string mods, Record record) => record.Items.All(item => !item.HadOld || Exists(OldOf(mods, item)));

    /// <summary>A file that was put where an old one belongs which nothing took the place of; null for none.</summary>
    internal static string? InTheWay(string mods, Record record) =>
        record.Items.FirstOrDefault(item => item is { HadOld: true, HasNew: false } && Exists(Path.Combine(mods, item.Name)))?.Name;

    /// <summary>Deletes the old files that were kept, and what notes them.</summary>
    internal static void Forget(string mods, Record record)
    {
        foreach (var item in record.Items.Where(item => item.HadOld))
            Delete(OldOf(mods, item));
        DeleteEmpty(Path.Combine(mods, Gta6ModsPaths.Legacy));
        File.Delete(Path.Combine(mods, Gta6ModsPaths.LegacyState));
    }

    /// <summary>
    /// Finishes what was interrupted: a conversion that was ready is brought to its end, one that wasn't leaves nothing behind.
    /// </summary>
    public static void Recover(string mods)
    {
        if (!Directory.Exists(Path.Combine(mods, Gta6ModsPaths.LegacyNew)) && (Load(mods) is not { } last || last.IsDone && OldCopies(mods, last).Any()))
            return;
        using var busy = Lock(mods);
        switch (Load(mods))
        {
            case { IsDone: false, GoesBack: true } record:
                GoBack(mods, record);
                break;
            case { IsDone: false } record:
                GoForward(mods, record);
                break;
            // (The user deletes old copies in Explorer, too.)
            case { } record when !OldCopies(mods, record).Any():
                Forget(mods, record);
                break;
            default:
                CleanUp(mods);
                break;
        }
    }

    /// <summary>Deletes what was made for a conversion, once nothing uses it.</summary>
    internal static void CleanUp(string mods)
    {
        DeleteNew(mods);
        Gta6ModsEdits.DeleteUnused(mods, Gta6ModsEdits.Load(mods));
        Rpf9Overlay.Collect(mods);
        Gta6TextureEdits.Collect(mods);
        foreach (string folder in new[] { Gta6ModsPaths.Legacy, Gta6ModsPaths.EditData, Rpf9Overlay.PieceFolder, Gta6LooseFile.PieceFolder })
            DeleteEmpty(Path.Combine(mods, folder));
    }

    // (Its folders are all that is left when the conversion was done. Should they stay now, they go the next time.)
    static void DeleteNew(string mods) => IfPossible(() => Delete(Path.Combine(mods, Gta6ModsPaths.LegacyNew)));

    static void IfPossible(Action delete)
    {
        try
        {
            delete();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    static void Delete(string path)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
        else if (File.Exists(path))
            File.Delete(path);
    }

    static void DeleteEmpty(string folder)
    {
        if (!Directory.Exists(folder))
            return;
        foreach (string inner in Directory.GetDirectories(folder))
            DeleteEmpty(inner);
        DeleteIfEmpty(folder);
    }

    // The folders that files were in which aren't there any more.
    static void DeleteEmptyAbove(string mods, IEnumerable<Item> gone)
    {
        foreach (var item in gone)
            for (string? folder = Path.GetDirectoryName(item.Name); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
                DeleteIfEmpty(Path.Combine(mods, folder));
    }

    static void DeleteIfEmpty(string folder)
    {
        if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
            IfPossible(() => Directory.Delete(folder));
    }

    /// <summary>
    /// Tells whether mods or the user changed something since: what the lists have the game read, and the records of it. Not
    /// where the data lies, which moves in and out of packages.
    /// </summary>
    internal static string Fingerprint(string mods)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in Rpf9Manifest.Read(mods))
            foreach (string line in file.Lines.Prepend(Path.GetFileName(file.Path)))
                hash.AppendData(Encoding.UTF8.GetBytes(line + "\n"));
        foreach (string name in new[] { Gta6LooseFile.ListFile, Gta6ModsPaths.Edits, Gta6ModsPaths.TextureEdits, Gta6ModsPaths.PedImport })
            hash.AppendData(File.Exists(Path.Combine(mods, name)) ? File.ReadAllBytes(Path.Combine(mods, name)) : [0]);
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
