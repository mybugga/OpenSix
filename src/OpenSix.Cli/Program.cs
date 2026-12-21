using System.Diagnostics;
using System.Text;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Crypto;
using OpenSix.Core.Formats.Gtav;

OpenSix.Core.AppDataFolder.MovePreviousSettings();
return Cli.Run(args);

static class Cli
{
    const string Usage = """
        opensix keys import --exe <GTA5.exe> --magic <magic.dat> [--keys <dir>]
        opensix keys import --from <dir with gtav_*.dat files> [--keys <dir>]
        opensix keys status [--keys <dir>]
        opensix ls <path>                 list a folder inside an archive (paths may go through nested .rpf)
        opensix tree <path>               list everything below a folder
        opensix extract <path> <output>   extract one file
        opensix awc info <path>           list tracks in a loose or archived GTA V AWC
        opensix awc export <path> <output.wav> [--mode mono|stereo|multichannel] [--track N]
                                           export a stream mix or an individual zero-based track
        opensix gxt2 export <path> <output.oxt>
                                           export a loose or archived GTA V text table
        opensix gxt2 import <input.oxt> <output.gxt2>
                                           rebuild a GTA V text table
        opensix otd export <path> <output.otd> [--adjacent]
                                           export a Legacy YTD with OTX and DDS sidecars
        opensix otd import <input.otd> <output.ytd>
                                           rebuild a Legacy YTD from an OTD with DDS images
        opensix drawable export <path.ydr|.ydd> <output.odr|.odd>
                                           export a supported Legacy drawable with mesh, skeleton and texture sidecars
        opensix drawable import <input.odr|.odd> <output.ydr|.ydd> [--protect-mesh] [--bundle-root <folder>]
                                           rebuild a supported Legacy drawable
        opensix collision export <path.ybn|.ybd> <output.obn|.obd>
        opensix collision import <input.obn|.obd> <output.ybn|.ybd>
                                           convert GTA V Legacy collision resources
        opensix yvr export <path.yvr> <output.ovr>
        opensix yvr import <input.ovr> <output.yvr>
                                           convert GTA V vehicle recordings
        opensix find <folder|archive> <pattern> [--limit N]
                                           search file and folder names, including nested RPFs
        opensix info <path>               show how one entry is stored
        opensix verify <folder|archive> [--deep]
                                           open every archive (and nested archive), decode every binary file and
                                           script; --deep also checks the payload of every resource
        opensix rpf8 <ls|tree|info|find|extract> ...
                                           read PC RDR2 archives with locally imported keys
        opensix yldb export <path> <output.oxt>
        opensix yldb import <input.oxt> <output.yldb>
                                           convert RDR2 language tables to and from openFormats text
        opensix textures <path> [--export <folder>]
                                           list a GTA V texture dictionary's textures, optionally as DDS files
        opensix gta6 <command> ...         GTA VI: archives, model and vehicle porters, animations, sounds, ped
                                           imports; "opensix gta6 help" lists them all
        opensix help                       show this list

        Archive read commands use --keys <dir> for supplied console AES keys.
        Key filenames are gtav_ps3_aes_key.dat, gtav_xbox360_aes_key.dat, and gtav_ps4_aes_keys.dat.
        """;

