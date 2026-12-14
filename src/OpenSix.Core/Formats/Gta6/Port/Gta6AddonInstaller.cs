using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>A model pack installed in a mods folder.</summary>
public sealed record Gta6InstalledPack(string Name, string Donor, string File);

/// <summary>The addon packs a mods folder holds (<c>opensix-addons.json</c>).</summary>
public sealed class Gta6AddonState
{
    public int Version { get; set; } = 1;
    /// <summary>Where mods\packs.rpf's data ended before any addon was appended (-1: no addon yet).</summary>
    public long RegionStart { get; set; } = -1;
    /// <summary>Where the packs' data ends (the vehicle addons' metadata follows it); -1 until a rebuild has recorded it.</summary>
    public long RegionEnd { get; set; } = -1;
    public List<Gta6InstalledPack> Packs { get; set; } = [];
}

/// <summary>
/// Puts addon model packs (<see cref="Gta6ModelPack"/>) into a GTA VI mods folder and takes them out, one pack per model,
/// like dlc.rpf packs. Every change rebuilds what the packs add from the game's own files, so packs never pile up and
/// removing the last one leaves the mods folder as it was:
/// <list type="number">
/// <item>packs.rpf is cut back to where the addons start (<see cref="Rpf9Redirect.Truncate"/>), the ped texture
/// databases go back to their state before the addons;</item>
/// <item>each pack's model name is added as its own asset owner (<see cref="Gta6AddonPeds.AddPed"/>), and its parts become
/// NEW entries of the template part's archive (<c>&lt;model&gt;__&lt;template entry&gt;</c>, <see cref="Rpf9Addition"/>), listed
/// in that archive's part registry with their +hi/+lo levels;</item>
/// <item>all packs' textures go into the texture databases as new textures, in the shard their hash picks, and into the
/// texture registries of their archives;</item>
/// <item>each model gets its own kit, a new entry named after it: the template's kit (from the game) naming the model's
/// parts and textures under kit hashes of its own, and its own outfit list in kitped_definitions;</item>
/// <item>the manifest the larp plugin reads (redirects and new entries) is written anew.</item>
/// </list>
/// The template ped only lends its outfit's layout: nothing of it changes, and any number of models share one.
/// </summary>
public static class Gta6AddonInstaller
{
    public const string StateFile = "opensix-addons.json", PacksFolder = "opensix-addons";

    public static Gta6AddonState Load(string modsFolder)
    {
        string path = Path.Combine(modsFolder, StateFile);
        return File.Exists(path) ? JsonSerializer.Deserialize<Gta6AddonState>(File.ReadAllText(path), Gta6PortOptions.Json) ?? new() : new();
    }

    static void Save(string modsFolder, Gta6AddonState state) =>
        File.WriteAllText(Path.Combine(modsFolder, StateFile), JsonSerializer.Serialize(state, Gta6PortOptions.Json));

    /// <summary>Installs a pack (replacing an installed one of the same name) and rebuilds.</summary>
    public static IReadOnlyList<string> Install(string packFile, string gameFolder, string modsFolder, Rpf9Keys keys,
        IProgress<Gta6ImportProgress>? progress = null, CancellationToken cancellation = default) =>
        Install([packFile], gameFolder, modsFolder, keys, progress, cancellation);

    /// <summary>Installs packs (each replacing an installed one of the same name) and rebuilds once.</summary>
    public static IReadOnlyList<string> Install(IReadOnlyList<string> packFiles, string gameFolder, string modsFolder, Rpf9Keys keys,
        IProgress<Gta6ImportProgress>? progress = null, CancellationToken cancellation = default)
    {
        var state = Load(modsFolder);
        Directory.CreateDirectory(Path.Combine(modsFolder, PacksFolder));
        foreach (string packFile in packFiles)
        {
            Gta6PackManifest manifest;
            using (var pack = Gta6ModelPack.Open(packFile))
                manifest = pack.Manifest;
            string stored = Path.Combine(modsFolder, PacksFolder, manifest.Name + Gta6ModelPack.Extension);
            if (!string.Equals(Path.GetFullPath(stored), Path.GetFullPath(packFile), StringComparison.OrdinalIgnoreCase))
                File.Copy(packFile, stored, overwrite: true);
            state.Packs.RemoveAll(p => p.Name == manifest.Name);
            state.Packs.Add(new Gta6InstalledPack(manifest.Name, manifest.Donor, Path.Combine(PacksFolder, manifest.Name + Gta6ModelPack.Extension)));
        }
        Save(modsFolder, state);
        return Rebuild(gameFolder, modsFolder, keys, progress, cancellation);
    }

