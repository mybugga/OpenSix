using System.Buffers.Binary;
using System.IO;
using OpenSix.App.Browsing;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Archives.Rpf8;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gta6.Packages;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Formats.MaxPayne3;
using OpenSix.Core.Formats.Meta;
using OpenSix.Core.Formats.Rdr2;
using OpenSix.Core.Packages;
using OpenSix.Core.Resources;

namespace OpenSix.App.Services;

internal static class StartupGameTarget
{
    internal sealed record Selection(GameInstallation? Installation, IReadOnlyList<GameKind>? CompatibleGames = null,
        Rpf7Platform? RequiredPlatform = null);

    internal static Selection Select(string? target, GameInstallation? selected, IReadOnlyList<GameInstallation> installs)
    {
        if (string.IsNullOrWhiteSpace(target))
            return new(selected);

        if (BrowserPath.GetFullPath(target) is not { } fullPath)
            return new(selected);
        if (BrowserPath.Resolve(fullPath) is not { } location)
            return new(selected);
        var (path, archivePath) = location;
        if (archivePath.Count > 0 && !LegacyArchive.IsArchiveName(path))
            return new(selected);
        bool file = File.Exists(path);
        IReadOnlyList<GameInstallation> candidates = selected == null ? installs : [selected, .. installs];
        if (file && ConsoleGameFolder.FromArchive(path) is { } console)
            return new(ContainingInstallation(path, candidates.Where(candidate => candidate.ArchivePlatform == console.ArchivePlatform)) ?? console,
                [GameKind.GtaVConsole], console.ArchivePlatform);
        if (!file)
            return new(ContainingInstallation(path, candidates) ?? XboxSeriesGameFolder.TryCreate(path) ?? ConsoleGameFolder.TryCreate(path) ?? selected);

        var containing = ContainingInstallation(path, candidates);
        var association = ShellFileAssociations.Find(Path.GetExtension(path));
        var kind = DetectFileGame(path, association, out var consoleFormat);
        if (association is { ConsoleFormats.Length: > 0 })
        {
            bool consoleOnly = association.Games.Count == 1;
            if (consoleFormat is { } format)
            {
                var platformInstalls = candidates.Where(candidate => candidate.ArchivePlatform == format.Platform).ToList();
                // Shared PS4 extensions may have the same signature as a PC resource.
                bool distinctConsoleHeader = consoleOnly || format.Platform != Rpf7Platform.PlayStation4;
                var match = distinctConsoleHeader ? ContainingInstallation(path, platformInstalls) :
                    containing?.ArchivePlatform == format.Platform ? containing : null;
                if (match == null && (distinctConsoleHeader || (containing == null && selected?.ArchivePlatform == format.Platform)))
                    match = platformInstalls.FirstOrDefault();
                if (match != null || (distinctConsoleHeader && !consoleOnly))
                    return new(match, [GameKind.GtaVConsole], format.Platform);
            }
            if (consoleOnly)
                return new(containing ?? selected);
        }
        if (association == null && kind == GameKind.Unknown)
            return new(containing ?? selected);

        var supportedGames = (association?.Games ?? GameInstallations.SetupOptions().Select(option => option.Kind).Distinct().ToArray())
            .Where(candidate => (association is not { ConsoleFormats.Length: > 0 } || candidate != GameKind.GtaVConsole) &&
                Matches(candidate, kind)).ToArray();
        if (supportedGames.Length == 0)
            return new(containing ?? selected);
        var packageGames = association?.Group == ShellFileAssociations.Category.Packages
            ? PackageTargets(path, supportedGames)
            : null;
        var allowedGames = packageGames ?? supportedGames;
        var compatible = candidates.Where(candidate => allowedGames.Contains(candidate.Kind)).ToList();
        var installation = ContainingInstallation(path, compatible) ?? compatible.FirstOrDefault();
        return kind != GameKind.Unknown || packageGames != null
            ? new(installation, allowedGames)
            : new(installation ?? selected);
    }

    static GameKind[]? PackageTargets(string path, GameKind[] candidates)
    {
        if (path.EndsWith(Gta6ModPackage.Extension, StringComparison.OrdinalIgnoreCase))
            return Gta6PackageTargets(path, candidates);
        try
        {
            using var package = OivPackage.Load(path);
            var matching = candidates.Where(candidate =>
                package.SupportsGame(GameInstallations.PackageGameId(candidate))).ToArray();
            if (matching.Length > 0)
                return matching;
        }
        catch (Exception error) when (error is OivLoadException or IOException or UnauthorizedAccessException)
        {
            // The installer shows the specific error when the user opens the package.
        }
        return null;
    }