    public static int Run(string[] args)
    {
        try
        {
            var (positional, options) = Parse(args);
            if (positional.ElementAtOrDefault(0) == "rpf8")
                return Rpf8Cli.Run(positional, options);
            if (positional.ElementAtOrDefault(0) == "yldb")
                return Rpf8Cli.RunYldb(positional, options);
            if (positional.ElementAtOrDefault(0) == "gta6")
                return Gta6Cli.Run(positional, options);
            string keysDir = options.GetValueOrDefault("keys") ?? Environment.GetEnvironmentVariable("OPENSIX_KEYS") ?? GtaVKeys.DefaultDirectory;
            switch (positional.ElementAtOrDefault(0))
            {
                case "keys" when positional.ElementAtOrDefault(1) == "import":
                    return ImportKeys(options, keysDir);
                case "keys" when positional.ElementAtOrDefault(1) == "status":
                    Console.WriteLine(GtaVKeys.TryLoadFromDirectory(keysDir, out _) ? $"Keys OK in {keysDir}" : $"No valid keys in {keysDir}");
                    return 0;
                case "ls" when positional.Count == 2:
                    return List(positional[1], LoadKeys(keysDir), keysDir, recursive: false);
                case "tree" when positional.Count == 2:
                    return List(positional[1], LoadKeys(keysDir), keysDir, recursive: true);
                case "find" when positional.Count == 3:
                    return Find(positional[1], positional[2], CliOptions.Int(options, "limit", 50), LoadKeys(keysDir), keysDir);
                case "textures" when positional.Count == 2:
                    return Textures(positional[1], options.GetValueOrDefault("export"), LoadKeys(keysDir));
                case "info" when positional.Count == 2:
                    return Info(positional[1], LoadKeys(keysDir), keysDir);
                case "extract" when positional.Count == 3:
                    return Extract(positional[1], positional[2], LoadKeys(keysDir), keysDir);
                case "awc" when positional is ["awc", "info", var awcInfoPath]:
                    return ListAwc(awcInfoPath, LoadKeys(keysDir));
                case "awc" when positional is ["awc", "export", var awcPath, var waveOutput]:
                    return ExportAwc(awcPath, waveOutput, LoadKeys(keysDir), options);
                case "gxt2" when positional is ["gxt2", "export", var gxt2Path, var oxtOutput]:
                    return ExportGxt2(gxt2Path, oxtOutput, LoadKeys(keysDir));
                case "gxt2" when positional is ["gxt2", "import", var oxtPath, var gxt2Output]:
                    return ImportGxt2(oxtPath, gxt2Output);
                case "otd" when positional is ["otd", "export", var ytdPath, var otdOutput]:
                    return ExportOtd(ytdPath, otdOutput, LoadKeys(keysDir), options.ContainsKey("adjacent"));
                case "otd" when positional is ["otd", "import", var otdPath, var ytdOutput]:
                    return ImportOtd(otdPath, ytdOutput);
                case "drawable" when positional is ["drawable", "export", var modelPath, var descriptorOutput]:
                    return ExportDrawable(modelPath, descriptorOutput, LoadKeys(keysDir));
                case "drawable" when positional is ["drawable", "import", var descriptorPath, var modelOutput]:
                    return ImportDrawable(descriptorPath, modelOutput, options);
                case "collision" when positional is ["collision", "export", var collisionPath, var collisionDescriptor]:
                    CollisionOpenFormats.Export(ReadExportSource(collisionPath, LoadKeys(keysDir)), collisionPath, collisionDescriptor);
                    return 0;
                case "collision" when positional is ["collision", "import", var collisionInput, var collisionOutput]:
                    return ImportCollision(collisionInput, collisionOutput);
                case "yvr" when positional is ["yvr", "export", var recordingPath, var recordingDescriptor]:
                    return ExportVehicleRecording(recordingPath, recordingDescriptor, LoadKeys(keysDir));
                case "yvr" when positional is ["yvr", "import", var recordingInput, var recordingOutput]:
                    return ImportVehicleRecording(recordingInput, recordingOutput);
                case "verify" when positional.Count == 2:
                    return Verify(positional[1], LoadKeys(keysDir), keysDir, options.ContainsKey("deep"), options.ContainsKey("ytd"));
                case "help" or "--help":
                    Console.WriteLine(Usage);
                    return 0;
                default:
                    Console.Error.WriteLine(Usage);
                    return 2;
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException
            or ArgumentException or KeyNotFoundException or System.Text.Json.JsonException or System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine("error: " + e.Message);
            return 1;
        }
        catch (Exception e) when (e is FormatException or OverflowException)
        {
            Console.Error.WriteLine("error: a number in the command is not valid (" + e.Message + ")");
            return 1;
        }
    }

    static (List<string>, Dictionary<string, string>) Parse(string[] args)
    {
        var positional = new List<string>();
        var options = new Dictionary<string, string>();
        string[] flags = ["deep", "ytd", "adjacent", "protect-mesh", "dry-run", "dry", "full-check", "female", "install", "in-place", "keep-rest-frames", "stiff", "yes"];
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--") && flags.Contains(args[i][2..]))
            {
                // A flag may be followed by yes/no (--install yes), which older docs and scripts pass.
                string flag = args[i][2..];
                string? answer = i + 1 < args.Length ? args[i + 1].ToLowerInvariant() : null;
                if (answer is "yes" or "true" or "no" or "false")
                    i++;
                if (answer is "no" or "false")
                    options.Remove(flag);
                else
                    options[flag] = "true";
            }
            else if (args[i].StartsWith("--") && i + 1 < args.Length)
                options[args[i][2..]] = args[++i];
            else
                positional.Add(args[i]);
        }
        return (positional, options);
    }

