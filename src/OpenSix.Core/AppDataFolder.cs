namespace OpenSix.Core;

/// <summary>
/// OpenSix keeps its settings, profiles, keys and name lists under %LOCALAPPDATA%\OpenSix. Before the rename the folder
/// was %LOCALAPPDATA%\ClosedIV; its contents are copied over the first time OpenSix starts, and the old folder is left
/// in place.
/// </summary>
public static class AppDataFolder
{
    /// <summary>
    /// Names another folder to use instead, so a test or measurement run never reads or saves the user's settings.
    /// Setting LOCALAPPDATA does not do this: Windows finds that folder through the shell, not the variable.
    /// </summary>
    public const string OverrideVariable = "OPENSIX_DATA_FOLDER";

    public static string Path => Instead.Value ?? folder;

    /// <summary>Another folder for a test and all it starts, beside others that use this one.</summary>
    internal static readonly AsyncLocal<string?> Instead = new();

    static readonly string folder = Environment.GetEnvironmentVariable(OverrideVariable) is { Length: > 0 } named
        ? System.IO.Path.GetFullPath(named)
        : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenSix");

    static bool Overridden => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(OverrideVariable));

    static string PreviousPath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClosedIV");

    /// <summary>Copies the ClosedIV folder to the OpenSix one when only the old folder exists.</summary>
    public static void MovePreviousSettings()
    {
        try
        {
            if (Overridden || Directory.Exists(Path) || !Directory.Exists(PreviousPath))
                return;
            // Copied into a staging folder first, so a failure part way never leaves a half-filled OpenSix folder.
            string staging = Path + ".moving";
            if (Directory.Exists(staging))
                Directory.Delete(staging, recursive: true);
            Copy(PreviousPath, staging);
            Directory.Move(staging, Path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Starting with default settings is better than not starting.
        }
    }

    static void Copy(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.EnumerateFiles(source))
            File.Copy(file, System.IO.Path.Combine(destination, System.IO.Path.GetFileName(file)));
        foreach (string folder in Directory.EnumerateDirectories(source))
            Copy(folder, System.IO.Path.Combine(destination, System.IO.Path.GetFileName(folder)));
    }
}
