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

    /// <summary>The file another program (Script Hook V, Ultimate ASI Loader...) put there, kept while OpenSix's is installed.</summary>
    public string BackupPath => InstalledPath + ".opensix-backup";

    /// <summary>The installed file is OpenSix's own (its version resource names OpenSix).</summary>
    public bool IsOurs => IsPresent && FileVersionInfo.GetVersionInfo(InstalledPath).ProductName == "OpenSix";

    /// <summary>What another program's file at this name says it is; null when the file is missing or OpenSix's.</summary>
    public string? ForeignDescription => IsPresent && !IsOurs
        ? FileVersionInfo.GetVersionInfo(InstalledPath) is { } info && !string.IsNullOrWhiteSpace(info.FileDescription) ? info.FileDescription : FileName
        : null;

    /// <summary>Not installed when the file is missing or another program's; otherwise installed unless the offered file is newer.</summary>
    public AsiState GetState()
    {
        if (!IsOurs)
            return AsiState.NotInstalled;
        return HasPayload && Version(InstalledPath) < Version(PayloadPath) ? AsiState.UpdateRequired : AsiState.Installed;
    }

    public string InstalledVersion => IsPresent ? FileVersionInfo.GetVersionInfo(InstalledPath).FileVersion ?? "" : "";
    public string OfferedVersion => HasPayload ? FileVersionInfo.GetVersionInfo(PayloadPath).FileVersion ?? "" : "";

    static Version Version(string path)
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
    }

    /// <summary>Puts OpenSix's copy in place: an older OpenSix copy is replaced, another program's file is kept as a backup.</summary>
    public void Install()
    {
        if (!HasPayload)
            throw new FileNotFoundException($"{FileName} is not included with this copy of OpenSix.", PayloadPath);
        if (IsOurs)
            File.Delete(InstalledPath);
        else if (IsPresent)
            File.Move(InstalledPath, File.Exists(BackupPath) ? $"{BackupPath}-{DateTime.Now:yyyyMMdd-HHmmss}" : BackupPath);
        File.Copy(PayloadPath, InstalledPath);
        if (!File.Exists(InstalledPath))
            throw new IOException($"Unable to install {Title}.");
    }

    /// <summary>Removes OpenSix's copy (never another program's file) and puts back the file it replaced.</summary>
    public void Uninstall()
    {
        if (IsOurs)
            File.Delete(InstalledPath);
        if (!IsPresent && File.Exists(BackupPath))
            File.Move(BackupPath, InstalledPath);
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

    /// <summary>The state a panel shows: an installed plugin is "disabled" while no loader (OpenSix's or another) is there.</summary>
    public AsiState DisplayState(AsiComponent component)
    {
        var state = component.GetState();
        return component != Loader && state == AsiState.Installed && !Loader.IsPresent
            ? AsiState.Disabled
            : state;
    }
}