    /// <summary>Takes a pack out and rebuilds (with none left, the mods folder is as before the addons).</summary>
    public static IReadOnlyList<string> Uninstall(string name, string gameFolder, string modsFolder, Rpf9Keys keys,
        IProgress<Gta6ImportProgress>? progress = null, CancellationToken cancellation = default)
    {
        var state = Load(modsFolder);
        if (state.Packs.RemoveAll(p => p.Name == name) == 0)
            throw new InvalidOperationException($"{name} is not installed.");
        Save(modsFolder, state);
        var log = Rebuild(gameFolder, modsFolder, keys, progress, cancellation).ToList();
        string stored = Path.Combine(modsFolder, PacksFolder, name + Gta6ModelPack.Extension);
        if (File.Exists(stored))
            File.Delete(stored);
        log.Add($"{name} uninstalled (its model name stays registered, with nothing to wear).");
        return log;
    }

    /// <summary>Rebuilds everything the installed packs add, from the game's own files.</summary>
    public static IReadOnlyList<string> Rebuild(string gameFolder, string modsFolder, Rpf9Keys keys,
        IProgress<Gta6ImportProgress>? progress = null, CancellationToken cancellation = default)
    {
        var log = new List<string>();
        var state = Load(modsFolder);
        string packsPath = Path.Combine(modsFolder, "packs.rpf");
        if (!File.Exists(packsPath))
        {
            progress?.Report(new("Copying packs.rpf into the mods folder", 0.01));
            Directory.CreateDirectory(modsFolder);
            File.Copy(Path.Combine(gameFolder, "packs.rpf"), packsPath);
        }

        // 1. Back to before the addons.
        progress?.Report(new("Taking out the addons' data", 0.03));
        if (state.RegionStart < 0)
        {
            state.RegionStart = Rpf9Redirect.DataEnd(packsPath);
            Save(modsFolder, state);
        }
        else
            Rpf9Redirect.Truncate(packsPath, state.RegionStart);
        for (int shard = 0; shard < Gta6AddonParts.PedTextureShards; shard++)
        {
            string relative = string.Format(CultureInfo.InvariantCulture, Gta6AddonParts.PedTextureShard, shard);
            Gta6AddonParts.RestoreBeforeAddons(Path.Combine(modsFolder, relative), modsFolder, relative);
        }
        var redirects = new List<(string, Rpf9Redirect)>();
        var additions = new List<(string, Rpf9Addition)>();
        // The user's own replacements (Edit mode) stay: written again where the cut above took their data.
        redirects.AddRange(Gta6ModsEdits.Reapply(modsFolder, keys, log).Select(r => (Gta6ModsEdits.Group, r)));
        if (state.Packs.Count == 0)
        {
            Rpf9Redirect.SaveAll(modsFolder, redirects);
            log.Add("No addon packs installed: the mods folder is back to before them.");
            return AfterPacks(gameFolder, modsFolder, keys, packsPath, log);
        }

        var packs = state.Packs.Select(p => Gta6ModelPack.Open(Path.Combine(modsFolder, p.File))).ToList();
        try
        {
            // 2. Model names (each its own asset owner) and parts: new entries named after the model, beside the template
            //    ped's (which only lends its outfits' layout and is never changed).
            //    Every model's row in one metapeds.psin, redirected: the rows outgrow the room the file has for them in place
            //    after about a dozen models (the file then grows, which only a redirect can carry).
            byte[] metapeds;
            using (var archive = Rpf9Archive.Open(packsPath, keys))
                metapeds = archive.Extract(archive.Entries.First(e => e.NameHash == Rpf9Names.Hash(Gta6AddonPeds.MetapedsPath) && !e.IsArchive && !e.IsResource));
            var withRows = Gta6AddonPeds.AddMetapedsRows(metapeds, packs.Select(p => (p.Manifest.Name, p.Manifest.Donor)), log);
            if (!withRows.AsSpan().SequenceEqual(metapeds))
                redirects.Add(("models", Gta6AddonParts.RedirectFile(packsPath, keys, Gta6AddonPeds.MetapedsPath, withRows).Redirect));
            int total = packs.Sum(p => p.Manifest.Parts.Count), done = 0;
            foreach (var pack in packs)
            {
                var manifest = pack.Manifest;
                foreach (var part in manifest.Parts)
                {
                    cancellation.ThrowIfCancellationRequested();
                    additions.Add((manifest.Name, Gta6AddonParts.AddEntry(packsPath, keys, Gta6PedAssembly.ModelsPath + part.Archive,
                        archive => Gta6AddonParts.FindEntry(archive, part.Entry), PartName(manifest.Name, part.Entry), pack.Read(part.File),
                        part.Flags, part.Kind)));
                    progress?.Report(new($"{manifest.Name}: {part.Entry}", 0.05 + 0.4 * ++done / Math.Max(1, total)));
                }
                log.Add($"{manifest.Name}: {manifest.Parts.Count} part entries of its own.");
            }

            // 2b. The part registries (packs/base/models/metapeds_<x>, one per archive): the game draws a part a kit names only
            //     when it is listed there, with its +hi/+lo levels. Each from the game's own file, every pack's parts added.
            progress?.Report(new("Listing the parts", 0.47));
            using (var original = Rpf9Archive.Open(Path.Combine(gameFolder, "packs.rpf"), keys))
                foreach (var archive in packs.SelectMany(pack => pack.Manifest.Parts.Select(part => (Model: pack.Manifest.Name, Part: part)))
                             .GroupBy(x => x.Part.Archive))
                {
                    string path = Gta6PedAssembly.ModelsPath + archive.Key;
                    ulong hash = Rpf9Names.Hash(path);
                    var file = original.Extract(original.Entries.First(e => !e.IsArchive && !e.IsResource && e.NameHash == hash));
                    var listed = Gta6TextureRegistry.Slots(file, Gta6TextureRegistry.PartMap).Select(s => s.Key).ToHashSet();
                    var parts = archive.Select(x => (Template: BaseName(x.Part.Entry), x.Model)).Distinct()
                        .Where(x => listed.Contains(Rpf9Names.Hash(x.Template)))
                        .Select(x => (x.Template, PartName(x.Model, x.Template))).ToList();
                    var (redirect, _) = Gta6AddonParts.RedirectFile(packsPath, keys, path, Gta6TextureRegistry.AddParts(file, parts));
                    redirects.Add(("parts", redirect));
                    log.Add($"{path}: {parts.Count} parts listed.");
                }

            // 3. Textures: the databases (by shard), then the registries.
            progress?.Report(new("Adding the textures", 0.5));
            // Each model's textures under names of its own (models built on the same template from GTA V peds share texture
            // names like head_diff_000_a: the first one in would dress them all).
            var textures = packs.SelectMany(pack => pack.Manifest.Textures.Select(texture => (Pack: pack,
                    Texture: texture with { Name = TextureName(pack.Manifest.Name, texture.Name) })))
                .DistinctBy(t => t.Texture.Name).ToList();
            var normals = textures.Where(t => t.Texture.Normal).Select(t => Rpf9Names.Hash(t.Texture.Name)).ToHashSet();
            foreach (var shard in textures.GroupBy(t => (int)(Rpf9Names.Hash(t.Texture.Name) % Gta6AddonParts.PedTextureShards)))
            {
                cancellation.ThrowIfCancellationRequested();
                string relative = string.Format(CultureInfo.InvariantCulture, Gta6AddonParts.PedTextureShard, shard.Key);
                string copy = Gta6ImportManifest.EnsureCopy(gameFolder, modsFolder, relative);
                if (!File.Exists(copy + Gta6AddonParts.BeforeAddonsSuffix))
                    File.Copy(copy, copy + Gta6AddonParts.BeforeAddonsSuffix);
                long before = Gta6AddonParts.DataStart(copy);
                var list = shard.Select(t => (Rpf9Names.Hash(t.Texture.Name), t.Pack.Read(t.Texture.File), t.Texture.Width, t.Texture.Height)).ToList();
                log.AddRange(Gta6TexturePack.AddTextures(copy, list, normals));
                if (Gta6AddonParts.DataStart(copy) - before is > 0 and var shift)
                {
                    var importManifest = Gta6ImportManifest.Load(modsFolder);
                    importManifest.Slots = [.. importManifest.Slots.Select(slot => slot.File == Gta6ImportManifest.Normalize(relative) && slot.Offset >= before
                        ? slot with { Offset = slot.Offset + shift } : slot)];
                    importManifest.Save(modsFolder);
                }
                File.WriteAllText(copy + Gta6AddonParts.AddonShiftSuffix, string.Create(CultureInfo.InvariantCulture, $"{before} {Gta6AddonParts.DataStart(copy) - before}"));
            }
            progress?.Report(new("Registering the textures", 0.75));
            using (var original = Rpf9Archive.Open(Path.Combine(gameFolder, "packs.rpf"), keys))
            {
                // The head archives (metapeds_head_fr ...) have no registry of their own: their parts' textures are listed in
                // another one.
                var files = original.Entries.Where(e => !e.IsArchive && !e.IsResource).GroupBy(e => e.NameHash).ToDictionary(g => g.Key, g => g.First());
                string RegistryOf(string archive) =>
                    files.ContainsKey(Rpf9Names.Hash(Gta6TextureRegistry.FileOf(archive))) ? Gta6TextureRegistry.FileOf(archive) : Gta6TextureRegistry.FileOf(FallbackRegistry);
                foreach (var registry in textures.GroupBy(t => RegistryOf(t.Texture.Archive)))
                {
                    ulong hash = Rpf9Names.Hash(registry.Key);
                    var file = original.Extract(files.TryGetValue(hash, out var found) ? found
                        : throw new InvalidDataException($"packs.rpf has no texture registry {registry.Key}."));
                    var edited = Gta6TextureRegistry.AddTextures(file, Gta6TextureRegistry.Plain(file),
                        [.. registry.Select(t => (Rpf9Names.Hash(t.Texture.Name), t.Texture.Colour))]);
                    var (redirect, _) = Gta6AddonParts.RedirectFile(packsPath, keys, registry.Key, edited);
                    redirects.Add(("textures", redirect));
                    log.Add($"{registry.Key}: {registry.Count()} textures listed.");
                }
            }

            // 4. Kits: each model's own, made from the template's, under kit hashes of its own; then the models' own outfit
            //    lists naming them (kitped_definitions, rewritten from the game's and redirected).
            progress?.Report(new("Making the models' kits", 0.85));
            var outfits = new List<(string, string, IReadOnlyDictionary<uint, uint>, float)>();
            foreach (var pack in packs)
            {
                cancellation.ThrowIfCancellationRequested();
                var (addition, edits, kits) = InstallKit(gameFolder, packsPath, keys, pack.Manifest);
                additions.Add((pack.Manifest.Name, addition));
                outfits.Add((pack.Manifest.Name, pack.Manifest.Donor, kits, pack.Manifest.Options.Scale));
                log.Add($"{pack.Manifest.Name}: its own kit, from {pack.Manifest.Donor}'s ({edits} values, {kits.Count} kits).");
            }
            using (var original = Rpf9Archive.Open(Path.Combine(gameFolder, "packs.rpf"), keys))
            {
                ulong hash = Rpf9Names.Hash(Gta6AddonPeds.KitpedPath);
                var kitped = original.Extract(original.Entries.First(e => !e.IsArchive && !e.IsResource && e.NameHash == hash));
                var (redirect, _) = Gta6AddonParts.RedirectFile(packsPath, keys, Gta6AddonPeds.KitpedPath, Gta6AddonPeds.OwnOutfits(kitped, outfits));
                redirects.Add(("outfits", redirect));
                log.Add($"kitped_definitions: {outfits.Count} model(s) with outfits of their own.");
            }
        }
        finally
        {
            foreach (var pack in packs)
                pack.Dispose();
        }

        // 5. The manifest the plugin reads.
        Rpf9Redirect.SaveAll(modsFolder, redirects, additions);
        progress?.Report(new("Done", 1));
        log.Add($"{state.Packs.Count} pack(s) installed: {additions.Count} new entries, {redirects.Count} redirects; packs.rpf ends at {new FileInfo(packsPath).Length:N0} bytes.");
        return AfterPacks(gameFolder, modsFolder, keys, packsPath, log);
    }

