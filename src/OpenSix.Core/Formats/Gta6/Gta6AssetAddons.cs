using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>Stages prebuilt GTA VI asset additions against stock archives for the larp loader.</summary>
public static class Gta6AssetAddons
{
    /// <summary>The staged additions' manifest owner; its section name also turns on the plugin's named lookup.</summary>
    public const string Group = "asset-addons";
    const ulong FileColumn = Rpf9Addition.FileColumn;
    const ulong FileOffsetMask = 0xFF_FFFF_FFFF;
    const uint ArchetypeKind = 74;
    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
    };

    sealed record Asset(string Archive, string? Nested, int Template, string Name, string? Input, string? Flags, string? Donor,
        Gta6SoundEvent[]? SoundEvents);
    sealed record AnimationClip(string dictionary, string clip);
    sealed record ParticleEffect(string Dictionary, string Effect);
    sealed record Prepared(string Archive, string Name, ulong ArchiveId, long ArchiveOffset, byte RowKind, byte[] Items,
        IReadOnlyDictionary<ulong, byte[]> Rows, byte[] Payload, uint EntryCount, uint? Kind, uint Joaat,
        Rpf9TablePlace? Replaces = null, AnimationClip[]? AnimationClips = null,
        ParticleEffect[]? ParticleEffects = null, Gta6SoundEvent[]? SoundEvents = null);

    /// <summary>
    /// Checks a native Sounds REL (.dat166.rel) for the order the game looks names up in and, with an output path, writes
    /// a copy in that order. Returns the log and whether the input was already in order.
    /// </summary>
    public static (IReadOnlyList<string> Log, bool InOrder) OrderSoundModule(string input, string? output)
    {
        byte[] data = File.ReadAllBytes(input);
        var log = Gta6SoundAddon.GameOrderProblems(data).ToList();
        bool inOrder = log.Count == 0;
        if (output == null)
        {
            log.Add(inOrder ? "In the game's lookup order." : "Not in the game's lookup order; give an output path for a fixed copy.");
            return (log, inOrder);
        }
        if (Path.Exists(output) && Path.GetFullPath(output) == Path.GetFullPath(input))
            throw new IOException("Write the fixed copy to a new path, not over the input.");
        byte[] ordered = Gta6SoundAddon.RestoreGameOrder(data);
        if (Gta6SoundAddon.GameOrderProblems(ordered).Count != 0)
            throw new InvalidDataException("The reordered Sounds REL still fails its order check.");
        File.WriteAllBytes(output, ordered);
        log.Add(inOrder && ordered.AsSpan().SequenceEqual(data)
            ? $"Already in the game's lookup order; wrote an identical copy to {output}."
            : $"Wrote {output} in the game's lookup order ({ordered.Length} bytes).");
        return (log, inOrder);
    }

    /// <summary>
    /// Writes a playable copy of a native Sounds REL: adds the addon banks (<c>Pack\bank</c>) its simple sounds name to its
    /// encrypted bank name table, puts each sound set row that names a simple sound without a category behind a wrapper
    /// with <paramref name="category"/>, and restores the lookup order. The keys come from the game's executable in
    /// <paramref name="game"/> (a game folder or the executable itself).
    /// </summary>
    public static IReadOnlyList<string> FixSoundModule(string input, string output, string game, string? module,
        IReadOnlyList<string> banks, string category)
    {
        if (Path.Exists(output))
            throw new IOException($"The output already exists: {output}.");
        string executable = File.Exists(game) ? game : Path.Combine(game, Rpf9Keys.ExecutableName);
        if (!File.Exists(executable))
            throw new FileNotFoundException($"Give the game folder or {Rpf9Keys.ExecutableName} with --game.", executable);
        var keys = Gta6SoundKeys.FindInExecutable(executable)
            ?? throw new InvalidDataException($"{executable} does not hold the Sounds bank name keys of game build 1.0.2.1.");
        var log = new List<string>();
        byte[] fixedData = Gta6SoundAddon.Complete(File.ReadAllBytes(input), module ?? Path.GetFileName(input), banks, keys, category, log);
        if (Gta6SoundAddon.GameOrderProblems(fixedData).Count != 0 || Gta6SoundAddon.BareRowCount(fixedData) != 0
            || Gta6SoundAddon.MissingBanks(fixedData, keys).Count != 0)
            throw new InvalidDataException("The fixed Sounds REL still fails its checks.");
        File.WriteAllBytes(output, fixedData);
        log.Add($"Wrote {output} ({fixedData.Length} bytes).");
        return log;
    }

    /// <summary>
    /// Registers addon wave banks (.awc files added to a pack such as Core.Resident) in a copy of the AudioConfig module
    /// and its name table, so the game loads them: a WaveSlot, a WaveSlotsList entry and a BankSizes row each, with the
    /// category fields of <paramref name="donor"/>, a stock bank of the same pack. List the banks in the order of their
    /// entries in the pack's archive.
    /// </summary>
    public static IReadOnlyList<string> RegisterAudioBanks(string config, string names, string outConfig, string outNames,
        string pack, string donor, IReadOnlyList<(string Name, string Awc)> banks)
    {
        foreach (string output in new[] { outConfig, outNames })
            if (Path.Exists(output))
                throw new IOException($"The output already exists: {output}.");
        var list = banks.Select(bank =>
        {
            var info = new FileInfo(bank.Awc);
            using var file = info.OpenRead();
            var head = new byte[16];
            file.ReadExactly(head);
            return new Gta6ResidentBank(bank.Name, checked((uint)info.Length), Gta6AudioConfig.AwcHeaderSize(head));
        }).ToArray();
        var (registered, table) = Gta6AudioConfig.RegisterBanks(File.ReadAllBytes(config), File.ReadAllBytes(names), pack, donor, list);
        File.WriteAllBytes(outConfig, registered);
        File.WriteAllBytes(outNames, table);
        return [.. list.Select(bank => $"Registered {pack}/{bank.Name}: {bank.FileSize} bytes, header {bank.HeaderSize}, like {pack}/{donor}."),
            $"Wrote {outConfig} ({registered.Length} bytes) and {outNames} ({table.Length} bytes)."];
    }

    /// <summary>Validates a manifest and optionally builds a fresh mods directory. The source archives are read-only.</summary>
    public static IReadOnlyList<string> Stage(string manifest, string game, string? output, Rpf9Keys keys)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(manifest))!;
        var assets = JsonSerializer.Deserialize<Asset[]>(File.ReadAllText(manifest), Json);
        if (assets is not { Length: > 0 } || assets.Any(asset => asset == null))
            throw new InvalidDataException("The asset manifest needs at least one entry.");
        if (output != null)
        {
            output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(output));
            if (Path.Exists(output))
                throw new IOException($"The output already exists: {output}. Choose a fresh staging directory.");
        }

        var prepared = new List<Prepared>();
        var names = Rpf9Names.TryLoad(Rpf9Names.DefaultFile);
        var soundKeys = new Lazy<Gta6SoundKeys?>(() => File.Exists(Path.Combine(game, Rpf9Keys.ExecutableName))
            ? Gta6SoundKeys.FindInExecutable(Path.Combine(game, Rpf9Keys.ExecutableName)) : null);
        foreach (var group in assets.GroupBy(a => a.Archive, StringComparer.OrdinalIgnoreCase))
        {
            string outer = group.Key?.ToLowerInvariant() ?? "";
            if (outer is not ("anim.rpf" or "levels.rpf" or "packs.rpf" or "data.rpf" or "audio.rpf"))
                throw new InvalidDataException($"Unsupported asset archive '{outer}'.");
            using var archive = Rpf9Archive.Open(Path.Combine(game, outer), keys, names);
            foreach (var scope in group.GroupBy(a => a.Nested, StringComparer.OrdinalIgnoreCase))
            {
                if (scope.Key == null)
                {
                    if (outer == "levels.rpf")
                        throw new InvalidDataException("Props in levels.rpf need a nested prop archive.");
                    PrepareScope(outer, archive, 0, scope, folder, prepared, soundKeys);
                    continue;
                }
                var nested = FindNested(archive, scope.Key);
                if (outer == "levels.rpf" && !nested.Path.StartsWith("levels/americas/props/", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Asset staging only accepts prop archives within levels.rpf.");
                using var inner = archive.OpenNested(nested);
                PrepareScope(outer, inner, nested.Offset, scope, folder, prepared, soundKeys);
            }
        }
        var additions = prepared.Where(entry => entry.Replaces == null).ToArray();
        var drawables = additions.Where(entry => entry.Archive == "levels.rpf" && entry.Kind is
                Gta6DrawableFile.DrawableKind or Gta6DrawableFile.FragmentKind)
            .Select(entry => WithoutExtension(entry.Name, Path.GetExtension(entry.Name))).ToHashSet(StringComparer.Ordinal);
        foreach (string prop in prepared.Where(entry => entry.Kind == ArchetypeKind && entry.Replaces != null)
            .SelectMany(entry => entry.Name.Split(", ", StringSplitOptions.RemoveEmptyEntries)))
            if (!drawables.Contains(prop))
                throw new InvalidDataException($"The donor archetype '{prop}' needs a matching {prop}.zdr or {prop}.zft addon in a prop archive.");
        foreach (var group in additions.GroupBy(entry => entry.ArchiveId))
        {
            uint count = group.First().EntryCount;
            if (count + group.Count() >= (count < 0xFF ? 0xFF : 0xFFFF))
                throw new InvalidDataException($"Archive {group.Key:X16} has too many entries for the larp additions table.");
            if (group.GroupBy(entry => BinaryPrimitives.ReadUInt64LittleEndian(entry.Rows[Rpf9Addition.NameColumn])).Any(names => names.Count() > 1))
                throw new InvalidDataException("The manifest adds the same archive name more than once.");
            if (group.Where(entry => entry.Rows.ContainsKey(Rpf9Addition.JoaatColumn))
                .GroupBy(entry => (entry.Kind, entry.Joaat)).Any(names => names.Count() > 1))
                throw new InvalidDataException("Two entries of the same type in one archive have the same joaat hash.");
        }
        if (additions.Where(entry => entry.Kind.HasValue).GroupBy(entry => (entry.Kind, entry.Joaat)).Any(group => group.Count() > 1))
            throw new InvalidDataException("The manifest adds two assets of the same type with the same streaming hash.");
        if (prepared.Where(entry => entry.Replaces != null).GroupBy(entry => (entry.ArchiveId, entry.Replaces!.RecordAt))
            .Any(group => group.Count() > 1))
            throw new InvalidDataException("Use the same nested archive reference for entries that extend the same stock metadata.");

        if (output != null)
            WriteStage(game, output, prepared);
        return prepared.Select(entry => $"{entry.Archive} / {entry.ArchiveId:X16} / {entry.Name}").ToArray();
    }

    static Rpf9Entry FindNested(Rpf9Archive archive, string name)
    {
        var entry = int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out int index)
            ? archive.Entries.FirstOrDefault(e => e.IsArchive && e.Index == index)
            : archive.Entries.FirstOrDefault(e => e.IsArchive && (string.Equals(e.Path, name, StringComparison.OrdinalIgnoreCase)
                || e.NameHash == Rpf9Names.Hash(WithoutExtension(name, ".rpf"))));
        if (entry == null || entry.Compression != Rpf9Compression.None || entry.IsEncrypted)
            throw new InvalidDataException($"'{name}' is not a directly stored nested archive in {archive.Name}.");
        return entry;
    }

    static void PrepareScope(string outer, Rpf9Archive archive, long archiveOffset, IEnumerable<Asset> scope, string folder, List<Prepared> prepared,
        Lazy<Gta6SoundKeys?> soundKeys)
    {
        var propEdits = new Dictionary<int, (Rpf9Entry Template, byte[] Data, ulong Flags, List<string> Names)>();
        var soundModules = new List<string>();
        var soundDefinitions = new HashSet<uint>();
        HashSet<uint>? stockSounds = null;
        foreach (var asset in scope)
        {
            string name = ValidateName(asset.Name);
            string extension = Path.GetExtension(name);
            string stem = WithoutExtension(name, extension);
            uint? kind = extension switch
            {
                ".zcd" => Gta6ClipDictionary.ResourceKind,
                ".zad" => Gta6AnimationDictionary.ResourceKind,
                ".zpt" => Gta6ParticleEffects.ResourceKind,
                ".zdr" => Gta6DrawableFile.DrawableKind,
                ".zft" => Gta6DrawableFile.FragmentKind,
                ".zdd" => Gta6DrawableFile.DictionaryKind,
                ".ztyp" => ArchetypeKind,
                ".ztd" => Gta6TextureDictionary.ResourceKind,
                ".awc" or ".rel" => null,
                _ => throw new InvalidDataException($"'{name}' has an unsupported asset extension."),
            };
            bool soundModule = extension == ".rel";
            var template = archive.Entries.FirstOrDefault(e => e.Index == asset.Template && !e.IsArchive)
                ?? throw new InvalidDataException($"Template entry {asset.Template} does not exist in {archive.Name}.");
            if (template.IsResource != kind.HasValue || (kind.HasValue ? template.Flags != kind : !soundModule && template.DetectedExtension != "awc")
                || template.IsEncrypted)
                throw new InvalidDataException($"Template entry {asset.Template} is not an unencrypted {extension} in {archive.Name}.");

            if (asset.Donor != null)
            {
                string prop = Path.GetFileName(stem);
                if (outer != "levels.rpf" || kind != ArchetypeKind || asset.Input != null || asset.Flags != null || asset.SoundEvents != null
                    || !string.Equals(stem, prop, StringComparison.Ordinal))
                    throw new InvalidDataException("Donor needs a prop metadata template and a bare new .ztyp name. Omit Input and Flags.");
                if (!propEdits.TryGetValue(template.Index, out var edit))
                    edit = (template, archive.Extract(template), template.ResourceFlags!.Value, []);
                var (data, editedFlags) = Gta6PropArchetype.Append(edit.Data, edit.Flags, asset.Donor, prop);
                edit.Names.Add(prop);
                propEdits[template.Index] = (template, data, editedFlags, edit.Names);
                continue;
            }
            if (asset.SoundEvents != null && !soundModule)
                throw new InvalidDataException("SoundEvents belong on a native .dat166.rel Sounds module.");

            ulong hash = Rpf9Names.Hash(kind.HasValue ? stem : name);
            uint joaat = GtaHash.Joaat(kind.HasValue ? Path.GetFileName(stem) : name);
            var rows = archive.RowsOf(template).ToDictionary();
            if (!rows.ContainsKey(Rpf9Addition.NameColumn))
                throw new InvalidDataException($"{archive.Name} has no name row for template {asset.Template}.");
            if (archive.Entries.Any(e => e.NameHash == hash || e.NameHash == Rpf9Names.Hash(stem))
                || (rows.ContainsKey(Rpf9Addition.JoaatColumn) && archive.HasJoaat(joaat)))
                throw new InvalidDataException($"'{name}' collides with a stock entry in {archive.Name}.");
            rows[Rpf9Addition.NameColumn] = BitConverter.GetBytes(hash);
            if (rows.ContainsKey(Rpf9Addition.JoaatColumn))
                rows[Rpf9Addition.JoaatColumn] = BitConverter.GetBytes(joaat);
            rows.Remove(Rpf9Addition.ChunkColumn);
            var (input, flags) = ReadAsset(asset, folder, kind);
            if (kind is uint resourceKind)
            {
                var animationClips = ValidateResource(input, flags, resourceKind, Path.GetFileName(stem), joaat, out var particleEffects);
                var (chain, streams) = Gta6AddonParts.Chain(input, flags);
                if (streams.Count is 0 or > ushort.MaxValue)
                    throw new InvalidDataException($"'{name}' has an unsupported number of resource chunks.");
                byte[] payload = [.. archive.ReadStored(template.Offset - 16, 16), .. chain];
                byte[] record = new byte[Rpf9Archive.ResourceRecordSize];
                BinaryPrimitives.WriteUInt64LittleEndian(record, flags);
                BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(8), (uint)(payload.Length / 16));
                BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(16), resourceKind);
                rows[Rpf9Addition.ResourceColumn] = record;
                prepared.Add(new(outer, name, archive.Header.ArchiveId, archiveOffset, 2,
                    [.. streams.SelectMany(stream => Rpf9Redirect.ChunkItem(stream.Inflated, stream.Stored))],
                    rows, payload, archive.Header.EntryCount, resourceKind, joaat, AnimationClips: animationClips, ParticleEffects: particleEffects));
            }
            else if (soundModule)
            {
                if (outer != "audio.rpf" || archiveOffset == 0 || template.Compression != Rpf9Compression.Zlib ||
                    asset.SoundEvents is not { Length: > 0 } || asset.Flags != null)
                    throw new InvalidDataException($"'{name}' needs an audio metadata archive, a Sounds template and at least one SoundEvents entry.");
                string module = Gta6SoundAddon.ModuleName(name);
                stockSounds ??= FindStockSounds(archive);
                var namesToRegister = Gta6SoundAddon.Validate(archive.Extract(template), input, asset.SoundEvents, stockSounds, soundDefinitions,
                    soundKeys.Value);
                soundModules.Add(module);
                var (chain, items) = PackFile(rows[FileColumn], input);
                prepared.Add(new(outer, $"{name} ({string.Join(", ", namesToRegister)})", archive.Header.ArchiveId, archiveOffset, 3,
                    items, rows, chain, archive.Header.EntryCount, null, joaat, SoundEvents: asset.SoundEvents));
            }
            else
            {
                if (asset.Flags != null || template.Compression != Rpf9Compression.None || !Gta6Awc.IsGta6(input))
                    throw new InvalidDataException($"'{name}' needs a GTA VI AWC and an uncompressed AWC template.");
                Gta6Awc.Load(input);
                int size = input.Length;
                Array.Resize(ref input, checked((size + 15) & ~15));
                byte[] record = rows[FileColumn];
                BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(8), (ulong)(input.Length / 16));
                BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(16), (ulong)size);
                prepared.Add(new(outer, name, archive.Header.ArchiveId, archiveOffset, 0, [],
                    rows, input, archive.Header.EntryCount, null, joaat));
            }
        }
        foreach (var edit in propEdits.Values)
        {
            var place = archive.TablePlace(edit.Template);
            var rows = archive.RowsOf(edit.Template);
            var (chain, streams) = Gta6AddonParts.Chain(edit.Data, edit.Flags);
            if (place.ChunkRowAt < 0 || streams.Count is 0 or > ushort.MaxValue)
                throw new InvalidDataException("The stock prop metadata cannot hold an addon redirect.");
            byte[] payload = [.. archive.ReadStored(edit.Template.Offset - 16, 16), .. chain];
            var record = rows[Rpf9Addition.ResourceColumn];
            BinaryPrimitives.WriteUInt64LittleEndian(record, edit.Flags);
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(8), (uint)(payload.Length / 16));
            prepared.Add(new(outer, string.Join(", ", edit.Names), archive.Header.ArchiveId, archiveOffset, 2,
                [.. streams.SelectMany(chunk => Rpf9Redirect.ChunkItem(chunk.Inflated, chunk.Stored))],
                rows, payload, archive.Header.EntryCount, ArchetypeKind, 0, place));
        }
        if (soundModules.Count != 0)
            PrepareSoundRegistration(outer, archive, archiveOffset, soundModules, prepared);
    }

    static (byte[] Chain, byte[] Items) PackFile(byte[] record, byte[] data)
    {
        var (chain, items) = Gta6AddonParts.FileChain(data);
        if (items.Length / 8 > ushort.MaxValue || chain.Length / 16 >= 1 << 28)
            throw new InvalidDataException("An addon metadata file exceeds the RPF9 chunk list limits.");
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(8), (ulong)(chain.Length / 16));
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(16), (ulong)data.Length);
        return (chain, items);
    }

    static void PrepareSoundRegistration(string outer, Rpf9Archive archive, long archiveOffset, List<string> modules,
        List<Prepared> prepared)
    {
        const string chunkList = Gta6SoundAddon.ChunkList;
        var entry = FindChunkList(archive);
        var rows = archive.RowsOf(entry);
        var place = archive.TablePlace(entry);
        if (place.ChunkRowAt < 0)
            throw new InvalidDataException($"'{chunkList}' has no stock chunk list.");
        var (chain, items) = PackFile(rows[FileColumn], Gta6SoundAddon.Register(archive.Extract(entry), modules));
        prepared.Add(new(outer, chunkList, archive.Header.ArchiveId, archiveOffset, 3, items,
            rows, chain, archive.Header.EntryCount, null, 0, place));
    }

    static Rpf9Entry FindChunkList(Rpf9Archive archive)
    {
        ulong hash = Rpf9Names.Hash(Gta6SoundAddon.ChunkList);
        var entry = archive.Entries.FirstOrDefault(e => e.NameHash == hash && !e.IsResource && !e.IsEncrypted
            && e.Compression == Rpf9Compression.Zlib)
            ?? throw new InvalidDataException($"{archive.Name} has no stock {Gta6SoundAddon.ChunkList} to register Sounds modules.");
        return entry;
    }

    static HashSet<uint> FindStockSounds(Rpf9Archive archive)
    {
        var stock = new HashSet<uint>();
        var chunkList = archive.Extract(FindChunkList(archive));
        foreach (string module in Gta6SoundAddon.RegisteredSounds(chunkList))
        {
            ulong hash = Rpf9Names.Hash($"config/{module}.dat166.rel");
            var entry = archive.Entries.FirstOrDefault(e => e.NameHash == hash && !e.IsResource && !e.IsEncrypted);
            if (entry != null)
                stock.UnionWith(Gta6SoundAddon.Definitions(archive.Extract(entry)));
        }
        return stock;
    }

    static (byte[] Data, ulong Flags) ReadAsset(Asset asset, string folder, uint? kind)
    {
        if (string.IsNullOrWhiteSpace(asset.Input))
            throw new InvalidDataException($"'{asset.Name}' needs an input file.");
        ulong flags = 0;
        if (kind.HasValue && !ulong.TryParse(asset.Flags, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out flags))
            throw new InvalidDataException($"'{asset.Name}' needs its resource page flags as a hex string.");
        return (File.ReadAllBytes(Path.GetFullPath(asset.Input, folder)), flags);
    }

    static AnimationClip[]? ValidateResource(byte[] data, ulong flags, uint kind, string name, uint hash, out ParticleEffect[]? particleEffects)
    {
        particleEffects = null;
        switch (kind)
        {
            case Gta6ClipDictionary.ResourceKind:
                var clips = Gta6ClipDictionary.Load(data, flags);
                if (!string.Equals(clips.Name, name, StringComparison.OrdinalIgnoreCase) || clips.Hash != hash)
                    throw new InvalidDataException($"The clip dictionary's internal name and hash must match '{name}'.");
                var reader = new Gta6ClipDictionary.Reader(data, (long)(flags & 0xFFFFFFF0));
                uint lookupFlags = reader.U32(0x6C) & 3;
                if (lookupFlags is 1 or 3)
                    return [];
                ulong qualifier = lookupFlags == 2 ? (ulong)hash << 32 : 0;
                var keys = reader.Map(0x48, validateBuckets: true).Where(entry => entry.Value != 0)
                    .Select(entry => entry.Key).ToHashSet();
                if (qualifier != 0 && keys.Count != 0 && !keys.Any(key => (key & 0xFFFFFFFF00000000UL) == qualifier))
                    throw new InvalidDataException($"The clip lookup keys in '{name}' still use a different dictionary hash.");
                return clips.Clips.Where(clip => clip.Key == (qualifier | GtaHash.Joaat(clip.Name)) && keys.Contains(clip.Key))
                    .Select(clip => new AnimationClip(name, clip.Name)).Distinct().ToArray();
            case Gta6AnimationDictionary.ResourceKind:
                var section = Gta6AnimationDictionary.Load(data, flags);
                if (!string.Equals(section.Name, name, StringComparison.OrdinalIgnoreCase) || section.Hash != hash)
                    throw new InvalidDataException($"The animation section's internal name and hash must match '{name}'.");
                break;
            case Gta6ParticleEffects.ResourceKind:
                var particles = Gta6ParticleEffects.Load(data, flags);
                if (!string.Equals(particles.Name, name, StringComparison.OrdinalIgnoreCase) || particles.Issues.Count != 0)
                    throw new InvalidDataException($"The particle dictionary must parse without issues and have the internal name '{name}'.");
                particleEffects = particles.EffectRules.Where(rule => rule.Name.Length != 0)
                    .Select(rule => new ParticleEffect(name, rule.Name)).Distinct().ToArray();
                break;
            case ArchetypeKind:
                Gta6PropArchetype.Load(data, flags);
                break;
            case Gta6TextureDictionary.ResourceKind:
                Gta6TextureDictionary.Load(data, flags);
                break;
            default:
                Gta6DrawableFile.Load(data, flags, kind);
                break;
        }
        return null;
    }

    static string ValidateName(string name)
    {
        if (string.IsNullOrEmpty(name) || name != name.ToLowerInvariant() || name.Split('/').Any(part => part is "" or "." or "..")
            || name.Any(c => !(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '_' or '-' or '@' or '.' or '/'))
            || string.IsNullOrEmpty(Path.GetFileNameWithoutExtension(name)))
            throw new InvalidDataException($"Invalid archive asset name '{name}'. Use a lower-case archive path with an extension.");
        return name;
    }

    static string WithoutExtension(string name, string extension) =>
        name.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? name[..^extension.Length] : name;

    static void WriteStage(string game, string output, List<Prepared> prepared)
    {
        string staging = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
        Directory.CreateDirectory(staging);
        try
        {
            var additions = new List<Rpf9Addition>();
            var redirects = new List<Rpf9Redirect>();
            foreach (var group in prepared.GroupBy(entry => entry.Archive))
            {
                string path = Path.Combine(staging, group.Key);
                File.Copy(Path.Combine(game, group.Key), path);
                foreach (var entry in group)
                {
                    ulong units = checked((ulong)((Rpf9Redirect.Append(path, entry.Payload) - entry.ArchiveOffset) / 16));
                    if (entry.Kind.HasValue)
                        BinaryPrimitives.WriteUInt32LittleEndian(entry.Rows[Rpf9Addition.ResourceColumn].AsSpan(12), checked((uint)units));
                    else
                    {
                        var file = entry.Rows[FileColumn];
                        if (units > FileOffsetMask)
                            throw new InvalidDataException($"'{entry.Name}' exceeds the range of an RPF9 file offset.");
                        ulong location = BinaryPrimitives.ReadUInt64LittleEndian(file);
                        BinaryPrimitives.WriteUInt64LittleEndian(file, (location & ~FileOffsetMask) | units);
                    }
                    if (entry.Replaces is { } place)
                    {
                        byte[] record = entry.Rows[entry.Kind.HasValue ? Rpf9Addition.ResourceColumn : FileColumn];
                        redirects.Add(new(entry.ArchiveId, place.RecordAt, place.ChunkRowAt, record, entry.RowKind, entry.Items));
                    }
                    else
                        additions.Add(new(entry.ArchiveId, entry.RowKind, entry.Items, entry.Rows.Select(row => (row.Key, row.Value)).ToArray()));
                }
            }
            Rpf9Manifest.Write(staging, Rpf9ManifestLayer.AssetAddons, Group, redirects, additions);
            Directory.CreateDirectory(Gta6ModsPaths.In(staging, Gta6ModsPaths.State));
            var animations = prepared.Where(entry => entry.AnimationClips != null).SelectMany(entry => entry.AnimationClips!)
                .OrderBy(clip => clip.dictionary, StringComparer.Ordinal).ThenBy(clip => clip.clip, StringComparer.Ordinal).ToArray();
            if (animations.Length > 0)
                File.WriteAllText(Gta6ModsPaths.In(staging, Gta6ModsPaths.AnimationCatalog), JsonSerializer.Serialize(new { animations },
                    new JsonSerializerOptions { WriteIndented = true }));
            var props = prepared.Where(entry => entry.Kind == ArchetypeKind && entry.Replaces != null)
                .SelectMany(entry => entry.Name.Split(", ", StringSplitOptions.RemoveEmptyEntries))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(name => new { name }).ToArray();
            var particles = prepared.SelectMany(entry => entry.ParticleEffects ?? []).Distinct()
                .OrderBy(effect => effect.Dictionary, StringComparer.Ordinal).ThenBy(effect => effect.Effect, StringComparer.Ordinal).ToArray();
            var sounds = prepared.SelectMany(entry => entry.SoundEvents ?? []).Distinct()
                .OrderBy(sound => sound.SoundSet, StringComparer.Ordinal).ThenBy(sound => sound.Event, StringComparer.Ordinal).ToArray();
            if (props.Length + particles.Length + sounds.Length > 0)
                File.WriteAllText(Gta6ModsPaths.In(staging, Gta6ModsPaths.AssetCatalog), JsonSerializer.Serialize(new { props, particles, sounds },
                    new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            Directory.Move(staging, output);
        }
        finally
        {
            if (Directory.Exists(staging))
                Directory.Delete(staging, recursive: true);
        }
    }
}