    // A GTA VI package names its game in package.json.
    static GameKind[]? Gta6PackageTargets(string path, GameKind[] candidates)
    {
        try
        {
            using var package = Gta6ModPackage.Open(path);
            return string.Equals(package.Manifest.Game, Gta6ModPackageManifest.GameId, StringComparison.OrdinalIgnoreCase) && candidates.Contains(GameKind.GtaVi)
                ? [GameKind.GtaVi]
                : null;
        }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            // The installer shows the specific error when the user opens the package.
            return null;
        }
    }

    static bool Matches(GameKind candidate, GameKind kind) => kind switch
    {
        GameKind.Unknown => true,
        GameKind.GtaIv => candidate is GameKind.GtaIv or GameKind.Eflc,
        GameKind.GtaVLegacy => candidate is GameKind.GtaVLegacy or GameKind.GtaVEnhanced,
        _ => candidate == kind,
    };

    static GameInstallation? ContainingInstallation(string path, IEnumerable<GameInstallation> candidates) =>
        candidates.Where(candidate => IsInsideInstall(path, candidate.Folder))
            .OrderByDescending(candidate => candidate.Folder.Length).FirstOrDefault();

    static bool IsInsideInstall(string path, string folder)
    {
        string root = Path.TrimEndingDirectorySeparator(folder);
        string prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        return Path.TrimEndingDirectorySeparator(path).Equals(root, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    static GameKind DetectFileGame(string path, ShellFileAssociations.FileType? association,
        out ShellFileAssociations.ConsoleResource? consoleFormat)
    {
        consoleFormat = null;
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension == ".yldb")
            return GameKind.Rdr2;
        if (extension is ".img" or ".sco" or ".wad" || GtaIvAudio.IsAudioName(path))
            return GameKind.GtaIv;
        if (extension is ".oiv" or ".o6mod" || association == null)
            return GameKind.Unknown;
        GameKind fallback = extension is ".wft" or ".wnv" ? GameKind.GtaIv : GameKind.Unknown;

        try
        {
            using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> header = stackalloc byte[16];
            int size = input.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            if (size < 4)
                return fallback;
            if (size == header.Length && association.ConsoleFormats.Length > 0)
            {
                foreach (var format in association.ConsoleFormats)
                {
                    bool littleEndian = format.Platform == Rpf7Platform.PlayStation4;
                    if ((littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(header) :
                        BinaryPrimitives.ReadUInt32BigEndian(header)) == Rsc7Resource.Magic &&
                        (littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) :
                        BinaryPrimitives.ReadUInt32BigEndian(header[4..])) == format.Version)
                    {
                        consoleFormat = format;
                        break;
                    }
                }
            }
            if (extension == ".cut")
            {
                if (header[..4].SequenceEqual("PSIN"u8))
                    return GameKind.GtaVLegacy;
                if (RbfFile.IsRbf(header[..size]))
                    return GameKind.MaxPayne3;
                input.Position = 0;
                return IvCutscene.HasTextHeader(input) ? GameKind.GtaIv : GameKind.Unknown;
            }
            if (header[..4].SequenceEqual("PSIN"u8) && Rdr2MetadataDocument.IsMetadataName(path))
            {
                input.Position = 0;
                return PsoLayoutProbe.Detect(input) switch
                {
                    PsoLayout.Rdr2 => GameKind.Rdr2,
                    PsoLayout.GtaV => GameKind.GtaVLegacy,
                    _ => GameKind.Unknown,
                };
            }
            uint primary = BinaryPrimitives.ReadUInt32LittleEndian(header);
            uint version = size >= 8 ? BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) : 0;
            return (extension, primary, version) switch
            {
                (".rpf", Rpf8Archive.Magic, _) => GameKind.Rdr2,
                (".rpf", Rpf9Archive.Magic, _) => GameKind.GtaVi,
                (".rpf", Rpf7Archive.Magic or Rpf7Archive.ConsoleMagic, _) => GameKind.GtaVLegacy,
                (".rpf", LegacyArchive.Rpf2Magic or LegacyArchive.Rpf3Magic or LegacyArchive.Img3Magic, _) => GameKind.GtaIv,
                (".rpf", LegacyArchive.Rpf4Magic, _) => GameKind.MaxPayne3,
                (".wtd", Rsc5Resource.Magic, WtdTextureDictionary.ResourceType) => GameKind.GtaIv,
                (".wtd", Rsc5Resource.Magic, MaxPayneTextureDictionaryWriter.ResourceType) => GameKind.MaxPayne3,
                (".wdr" or ".wdd", Rsc5Resource.Magic, GtaIvDrawableDictionary.ResourceType) => GameKind.GtaIv,
                (".wdr" or ".wdd", Rsc5Resource.Magic, MaxPayneDrawable.ResourceType) => GameKind.MaxPayne3,
                (".wft", Rsc5Resource.Magic, MaxPayneDrawable.FragmentResourceType) => GameKind.MaxPayne3,
                (".wpfl", Rsc5Resource.Magic, GtaIvParticleEffectsFile.ResourceType) => GameKind.GtaIv,
                (".wpfl", Rsc5Resource.Magic, MaxPayneParticleEffectsFile.ResourceType) => GameKind.MaxPayne3,
                (".wbn" or ".wbd", Rsc5Resource.Magic, CollisionBound.GtaIvResourceVersion) => GameKind.GtaIv,
                (".wbn" or ".wbd", Rsc5Resource.Magic, MaxPayneCollisionFile.ResourceType) => GameKind.MaxPayne3,
                (".wnv", Rsc5Resource.Magic, Navmesh.MaxPayneResourceVersion) => GameKind.MaxPayne3,
                (".wpl", 3, _) => GameKind.GtaIv,
                (".wpl", 5, _) => GameKind.MaxPayne3,
                (_, Rsc8Resource.Magic, _) when extension.StartsWith(".y", StringComparison.Ordinal) => GameKind.Rdr2,
                (_, Rsc7Resource.Magic, _) when extension.StartsWith(".y", StringComparison.Ordinal) => GameKind.GtaVLegacy,
                _ => fallback,
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return fallback;
        }
    }
}
