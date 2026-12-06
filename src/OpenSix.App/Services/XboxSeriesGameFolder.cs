using System.IO;
using System.Xml;
using System.Xml.Linq;
using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.App.Services;

/// <summary>
/// A Grand Theft Auto VI folder copied from an Xbox Series console, recognized by its MicrosoftGame.Config. Its archives
/// are RPF9, not RPF7, so the installation keeps the default RPF7 platform and is told apart by its executable.
/// </summary>
internal static class XboxSeriesGameFolder
{
    internal const string Title = "Grand Theft Auto VI";
    internal const string Platform = "Xbox Series";
    internal const string Executable = Rpf9Keys.ExecutableName;
    const string ConfigName = "MicrosoftGame.Config";

    internal static GameInstallation? TryCreate(string folder)
    {
        string config = Path.Combine(folder, ConfigName);
        if (!File.Exists(config) || !IsGtaVi(config))
            return null;
        return new GameInstallation(Title, Platform, Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)), Executable)
            { GameConfig = Path.GetFullPath(config) };
    }

    /// <summary>True when the config names the game or lists its Xbox Series executable.</summary>
    static bool IsGtaVi(string config)
    {
        try
        {
            using var input = File.Open(config, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (input.Length > 1024 * 1024)
                return false;
            var game = XDocument.Load(input).Root;
            if (game?.Name.LocalName != "Game")
                return false;
            bool named = game.Descendants().Any(element => element.Name.LocalName == "ShellVisuals" &&
                string.Equals((string?)element.Attribute("DefaultDisplayName"), Title, StringComparison.OrdinalIgnoreCase));
            bool listed = game.Descendants().Any(element => element.Name.LocalName == "Executable" &&
                string.Equals((string?)element.Attribute("Name"), Executable, StringComparison.OrdinalIgnoreCase));
            return named || listed;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException)
        {
            return false;
        }
    }
}