    // Where the packs' data ends in packs.rpf: the vehicle addons' metadata goes after it, and is put back each time (the
    // packs' rebuild cut it off).
    static List<string> AfterPacks(string gameFolder, string modsFolder, Rpf9Keys keys, string packsPath, List<string> log)
    {
        var state = Load(modsFolder);
        state.RegionEnd = new FileInfo(packsPath).Length;
        Save(modsFolder, state);
        if (Gta6VehicleInstaller.Load(modsFolder).Vehicles.Count > 0)
            log.AddRange(Gta6VehicleInstaller.RebuildPacks(gameFolder, modsFolder, keys));
        return log;
    }

    /// <summary>A model's own entry for one of its template's part entries (<c>cj__head_mr1_000_full+hi</c>).</summary>
    public static string PartName(string model, string templateEntry) => $"{model}__{templateEntry}";

    /// <summary>A model's own name for one of its pack's textures (<c>cj__&lt;texture&gt;</c>).</summary>
    public static string TextureName(string model, string texture) =>
        texture.StartsWith(model + "__", StringComparison.Ordinal) ? texture : $"{model}__{texture}";

    // A part entry's part: its name without the +hi/+lo level.
    static string BaseName(string entry) =>
        entry.EndsWith("+hi", StringComparison.Ordinal) || entry.EndsWith("+lo", StringComparison.Ordinal) ? entry[..^3] : entry;

