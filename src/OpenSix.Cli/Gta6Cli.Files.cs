using System.Globalization;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;
using OpenSix.Core.Mods;

// Any GTA VI file from the command line, as the app's Edit mode handles it: extracting files of archives (nested ones
// too), replacing them, their textures and sounds through the "mods" folder, and exporting metadata, scripts and
// animation data as text. Paths go through archives: C:\Game\data.rpf\models\weapons.rpf\w_me_baseballbat_01.zft.
static partial class Gta6Cli
{
    const string FilesUsage = """
        Files, textures and sounds (any GTA VI file; paths go through archives, nested ones too, e.g.
        C:\Game\data.rpf\models\weapons.rpf\w_me_baseballbat_01.zft; #<index> or 0x<name hash> name an entry.
        C:\Game\mods\data.rpf\... is the same file as the game loads it, with what mods and you changed):
        opensix gta6 extract <path> <output>              extract a file (a resource as its two inflated sections)
        opensix gta6 mods-replace <path> <input> [--flags <hex>] [--game <game>]
                                                          replace a file, with one of any size: it is saved in the mods
                                                          folder, and OpenSix's mod loader has the game read it there.
                                                          Nothing is copied, and the game's archive stays as it is.
                                                          A resource of another size keeps its graphics section and grows
                                                          its system one, unless --flags gives its page flags.
        opensix gta6 mods-edits [--game <game>]           the files and textures you replaced
        opensix gta6 mods-restore <path> [--game <game>]  take a replacement back (the file reads as before); of a texture
                                                          database those of all its textures, or of one that the path goes
                                                          on to (...\ttdb_ui.ttpf\<name|0xhash>)
        opensix gta6 mods-reapply [--anyway] [--game <game>]
                                                          put your replacements in again after an update of the game, which
                                                          has none of them until then. A file that the update changed too
                                                          is left alone; --anyway puts yours in without that change.
        opensix gta6 mods-restore waiting [--game <game>] take back all that wait to be put in again

        opensix gta6 textures <path>                      the textures of a texture database (.ttpf on disk), a texture
                                                          dictionary (.ztd) or a model (.zdr, .zdd, .zft: its embedded ones)
        opensix gta6 texture-export <path> <name|0xhash|all> <output> [--format png|dds]
                                                          export a texture (output: a file), or all of them (a folder)
        opensix gta6 texture-replace <path> <name|0xhash> <image.png|.dds|.tga> [--resize yes] [--game <game>]
                                                          replace a texture through the mods folder, keeping its size and
                                                          format (--resize scales an image of another size)

        opensix gta6 sounds <path.awc>                    the sounds of a sound bank
        opensix gta6 sound-export <path.awc> <id|all> <output>
                                                          a sound as WAV (output: a file), or all of them (a folder)
        opensix gta6 sound-replace <path.awc> <id> <input.wav> [--trim yes] [--game <game>]
                                                          replace a sound through the mods folder (the bank keeps its
                                                          size; --trim shortens a sound that doesn't fit)

        opensix gta6 meta-export <path> <output.xml>      metadata (PSO, .psin and metadata resources) as XML
        opensix gta6 script-export <path> <output.txt>    a script as a disassembly listing
        opensix gta6 anim-export <path> <output.xml>      animation data (clips, dictionaries) as XML
        """;

    static readonly Rpf9Names? PathNames = Rpf9Names.Shared();

    // A path in a mods folder leads to the file as the game loads it.
    static Gta6ArchivePath OpenFile(string path, Rpf9Keys keys) => Gta6ArchivePath.Open(path, keys, PathNames, Gta6ModsArchive.ChangesFor(path));

    static int ExtractFile(string path, string output, Rpf9Keys keys)
    {
        using var found = OpenFile(path, keys);
        byte[] data = found.Extract();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        File.WriteAllBytes(output, data);
        Console.WriteLine($"{found.Inner} -> {output} ({data.Length:N0} bytes{(found.Entry.ResourceFlags is ulong flags ? $", resource kind {found.Entry.Flags}, page flags {flags:X16}" : "")})");
        return 0;
    }

