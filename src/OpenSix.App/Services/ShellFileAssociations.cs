using System.IO;
using System.Runtime.InteropServices;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Formats.Gtav;
using Microsoft.Win32;

namespace OpenSix.App.Services;

internal static class ShellFileAssociations
{
    internal enum Category { Packages, Archives, Resources }
    internal sealed record ConsoleResource(Rpf7Platform Platform, uint Version);
    internal sealed record FileType(string Extension, Category Group, IReadOnlyList<GameKind> Games, params ConsoleResource[] ConsoleFormats);

    internal const string UserClasses = @"Software\Classes";
    static readonly GameKind[] GtaV = [GameKind.GtaVLegacy, GameKind.GtaVEnhanced];
    static readonly GameKind[] GtaIv = [GameKind.GtaIv, GameKind.Eflc];
    static readonly GameKind[] Legacy = [.. GtaIv, GameKind.MaxPayne3];
    static readonly GameKind[] Rdr2 = [GameKind.Rdr2];
    static readonly GameKind[] Modern = [.. GtaV, .. Rdr2];
    static readonly GameKind[] All = [.. Modern, .. Legacy];

    internal static IReadOnlyList<FileType> FileTypes { get; } =
    [
        new(".oiv", Category.Packages, [.. GtaV, .. Legacy]),
        new(".o6mod", Category.Packages, [GameKind.GtaVi]),
        new(".rpf", Category.Archives, [.. All, GameKind.GtaVConsole, GameKind.GtaVi]),
        new(".img", Category.Archives, GtaIv),
        .. Resources(GtaV, ".ybd", ".ynv", ".ycd", ".pso", ".gxt2"),
        new(".cut", Category.Resources, [.. GtaV, .. Legacy]),
        .. Resources(Modern, ".ybn", ".ymap", ".ytyp", ".ymt", ".ymf"),
        ConsoleType(".ctd", Rpf7Platform.PlayStation3, CellTextureDictionary.ResourceVersion),
        ConsoleType(".cbn", Rpf7Platform.PlayStation3, ConsoleCollisionFile.ResourceVersion),
        ConsoleType(".cbd", Rpf7Platform.PlayStation3, ConsoleCollisionFile.ResourceVersion),
        ConsoleType(".xtd", Rpf7Platform.Xbox360, XenonTextureDictionary.ResourceVersion),
        ConsoleType(".xdr", Rpf7Platform.Xbox360, XenonDrawableBounds.ResourceVersion),
        ConsoleType(".xdd", Rpf7Platform.Xbox360, XenonDrawableBounds.ResourceVersion),
        ConsoleType(".xft", Rpf7Platform.Xbox360, XenonFragmentFile.ResourceVersion),
        ConsoleType(".xpt", Rpf7Platform.Xbox360, XenonParticleEffectsFile.ResourceVersion),
        ConsoleType(".xbn", Rpf7Platform.Xbox360, ConsoleCollisionFile.ResourceVersion),
        ConsoleType(".xbd", Rpf7Platform.Xbox360, ConsoleCollisionFile.ResourceVersion),
        OrbisType(".otd", OrbisTextureDictionary.ResourceVersion),
        OrbisType(".odr", OrbisDrawableFile.ResourceVersion),
        OrbisType(".odd", OrbisDrawableFile.ResourceVersion),
        OrbisType(".oft", OrbisFragmentFile.ResourceVersion),
        OrbisType(".opt", OrbisParticleEffectsFile.ResourceVersion),
        OrbisType(".ydr", OrbisDrawableFile.ResourceVersion, GtaV),
        OrbisType(".ydd", OrbisDrawableFile.ResourceVersion, GtaV),
        OrbisType(".yft", OrbisFragmentFile.ResourceVersion, GtaV),
        new(".ypt", Category.Resources, [.. GtaV, GameKind.GtaVConsole],
            new ConsoleResource(Rpf7Platform.PlayStation4, OrbisParticleEffectsFile.ResourceVersion),
            new ConsoleResource(Rpf7Platform.Xbox360, XenonParticleEffectsFile.ResourceVersion)),
        OrbisType(".ytd", OrbisTextureDictionary.ResourceVersion, Modern),
        .. Resources(Rdr2, ".yldb", ".yas", ".ych"),
        .. Resources(GtaIv, ".wad", ".sco", ".ivaud", ".rage_audio_file", ".rage_sound_bank"),
        .. Resources(Legacy, ".gxt", ".wtd", ".wdr", ".wdd", ".wft", ".wpl", ".wbn", ".wbd", ".wnv"),
        .. Resources([GameKind.GtaIv, GameKind.Eflc, GameKind.MaxPayne3], ".wpfl"),
        .. Resources([.. Modern, GameKind.MaxPayne3], ".awc"),
        .. Resources(All, ".oxt"),
    ];

    static FileType ConsoleType(string extension, Rpf7Platform platform, uint version) =>
        new(extension, Category.Resources, [GameKind.GtaVConsole], new ConsoleResource(platform, version));

    static FileType OrbisType(string extension, uint version, IReadOnlyList<GameKind>? pc = null) => pc == null
        ? ConsoleType(extension, Rpf7Platform.PlayStation4, version)
        : new(extension, Category.Resources, [.. pc, GameKind.GtaVConsole], new ConsoleResource(Rpf7Platform.PlayStation4, version));

    static IEnumerable<FileType> Resources(IReadOnlyList<GameKind> games, params string[] extensions) =>
        extensions.Select(extension => new FileType(extension, Category.Resources, games));

    internal static FileType? Find(string extension) => FileTypes.FirstOrDefault(type =>
        extension.Equals(type.Extension, StringComparison.OrdinalIgnoreCase));

    internal static bool IsRegistered(RegistryKey classes, string extension)
    {
        using var openWith = classes.OpenSubKey($@"{extension}\OpenWithProgids");
        return openWith?.GetValue(GetProgId(extension)) != null;
    }

    internal static void SetRegistered(RegistryKey classes, string extension, string description, bool registered, string commandLine)
    {
        string progId = GetProgId(extension);
        string openWithPath = $@"{extension}\OpenWithProgids";
        if (!registered)
        {
            using var existing = classes.OpenSubKey(openWithPath, writable: true);
            existing?.DeleteValue(progId, throwOnMissingValue: false);
            return;
        }

        using var type = classes.CreateSubKey(progId);
        type.SetValue("", description);
        using var command = type.CreateSubKey(@"shell\open\command");
        command.SetValue("", commandLine);
        using var openWith = classes.CreateSubKey(openWithPath);
        openWith.SetValue(progId, "", RegistryValueKind.String);
    }

    internal static string OpenCommand()
    {
        string process = Environment.ProcessPath ?? throw new InvalidOperationException("The OpenSix executable could not be located.");
        if (Path.GetFileNameWithoutExtension(process).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            return $"\"{process}\" \"{typeof(App).Assembly.Location}\" \"%1\"";
        return $"\"{process}\" \"%1\"";
    }

    static string GetProgId(string extension) => $"OpenSix{extension}";

    internal static void NotifyExplorer() => SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);

    [DllImport("shell32.dll")]
    static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