    // An addon model registered before it had its own kit names the template as its asset owner: it owns itself now.
    static Rpf9Redirect? OwnItself(string packsPath, Rpf9Keys keys, string name)
    {
        byte[] metapeds;
        Rpf9Entry entry;
        using (var archive = Rpf9Archive.Open(packsPath, keys))
        {
            entry = archive.Entries.First(e => e.NameHash == Rpf9Names.Hash(Gta6AddonPeds.MetapedsPath) && !e.IsArchive && !e.IsResource);
            metapeds = archive.Extract(entry);
        }
        if (Gta6AddonPeds.SetMetapedsOwner(metapeds, name, name) is not { } edited)
            return null;
        try
        {
            Rpf9Archive.EditInPlace(packsPath, keys, [new Rpf9EntryEdit([entry.Index], Rpf9Replacement.FromBytes(edited))]);
            return null;
        }
        catch (InvalidOperationException)
        {
            return Gta6AddonParts.RedirectFile(packsPath, keys, Gta6AddonPeds.MetapedsPath, edited).Redirect;
        }
    }

    // The model's own kit: the template's, each pack part's states naming the pack's textures and the model's own part
    // entries. A state is {drawable, albedo, normal, material} (u64s); variation states name the textures without the
    // drawable, so the template's values are also swapped wherever else they appear. Added as a new entry named after the
    // model (the name the game looks its kit up by, as the model's own asset owner).
    // The registry for parts whose archive has none (the head archives): the one the first ported models' parts used.
    const string FallbackRegistry = "metapeds_s";