    // The game folder from --game, or the one the path lies in.
    static string GameOf(string diskPath, Dictionary<string, string> options) =>
        options.GetValueOrDefault("game") ?? Gta6ModsArchive.FindGameRoot(diskPath)
        ?? throw new InvalidOperationException($"{diskPath} is not in a GTA VI game folder (one with packs.rpf); give it with --game.");

    // A file of the game's archives by its path in the mods folder, where changes of it go.
    static (string Game, string Mods, string Archive, string Path) InMods(string path, Dictionary<string, string> options)
    {
        var (diskPath, inner) = Gta6ArchivePath.Split(path) ?? throw new FileNotFoundException($"{path} doesn't go through a GTA VI archive on disk.");
        string game = GameOf(diskPath, options), mods = Path.Combine(game, ModsFolder.FolderName), archive = Gta6ModsArchive.NameOf(game, diskPath);
        return (game, mods, archive, Path.Combine(mods, archive, inner.Replace('/', Path.DirectorySeparatorChar)));
    }

    // The file as the game loads it, with its archive ready to be changed.
    static (Gta6ArchivePath Found, string Mods) OpenToChange(string path, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (game, mods, archive, file) = InMods(path, options);
        PrintLog(Gta6ModsLayout.Prepare(mods));
        Gta6ModsArchive.Ready(game, mods, archive, keys);
        return (OpenFile(file, keys), mods);
    }

    // Saves a file's new contents; when only a part of it was changed, they are made from what the game loads now.
    static void Change(Gta6ArchivePath found, string mods, byte[] data, ulong? flags, bool part, string what, Rpf9Keys keys)
    {
        Gta6ModsEdits.Replace(mods, found.DiskPath, found.Location, data, keys, flags, found.Entry.IsResource ? found.Entry.Flags : null);
        Console.WriteLine($"{what}: replaced. The game reads it from its next start, through OpenSix's mod loader.");
        if (found.Entry.ChangedBy is { } owner and not Gta6ModsEdits.Owner)
            Console.WriteLine($"Note: this file was changed by {Gta6ModsOwners.Describe(mods, owner)} already. {(part ? "Yours is made from that version." : "The game now reads yours instead.")}");
    }

    static int ModsReplace(string path, string input, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (found, mods) = OpenToChange(path, options, keys);
        using (found)
        {
            byte[] data = File.ReadAllBytes(input);
            ulong? flags = null;
            if (found.Entry.ResourceFlags is ulong old)
            {
                long size = (long)(old & 0xFFFFFFF0) + (long)(old >> 32 & 0xFFFFFFF0);
                flags = options.GetValueOrDefault("flags") is { } given ? ulong.Parse(given.Replace("0x", "", StringComparison.OrdinalIgnoreCase), NumberStyles.HexNumber, CultureInfo.InvariantCulture)
                    : data.Length == size ? old : Gta6ModsEdits.GrownFlags(old, data.Length);
                if (flags != old)
                    Console.WriteLine($"Page flags {old:X16} -> {flags:X16}");
            }
            Change(found, mods, data, flags, part: false, found.Inner, keys);
        }
        return 0;
    }

