using System.Diagnostics;
using System.IO;

namespace OpenSix.App.Services;

internal static class GameLaunch
{
    internal const string VerifyHelp = "https://rsg.ms/verify";

    internal static ProcessStartInfo? GetStartInfo(GameInstallation game)
    {
        // Console games, GTA VI's Xbox Series files included, are browsed but not run.
        if (game.IsConsole || game.Kind == GameKind.GtaVi || !File.Exists(game.ExecutablePath))
            return null;

        bool enhanced = game.Kind == GameKind.GtaVEnhanced;
        string steamLibrary = $"{Path.DirectorySeparatorChar}steamapps{Path.DirectorySeparatorChar}common{Path.DirectorySeparatorChar}";
        if (File.Exists(Path.Combine(game.Folder, "steam_api64.dll")) ||
            (game.UsesLegacyArchives && File.Exists(Path.Combine(game.Folder, "steam_api.dll"))) ||
            game.Folder.Contains(steamLibrary, StringComparison.OrdinalIgnoreCase))
        {
            int steamApp = GameInstallations.GetSteamAppId(game.Kind);
            if (steamApp != 0)
                return new ProcessStartInfo($"steam://run/{steamApp}") { UseShellExecute = true };
        }

        if (File.Exists(Path.Combine(game.Folder, "EOSSDK-Win64-Shipping.dll")) ||
            Directory.Exists(Path.Combine(game.Folder, ".egstore")) ||
            game.Folder.Split(Path.DirectorySeparatorChar).Contains("Epic Games", StringComparer.OrdinalIgnoreCase))
        {
            string folder = Uri.EscapeDataString(game.Folder.Replace('\\', '/'));
            return new ProcessStartInfo($"com.epicgames.launcher://apps/{folder}?action=launch&silent=true")
                { UseShellExecute = true };
        }

        string[] launchers = game.Kind switch
        {
            GameKind.GtaIv => ["PlayGTAIV.exe", "LaunchGTAIV.exe"],
            GameKind.Eflc => ["LaunchEFLC.exe"],
            GameKind.MaxPayne3 => ["PlayMaxPayne3.exe"],
            GameKind.Rdr2 => ["PlayRDR2.exe"],
            _ => ["PlayGTAV.exe"],
        };
        string? launcher = launchers.Select(name => Path.Combine(game.Folder, name)).FirstOrDefault(File.Exists);
        if (launcher == null)
            return null;
        return new ProcessStartInfo(launcher)
        {
            UseShellExecute = true,
            WorkingDirectory = game.Folder,
            Arguments = game.IsGtaV && !enhanced ? "-minmodeapp=gta5" : "",
        };
    }
}