    const uint PlainPreset = 0xB4D9D470, SkinPreset = 0xC31870ED;
    const int PresetAfterAlbedo = 48;

    static (Rpf9Addition Addition, int Edits, IReadOnlyDictionary<uint, uint> Kits) InstallKit(string gameFolder, string packsPath, Rpf9Keys keys, Gta6PackManifest manifest)
    {
        var kitParts = Gta6PedAssembly.OutfitParts(gameFolder, keys, manifest.Donor);
        byte[] kit;
        ulong flags;
        uint kind;
        ulong modelHash = Rpf9Names.Hash(manifest.Donor);
        using (var packs = Rpf9Archive.Open(Path.Combine(gameFolder, "packs.rpf"), keys))
        using (var archive = Gta6PedAssembly.OpenNestedArchive(packs, Gta6PedAssembly.SharedKitsPath) ?? throw new InvalidDataException("No kit archive."))
        {
            var entry = archive.Entries.FirstOrDefault(e => e.NameHash == modelHash && e.IsResource)
                ?? throw new InvalidDataException($"{manifest.Donor} has no kit of its own.");
            kit = archive.Extract(entry);
            (flags, kind) = (entry.ResourceFlags!.Value, entry.Flags);
        }
        int edits = 0;
        foreach (var part in manifest.Kit)
        {
            ulong drawable = Rpf9Names.Hash(part.Part);
            ulong albedo = Rpf9Names.Hash(TextureName(manifest.Name, part.Albedo));
            ulong normal = part.Normal != null ? Rpf9Names.Hash(TextureName(manifest.Name, part.Normal)) : Gta6AddonParts.LegacyNormal;
            ulong material = part.Material == Gta6PortMaterial.Skin ? 0 : Gta6AddonParts.LegacyMaterial;
            for (int at = 0; at + 32 <= kit.Length; at += 8)
            {
                if (BinaryPrimitives.ReadUInt64LittleEndian(kit.AsSpan(at)) != drawable ||
                    kitParts.All(k => k.Albedo != BinaryPrimitives.ReadUInt64LittleEndian(kit.AsSpan(at + 8))))
                    continue;
                BinaryPrimitives.WriteUInt64LittleEndian(kit.AsSpan(at + 8), albedo);
                BinaryPrimitives.WriteUInt64LittleEndian(kit.AsSpan(at + 16), normal);
                BinaryPrimitives.WriteUInt64LittleEndian(kit.AsSpan(at + 24), material);
                edits += 3;
            }
            // A part whose textures come from a parent kit: those references follow, unless another part shares them (a modular
            // kit's parts share a base texture, e.g. cs_mandy's 2E67967223889F9D on six parts: replaced everywhere, every one
            // of them took this part's texture).
            foreach (var kitPart in kitParts.Where(k => k.Drawable == drawable))
            {
                bool Shared(Func<Gta6KitPart, ulong> of) => kitParts.Any(k => k.Drawable != drawable && of(k) == of(kitPart));
                if (kitPart.Albedo != 0 && !Shared(k => k.Albedo))
                    edits += Gta6AddonParts.Replace64(kit, kitPart.Albedo, albedo);
                if (kitPart.Normal != 0 && !Shared(k => k.Normal))
                    edits += Gta6AddonParts.Replace64(kit, kitPart.Normal, normal);
                if (kitPart.Material != 0 && !Shared(k => k.Material))
                    edits += Gta6AddonParts.Replace64(kit, kitPart.Material, material);
            }
            // The state's colour preset (+64 of the 184-byte part state, 48 bytes after its albedo): a modular kit tints its
            // shared base texture with presets of its own (cs_mandy: 999CC69E, 4A2F7F1D, EDF746AE ...), which made the model's
            // own textures nearly black (2026-12-13). The legacy kits' plain presets: B4D9D470, skin C31870ED.
            uint preset = part.Material == Gta6PortMaterial.Skin ? SkinPreset : PlainPreset;
            for (int at = 8; at + 52 <= kit.Length; at += 8)
                if (BinaryPrimitives.ReadUInt64LittleEndian(kit.AsSpan(at)) == albedo &&
                    BinaryPrimitives.ReadUInt32LittleEndian(kit.AsSpan(at + PresetAfterAlbedo)) != preset)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(kit.AsSpan(at + PresetAfterAlbedo), preset);
                    edits++;
                }
        }
        // The parts: the template's entries' names -> the model's (the +hi/+lo levels follow their part's name).
        foreach (string entry in manifest.Parts.Select(p => p.Entry.EndsWith("+hi", StringComparison.Ordinal) || p.Entry.EndsWith("+lo", StringComparison.Ordinal)
                     ? p.Entry[..^3] : p.Entry).Distinct())
            edits += Gta6AddonParts.Replace64(kit, Rpf9Names.Hash(entry), Rpf9Names.Hash(PartName(manifest.Name, entry)));
        // Kit hashes of its own: the game keeps built outfits by kit hash, so a kit sharing the template's would dress the
        // template as the model (or the model as the template).
        var renamed = new Dictionary<uint, uint>();
        foreach (uint kitHash in Gta6CharacterKits.Read(Gta6Pso.LoadResource(kit, flags)).KitHashes.Distinct())
        {
            uint own = GtaHash.Joaat($"{manifest.Name}:{kitHash:x8}");
            renamed[kitHash] = own;
            for (int at = 0; at + 4 <= kit.Length; at += 4)
                if (BinaryPrimitives.ReadUInt32LittleEndian(kit.AsSpan(at)) == kitHash)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(kit.AsSpan(at), own);
                    edits++;
                }
        }
        var addition = Gta6AddonParts.AddEntry(packsPath, keys, Gta6PedAssembly.SharedKitsPath,
            archive => archive.Entries.First(e => e.NameHash == modelHash && e.IsResource), manifest.Name, kit, flags, kind, joaat: true);
        return (addition, edits, renamed);
    }
}