    static GtaVKeys? LoadKeys(string dir) => GtaVKeys.TryLoadFromDirectory(dir, out var keys) ? keys : null;

    static int ImportKeys(Dictionary<string, string> options, string keysDir)
    {
        GtaVKeys keys;
        if (options.TryGetValue("from", out var from))
        {
            keys = GtaVKeys.LoadFromDirectory(from);
        }
        else if (options.TryGetValue("exe", out var exe) && options.TryGetValue("magic", out var magic))
        {
            Console.WriteLine($"Searching {Path.GetFileName(exe)} for the AES key...");
            var aes = GtaVKeys.FindAesKey(exe) ?? throw new InvalidDataException("AES key not found in the executable.");
            keys = GtaVKeys.ImportCodeWalkerMagic(File.ReadAllBytes(magic), aes);
        }
        else
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }
        keys.SaveToDirectory(keysDir);
        Console.WriteLine($"Keys verified and saved to {keysDir}");
        return 0;
    }

    static int List(string path, GtaVKeys? keys, string keyDirectory, bool recursive)
    {
        using var location = Rpf7Path.OpenWithConsoleKeys(path, keys, keyDirectory);
        if (location.Entry is not Rpf7Directory dir)
        {
            Print(location.Archive, location.Entry, "");
            return 0;
        }
        Console.WriteLine($"{location.Archive.Name} [{ArchiveEncoding(location.Archive)}] {location.Archive.Entries.Count} entries");
        Walk(location.Archive, dir, recursive, "");
        return 0;
    }

    static void Walk(Rpf7Archive archive, Rpf7Directory dir, bool recursive, string indent)
    {
        foreach (var child in dir.Children.OrderBy(c => c is not Rpf7Directory).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
        {
            Print(archive, child, indent);
            if (recursive && child is Rpf7Directory sub)
                Walk(archive, sub, recursive, indent + "  ");
        }
    }

    static void Print(Rpf7Archive archive, Rpf7Entry entry, string indent)
    {
        string info = entry switch
        {
            Rpf7Directory d => $"<dir> {d.Children.Count} items",
            Rpf7BinaryFile b => $"{b.UncompressedSize,12:N0}  stored {archive.GetStoredLength(b),12:N0}{(b.IsEncrypted ? "  encrypted" : "")}",
            Rpf7ResourceFile r => $"{"resource v" + r.Version,12}  stored {archive.GetStoredLength(r),12:N0}",
            _ => "",
        };
        Console.WriteLine($"{indent}{entry.Name,-40} {info}");
    }

    static int Find(string path, string pattern, int limit, GtaVKeys? keys, string keyDirectory)
    {
        using var cancel = new CancellationTokenSource();
        int found = 0;
        bool directArchive = File.Exists(path);
        bool failed = false;
        try
        {
            OpenSix.Core.Archives.ArchiveSearch.RunRpf7(path, OpenSix.Core.Archives.SearchArea.Everywhere,
                OpenSix.Core.Archives.ArchiveSearch.CreateMatcher(pattern), file => Rpf7Archive.OpenWithConsoleKeys(file, keys, keyDirectory), hit =>
                {
                    Console.WriteLine($"{(hit.IsFolder ? "<dir>" : hit.Size.ToString("N0")),12}  {hit.FullPath}");
                    if (++found >= limit)
                        cancel.Cancel();
                }, null, cancel.Token, directArchive ? ReportError : null);
        }
        catch (OperationCanceledException)
        {
        }
        return failed ? 1 : 0;

        void ReportError(string archive, Exception error)
        {
            failed = true;
            Console.Error.WriteLine($"{archive}: {error.Message}");
        }
    }

    static int Textures(string path, string? exportDir, GtaVKeys? keys)
    {
        using var location = Rpf7Path.Open(path, keys);
        if (location.Entry is not Rpf7ResourceFile file)
            throw new InvalidDataException("Path is not a resource file.");
        var dict = OpenSix.Core.Formats.Gtav.TextureDictionary.Load(location.Archive.ReadResource(file));
        foreach (var t in dict.Textures)
            Console.WriteLine($"{t.Name,-40} {t.Width,5}x{t.Height,-5} {t.Format,-9} levels {t.Levels,2}  stride {t.Stride,5}  {t.Data.Length,10:N0} bytes");
        if (exportDir != null)
        {
            Directory.CreateDirectory(exportDir);
            foreach (var t in dict.Textures)
                File.WriteAllBytes(Path.Combine(exportDir, t.Name + ".dds"), OpenSix.Core.Imaging.DdsWriter.Write(t));
            Console.WriteLine($"exported {dict.Textures.Count} DDS files to {exportDir}");
        }
        return 0;
    }

    static string ArchiveEncoding(Rpf7Archive archive) => archive.Platform switch
    {
        Rpf7Platform.PlayStation3 => $"PlayStation 3, {archive.Encryption}",
        Rpf7Platform.Xbox360 => $"Xbox 360, {archive.Encryption}",
        _ => archive.Encryption.ToString(),
    };

    static int Info(string path, GtaVKeys? keys, string keyDirectory)
    {
        using var location = Rpf7Path.OpenWithConsoleKeys(path, keys, keyDirectory);
        var archive = location.Archive;
        Console.WriteLine($"archive    {archive.Name} [{ArchiveEncoding(archive)}] {archive.Length:N0} bytes");
        Console.WriteLine($"entry      #{location.Entry.Index} {location.Entry.Path} ({location.Entry.GetType().Name})");
        if (location.Entry is Rpf7File file)
        {
            Console.WriteLine($"offset     block {file.BlockOffset} (0x{file.DataOffset:X}), stored {archive.GetStoredLength(file):N0}");
            if (file is Rpf7BinaryFile b)
                Console.WriteLine($"binary     size {b.UncompressedSize:N0}, compressed {b.IsCompressed}, encrypted {b.IsEncrypted}");
            if (file is Rpf7ResourceFile r)
                Console.WriteLine($"resource   v{r.Version}, system 0x{r.SystemFlags:X8}, graphics 0x{r.GraphicsFlags:X8}");
            var stored = archive.ReadStored(file);
            Console.WriteLine($"stored[0:32] {Convert.ToHexString(stored.AsSpan(0, Math.Min(32, stored.Length)))}");
        }
        return 0;
    }

    static int Extract(string path, string output, GtaVKeys? keys, string keyDirectory)
    {
        using var location = Rpf7Path.OpenWithConsoleKeys(path, keys, keyDirectory, enterArchive: false);
        if (location.Entry is not Rpf7File file)
            throw new InvalidDataException("Path is a folder, not a file.");
        using var input = location.Archive.OpenFile(file);
        string target = WriteExtractedFile(output, location.DiskPath, input);
        Console.WriteLine($"{file.Name}: {input.Length:N0} bytes -> {target}");
        return 0;
    }

    internal static string WriteExtractedFile(string output, string archivePath, Stream input)
    {
        string target = Path.GetFullPath(output);
        if (target.Equals(archivePath, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The output path points to the source archive.");
        string pending = Path.Combine(Path.GetDirectoryName(target)!, $".opensix-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var destination = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                input.CopyTo(destination);
            File.Move(pending, target, overwrite: true);
        }
        finally
        {
            File.Delete(pending);
        }
        return target;
    }

    static int ExportGxt2(string path, string output, GtaVKeys? keys)
    {
        var table = Gxt2File.Load(ReadExportSource(path, keys));
        File.WriteAllText(output, table.ToOxt(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        Console.WriteLine($"Exported {table.Entries.Count:N0} text entries to {output}");
        return 0;
    }

    static byte[] ReadExportSource(string path, GtaVKeys? keys)
    {
        if (File.Exists(path))
            return File.ReadAllBytes(path);
        using var location = Rpf7Path.Open(path, keys);
        if (location.Entry is not Rpf7File file)
            throw new InvalidDataException("Choose a file to export.");
        return location.Archive.Extract(file);
    }

    static int ListAwc(string path, GtaVKeys? keys)
    {
        var container = AwcContainer.Load(ReadExportSource(path, keys), keys?.AwcKey);
        Console.WriteLine($"{Path.GetFileName(path)}: {container.Tracks.Count} {(container.IsStream ? "stream channels" : "bank tracks")}");
        for (int i = 0; i < container.Tracks.Count; i++)
        {
            var track = container.Tracks[i];
            string codec = track.CanDecode ? track.Codec.ToString() : $"unsupported codec {(byte)track.Codec}";
            Console.WriteLine($"{i,4}  0x{track.Id:X8}  {codec}, {track.SampleRate} Hz, {track.SampleCount:N0} samples");
        }
        return 0;
    }

    static int ExportAwc(string path, string output, GtaVKeys? keys, Dictionary<string, string> options)
    {
        string requestedMode = options.GetValueOrDefault("mode", "stereo");
        if (!Enum.TryParse<AwcPlaybackMode>(requestedMode, ignoreCase: true, out var mode) || !Enum.IsDefined(mode))
            throw new InvalidDataException("The AWC playback mode must be mono, stereo or multichannel.");
        var container = AwcContainer.Load(ReadExportSource(path, keys), keys?.AwcKey);
        int? track = null;
        if (options.TryGetValue("track", out string? trackOption))
        {
            if (!int.TryParse(trackOption, out int index) || index < 0 || index >= container.Tracks.Count)
                throw new InvalidDataException("The AWC track index is outside the file's track list.");
            track = index;
        }

        string target = Path.GetFullPath(output);
        string temporary = Path.Combine(Path.GetDirectoryName(target)!, $".opensix-{Guid.NewGuid():N}.wav");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew))
                container.WriteWave(stream, Path.GetFileName(path), mode, track);
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
        Console.WriteLine($"Exported audio to {output}");
        return 0;
    }

    static int ExportOtd(string path, string output, GtaVKeys? keys, bool adjacent)
    {
        var dictionary = TextureDictionary.Load(ReadExportSource(path, keys));
        OtdFile.Save(output, dictionary, adjacent);
        Console.WriteLine($"Exported {dictionary.Textures.Count:N0} textures to {output}");
        return 0;
    }

    static int ImportOtd(string path, string output)
    {
        var dictionary = OtdFile.Load(path);
        File.WriteAllBytes(output, dictionary.Save());
        Console.WriteLine($"Imported {dictionary.Textures.Count:N0} textures to {output}");
        return 0;
    }

    static int ExportDrawable(string path, string output, GtaVKeys? keys)
    {
        DrawableOpenFormats.Export(ReadExportSource(path, keys), path, output);
        Console.WriteLine($"Exported drawable to {output}");
        return 0;
    }

    static int ImportDrawable(string path, string output, Dictionary<string, string> options)
    {
        string? extension = DrawableOpenFormats.ResourceExtension(path);
        if (extension == null || !Path.GetExtension(output).Equals(extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Import ODR to YDR or ODD to YDD.");
        var bytes = DrawableOpenFormats.Import(path, options.ContainsKey("protect-mesh"), options.GetValueOrDefault("bundle-root"));
        using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
        Console.WriteLine($"Imported drawable to {output}");
        return 0;
    }

    static int ImportCollision(string path, string output)
    {
        string? extension = CollisionOpenFormats.ResourceExtension(path);
        if (extension == null || !Path.GetExtension(output).Equals(extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Import OBN to YBN or OBD to YBD.");
        var bytes = CollisionOpenFormats.Import(path);
        using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
        Console.WriteLine($"Imported collision resource to {output}");
        return 0;
    }

    static int ExportVehicleRecording(string path, string output, GtaVKeys? keys)
    {
        if (VehicleRecordingOpenFormats.ResourceExtension(output) == null)
            throw new InvalidDataException("Export a YVR to an OVR descriptor.");
        VehicleRecordingOpenFormats.Export(ReadExportSource(path, keys), output);
        Console.WriteLine($"Exported vehicle recording to {output}");
        return 0;
    }

    static int ImportVehicleRecording(string path, string output)
    {
        if (VehicleRecordingOpenFormats.ResourceExtension(path) == null || !VehicleRecording.IsVehicleRecordingName(output))
            throw new InvalidDataException("Import OVR to YVR.");
        var bytes = VehicleRecordingOpenFormats.Import(path);
        using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
        Console.WriteLine($"Imported vehicle recording to {output}");
        return 0;
    }

    static int ImportGxt2(string path, string output)
    {
        string document;
        try
        {
            document = File.ReadAllText(path, new UTF8Encoding(false, throwOnInvalidBytes: true));
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException("The OXT file contains invalid text encoding.", ex);
        }
        var table = Gxt2File.FromOxt(document);
        File.WriteAllBytes(output, table.Save());
        Console.WriteLine($"Imported {table.Entries.Count:N0} text entries to {output}");
        return 0;
    }

    static int Verify(string path, GtaVKeys? keys, string keyDirectory, bool deep, bool textures)
    {
        var sw = Stopwatch.StartNew();
        long archives = 0, files = 0, resources = 0, encrypted = 0, bytes = 0, textureCount = 0;
        var formats = new Dictionary<string, int>();
        var failures = new List<string>();
        var archivesToVerify = File.Exists(path) ? [path] : Directory.EnumerateFiles(path, "*.rpf", SearchOption.AllDirectories);
        foreach (var rpf in archivesToVerify)
        {
            try
            {
                using var archive = Rpf7Archive.OpenWithConsoleKeys(rpf, keys, keyDirectory);
                VerifyArchive(archive, rpf);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
            {
                failures.Add($"{rpf}: {e.Message}");
            }
        }
        Console.WriteLine($"archives {archives:N0}, binary files {files:N0} ({encrypted:N0} encrypted), resources {resources:N0}, " +
            $"{bytes / 1048576.0:N0} MB decoded in {sw.Elapsed.TotalSeconds:N1}s");
        if (textures)
            Console.WriteLine($"textures {textureCount:N0}: " + string.Join(", ", formats.OrderByDescending(f => f.Value).Select(f => $"{f.Key} {f.Value:N0}")));
        Console.WriteLine($"failures: {failures.Count}");
        foreach (var f in failures.Take(30))
            Console.WriteLine("  " + f);
        return failures.Count == 0 ? 0 : 1;

        // For DEFLATE resources, checking the start validates the payload without loading the full resource.
        static void InflateStart(byte[] resource)
        {
            using var deflate = new System.IO.Compression.DeflateStream(new MemoryStream(resource, 16, resource.Length - 16),
                System.IO.Compression.CompressionMode.Decompress);
            var buffer = new byte[65536];
            if (deflate.ReadAtLeast(buffer, 1, throwOnEndOfStream: false) == 0)
                throw new InvalidDataException("empty resource payload");
        }

        void VerifyArchive(Rpf7Archive archive, string label)
        {
            archives++;
            foreach (var entry in archive.Entries)
            {
                string where = $"{label}\\{entry.Path}";
                try
                {
                    switch (entry)
                    {
                        case Rpf7BinaryFile b when Rpf7Archive.IsArchiveName(b.Name):
                            using (var nested = archive.OpenNested(b))
                                VerifyArchive(nested, where);
                            break;
                        case Rpf7BinaryFile b:
                            files++;
                            if (b.IsEncrypted)
                                encrypted++;
                            bytes += archive.ReadBinary(b).Length;
                            break;
                        case Rpf7ResourceFile r:
                            resources++;
                            bytes += archive.GetStoredLength(r);
                            if (textures && archive.Platform == Rpf7Platform.Pc && r.Name.EndsWith(".ytd", StringComparison.OrdinalIgnoreCase))
                            {
                                foreach (var t in OpenSix.Core.Formats.Gtav.TextureDictionary.Load(archive.ReadResource(r)).Textures)
                                {
                                    textureCount++;
                                    formats[t.Format.ToString()] = formats.GetValueOrDefault(t.Format.ToString()) + 1;
                                }
                            }
                            else if (deep || archive.Platform == Rpf7Platform.Pc && r.IsEncrypted)
                            {
                                var resource = archive.ReadResource(r);
                                if (archive.Platform == Rpf7Platform.Xbox360)
                                    _ = OpenSix.Core.Resources.Rsc7Resource.LoadXbox360(resource);
                                else
                                    InflateStart(resource);
                            }
                            break;
                    }
                }
                catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
                {
                    failures.Add($"{where}: {e.Message}");
                }
            }
        }
    }
}
