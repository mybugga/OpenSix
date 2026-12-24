using System.Security.Cryptography;
using System.Text.Json;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>A byte range of a game file an import overwrote in its copy under <c>mods</c>: restored from the original to undo it.</summary>
/// <param name="File">The file's path relative to the game folder (and to <c>mods</c>): <c>packs.rpf</c>, <c>data/ttdb/peds/ttdb_peds_1_3.ttpf</c>.</param>
public sealed record Gta6ImportSlot(string File, long Offset, long Length, string What);

/// <summary>
/// What OpenSix's GTA V ped imports changed in a <c>mods</c> folder (<see cref="FileName"/> in it): every byte range of every
/// copied game file they wrote, so <see cref="Uninstall"/> can put the original bytes back and remove the copies that are
/// then the same as the game's own.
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

    public void Save(string modsFolder)
    {
        string path = Path.Combine(modsFolder, FileName), temporary = path + ".tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, Json));
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>Records a range (once: a range already recorded keeps its first description).</summary>
    public void Add(string file, long offset, long length, string what)
    {
        file = Normalize(file);
        if (!Slots.Any(slot => slot.File == file && slot.Offset == offset && slot.Length == length))
            Slots.Add(new Gta6ImportSlot(file, offset, length, what));
    }

    public static string Normalize(string relative) => relative.Replace('\\', '/').TrimStart('/');

    /// <summary>
    /// Puts the original bytes back into the ranges of a copied file recorded with the given description (what an earlier
    /// import wrote there), so writing it again starts from the game's own data.
    /// </summary>
    public void Restore(string gameFolder, string modsFolder, string file, string what)
    {
        file = Normalize(file);
        var ranges = Slots.Where(slot => slot.File == file && slot.What == what).ToList();
        if (ranges.Count == 0)
            return;
        using var input = new FileStream(Path.Combine(gameFolder, file), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var output = new FileStream(Path.Combine(modsFolder, file), FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        foreach (var slot in ranges)
        {
            var bytes = new byte[slot.Length];
            input.Position = slot.Offset;
            input.ReadExactly(bytes);
            output.Position = slot.Offset;
            output.Write(bytes);
        }
    }

    /// <summary>
    /// Copies a game file into the mods folder at the same relative path, unless the copy exists: streamed, then checked
    /// against the original by SHA-256. Returns the copy's path.
    /// </summary>
    public static string EnsureCopy(string gameFolder, string modsFolder, string relative, IProgress<Gta6ImportProgress>? progress = null,
        CancellationToken cancellation = default)
    {
        string source = Path.Combine(gameFolder, relative), copy = Path.Combine(modsFolder, relative);
        if (File.Exists(copy))
        {
            if (new FileInfo(copy).Length != new FileInfo(source).Length)
                throw new InvalidOperationException($"{copy} is not the same size as the game's {relative}: it is from another version of the game.");
            return copy;
        }
        Port.Gta6ModsWriter.NeedRoom(gameFolder, modsFolder, relative);
        if (progress == null)
            Port.Gta6ModsWriter.Announce(gameFolder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        string temporary = copy + Port.Gta6ModsWriter.CopySuffix;
        long total = new FileInfo(source).Length, done = 0;
        byte[] sourceHash;
        using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20))
        using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
        using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            var buffer = new byte[4 << 20];
            int read;
            while ((read = input.Read(buffer)) > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                hasher.AppendData(buffer, 0, read);
                output.Write(buffer, 0, read);
                done += read;
                progress?.Report(new($"Copying {relative} into mods ({done / (1 << 20):N0} of {total / (1 << 20):N0} MB)", (double)done / total));
            }
            sourceHash = hasher.GetHashAndReset();
        }
        progress?.Report(new($"Checking the copy of {relative}", 1));
        byte[] copyHash;
        using (var check = new FileStream(temporary, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
            copyHash = SHA256.HashData(check);
        if (!sourceHash.AsSpan().SequenceEqual(copyHash))
        {
            File.Delete(temporary);
            throw new IOException($"The copy of {relative} does not match the original (SHA-256).");
        }
        File.Move(temporary, copy);
        return copy;
    }

    /// <summary>
    /// Undoes every recorded import: each range is copied back from the game's original file, then each copy that is then
    /// byte for byte the original is deleted, and the manifest with it. Returns what was done.
    /// </summary>
    public static List<string> Uninstall(string gameFolder, string modsFolder, IProgress<Gta6ImportProgress>? progress = null,
        CancellationToken cancellation = default)
    {
        var log = new List<string>();
        var manifest = Load(modsFolder);
        if (manifest.Slots.Count == 0)
        {
            log.Add("Nothing to uninstall: the mods folder records no GTA V ped import.");
            return log;
        }
        foreach (var group in manifest.Slots.GroupBy(slot => slot.File))
        {
            string original = Path.Combine(gameFolder, group.Key), copy = Path.Combine(modsFolder, group.Key);
            if (!File.Exists(copy))
            {
                log.Add($"{group.Key}: the copy is gone; nothing to restore.");
                continue;
            }
            using (var input = new FileStream(original, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var output = new FileStream(copy, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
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
                log.Add($"{group.Key}: now the same as the game's, so the copy in mods was removed.");
                RemoveEmptyFolders(Path.GetDirectoryName(copy)!, modsFolder);
            }
            else
                log.Add($"{group.Key}: still differs from the game's (other mods' changes), so the copy stays.");
        }
        File.Delete(Path.Combine(modsFolder, FileName));
        return log;
    }

    /// <summary>Whether two files hold the same bytes.</summary>
    public static bool SameFile(string first, string second, CancellationToken cancellation = default)
    {
        var a = new FileInfo(first);
        var b = new FileInfo(second);
        if (a.Length != b.Length)
            return false;
        using var x = new FileStream(first, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20);
        using var y = new FileStream(second, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20);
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

    /// <summary>The number of bytes in a range of two files that differ outside the given ranges (which may overlap it).</summary>
    public static long DifferencesOutside(string first, string second, long start, long length, IReadOnlyList<(long Offset, long Length)> allowed,
        CancellationToken cancellation = default)
    {
        var sorted = allowed.OrderBy(range => range.Offset).ToArray();
        using var x = new FileStream(first, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20);
        using var y = new FileStream(second, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20);
        x.Position = y.Position = start;
        var bx = new byte[4 << 20];
        var by = new byte[4 << 20];
        long differences = 0, at = start, end = start + length;
        int next = 0;
        while (at < end)
        {
            cancellation.ThrowIfCancellationRequested();
            int count = (int)Math.Min(bx.Length, end - at);
            x.ReadExactly(bx, 0, count);
            y.ReadExactly(by, 0, count);
            if (!bx.AsSpan(0, count).SequenceEqual(by.AsSpan(0, count)))
                for (int i = 0; i < count; i++)
                {
                    if (bx[i] == by[i])
                        continue;
                    long position = at + i;
                    while (next < sorted.Length && sorted[next].Offset + sorted[next].Length <= position)
                        next++;
                    if (next >= sorted.Length || position < sorted[next].Offset)
                        differences++;
                }
            at += count;
        }
        return differences;
    }

    static void RemoveEmptyFolders(string folder, string stop)
    {
        string root = Path.GetFullPath(stop);
        for (string? at = Path.GetFullPath(folder); at != null && at.Length > root.Length && at.StartsWith(root, StringComparison.OrdinalIgnoreCase);
             at = Path.GetDirectoryName(at))
        {
            if (Directory.EnumerateFileSystemEntries(at).Any())
                break;
            Directory.Delete(at);
        }
    }
}
