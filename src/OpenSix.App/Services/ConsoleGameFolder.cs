using System.IO;
using OpenSix.Core.Archives.Rpf7;

namespace OpenSix.App.Services;

internal static class ConsoleGameFolder
{
    internal static Rpf7Platform? PlatformFromId(string? id) => id?.ToLowerInvariant() switch
    {
        "pc" => Rpf7Platform.Pc,
        "cell" => Rpf7Platform.PlayStation3,
        "xenon" => Rpf7Platform.Xbox360,
        "orbis" => Rpf7Platform.PlayStation4,
        _ => null,
    };

    internal static string Title(Rpf7Platform? platform) => platform == null ? "Grand Theft Auto V"
        : $"Grand Theft Auto V ({Label(platform.Value)})";

    internal static string Label(Rpf7Platform platform) => platform switch
    {
        Rpf7Platform.PlayStation3 => "PlayStation 3",
        Rpf7Platform.Xbox360 => "Xbox 360",
        Rpf7Platform.PlayStation4 => "PlayStation 4",
        _ => throw new ArgumentOutOfRangeException(nameof(platform)),
    };

    internal static GameInstallation? TryCreate(string folder, Rpf7Platform? required = null)
    {
        if (!Directory.Exists(folder))
            return null;
        try
        {
            foreach (string path in Directory.EnumerateFiles(folder, "*.rpf"))
                if (FromArchive(path) is { } install && (required == null || install.ArchivePlatform == required))
                    return install;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return null;
    }

    internal static GameInstallation? FromArchive(string path)
    {
        if (!path.EndsWith(".rpf", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            return null;
        try
        {
            using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> header = stackalloc byte[16];
            if (input.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) != header.Length ||
                Rpf7Archive.DetectPlatform(header) is not { } platform || platform == Rpf7Platform.Pc)
                return null;
            string fullPath = Path.GetFullPath(path);
            return new GameInstallation("Grand Theft Auto V", Label(platform), Path.GetDirectoryName(fullPath)!, "")
            {
                ArchivePlatform = platform,
                ConsoleArchive = fullPath,
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static string? EncryptionKey(string? root, string archive)
    {
        if (root == null)
            return null;
        string directory = Path.TrimEndingDirectorySeparator(root);
        string prefix = Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar;
        return Path.GetFullPath(archive).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(directory, "encryption_key.bin") : null;
    }
}
