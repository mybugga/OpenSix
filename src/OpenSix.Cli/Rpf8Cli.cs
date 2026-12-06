using System.Text;
using OpenSix.Core.Archives;
using OpenSix.Core.Archives.Rpf8;
using OpenSix.Core.Formats.Rdr2;
using OpenSix.Core.Resources;

static class Rpf8Cli
{
    const string Usage = """
        opensix rpf8 ls <archive|virtual path>
        opensix rpf8 tree <archive|virtual path>
        opensix rpf8 info <archive|virtual path>
        opensix rpf8 find <disk folder|disk archive> <pattern> [--limit N]
        opensix rpf8 extract <virtual file path> <output>

        List, info, and extract paths can pass through nested RPF8 archives. Find also searches nested entries.
        Use --keys <ORRDR2K1 file>, --names <name cache>, or --game <RDR2 installation> to override the local sources.
        """;

    public static int Run(List<string> args, Dictionary<string, string> options)
    {
        bool list = args is ["rpf8", "ls" or "tree" or "info", _];
        bool export = args is ["rpf8", "extract" or "find", _, _];
        if (!list && !export)
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }

        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[2]));
        string keyPath = Path.GetFullPath(options.GetValueOrDefault("keys") ?? Rpf8Keys.DefaultFile);
        var keys = File.Exists(keyPath) || options.ContainsKey("keys") ? Rpf8Keys.Load(keyPath) : null;
        string keyFolder = Path.GetDirectoryName(keyPath)!;
        var names = options.TryGetValue("names", out var namesPath)
            ? Rpf8Names.Load(namesPath)
            : Rpf8Names.Combine(LoadLocalNames(keyFolder, "rdr2-names.txt"), LoadLocalNames(keyFolder, "rdr2-user-names.txt"));
        string? oodle = FindOodle(path, options.GetValueOrDefault("game"));
        Rpf8Archive Open(string archive) => Rpf8Archive.Open(archive, keys, oodle, names);

        switch (args[1])
        {
            case "find":
                if (!int.TryParse(options.GetValueOrDefault("limit") ?? "50", out int limit) || limit <= 0)
                {
                    Console.Error.WriteLine("error: --limit must be a positive integer.");
                    return 2;
                }
                return Find(path, args[3], limit, Open);
            case "extract":
                return Extract(path, args[3], Open);
            case "info":
                using (var location = Rpf8Path.Open(path, Open, enterArchive: false))
                {
                    var archive = location.Archive;
                    Console.WriteLine($"{archive.Name} [RPF8 table tag 0x{archive.EncryptionTag:X2}] {archive.Length:N0} bytes");
                    if (location.Entry is { } entry)
                    {
                        Print(entry, entry.Path);
                        Console.WriteLine($"hash 0x{entry.Hash:X8}, offset 0x{entry.Offset:X}, extension ID 0x{entry.ExtensionId:X2}, compression {entry.Compression}");
                        if (entry.IsEncrypted)
                            Console.WriteLine($"payload key 0x{entry.KeyId:X2}, configuration 0x{entry.EncryptionConfig:X2}");
                    }
                    else
                    {
                        if (location.RelativePath.Length != 0)
                            Console.WriteLine($"folder {location.RelativePath}");
                        Console.WriteLine($"{EntriesAt(location).Count():N0} entries");
                    }
                }
                return 0;
            default:
                using (var location = Rpf8Path.Open(path, Open))
                    List(location, args[1] == "tree");
                return 0;
        }
    }

    const string YldbUsage = """
        opensix yldb export <loose .yldb|virtual path> <output.oxt>
        opensix yldb import <input.oxt> <output.yldb>

        Converts RDR2 language tables to and from OpenIV's Version 5 40 openFormats text.
        Export names labels from the imported RDR2 text keys. Import writes an unencrypted RSC8 resource,
        compressed with Oodle when an RDR2 installation is found (--game or above the output) and DEFLATE otherwise.
        Use --keys <ORRDR2K1 file> or --game <RDR2 installation> to override the local sources.
        """;

    public static int RunYldb(List<string> args, Dictionary<string, string> options)
    {
        if (args is not ["yldb", "export" or "import", var source, var output])
        {
            Console.Error.WriteLine(YldbUsage);
            return 2;
        }
        source = Path.GetFullPath(source);
        output = Path.GetFullPath(output);
        string keyPath = Path.GetFullPath(options.GetValueOrDefault("keys") ?? Rpf8Keys.DefaultFile);
        if (args[1] == "import")
        {
            string document;
            try
            {
                document = File.ReadAllText(source, new UTF8Encoding(false, throwOnInvalidBytes: true));
            }
            catch (DecoderFallbackException error)
            {
                throw new InvalidDataException("The text file contains invalid UTF-8.", error);
            }
            var table = YldbFile.FromOpenFormats(document);
            string? library = FindOodle(Path.GetDirectoryName(output)!, options.GetValueOrDefault("game"));
            File.WriteAllBytes(output, table.Save(library));
            Console.WriteLine($"Imported {table.Entries.Count:N0} text entries to {output} ({(library != null ? "Oodle" : "DEFLATE")})");
            return 0;
        }

        var keys = File.Exists(keyPath) || options.ContainsKey("keys") ? Rpf8Keys.Load(keyPath) : null;
        string? oodle = FindOodle(source, options.GetValueOrDefault("game"));
        byte[] resource = File.Exists(source) ? File.ReadAllBytes(source) :
            Rpf8Path.Extract(source, archive => Rpf8Archive.Open(archive, keys, oodle));
        var labelsPath = Path.Combine(Path.GetDirectoryName(keyPath)!, "rdr2-text-keys.txt");
        var labels = File.Exists(labelsPath) ? Rpf8Names.LoadTextKeys(labelsPath) : null;
        var exported = YldbFile.Load(Rsc8Resource.Load(resource, keys, oodle));
        File.WriteAllText(output, exported.ToOpenFormats(hash => labels?.GetValueOrDefault(hash)),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        Console.WriteLine($"Exported {exported.Entries.Count:N0} text entries to {output}");
        return 0;
    }

    static IReadOnlyDictionary<(uint, byte), string>? LoadLocalNames(string folder, string name)
    {
        string path = Path.Combine(folder, name);
        return File.Exists(path) ? Rpf8Names.Load(path) : null;
    }

    static string? FindOodle(string path, string? game)
    {
        if (game != null)
        {
            game = Path.GetFullPath(game);
            if (!Directory.Exists(game))
                throw new DirectoryNotFoundException($"The RDR2 installation '{game}' does not exist.");
        }
        else
        {
            for (string? folder = path; folder != null; folder = Path.GetDirectoryName(folder))
                if (File.Exists(Path.Combine(folder, "RDR2.exe")))
                {
                    game = folder;
                    break;
                }
        }
        if (game == null)
            return null;
        string stock = Path.Combine(game, "oo2core_5_win64.dll");
        return File.Exists(stock) ? stock : Directory.EnumerateFiles(game, "oo2core_*_win64.dll").Order().FirstOrDefault();
    }

    static IEnumerable<Rpf8Entry> EntriesAt(Rpf8Path location)
    {
        string folder = location.RelativePath;
        return folder.Length == 0 ? location.Archive.Entries :
            location.Archive.Entries.Where(entry => entry.Path.StartsWith(folder + '/', StringComparison.OrdinalIgnoreCase));
    }

    static void List(Rpf8Path location, bool recursive)
    {
        if (location.Entry is { } selected)
        {
            Print(selected, selected.Path);
            return;
        }
        int prefixLength = location.RelativePath.Length == 0 ? 0 : location.RelativePath.Length + 1;
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in EntriesAt(location).OrderBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase))
        {
            string path = entry.Path[prefixLength..];
            int separator = path.IndexOf('/');
            if (recursive || separator < 0)
                Print(entry, path);
            else if (folders.Add(path[..separator]))
                Console.WriteLine($"       <dir>  {path[..separator]}");
        }
    }

    static void Print(Rpf8Entry entry, string path)
    {
        string kind = entry.IsResource ? "resource" : entry.IsArchive ? "archive" : "binary";
        Console.WriteLine($"{entry.Size,12:N0}  {path} [{kind}, {entry.StoredSize:N0} stored bytes]");
    }

    static int Find(string path, string pattern, int limit, Func<string, Rpf8Archive> open)
    {
        if (!Directory.Exists(path) && (!File.Exists(path) || !Rpf8Archive.IsArchiveName(path)))
            throw new FileNotFoundException("Specify an existing RPF8 archive or a folder.", path);
        using var cancel = new CancellationTokenSource();
        int count = 0;
        bool skipped = false;
        try
        {
            ArchiveSearch.RunRpf8(path, SearchArea.Everywhere, ArchiveSearch.CreateMatcher(pattern), open, hit =>
            {
                Console.WriteLine($"{(hit.IsFolder ? "<dir>" : hit.Size.ToString("N0")),12}  {hit.FullPath}");
                if (++count >= limit)
                    cancel.Cancel();
            }, null, cancel.Token, (archive, error) =>
            {
                skipped = true;
                Console.Error.WriteLine($"{archive}: {error.Message}");
            }, hashQuery: pattern);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
        }
        return skipped ? 1 : 0;
    }

    static int Extract(string path, string output, Func<string, Rpf8Archive> open)
    {
        using var location = Rpf8Path.Open(path, open, enterArchive: false);
        var entry = location.Entry ?? throw new InvalidDataException("Specify a file within an RPF8 archive.");
        using var input = location.Archive.OpenFile(entry);
        string target = Cli.WriteExtractedFile(output, location.DiskPath, input);
        Console.WriteLine($"{entry.Path}: {input.Length:N0} bytes -> {target}");
        return 0;
    }
}
