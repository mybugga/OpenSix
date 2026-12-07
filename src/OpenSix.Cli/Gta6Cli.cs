using System.Globalization;
using OpenSix.Core.Archives.Rpf9;

static class Gta6Cli
{
    const string Usage = """
        opensix gta6 ls <archive>                         list the archive's entries (index, path, sizes)
        opensix gta6 replace <archive> <entry> <input>    replace an entry's data IN PLACE (keeps the table and
                                                          trailer byte-identical, which is what GTA VI requires).
                                                          Refuses when the replacement does not fit the entry's slot
                                                          or the entry is nested/resource/payload-encrypted.
        opensix gta6 replace-table <archive> <entry> <input>
                                                          Replace by rewriting the archive table. Larger replacements
                                                          fit, but the game may refuse the resulting archive because
                                                          its trailer no longer matches the table.

        opensix gta6 import-ped <gtav-ped-folder|part.ydd> --target jason [--outfit current|all] [--mods <game>\mods]
                                [--game <game>] [--only top,bottom,shoes,head,skin,eyes,hair,beard] [--eyes on|off]
                                [--dry-run] [--full-check]
                                                          Import a GTA V ped (component .ydd/.ytd files, .yft skeleton)
                                                          onto a GTA VI ped, in place in copies under mods: its upper body
                                                          over every top the target's outfits wear, lower body over
                                                          trousers and shorts, feet over shoes and boots, head shape and
                                                          face texture, skin tone, and short grooms over its hair and
                                                          beard. --outfit all (the default) takes every outfit's parts,
                                                          so it works whatever a saved game wears. --dry-run prints the
                                                          plan only. --target takes jason or a ped model name.
        opensix gta6 uninstall-ped [--mods <game>\mods] [--game <game>]
                                                          Undo every GTA V ped import: restore the original bytes of
                                                          every slot it wrote and remove copies that are then the same.

        <entry> is either an entry index (printed by `ls`) or the entry's path inside the archive. For a path, the
        entry must have one (not every entry is named in the archive).

        Use --keys <file> to override the OpenSix GTA VI key file (default: %LOCALAPPDATA%\OpenSix\Keys\gta6-keys.bin).
        """;

    public static int Run(List<string> args, Dictionary<string, string> options)
    {
        if (args.Count < 2)
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }

