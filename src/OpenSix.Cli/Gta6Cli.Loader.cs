using OpenSix.Core;
using OpenSix.Core.Mods;

// The mod loader from the command line: which one there is, and installing or updating it.
static partial class Gta6Cli
{
    static int ModsLoader(Dictionary<string, string> options)
    {
        var mods = LoaderFolder(options);
        if (options.ContainsKey("update"))
            UpdateLoader(mods);
        else
            Console.WriteLine((mods.RunnerPluginVersion is { } version ? $"The mod loader in {mods.RunnerFolder} is {version}." : "There is no mod loader" +
                (mods.RunnerFolder == null ? "." : $" in {mods.RunnerFolder}.")) + $" This OpenSix comes with {ModsFolder.LoaderVersion}.");
        return mods.RunnerPluginVersion >= ModsFolder.NeededLoader ? 0 : 1;
    }

    // The mods folder with the folder of the program that runs the game: --runner, else where its mod loader is, the one chosen
    // in the app, or one that runs.
    static ModsFolder LoaderFolder(Dictionary<string, string> options)
    {
        var (game, mods) = Folders(options);
        return new ModsFolder(game)
        {
            LoadedByRunner = true, Root = Path.GetFullPath(mods),
            RunnerFolder = options.GetValueOrDefault("runner") ?? ModsFolder.RecordedRunner(mods) ?? SavedSettings.Gta6RunnerFolder() ?? ModsFolder.FindRunningRunner(),
        };
    }

    static void UpdateLoader(ModsFolder mods)
    {
        if (!ModsFolder.IsRunnerFolder(mods.RunnerFolder))
            throw new InvalidOperationException($"{(mods.RunnerFolder == null ? "It isn't known where larp.exe, vodka.exe or tequila.exe is" : $"{mods.RunnerFolder} has no larp.exe, vodka.exe or tequila.exe")}: give the folder with --runner.");
        if (!File.Exists(ModsFolder.ShippedLoader))
            throw new FileNotFoundException($"This copy of OpenSix is missing its mod loader ({ModsFolder.ShippedLoader}).");
        if (mods.IsRunnerPluginInstalled && !mods.IsRunnerPluginOutdated(ModsFolder.ShippedLoader))
        {
            mods.RecordRunner();
            Console.WriteLine($"The mod loader in {mods.RunnerFolder} is up to date ({mods.RunnerPluginVersion}).");
            return;
        }
        if (ModsFolder.FindRunningRunner() is { } running && Path.GetFullPath(running).Equals(Path.GetFullPath(mods.RunnerFolder!), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The game is running and uses the mod loader: close it first.");
        mods.InstallRunnerPlugin(ModsFolder.ShippedLoader);
        Console.WriteLine($"The mod loader {mods.RunnerPluginVersion} is installed in {mods.RunnerFolder}. The game uses it from its next start.");
    }
}
