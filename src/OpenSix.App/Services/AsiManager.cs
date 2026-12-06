using System.Diagnostics;
using System.IO;

namespace OpenSix.App.Services;

public enum AsiState
{
    Installed = 1,
    Disabled = 2,
    NotInstalled = 3,
    UpdateRequired = 4,
}

/// <summary>
/// One game plugin the ASI Manager installs: a file copied from
/// OpenSix's plugins folder into the game folder.
/// </summary>
public sealed class AsiComponent(string title, string description, string fileName, string logFile, string gameRoot)
{
    public string Title { get; } = title;
    public string Description { get; } = description;
    public string FileName { get; } = fileName;
    public string InstalledPath { get; } = Path.Combine(gameRoot, fileName);
    public string LogPath { get; } = Path.Combine(gameRoot, logFile);
    public string PayloadPath { get; } = Path.Combine(AsiManager.PayloadFolder, fileName);

    public bool HasPayload => File.Exists(PayloadPath);
    public bool IsPresent => File.Exists(InstalledPath);

    /// <summary>
    /// Not installed when the file is missing; otherwise installed unless the offered file has a higher version.
    /// Versions compare as the integer formed by their digits (1.2.0.1 → 1201); a missing installed version counts
    /// as 1000 and a missing offered one as 1001.
    /// </summary>
    public AsiState GetState()
    {
        if (!IsPresent)
            return AsiState.NotInstalled;
        long installed = VersionNumber(InstalledPath, 1000);
        long offered = HasPayload ? VersionNumber(PayloadPath, 1001) : 1001;
        return installed >= offered ? AsiState.Installed : AsiState.UpdateRequired;
    }

    public string InstalledVersion => IsPresent ? FileVersionInfo.GetVersionInfo(InstalledPath).FileVersion ?? "" : "";
    public string OfferedVersion => HasPayload ? FileVersionInfo.GetVersionInfo(PayloadPath).FileVersion ?? "" : "";

    static long VersionNumber(string path, long fallback)
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        var digits = $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}.{info.FilePrivatePart}".Replace(".", "");
        return info.FileVersion == null || !long.TryParse(digits, out long value) ? fallback : value;
    }

    /// <summary>Replaces whatever file is installed with OpenSix's copy (there is no backup, as in OpenIV).</summary>
    public void Install()
    {
        if (!HasPayload)
            throw new FileNotFoundException($"{FileName} is not included with this copy of OpenSix.", PayloadPath);
        if (File.Exists(InstalledPath))
            File.Delete(InstalledPath);
        File.Copy(PayloadPath, InstalledPath);
        if (!File.Exists(InstalledPath))
            throw new IOException($"Unable to install {Title}.");
    }

    public void Uninstall()
    {
        if (File.Exists(InstalledPath))
            File.Delete(InstalledPath);
        if (File.Exists(LogPath))
            File.Delete(LogPath);
    }
}

public sealed class AsiManager
{
    /// <summary>Where OpenSix keeps the plugin files it installs.</summary>
    public static string PayloadFolder { get; } = Path.Combine(AppContext.BaseDirectory, "plugins", "gtav");

    public AsiManager(Core.Mods.ModsFolder mods)
    {
        GameRoot = mods.GameRoot;
        // Descriptions as OpenIV's ASI Manager words them.
        Loader = new AsiComponent("ASI Loader",
            "ASI Loader is the tool that loads custom libraries with the file extension .asi into the game process.",
            mods.AsiLoaderFile, "asiloader.log", GameRoot);
        ModsPlugin = new AsiComponent("OpenSix.asi",
            "This ASI Plugin is allow your game to load modified RPF archives. It is also provides support for \"mods\" folder.",
            "OpenSix.asi", "OpenSix.log", GameRoot);
    }

    public string GameRoot { get; }
    public AsiComponent Loader { get; }
    public AsiComponent ModsPlugin { get; }
    public IReadOnlyList<AsiComponent> Components => [Loader, ModsPlugin];

    /// <summary>OpenIV's own mods plugin, which does the same job when OpenIV installed it.</summary>
    public bool IsOpenIvPluginPresent => File.Exists(Path.Combine(GameRoot, "OpenIV.asi"));

    /// <summary>The state a panel shows: an installed plugin is "disabled" while the loader is missing.</summary>
    public AsiState DisplayState(AsiComponent component)
    {
        var state = component.GetState();
        return component != Loader && state == AsiState.Installed && Loader.GetState() is not (AsiState.Installed or AsiState.UpdateRequired)
            ? AsiState.Disabled
            : state;
    }
}