        var keys = LoadKeys(options);
        switch (args[1])
        {
            case "ls" when args.Count == 3:
                return List(args[2], keys);
            case "replace" when args.Count == 5:
                return Replace(args[2], args[3], args[4], keys, inPlace: true);
            case "replace-table" when args.Count == 5:
                return Replace(args[2], args[3], args[4], keys, inPlace: false);
            case "import-ped" when args.Count == 3:
                return ImportPed(args[2], options, keys);
            case "uninstall-ped" when args.Count == 2:
                return UninstallPed(options);
            default:
                Console.Error.WriteLine(Usage);
                return 2;
        }
    }

    static Rpf9Keys LoadKeys(Dictionary<string, string> options)
    {
        string path = options.GetValueOrDefault("keys") ?? Rpf9Keys.DefaultFile;
        if (!File.Exists(path))
            throw new FileNotFoundException(
                $"No GTA VI key file at {path}. Point --keys at a file produced by OpenSix's \"GTA VI keys\" import.",
                path);
        return Rpf9Keys.Load(path);
    }

    static int List(string path, Rpf9Keys keys)
    {
        using var archive = Rpf9Archive.Open(path, keys, Rpf9Names.TryLoad(Rpf9Names.DefaultFile));
        Console.WriteLine($"{Path.GetFileName(path)}  {archive.Entries.Count} entries, trailer {archive.Header.TrailerSize:N0} bytes, " +
            $"schedule {archive.KeySchedule}{(archive.IsSalvaged ? " (salvaged)" : "")}");
        foreach (var entry in archive.Entries)
        {
            string name = entry.Path ?? $"<hash:{entry.NameHash:x16}>";
            string kind = entry.IsResource ? "res" : entry.IsEncrypted ? "enc" : "   ";
            Console.WriteLine($"{entry.Index,5}  {kind}  off=0x{entry.Offset:x10} stored={entry.StoredSize,12:N0} size={entry.Size,12:N0}  {name}");
        }
        return 0;
    }

    static int Replace(string archivePath, string entryRef, string inputPath, Rpf9Keys keys, bool inPlace)
    {
        int index;
        using (var archive = Rpf9Archive.Open(archivePath, keys, Rpf9Names.TryLoad(Rpf9Names.DefaultFile)))
            index = ResolveEntry(archive, entryRef);
        var replacement = Rpf9Replacement.FromFile(inputPath);
        var edit = new Rpf9EntryEdit([index], replacement);
        if (inPlace)
        {
            Rpf9Archive.EditInPlace(archivePath, keys, [edit]);
            Console.WriteLine($"Replaced entry {index} of {Path.GetFileName(archivePath)} in place ({replacement.Length:N0} bytes).");
        }
        else
        {
            Rpf9Archive.Edit(archivePath, keys, [edit]);
            Console.WriteLine($"Replaced entry {index} of {Path.GetFileName(archivePath)} by rewriting the table.");
            Console.WriteLine("WARNING: GTA VI validates each archive's table against its end-of-file trailer. The game may refuse this archive.");
        }
        return 0;
    }

    // The game folder and mods folder from --game and --mods (each defaults from the other: <game>\mods).
    static (string Game, string Mods) Folders(Dictionary<string, string> options)
    {
        string? game = options.GetValueOrDefault("game"), mods = options.GetValueOrDefault("mods");
        if (game == null && mods != null && Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(mods))).Equals("mods", StringComparison.OrdinalIgnoreCase))
            game = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(mods)));
        if (game == null)
            throw new InvalidOperationException("Give the GTA VI game folder with --game (or its mods folder with --mods <game>\\mods).");
        if (!File.Exists(Path.Combine(game, "packs.rpf")))
            throw new FileNotFoundException($"{game} has no packs.rpf: it is not a GTA VI game folder.");
        return (game, mods ?? Path.Combine(game, "mods"));
    }

    static string TargetModel(string target) => target.ToLowerInvariant() switch
    {
        "jason" => OpenSix.Core.Formats.Gta6.Gta6PedAssembly.JasonModel,
        "lucia" => OpenSix.Core.Formats.Gta6.Gta6PedAssembly.LuciaModel,
        _ => target,
    };

    static int ImportPed(string sourcePath, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (game, mods) = Folders(options);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var names = Rpf9Names.TryLoad(Rpf9Names.DefaultFile);
        var source = OpenSix.Core.Formats.Gta6.Gta6PedSource.Scan(sourcePath);
        Console.WriteLine($"Source: {source.Name}, {source.Components.Count} components ({string.Join(", ", source.Components.Select(c => c.Slot).Distinct())}), " +
            $"skeleton {(source.SkeletonPath != null ? Path.GetFileName(source.SkeletonPath) : "none")}");
        string model = TargetModel(options.GetValueOrDefault("target", "jason"));
        bool all = !string.Equals(options.GetValueOrDefault("outfit", "all"), "current", StringComparison.OrdinalIgnoreCase);
        var progress = new ConsoleProgress();
        var target = OpenSix.Core.Formats.Gta6.Gta6PedImporter.ReadTarget(game, keys, names, model, all, progress);
        Console.Error.WriteLine();
        int? tone = OpenSix.Core.Formats.Gta6.Gta6PedImporter.SkinColour(source) is { } colour ? OpenSix.Core.Formats.Gta6.Gta6PedImporter.NearestSkinTone(colour) : null;
        var rows = OpenSix.Core.Formats.Gta6.Gta6PedImportPlan.Build(source, target, tone);
        if (options.GetValueOrDefault("only") is { } only)
        {
            var kinds = only.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(kind => Enum.Parse<OpenSix.Core.Formats.Gta6.Gta6ImportKind>(kind, ignoreCase: true)).ToHashSet();
            foreach (var row in rows)
                row.Enabled &= kinds.Contains(row.Kind);
        }
        if (options.GetValueOrDefault("eyes") is { } eyes)
            foreach (var row in rows.Where(row => row.Kind == OpenSix.Core.Formats.Gta6.Gta6ImportKind.Eyes))
                row.Enabled = eyes.Equals("on", StringComparison.OrdinalIgnoreCase);
        Console.WriteLine($"Target: {model}, {(all ? "every outfit" : "its default outfit")}; game {game}; mods {mods}");
        Console.WriteLine($"Plan ({rows.Count(row => row.Enabled)} of {rows.Count} rows enabled):");
        foreach (var row in rows)
            Console.WriteLine($"  [{(row.Enabled ? "x" : " ")}] {row.Kind,-8} {row.Source,-40} -> {row.Target}{(row.Note.Length > 0 ? $"  ({row.Note})" : "")}");
        Console.WriteLine($"Read and planned in {clock.Elapsed.TotalSeconds:F1} s.");
        if (options.ContainsKey("dry-run"))
            return 0;
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
        var result = OpenSix.Core.Formats.Gta6.Gta6PedImporter.Import(source, target, rows, game, mods, keys, names, progress, cancel.Token,
            options.ContainsKey("full-check"));
        Console.Error.WriteLine();
        foreach (string line in result.Log)
            Console.WriteLine(line);
        if (result.Failures.Count > 0)
        {
            Console.WriteLine($"{result.Failures.Count} problems:");
            foreach (string failure in result.Failures)
                Console.WriteLine("  " + failure);
        }
        Console.WriteLine($"Files written under {mods}: {string.Join(", ", result.Files)}");
        Console.WriteLine($"Total {clock.Elapsed.TotalSeconds:F1} s; check {(result.Verified ? "passed" : "FAILED")}.");
        return result.Verified ? 0 : 1;
    }

    static int UninstallPed(Dictionary<string, string> options)
    {
        var (game, mods) = Folders(options);
        var progress = new ConsoleProgress();
        var result = OpenSix.Core.Formats.Gta6.Gta6PedImporter.Uninstall(game, mods, progress);
        Console.Error.WriteLine();
        foreach (string line in result.Log)
            Console.WriteLine(line);
        Console.WriteLine($"Done in {result.Elapsed.TotalSeconds:F1} s.");
        return 0;
    }

    static string Trim(string text) => text.Length > 110 ? text[..107] + "..." : text;

    // Reports written on the reporting thread, in order (Progress<T> would post them to the thread pool).
    sealed class ConsoleProgress : IProgress<OpenSix.Core.Formats.Gta6.Gta6ImportProgress>
    {
        readonly object gate = new();
        public void Report(OpenSix.Core.Formats.Gta6.Gta6ImportProgress value)
        {
            lock (gate)
                Console.Error.Write($"\r{Trim(value.Message),-110}");
        }
    }

    static int ResolveEntry(Rpf9Archive archive, string entryRef)
    {
        if (int.TryParse(entryRef, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index))
        {
            if (index < 0 || index >= archive.Entries.Count)
                throw new InvalidOperationException($"{archive.Name} has no entry {index} (0 to {archive.Entries.Count - 1}).");
            return index;
        }
        var match = archive.Entries.FirstOrDefault(e =>
            string.Equals(e.Path, entryRef, StringComparison.OrdinalIgnoreCase));
        if (match == null)
            throw new InvalidOperationException($"{archive.Name} has no entry named \"{entryRef}\". Try `opensix gta6 ls` to list entries by index.");
        return match.Index;
    }
}
