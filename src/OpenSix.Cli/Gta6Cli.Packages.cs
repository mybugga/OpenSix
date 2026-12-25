using System.Diagnostics.CodeAnalysis;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6.Packages;

// GTA VI mod packages (.o6mod) from the command line: what one holds, installing it into the mods folder and taking it
// out again, the installed ones, and building one from a package project.
static partial class Gta6Cli
{
    const string PackagesUsage = """
        Mod packages (.o6mod: one file with peds, vehicles, animations, particle effects, replacements, textures, ASI plugins):
        opensix gta6 package-info <file.o6mod>            what a package holds, and what is wrong with it
        opensix gta6 package-install <file.o6mod> [--yes] [--game <game>]
                                                          install a package into the mods folder (an installed version of
                                                          it comes out first). Lists what it would meet and asks first
                                                          unless --yes; a failed install takes out what it installed.
        opensix gta6 package-uninstall <id|name> [--game <game>]
                                                          take an installed package out, every item of it
        opensix gta6 package-list [--game <game>]         the packages installed in the mods folder
        opensix gta6 package-build <package.json> <out.o6mod>
                                                          build a package from a project folder laid out as the package
                                                          is (package.json, icon.png, licence.txt, content/...)
        """;

    static bool IsPackage([NotNullWhen(true)] string? file) => Path.GetExtension(file) is { } extension && extension.Equals(Gta6ModPackage.Extension, StringComparison.OrdinalIgnoreCase);

    static int PackageInfo(string file)
    {
        using var package = Gta6ModPackage.Open(file);
        var manifest = package.Manifest;
        Console.WriteLine($"{manifest.Name} {manifest.Version} by {manifest.Author}{(manifest.AuthorLink is { Length: > 0 } link ? $" ({link})" : "")}");
        Console.WriteLine($"id {manifest.Id}, format {manifest.Format}{(manifest.GameBuild is { Length: > 0 } build ? $", made for game version {build}" : "")}");
        if (!string.IsNullOrWhiteSpace(manifest.Description))
            Console.WriteLine(manifest.Description);
        foreach (var item in manifest.Items)
            Console.WriteLine($"  {item.Describe()}");
        Console.WriteLine($"{package.Files.Count} file(s){(package.Icon != null ? ", an icon" : "")}{(package.Licence != null ? ", a licence" : "")}.");
        var problems = manifest.Validate(package.Has);
        foreach (string problem in problems)
            Console.WriteLine("PROBLEM: " + problem);
        return problems.Count == 0 ? 0 : 1;
    }

    static int PackageInstall(string file, Dictionary<string, string> options)
    {
        var (game, mods) = Folders(options);
        var keys = OptionalKeys(options);
        using var package = Gta6ModPackage.Open(file);
        var check = Gta6PackageInstaller.Check(package, game, mods, keys);
        Console.WriteLine($"{package.Manifest.Name} {package.Manifest.Version}{(check.Installed is { } old ? $" (replaces the installed {old.Version})" : "")}:");
        foreach (var item in package.Manifest.Items)
            Console.WriteLine($"  {item.Describe()}");
        foreach (string warning in check.Warnings)
            Console.WriteLine("Note: " + warning);
        foreach (string problem in check.Problems)
            Console.WriteLine("PROBLEM: " + problem);
        if (!check.CanInstall)
            return 1;
        if (!options.ContainsKey("yes"))
        {
            Console.Write("Install it? [y/N] ");
            if (Console.ReadLine()?.Trim().ToLowerInvariant() is not ("y" or "yes"))
            {
                Console.WriteLine("Not installed (--yes installs without asking).");
                return 1;
            }
        }
        return PackageLog(() => Gta6PackageInstaller.Install(package, game, mods, keys, new ConsoleStatus()));
    }

    static int PackageUninstall(string idOrName, Dictionary<string, string> options)
    {
        var (game, mods) = Folders(options);
        return PackageLog(() => Gta6PackageInstaller.Uninstall(idOrName, game, mods, OptionalKeys(options), new ConsoleStatus()));
    }

    static int PackageList(Dictionary<string, string> options)
    {
        var (_, mods) = Folders(options);
        var packages = Gta6PackageInstaller.List(mods);
        foreach (var package in packages)
        {
            Console.WriteLine($"{package.Name} {package.Version} by {package.Author}  {package.Id}  installed {package.Installed:yyyy-MM-dd HH:mm}" +
                (package.Complete ? "" : "  (unfinished: uninstall it to clean up)"));
            foreach (string item in package.Items)
                Console.WriteLine($"  {item}");
        }
        Console.WriteLine($"{packages.Count} package(s) installed.");
        return 0;
    }

    static int PackageBuild(string project, string output)
    {
        var manifest = Gta6ModPackageWriter.Build(project, output);
        Console.WriteLine($"{manifest.Name} {manifest.Version} ({manifest.Items.Count} item(s)) -> {output} ({new FileInfo(output).Length:N0} bytes)");
        return 0;
    }

    // The keys when there are (a package of ASI plugins and textures installs without them; Check says when they're needed).
    static Rpf9Keys? OptionalKeys(Dictionary<string, string> options) =>
        File.Exists(options.GetValueOrDefault("keys") ?? Rpf9Keys.DefaultFile) ? LoadKeys(options) : null;

    static int PackageLog(Func<IReadOnlyList<string>> action)
    {
        try
        {
            var log = action();
            Console.Error.WriteLine();
            return PrintLog(log);
        }
        catch (Gta6PackageException error)
        {
            Console.Error.WriteLine();
            PrintLog(error.Log);
            Console.Error.WriteLine("error: " + error.Message);
            return 1;
        }
    }

    // An install's lines on one status line (the full log is printed at the end).
    sealed class ConsoleStatus : IProgress<string>
    {
        readonly ConsoleProgress line = new();
        public void Report(string value) => line.Report(new OpenSix.Core.Formats.Gta6.Gta6ImportProgress(value, 0));
    }
}
