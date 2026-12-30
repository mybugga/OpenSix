using System.Text.Json;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>A byte range that an import overwrote in the Legacy copy of a game file: restored from the original to undo it.</summary>
/// <param name="File">The file's path relative to the game folder (and to <c>mods</c>): <c>packs.rpf</c>.</param>
public sealed record Gta6ImportSlot(string File, long Offset, long Length, string What);

/// <summary>
/// The byte ranges that the GTA V ped imports of OpenSix before 0.10 wrote into the Legacy copy of packs.rpf
/// (<see cref="FileName"/> in the <c>mods</c> folder). <see cref="Uninstall"/> puts the original bytes back and removes the
/// copy when it is then the same as the game's own. (Those they wrote into texture databases are listed with the other
/// textures now, <see cref="Port.Gta6ModsLayout"/>.)
/// </summary>
public sealed class Gta6ImportManifest
{
    public const string FileName = Port.Gta6ModsPaths.PedImport;

    public int Version { get; set; } = 1;
    public List<Gta6ImportSlot> Slots { get; set; } = [];

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static Gta6ImportManifest Load(string modsFolder)
    {
        string path = Path.Combine(modsFolder, FileName);
        return File.Exists(path) ? JsonSerializer.Deserialize<Gta6ImportManifest>(File.ReadAllText(path)) ?? new() : new();
    }

    /// <summary>Writes the record; there is none with nothing in it.</summary>
    public void Save(string modsFolder)
    {
        string path = Path.Combine(modsFolder, FileName);
        if (Slots.Count == 0)
        {
            if (File.Exists(path))
                File.Delete(path);
            return;
        }
        WholeFile.Write(path, JsonSerializer.Serialize(this, Json));
    }

    public static string Normalize(string relative) => relative.Replace('\\', '/').TrimStart('/');

    /// <summary>
    /// Undoes every recorded import: each range is copied back from the game's original file, then each copy that is then
    /// byte for byte the original is deleted, and the manifest with it. Returns what was done.
    /// </summary>
    public static List<string> Uninstall(string gameFolder, string modsFolder, IProgress<Gta6ImportProgress>? progress = null,
        CancellationToken cancellation = default)
    {
        var log = new List<string>();
        var manifest = Load(modsFolder);
        foreach (var group in manifest.Slots.GroupBy(slot => slot.File))
        {
            string original = Path.Combine(gameFolder, group.Key), copy = Path.Combine(modsFolder, group.Key);
            if (!File.Exists(copy))
            {
                log.Add($"{group.Key} isn't changed any more; nothing to restore.");
                continue;
            }
            using (var input = new FileStream(original, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var output = new FileStream(copy, FileMode.Open, FileAccess.Write, FileShare.Read))
            {
                foreach (var slot in group)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var bytes = new byte[slot.Length];
                    input.Position = slot.Offset;
                    input.ReadExactly(bytes);
                    output.Position = slot.Offset;
                    output.Write(bytes);
                }
            }
            log.Add($"{group.Key}: {group.Count()} ranges restored from the original.");
            progress?.Report(new($"Comparing {group.Key} with the original", 0));
            if (SameFile(original, copy, cancellation))
            {
                File.Delete(copy);
                log.Add($"{group.Key} is the game's own again.");
                RemoveEmptyFolders(Path.GetDirectoryName(copy)!, modsFolder);
            }
            else
                log.Add($"{group.Key} still has other mods' changes, which stay.");
        }
        File.Delete(Path.Combine(modsFolder, FileName));
        return log;
    }

    /// <summary>Whether two files hold the same bytes.</summary>
    public static bool SameFile(string first, string second, CancellationToken cancellation = default)
    {
        using var x = Gta6LooseFile.OpenRead(first);
        using var y = Gta6LooseFile.OpenRead(second);
        return Same(x, y, cancellation);
    }

    internal static bool Same(Stream x, Stream y, CancellationToken cancellation)
    {
        if (x.Length != y.Length)
            return false;
        var bx = new byte[4 << 20];
        var by = new byte[4 << 20];
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            int nx = x.ReadAtLeast(bx, bx.Length, false), ny = y.ReadAtLeast(by, by.Length, false);
            if (nx != ny || !bx.AsSpan(0, nx).SequenceEqual(by.AsSpan(0, ny)))
                return false;
            if (nx == 0)
                return true;
        }
    }

    /// <summary>Deletes a folder of the mods folder when nothing is in it any more, and those above it.</summary>
    internal static void RemoveEmptyFolders(string folder, string stop)
    {
        string root = Path.GetFullPath(stop);
        for (string? at = Path.GetFullPath(folder); at != null && at.Length > root.Length && at.StartsWith(root, StringComparison.OrdinalIgnoreCase);
             at = Path.GetDirectoryName(at))
        {
            if (!Directory.Exists(at) || Directory.EnumerateFileSystemEntries(at).Any())
                break;
            Directory.Delete(at);
        }
    }
}