    static int ModsEditsList(Dictionary<string, string> options)
    {
        string mods = Folders(options).Mods;
        var (edits, textures) = (Gta6ModsEdits.Users(mods), Gta6TextureEdits.Users(mods));
        static string Notes(DateTime? made, bool waits) => $"{(made is { } when ? $"  ({when:yyyy-MM-dd HH:mm})" : "")}{(waits ? "  (waits: the game's files have changed since)" : "")}";
        foreach (var edit in edits)
            Console.WriteLine($"{edit.Archive,-28} {string.Join('/', edit.Location),-12} {edit.Name}{Notes(edit.Made, edit.Waits)}");
        foreach (var edit in textures)
            Console.WriteLine($"{edit.Database} {edit.Texture}{Notes(edit.Made, edit.Waits)}");
        Console.WriteLine($"{edits.Count} file(s) and {textures.Count} texture(s) replaced.");
        return 0;
    }

    static int ModsReapply(Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (game, mods) = Folders(options);
        var (files, textures, log) = Gta6GameUpdate.PutBack(game, mods, keys, options.ContainsKey("anyway") ? Gta6ModsEdits.Load(mods) : null);
        void Print(IEnumerable<Gta6ModsEdit> edits, string own, string ofMod)
        {
            foreach (var edit in edits)
                Console.WriteLine($"{edit.Name}: {(Gta6ModsEdits.IsUsers(edit.Owner ?? Gta6ModsEdits.Owner) ? own : string.Format(CultureInfo.InvariantCulture, ofMod, Gta6ModsOwners.Describe(mods, edit.Owner!)))}");
        }
        Print(files.PutIn, "put in again.", "put in again ({0}).");
        Print(files.Changed, "the game's own may have changed too since you made yours, which waits. --anyway puts it in without what was changed there.",
            "the game's own may have changed too, so what {0} changed is left out. Install that again.");
        Print(files.Lost, "the game has no such file any more, or your version of it is gone. mods-restore waiting takes it off the list.",
            "the game has no such file any more, so what {0} changed is left out. Look for a newer version of that.");
        foreach (string line in log)
            Console.WriteLine(line);
        Console.WriteLine($"{files.PutIn.Count} file(s) and {textures.Count} texture(s) put in again. The game reads them from its next start.");
        if (Gta6GameUpdate.ModsOut(game, mods, keys).Names is { Count: > 0 } modsOut)
            Console.WriteLine($"Out of the game until they are installed again: {string.Join(", ", modsOut)}.");
        return files.Changed.Count + files.Lost.Count + log.Count == 0 ? 0 : 1;
    }

    // A texture database on disk, and the texture of it that a path goes on to.
    static (string Database, string? Texture)? InTexturePack(string path) => IsTexturePackFile(path) ? (path, null)
        : Path.GetDirectoryName(Path.GetFullPath(path)) is { } parent && IsTexturePackFile(parent) ? (parent, Path.GetFileName(path)) : null;

    static int RestoreTextures(string database, string? texture, Dictionary<string, string> options)
    {
        string game = GameOf(database, options), mods = Path.Combine(game, ModsFolder.FolderName), name = Gta6ModsArchive.NameOf(game, database);
        var edits = Gta6TextureEdits.Users(mods).Where(edit => edit.Database.Equals(name, StringComparison.OrdinalIgnoreCase) && (texture == null || edit.Hash == TextureHash(texture))).ToList();
        if (edits.Count == 0)
            throw new InvalidOperationException($"{texture ?? name} has no replacement of yours.");
        foreach (string line in Gta6TextureEdits.Remove(game, mods, edits))
            Console.WriteLine(line);
        foreach (var edit in edits)
            Console.WriteLine($"{edit.Texture} in {name}: your replacement is taken back.");
        return 0;
    }

    static int RestoreWaiting(Dictionary<string, string> options)
    {
        var (game, mods) = Folders(options);
        var (edits, textures) = (Gta6ModsEdits.Users(mods).Where(edit => edit.Waits).ToList(), Gta6TextureEdits.Users(mods).Where(edit => edit.Waits).ToList());
        Gta6ModsEdits.Remove(mods, edits);
        foreach (string line in Gta6TextureEdits.Remove(game, mods, textures))
            Console.WriteLine(line);
        Console.WriteLine($"{edits.Count} file(s) and {textures.Count} texture(s) that waited are taken off the list.");
        return 0;
    }

    static int ModsRestore(string path, Dictionary<string, string> options, Rpf9Keys keys)
    {
        if (path == "waiting")
            return RestoreWaiting(options);
        if (InTexturePack(path) is var (database, texture))
            return RestoreTextures(database, texture, options);
        var (_, mods, archive, file) = InMods(path, options);
        if (!Rpf9Overlay.Exists(Path.Combine(mods, archive)))
            throw new InvalidOperationException($"Nothing of {archive} is replaced.");
        using (var found = OpenFile(file, keys))
        {
            var edits = Gta6ModsEdits.Users(mods, found.DiskPath, found.Location);
            if (edits.Count == 0)
                throw new InvalidOperationException($"{found.Inner} has no replacement of yours.");
            Gta6ModsEdits.Remove(mods, [.. edits]);
        }
        using (var found = OpenFile(file, keys))
            Console.WriteLine($"{found.Inner}: the game reads {(found.Entry.ChangedBy is { } owner ? $"it as changed by {Gta6ModsOwners.Describe(mods, owner)}" : "the archive's own contents")} again.");
        return 0;
    }

    // ---- Textures

    static bool IsTexturePackFile(string path)
    {
        if (!Gta6LooseFile.Exists(path))
            return false;
        Span<byte> header = stackalloc byte[16];
        using var file = Gta6LooseFile.OpenRead(path);
        return file.Read(header) == header.Length && Gta6TexturePack.IsTexturePack(header);
    }

    static ulong TextureHash(string name) =>
        name.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? ulong.Parse(name[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture) : Gta6TextureDatabase.NameHash(name);

    // The textures of a dictionary or model resource, by name.
    static IReadOnlyList<Texture> ResourceTextures(byte[] data, Rpf9Entry entry)
    {
        if (entry.ResourceFlags is not ulong flags)
            throw new InvalidDataException($"{entry.Path} is not a resource with textures.");
        if (entry.Flags == Gta6TextureDictionary.ResourceKind)
            return Gta6TextureDictionary.Load(data, flags).Dictionary.Textures;
        if (Gta6DrawableFile.IsDrawableKind(entry.Flags))
            return [.. Gta6DrawableFile.Load(data, flags, entry.Flags).Drawables.SelectMany(d => d.Model.EmbeddedTextures?.Textures ?? [])
                .DistinctBy(t => t.Name, StringComparer.OrdinalIgnoreCase)];
        throw new InvalidDataException($"{entry.Path} is neither a texture dictionary nor a model.");
    }

    static int Textures(string path, Rpf9Keys keys)
    {
        if (IsTexturePackFile(path))
        {
            var pack = Gta6TexturePack.Open(path);
            foreach (var texture in pack.Textures)
                Console.WriteLine($"0x{texture.Hash:X16}  {texture.Width}x{texture.Height}  {texture.Levels} mips");
            Console.WriteLine($"{pack.Textures.Count} textures.");
            return 0;
        }
        using var found = OpenFile(path, keys);
        var textures = ResourceTextures(found.Extract(), found.Entry);
        foreach (var texture in textures)
            Console.WriteLine($"{texture.Name,-40} {texture.Width}x{texture.Height}  {texture.Format}  {texture.Levels} mips");
        Console.WriteLine($"{textures.Count} textures.");
        return 0;
    }

    static void SaveTexture(Texture texture, string output, string format)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        File.WriteAllBytes(output, format == "dds" ? DdsWriter.Write(texture) : PngCodec.Write(BcDecoder.DecodeToBgra(texture, 0), texture.Width, texture.Height));
        Console.WriteLine($"{texture.Name} -> {output}");
    }

    static int TextureExport(string path, string name, string output, Dictionary<string, string> options, Rpf9Keys keys)
    {
        string format = (options.GetValueOrDefault("format") ?? "png").ToLowerInvariant();
        if (format is not ("png" or "dds"))
            throw new ArgumentException("--format is png or dds.");
        bool all = name.Equals("all", StringComparison.OrdinalIgnoreCase);
        string Target(string textureName) => all ? Path.Combine(output, string.Concat(textureName.Split(Path.GetInvalidFileNameChars())) + "." + format) : output;
        if (IsTexturePackFile(path))
        {
            var pack = Gta6TexturePack.Open(path);
            var entries = all ? pack.Textures : [pack.Find(TextureHash(name)) ?? throw new InvalidOperationException($"{name} is not in {Path.GetFileName(path)}.")];
            foreach (var entry in entries)
            {
                string textureName = $"0x{entry.Hash:X16}";
                SaveTexture(pack.ReadTexture(entry, textureName, out _), Target(textureName), format);
            }
            return 0;
        }
        using var found = OpenFile(path, keys);
        var textures = ResourceTextures(found.Extract(), found.Entry);
        foreach (var texture in all ? textures : [textures.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase))
                     ?? throw new InvalidOperationException($"{found.Entry.Path} has no texture {name}.")])
            SaveTexture(texture, Target(texture.Name), format);
        return 0;
    }

