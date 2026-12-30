namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>The room an install needs on the mods folder's drive.</summary>
/// <param name="Backups">Files it backs up first, by the backups' paths in the mods folder.</param>
/// <param name="Working">Bytes for files that are only there while it works, and for what it adds.</param>
public sealed record Gta6SpaceNeed(IReadOnlyList<(string Name, long Length)> Backups, long Working = 0);

/// <summary>Whether the mods folder's drive has room for what an install writes, asked before it writes anything.</summary>
public static class Gta6ModsRoom
{
    const long ToSpare = 256L << 20;

    /// <summary>The free space of the drive a mods folder is on; replaced by tests.</summary>
    internal static Func<string, long> FreeSpace { get; set; } = modsFolder => new DriveInfo(Path.GetPathRoot(Path.GetFullPath(modsFolder))!).AvailableFreeSpace;

    /// <summary>Refuses with <see cref="Problem(string, Gta6SpaceNeed)"/>.</summary>
    public static void Need(string modsFolder, Gta6SpaceNeed need)
    {
        if (Problem(modsFolder, need) is { } problem)
            throw new IOException(problem);
    }

    /// <summary>What to say when the mods folder's drive has no room for what an install needs; null when it has.</summary>
    public static string? Problem(string modsFolder, Gta6SpaceNeed need) =>
        need is { Backups.Count: 0, Working: 0 } || Path.GetPathRoot(Path.GetFullPath(modsFolder)) is not [var drive, ':', ..] ? null
            : Problem(need, FreeSpace(modsFolder), drive);

    internal static string? Problem(Gta6SpaceNeed need, long free, char drive)
    {
        long needed = need.Backups.Sum(backup => backup.Length) + need.Working + ToSpare;
        return needed <= free ? null
            : $"Not enough free space on drive {drive}: {Size(needed)} needed, {Size(free)} free." + (need.Backups.Count == 0 ? ""
                : $" {string.Join(", ", need.Backups.Select(backup => $"{Path.GetFileNameWithoutExtension(backup.Name)} ({Size(backup.Length)})"))} has to be backed up first.");
    }

    public static string Size(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):N1} GB" : $"{Math.Max(1, bytes >> 20):N0} MB";

    // Also of a file that is a link, whose own length is 0.
    internal static long LengthOf(string file)
    {
        using var handle = File.OpenHandle(file, share: FileShare.ReadWrite);
        return RandomAccess.GetLength(handle);
    }
}