    static int TextureReplace(string path, string name, string image, Dictionary<string, string> options, Rpf9Keys keys)
    {
        try
        {
            return ReplaceTexture(path, name, image, options, keys);
        }
        catch (ArgumentException error) when (error.ParamName == null)
        {
            Console.Error.WriteLine($"error: {error.Message} Add --resize yes to scale the image to the texture's size.");
            return 1;
        }
    }

    static int ReplaceTexture(string path, string name, string image, Dictionary<string, string> options, Rpf9Keys keys)
    {
        bool resize = options.GetValueOrDefault("resize") is "yes" or "true";
        if (IsTexturePackFile(path))
        {
            string game = GameOf(path, options), modsFolder = Path.Combine(game, ModsFolder.FolderName), database = Gta6ModsArchive.NameOf(game, path);
            ulong hash = TextureHash(name);
            var entry = Gta6TexturePack.Open(Gta6ModsArchive.TexturesPath(game, modsFolder, database)).Find(hash) ?? throw new InvalidOperationException($"{name} is not in {database}.");
            byte[] bgra = ImageFile.ReadAs(image, entry.Width, entry.Height, resize);
            PrintLog(Gta6ModsLayout.Prepare(modsFolder));
            try
            {
                int[] steps = Gta6TextureEdits.Replace(game, modsFolder, database, hash, bgra, entry.Width, entry.Height);
                Console.WriteLine($"0x{hash:X16} in {database}: replaced{(steps.Any(s => s > 0) ? $" (fitted with extra encoder tolerance: steps {string.Join(',', steps)})" : "")}. The game reads it from its next start, through OpenSix's mod loader.");
            }
            catch (Gta6TextureDoesNotFitException error)
            {
                Console.Error.WriteLine($"The image doesn't compress into the texture's place in the file: {error.Message} An image with less fine detail fits more easily.");
                return 1;
            }
            return 0;
        }
        var (found, mods) = OpenToChange(path, options, keys);
        using (found)
        {
            if (found.Entry.ResourceFlags is not ulong flags)
                throw new InvalidDataException($"{found.Entry.Path} is not a resource with textures.");
            byte[] data = found.Extract();
            var texture = ResourceTextures(data, found.Entry).FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"{found.Entry.Path} has no texture {name}.");
            byte[] bgra = ImageFile.ReadAs(image, texture.Width, texture.Height, resize);
            if (found.Entry.Flags == Gta6TextureDictionary.ResourceKind)
                Gta6TextureDictionary.ReplaceTexture(data, flags, 0, texture.Name, bgra, texture.Width, texture.Height);
            else
                Gta6TextureDictionary.ReplaceEmbeddedTexture(data, flags, found.Entry.Flags, texture.Name, bgra, texture.Width, texture.Height);
            Change(found, mods, data, flags, part: true, $"{texture.Name} in {found.Inner}", keys);
        }
        return 0;
    }

    // ---- Sounds

    static AwcContainer LoadBank(byte[] data, string name) =>
        Gta6Awc.IsGta6(data) ? Gta6Awc.Load(data) : throw new InvalidDataException($"{name} is not a GTA VI sound bank.");

    static int Sounds(string path, Rpf9Keys keys)
    {
        using var found = OpenFile(path, keys);
        var bank = LoadBank(found.Extract(), found.Inner);
        foreach (var track in bank.Tracks)
            Console.WriteLine($"0x{track.Id:X8}  {track.SampleRate,6} Hz  {track.SampleCount / (double)Math.Max(1, track.SampleRate),7:0.00} s  {track.Codec}{(track.CanDecode ? "" : " (can't be decoded here)")}");
        Console.WriteLine($"{bank.Tracks.Count} sounds.");
        return 0;
    }

    static uint SoundId(string id) => uint.Parse(id.Replace("0x", "", StringComparison.OrdinalIgnoreCase), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    static int SoundExport(string path, string id, string output, Rpf9Keys keys)
    {
        using var found = OpenFile(path, keys);
        var bank = LoadBank(found.Extract(), found.Inner);
        bool all = id.Equals("all", StringComparison.OrdinalIgnoreCase);
        uint wanted = all ? 0 : SoundId(id);
        for (int i = 0; i < bank.Tracks.Count; i++)
        {
            var track = bank.Tracks[i];
            if (!all && track.Id != wanted)
                continue;
            if (!track.CanDecode)
            {
                Console.WriteLine($"0x{track.Id:X8}: {track.Codec} can't be decoded here; skipped.");
                continue;
            }
            string target = all ? Path.Combine(output, $"0x{track.Id:X8}.wav") : output;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target))!);
            using (var file = File.Create(target))
                bank.WriteWave(file, Path.GetFileName(found.Inner), AwcPlaybackMode.Mono, i);
            Console.WriteLine($"0x{track.Id:X8} -> {target}");
            if (!all)
                return 0;
        }
        if (!all)
            throw new InvalidOperationException($"{found.Inner} has no sound 0x{wanted:X8}.");
        return 0;
    }

    static int SoundReplace(string path, string id, string wave, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (found, mods) = OpenToChange(path, options, keys);
        using (found)
        {
            uint soundId = SoundId(id);
            byte[] data = found.Extract();
            var (rate, channels) = Gta6AwcWriter.FormatOf(data, soundId);
            var sound = Gta6Sound.ReadWave(File.ReadAllBytes(wave)).Convert(rate, channels);
            byte[] bank;
            try
            {
                bank = Gta6AwcWriter.ReplaceSound(data, soundId, sound, trim: options.GetValueOrDefault("trim") is "yes" or "true");
            }
            catch (Gta6SoundTooLongException tooLong)
            {
                Console.Error.WriteLine($"{Path.GetFileName(wave)} is {tooLong.Seconds:0.##} s and this sound's place holds {tooLong.FitSeconds:0.##} s " +
                    "(the game loads a bank into memory of its own size, so it can't grow). Add --trim yes to use the start of it.");
                return 1;
            }
            Change(found, mods, bank, flags: null, part: true, $"sound 0x{soundId:X8} in {found.Inner}", keys);
        }
        return 0;
    }

    // ---- Text exports

    static Gta6PsoNames PsoNames() => new(OpenSix.Core.Formats.Meta.MetaNames.LoadDefault(), PathNames?.Paths);

    static void SaveText(byte[] text, string output, Gta6ArchivePath found, IReadOnlyList<string>? issues = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        File.WriteAllBytes(output, text);
        Console.WriteLine($"{found.Inner} -> {output}");
        foreach (string issue in issues ?? [])
            Console.WriteLine($"Note: {issue}");
    }

    static int MetaExport(string path, string output, Rpf9Keys keys)
    {
        using var found = OpenFile(path, keys);
        byte[] data = found.Extract();
        var document = found.Entry.ResourceFlags is ulong flags ? Gta6PsoXml.Write(Gta6Pso.LoadResource(data, flags), PsoNames())
            : Gta6Pso.IsGta6Pso(data) ? Gta6PsoXml.Read(data, PsoNames())
            : throw new InvalidDataException($"{found.Inner} is not GTA VI metadata.");
        SaveText(document.Xml, output, found, document.Issues);
        return 0;
    }

    static int ScriptExport(string path, string output, Rpf9Keys keys)
    {
        using var found = OpenFile(path, keys);
        string listing = Gta6ScriptListing.Write(Gta6Script.Load(found.Extract()), new Gta6ScriptNames(PathNames?.Paths));
        SaveText(System.Text.Encoding.UTF8.GetBytes(listing), output, found);
        return 0;
    }

    static int AnimExport(string path, string output, Rpf9Keys keys)
    {
        using var found = OpenFile(path, keys);
        if (found.Entry.ResourceFlags is not ulong flags)
            throw new InvalidDataException($"{found.Inner} is not an animation resource.");
        var names = new Gta6AnimationNames(Gta6BoneNames.TryLoad(Gta6BoneNames.DefaultFile), PsoNames(), PathNames);
        var document = Gta6AnimationData.Write(found.Entry.Flags, found.Extract(), flags, names);
        SaveText(document.Xml, output, found, document.Issues);
        return 0;
    }
}
