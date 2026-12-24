using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>A model pack installed in a mods folder.</summary>
public sealed record Gta6InstalledPack(string Name, string Donor, string File);

/// <summary>The addon packs a mods folder holds (<see cref="Gta6ModsPaths.PedState"/>).</summary>
public sealed class Gta6AddonState
{
    public int Version { get; set; } = 1;
    public List<Gta6InstalledPack> Packs { get; set; } = [];
    /// <summary>The name hashes of the textures of clothes taken out that are still in the texture databases.</summary>
    public List<ulong> LeftTextures { get; set; } = [];
}

/// <summary>
/// Puts addon model packs (<see cref="Gta6ModelPack"/>) into a GTA VI mods folder and takes them out, one pack per model,
/// like dlc.rpf packs. Clothing packs go in and out beside the peds (<see cref="ChangeClothes"/>); every other change rebuilds
/// what the packs add from the game's own files, so packs never pile up and removing the last one leaves the mods folder as
/// it was:
/// <list type="number">
/// <item>packs.rpf is cut back to where the packs' data starts (<see cref="Gta6ModsRewind"/>, which moves other tools' data
/// out of the way and back), the ped texture databases go back to their state before the addons;</item>
/// <item>each pack's model name is added as its own asset owner (<see cref="Gta6AddonPeds.AddPed"/>), and its parts become
/// NEW entries of the template part's archive (<c>&lt;model&gt;__&lt;template entry&gt;</c>, <see cref="Rpf9Addition"/>), listed
/// in that archive's part registry with their +hi/+lo levels;</item>
/// <item>all packs' textures go into the texture databases as new textures, in the shard their hash picks, and into the
/// texture registries of their archives;</item>
/// <item>each model gets its own kit, a new entry named after it: the template's kit (from the game) naming the model's
/// parts and textures under kit hashes of its own, and its own outfit list in kitped_definitions;</item>
/// <item>a clothing pack's garments (<see cref="Gta6ClothingPort"/>) become kits of the shared kit library, or take over ones it has;</item>
/// <item>the packs' manifest file the larp plugin reads (redirects and new entries, owner <see cref="Owner"/>) is written anew.</item>
/// </list>
/// The template ped only lends its outfit's layout: nothing of it changes, and any number of models share one.
/// </summary>
public static class Gta6AddonInstaller
{
    public const string StateFile = Gta6ModsPaths.PedState, PacksFolder = Gta6ModsPaths.Packs;
    /// <summary>The packs' manifest file owner.</summary>
    public const string Owner = "peds";

    public static Gta6AddonState Load(string modsFolder)
    {
        string path = Path.Combine(modsFolder, StateFile);
        if (!File.Exists(path))
            return new();
        try
        {
            return JsonSerializer.Deserialize<Gta6AddonState>(File.ReadAllText(path), Gta6PortOptions.Json) ?? new();
        }
        catch (JsonException error)
        {
            throw new InvalidDataException($"{path} is damaged, so OpenSix can't tell which model packs are installed ({error.Message}). " +
                "Restore it from a backup, or delete it and install the packs again.", error);
        }
    }

    static void Save(string modsFolder, Gta6AddonState state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(modsFolder, StateFile))!);
        File.WriteAllText(Path.Combine(modsFolder, StateFile), JsonSerializer.Serialize(state, Gta6PortOptions.Json));
    }

    /// <summary>Installs a pack (replacing an installed one of the same name) and rebuilds.</summary>
    public static IReadOnlyList<string> Install(string packFile, string gameFolder, string modsFolder, Rpf9Keys keys,
        IProgress<Gta6ImportProgress>? progress = null, CancellationToken cancellation = default) =>
        Install([packFile], gameFolder, modsFolder, keys, progress, cancellation);

    /// <summary>Installs packs (each replacing an installed one of the same name) and rebuilds once.</summary>
    public static IReadOnlyList<string> Install(IReadOnlyList<string> packFiles, string gameFolder, string modsFolder, Rpf9Keys keys,
        IProgress<Gta6ImportProgress>? progress = null, CancellationToken cancellation = default)
    {
        Gta6ModsLayout.Prepare(modsFolder);
        var state = Load(modsFolder);
        if (Refusal(state, packFiles) is { } refusal)
            throw new InvalidOperationException(refusal);
        bool beside = CanChangeClothes(modsFolder, state) && packFiles.All(IsClothing);
        var names = new List<string>();
        Gta6ModsWriter.NeedRoom(modsFolder, Need(gameFolder, modsFolder, packFiles));
        var recovered = new List<string>();
        Gta6TextureBackups.Recover(gameFolder, modsFolder, recovered, beside ? packFiles.SelectMany(ShardsOf) : Gta6TextureBackups.All);
        if (beside && WhyRebuild(modsFolder, state, packFiles, []) is { } why)
        {
            recovered.Add(why);
            beside = false;
            (progress, cancellation) = ToTheEnd(progress, cancellation);
        }
        var before = state.Packs.ToList();
        List<string> arrived = [], replaced = [];
        Directory.CreateDirectory(Path.Combine(modsFolder, PacksFolder));
        try
        {
            foreach (string packFile in packFiles)
            {
                Gta6PackManifest manifest;
                using (var pack = Gta6ModelPack.Open(packFile))
                    manifest = pack.Manifest;
                names.Add(manifest.Name);
                string stored = Path.Combine(modsFolder, PacksFolder, manifest.Name + Gta6ModelPack.Extension);
                if (!string.Equals(Path.GetFullPath(stored), Path.GetFullPath(packFile), StringComparison.OrdinalIgnoreCase))
                {
                    // The version it replaces, for the lists that one is in and to go back to.
                    if (File.Exists(stored) && !arrived.Contains(stored))
                    {
                        File.Move(stored, stored + ReplacedSuffix, overwrite: true);
                        replaced.Add(stored + ReplacedSuffix);
                    }
                    arrived.Add(stored);
                    File.Copy(packFile, stored, overwrite: true);
                }
                state.Packs.RemoveAll(p => p.Name == manifest.Name);
                state.Packs.Add(new Gta6InstalledPack(manifest.Name, manifest.Donor, Path.Combine(PacksFolder, manifest.Name + Gta6ModelPack.Extension)));
            }
            IReadOnlyList<string> log;
            if (beside)
            {
                log = ChangeClothes(gameFolder, modsFolder, keys, state, names, replaced, progress, cancellation);
                Save(modsFolder, state);
            }
            else
            {
                Save(modsFolder, state);
                log = Rebuild(gameFolder, modsFolder, keys, progress, cancellation);
            }
            replaced.ForEach(File.Delete);
            return [.. recovered, .. log];
        }
        catch
        {
            // Nothing that isn't in the game stays listed as installed, or behind as a file.
            arrived.ForEach(File.Delete);
            foreach (string old in replaced)
                File.Move(old, old[..^ReplacedSuffix.Length], overwrite: true);
            if (!beside)
                Save(modsFolder, new Gta6AddonState { Packs = before, LeftTextures = state.LeftTextures });
            throw;
        }
    }

    /// <summary>Why <see cref="Install(IReadOnlyList{string}, string, string, Rpf9Keys, IProgress{Gta6ImportProgress}?, CancellationToken)"/>
    /// would refuse these packs, or null when it takes them.</summary>
    public static string? Refusal(string modsFolder, IReadOnlyList<string> packFiles) => Refusal(Load(modsFolder), packFiles);

    /// <summary>
    /// The room installing packs needs: a copy of packs.rpf and of each texture database their textures go in, a second one
    /// of each database as it was before the addons, those only that aren't there yet; and to work in, one database (each is
    /// written anew beside itself) and the packs' own data. Without packs, for some not made yet: every database.
    /// </summary>
    public static Gta6SpaceNeed Need(string gameFolder, string modsFolder, IReadOnlyList<string>? packFiles = null)
    {
        // The installed ones too: a rebuild adds theirs again.
        var shards = packFiles == null ? [.. Gta6TextureBackups.All]
            : packFiles.Concat(Load(modsFolder).Packs.Select(pack => Path.Combine(modsFolder, pack.File)).Where(File.Exists)).SelectMany(ShardsOf).ToHashSet();
        string[] databases = [.. shards.Order().Select(Gta6TextureBackups.Database)];
        var copies = Gta6ModsWriter.Missing(gameFolder, modsFolder, ["packs.rpf", .. databases]).ToList();
        long largest = 0;
        foreach (string database in databases)
        {
            string copy = Path.Combine(modsFolder, database), backup = Gta6ModsPaths.TextureBackup(database, Gta6AddonParts.BeforeAddonsSuffix);
            long length = Gta6ModsWriter.LengthOf(File.Exists(copy) ? copy : Path.Combine(gameFolder, database));
            largest = Math.Max(largest, length);
            if (!File.Exists(Path.Combine(modsFolder, backup)))
                copies.Add((backup, length));
        }
        // Each pack is kept, and its data goes into the copies.
        return new Gta6SpaceNeed(copies, largest + 2 * (packFiles ?? []).Sum(Gta6ModsWriter.LengthOf));
    }

    static IEnumerable<int> ShardsOf(string packFile)
    {
        using var pack = Gta6ModelPack.Open(packFile);
        return TexturesOf([pack]).Select(t => ShardOf(t.Texture)).Distinct().ToList();
    }

    // The texture database a texture goes in: the game looks it up only in ttdb_peds_<hash % 4>_3.
    static int ShardOf(Gta6PackTexture texture) => (int)(Rpf9Names.Hash(texture.Name) % Gta6AddonParts.PedTextureShards);

    // A pack replaces the installed one of its name, but clothes don't take the place of a ped, nor a ped that of clothes:
    // GTA V's own names (player_zero) fit both.
    static string? Refusal(Gta6AddonState state, IReadOnlyList<string> packFiles)
    {
        var arriving = new Dictionary<string, bool>();
        foreach (string packFile in packFiles)
        {
            using var pack = Gta6ModelPack.Open(packFile);
            var (name, clothes) = (pack.Manifest.Name, pack.Manifest.Donor.Length == 0);
            if (state.Packs.Any(p => p.Name == name && p.Donor.Length == 0 != clothes))
                return $"{(clothes ? "A ped" : "A clothing pack")} named {name} is installed, and this {(clothes ? "clothing pack" : "ped")} " +
                    $"would take its place. Port it under another name (--name), or take the installed one out first (pack-uninstall {name}).";
            if (arriving.TryGetValue(name, out bool other) && other != clothes)
                return $"A ped and a clothing pack are both named {name}, so one would take the other's place. Port one of them under another name (--name).";
            arriving[name] = clothes;
        }
        return null;
    }

    /// <summary>Takes a pack out and rebuilds (with none left, the mods folder is as before the addons).</summary>
    public static IReadOnlyList<string> Uninstall(string name, string gameFolder, string modsFolder, Rpf9Keys keys,
        IProgress<Gta6ImportProgress>? progress = null, CancellationToken cancellation = default)
    {
        Gta6ModsLayout.Prepare(modsFolder);
        var state = Load(modsFolder);
        string stored = Path.Combine(modsFolder, PacksFolder, name + Gta6ModelPack.Extension);
        bool clothing = File.Exists(stored) && IsClothing(stored);
        if (state.Packs.RemoveAll(p => p.Name == name) == 0)
            throw new InvalidOperationException($"{name} is not installed.");
        var log = new List<string>();
        bool beside = clothing && CanChangeClothes(modsFolder, state);
        if (beside && WhyRebuild(modsFolder, state, [], [stored]) is { } why)
        {
            log.Add(why);
            beside = false;
            (progress, cancellation) = ToTheEnd(progress, cancellation);
        }
        if (beside)
        {
            var changes = ChangeClothes(gameFolder, modsFolder, keys, state, [], [stored], progress, cancellation).ToList();
            Save(modsFolder, state);
            File.Delete(stored);
            changes.Add($"{name} uninstalled.");
            return changes;
        }
        Gta6TextureBackups.Recover(gameFolder, modsFolder, log, Gta6TextureBackups.All);
        Save(modsFolder, state);
        log.AddRange(Rebuild(gameFolder, modsFolder, keys, progress, cancellation));
        if (File.Exists(stored))
            File.Delete(stored);
        log.Add(clothing ? $"{name} uninstalled." : $"{name} uninstalled (its model name stays registered, with nothing to wear).");
        return log;
    }

    /// <summary>Rebuilds everything the installed packs add, from the game's own files.</summary>
    public static IReadOnlyList<string> Rebuild(string gameFolder, string modsFolder, Rpf9Keys keys,
        IProgress<Gta6ImportProgress>? progress = null, CancellationToken cancellation = default)
    {
        var log = new List<string>(Gta6ModsLayout.Prepare(modsFolder));
        var state = Load(modsFolder);
        Gta6TextureBackups.Recover(gameFolder, modsFolder, log, Gta6TextureBackups.All);
        string packsPath = Path.Combine(modsFolder, "packs.rpf");
        if (!File.Exists(packsPath))
        {
            progress?.Report(new("Copying packs.rpf into the mods folder", 0.01));
            Gta6VehicleInstaller.ModsCopy(gameFolder, modsFolder, "packs.rpf", log);
        }

        // 1. Back to before the addons (other tools' data in packs.rpf is moved out of the way and back).
        progress?.Report(new("Taking out the addons' data", 0.03));
        using var rewind = Gta6ModsRewind.Begin(modsFolder, keys, packsPath, owner => owner == Owner);
        foreach (string relative in Gta6TextureBackups.All.Select(Gta6TextureBackups.Database))
            Gta6AddonParts.RestoreBeforeAddons(Path.Combine(modsFolder, relative), modsFolder, relative);
        if (state.LeftTextures.Count > 0)
        {
            state.LeftTextures = [];
            Save(modsFolder, state);
        }
        var redirects = new List<(string, Rpf9Redirect)>();
        var additions = new List<(string, Rpf9Addition)>();
        if (state.Packs.Count == 0)
        {
            Rpf9Manifest.Remove(modsFolder, Owner);
            Gta6ClothingInstall.SaveCatalog(modsFolder, []);
            rewind.Finish();
            log.Add("No addon packs installed: the mods folder is back to before them.");
            return log;
        }

        var packs = state.Packs.Select(p => Gta6ModelPack.Open(Path.Combine(modsFolder, p.File))).ToList();
        // A clothing pack adds parts, textures and kits like a ped's, but no ped.
        var peds = packs.Where(p => p.Manifest.Garments.Count == 0).ToList();
        try
        {
            // 2. Model names (each its own asset owner) and parts: new entries named after the model, beside the template
            //    ped's (which only lends its outfits' layout and is never changed).
            //    Every model's row in one metapeds.psin, redirected: the rows outgrow the room the file has for them in place
            //    after about a dozen models (the file then grows, which only a redirect can carry).
            byte[] metapeds;
            using (var archive = Rpf9Archive.Open(packsPath, keys))
                metapeds = archive.Extract(archive.Entries.First(e => e.NameHash == Rpf9Names.Hash(Gta6AddonPeds.MetapedsPath) && !e.IsArchive && !e.IsResource));
            var withRows = Gta6AddonPeds.AddMetapedsRows(metapeds, peds.Select(p => (p.Manifest.Name, p.Manifest.Donor)), log);
            if (!withRows.AsSpan().SequenceEqual(metapeds))
                redirects.Add(("models", Gta6AddonParts.RedirectFile(packsPath, keys, Gta6AddonPeds.MetapedsPath, withRows).Redirect));
            int total = packs.Sum(p => p.Manifest.Parts.Count), done = 0;
            using (var archives = new Gta6NestedArchives(packsPath, keys))
                foreach (var pack in packs)
                {
                    var manifest = pack.Manifest;
                    foreach (var part in manifest.Parts)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        additions.Add((manifest.Name, Gta6AddonParts.AddEntry(archives, Gta6PedAssembly.ModelsPath + part.Archive,
                            archive => Gta6AddonParts.FindEntry(archive, part.Entry), part.Name ?? PartName(manifest.Name, part.Entry), pack.Read(part.File),
                            part.Flags, part.Kind)));
                        progress?.Report(new($"{manifest.Name}: {part.Entry}", 0.05 + 0.4 * ++done / Math.Max(1, total)));
                    }
                    log.Add($"{manifest.Name}: {manifest.Parts.Count} part entries of its own.");
                }

            // 2b. The part registries (packs/base/models/metapeds_<x>, one per archive): the game draws a part a kit names only
            //     when it is listed there, with its +hi/+lo levels. Each from the game's own file, every pack's parts added.
            progress?.Report(new("Listing the parts", 0.47));
            using (var original = Rpf9Archive.Open(Path.Combine(gameFolder, "packs.rpf"), keys))
                foreach (string archive in packs.SelectMany(pack => pack.Manifest.Parts).Select(part => part.Archive).Distinct())
                    redirects.Add(("parts", ListParts(original, packsPath, keys, archive, packs, log)));

            // 3. Textures: the databases (by shard), then the registries.
            progress?.Report(new("Adding the textures", 0.5));
            AddTextures(gameFolder, modsFolder, packs, log, cancellation);
            progress?.Report(new("Registering the textures", 0.75));
            using (var original = Rpf9Archive.Open(Path.Combine(gameFolder, "packs.rpf"), keys))
                redirects.AddRange(ListTextures(original, packsPath, keys, packs, packs, log).Select(redirect => ("textures", redirect)));

            // 4. Kits: each model's own, made from the template's, under kit hashes of its own; then the models' own outfit
            //    lists naming them (kitped_definitions, rewritten from the game's and redirected).
            progress?.Report(new("Making the models' kits", 0.85));
            var outfits = new List<(string, string, IReadOnlyDictionary<uint, uint>, float)>();
            using (var archives = new Gta6NestedArchives(packsPath, keys))
                foreach (var pack in peds)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var (addition, edits, kits) = InstallKit(gameFolder, archives, keys, pack.Manifest);
                    additions.Add((pack.Manifest.Name, addition));
                    outfits.Add((pack.Manifest.Name, pack.Manifest.Donor, kits, pack.Manifest.Options.Scale));
                    log.Add($"{pack.Manifest.Name}: its own kit, from {pack.Manifest.Donor}'s ({edits} values, {kits.Count} kits).");
                }
            if (outfits.Count > 0)
            {
                using var original = Rpf9Archive.Open(Path.Combine(gameFolder, "packs.rpf"), keys);
                ulong hash = Rpf9Names.Hash(Gta6AddonPeds.KitpedPath);
                var kitped = original.Extract(original.Entries.First(e => !e.IsArchive && !e.IsResource && e.NameHash == hash));
                var (redirect, _) = Gta6AddonParts.RedirectFile(packsPath, keys, Gta6AddonPeds.KitpedPath, Gta6AddonPeds.OwnOutfits(kitped, outfits));
                redirects.Add(("outfits", redirect));
                log.Add($"kitped_definitions: {outfits.Count} model(s) with outfits of their own.");
            }

            // 4b. Clothes: kits of the library every ped shares, rewritten from the game's and redirected.
            progress?.Report(new("Adding the clothes", 0.92));
            var garments = packs.SelectMany(p => p.Manifest.Garments).ToList();
            if (garments.Count > 0)
                redirects.Add((ClothesGroup, DressLibrary(gameFolder, packsPath, keys, garments, log)));
            Gta6ClothingInstall.SaveCatalog(modsFolder, garments);
        }
        finally
        {
            foreach (var pack in packs)
                pack.Dispose();
        }

        // 5. The packs' manifest file the plugin reads, one section per group (a pack's new entries, the shared redirects).
        Rpf9Manifest.Write(modsFolder, Rpf9ManifestLayer.Peds, Owner,
            redirects.Select(r => (Group: r.Item1, Line: r.Item2.ToLine())).Concat(additions.Select(a => (Group: a.Item1, Line: a.Item2.ToLine())))
                .GroupBy(x => x.Group).Select(group => new Rpf9ManifestSection(group.Key, [.. group.Select(x => x.Line)])));
        rewind.Finish();
        progress?.Report(new("Done", 1));
        log.Add($"{state.Packs.Count} pack(s) installed: {additions.Count} new entries, {redirects.Count} redirects; packs.rpf ends at {new FileInfo(packsPath).Length:N0} bytes.");
        return log;
    }

    /// <summary>
    /// Adds and takes out clothing packs without rebuilding the peds: a clothing pack's entries stand alone, so they are
    /// appended, and only the lists its parts, textures and kits are in are written again (from the game's own and every
    /// pack's manifest). What the old lists and a removed pack took up in the files stays unused until the next
    /// <see cref="Rebuild"/>. Cancelled or failed, it leaves the files as they were.
    /// </summary>
    static IReadOnlyList<string> ChangeClothes(string gameFolder, string modsFolder, Rpf9Keys keys, Gta6AddonState state, IReadOnlyList<string> added,
        IReadOnlyList<string> removed, IProgress<Gta6ImportProgress>? progress, CancellationToken cancellation)
    {
        var log = new List<string>();
        string packsPath = Path.Combine(modsFolder, "packs.rpf");
        var current = Rpf9Manifest.Find(modsFolder, Owner) ?? throw new InvalidDataException("The installed packs have no manifest: rebuild them first.");
        var packs = state.Packs.Select(p => Gta6ModelPack.Open(Path.Combine(modsFolder, p.File))).ToList();
        var gone = removed.Select(file => Gta6ModelPack.Open(file)).ToList();
        using var undo = new Gta6ChangeUndo(modsFolder);
        undo.Archive("packs.rpf");
        undo.SmallFile(Gta6ModsPaths.ClothingCatalog);
        try
        {
            var arriving = packs.Where(p => added.Contains(p.Manifest.Name)).ToList();
            var changed = arriving.Concat(gone).ToList();
            var fresh = new List<(string Group, string Line)>();
            // The redirects of the game's lists that no pack's parts or textures are in any more.
            var emptied = new HashSet<string>();
            progress?.Report(new("Adding the clothes' parts", 0.05));
            using (var archives = new Gta6NestedArchives(packsPath, keys))
                foreach (var pack in arriving)
                    foreach (var part in pack.Manifest.Parts)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        fresh.Add((pack.Manifest.Name, Gta6AddonParts.AddEntry(archives, Gta6PedAssembly.ModelsPath + part.Archive,
                            archive => Gta6AddonParts.FindEntry(archive, part.Entry), part.Name!, pack.Read(part.File), part.Flags, part.Kind).ToLine()));
                    }
            using (var original = Rpf9Archive.Open(Path.Combine(gameFolder, "packs.rpf"), keys))
            {
                progress?.Report(new("Listing the parts", 0.2));
                var partArchives = packs.SelectMany(pack => pack.Manifest.Parts).Select(part => part.Archive).ToHashSet();
                foreach (string archive in changed.SelectMany(pack => pack.Manifest.Parts).Select(part => part.Archive).Distinct())
                    if (partArchives.Contains(archive))
                        fresh.Add(("parts", ListParts(original, packsPath, keys, archive, packs, log).ToLine()));
                    else
                        emptied.Add(Gta6AddonParts.RedirectKey(original, Gta6PedAssembly.ModelsPath + archive));
                progress?.Report(new("Adding the textures", 0.3));
                AddTextures(gameFolder, modsFolder, arriving, log, cancellation, undo);
                cancellation.ThrowIfCancellationRequested();
                progress?.Report(new("Registering the textures", 0.8));
                fresh.AddRange(ListTextures(original, packsPath, keys, packs, changed, log, emptied).Select(redirect => ("textures", redirect.ToLine())));
            }
            progress?.Report(new("Adding the clothes", 0.9));
            var garments = packs.SelectMany(p => p.Manifest.Garments).ToList();
            if (garments.Count > 0)
                fresh.Add((ClothesGroup, DressLibrary(gameFolder, packsPath, keys, garments, log).ToLine()));

            Gta6ClothingInstall.SaveCatalog(modsFolder, garments);
            cancellation.ThrowIfCancellationRequested();
            // The manifest last: until it is written the game sees nothing of the change.
            Rpf9Manifest.Write(modsFolder, Rpf9ManifestLayer.Peds, Owner, Merge(current.Sections, changed.Select(p => p.Manifest.Name).ToHashSet(), fresh, emptied));
            undo.Keep();
            state.LeftTextures = [.. state.LeftTextures.Union(HashesOf(gone)).Except(HashesOf(packs)).Order()];
        }
        finally
        {
            foreach (var pack in packs.Concat(gone))
                pack.Dispose();
        }
        progress?.Report(new("Done", 1));
        log.Add($"{state.Packs.Count} pack(s) installed; the peds among them were left as they are.");
        return log;
    }

    /// <summary>
    /// The manifest after a change of clothes: the changed packs' own lines and the lists written anew (<paramref name="fresh"/>)
    /// replace the ones there, and the <paramref name="emptied"/> lists' redirects go, as the game's own say the same. Every
    /// other line stays as it is.
    /// </summary>
    internal static IReadOnlyList<Rpf9ManifestSection> Merge(IEnumerable<Rpf9ManifestSection> current, IReadOnlySet<string> changed,
        IReadOnlyList<(string Group, string Line)> fresh, IReadOnlySet<string> emptied)
    {
        var replaced = fresh.Where(x => x.Line.StartsWith("redirect ", StringComparison.Ordinal)).Select(x => Rpf9Manifest.EntryKey(x.Line)).Concat(emptied).ToHashSet();
        var sections = current.Where(section => !changed.Contains(section.Group) && section.Group != ClothesGroup)
            .Select(section => (section.Group, Lines: section.Lines.Where(line => !replaced.Contains(Rpf9Manifest.EntryKey(line))).ToList())).ToList();
        foreach (var group in fresh.GroupBy(x => x.Group))
        {
            if (sections.FindIndex(section => section.Group == group.Key) is >= 0 and var at)
                sections[at].Lines.AddRange(group.Select(x => x.Line));
            else
                sections.Add((group.Key, [.. group.Select(x => x.Line)]));
        }
        return [.. sections.Where(section => section.Lines.Count > 0).Select(section => new Rpf9ManifestSection(section.Group, section.Lines))];
    }

    const string ReplacedSuffix = ".replaced";

    // The manifest section of the shared kit library's redirect.
    const string ClothesGroup = "clothes";

    // The sections every pack's lists go in; the others are named after their pack.
    internal static readonly IReadOnlySet<string> SharedGroups = new HashSet<string> { "models", "parts", "textures", "outfits", ClothesGroup };

    /// <summary>
    /// Whether clothes go in and out beside what is installed, so that a change of them that is cancelled leaves everything as
    /// it was. A <see cref="Rebuild"/> that is cancelled leaves the installed packs out of the game until the next one.
    /// </summary>
    public static bool ChangesClothesBeside(string modsFolder) => CanChangeClothes(modsFolder, Load(modsFolder));

    // Whether the clothes can go in or out beside what is installed: something is, and its files are where it left them.
    static bool CanChangeClothes(string modsFolder, Gta6AddonState state) => state.Packs.Count > 0 &&
        File.Exists(Path.Combine(modsFolder, "packs.rpf")) && Rpf9Manifest.Find(modsFolder, Owner) != null;

    // For a rebuild that nobody asked for: cancelled halfway, it would leave what is installed out of the game.
    static (IProgress<Gta6ImportProgress>?, CancellationToken) ToTheEnd(IProgress<Gta6ImportProgress>? progress, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        return (progress == null ? null : new UncancellableProgress(progress), CancellationToken.None);
    }

    sealed class UncancellableProgress(IProgress<Gta6ImportProgress> progress) : IProgress<Gta6ImportProgress>
    {
        public void Report(Gta6ImportProgress value) =>
            progress.Report(value with { Message = $"Adding every installed pack anew, can't be cancelled: {value.Message}", Cancellable = false });
    }

    // Why changing the clothes beside the others won't do, to be told; null when it will. `state` no longer has the packs of the
    // files `leaving`, and still has those that the ones `arriving` take the place of.
    static string? WhyRebuild(string modsFolder, Gta6AddonState state, IReadOnlyList<string> arriving, IReadOnlyList<string> leaving)
    {
        var opened = new List<Gta6ModelPack>();
        List<Gta6ModelPack> Open(IEnumerable<string> files)
        {
            var packs = files.Select(file => Gta6ModelPack.Open(file)).ToList();
            opened.AddRange(packs);
            return packs;
        }
        try
        {
            var (coming, going, installed) = (Open(arriving), Open(leaving), Open(state.Packs.Select(pack => Path.Combine(modsFolder, pack.File))));
            var replaced = installed.Where(pack => coming.Any(other => other.Manifest.Name == pack.Manifest.Name)).ToList();
            return Gta6TextureRoom.WhyRebuild(modsFolder, HashesOf(installed.Except(replaced)).ToHashSet(), HashesOf(coming).ToHashSet(),
                    state.LeftTextures.Concat(HashesOf(going)).Concat(HashesOf(replaced)).ToHashSet()) is { } why
                ? $"The ped textures were made anew with those of every installed pack: {why}." : null;
        }
        finally
        {
            opened.ForEach(pack => pack.Dispose());
        }
    }

    static IEnumerable<ulong> HashesOf(IEnumerable<Gta6ModelPack> packs) => TexturesOf(packs).Select(t => Rpf9Names.Hash(t.Texture.Name));

    static bool IsClothing(string packFile)
    {
        using var pack = Gta6ModelPack.Open(packFile);
        return pack.Manifest.Garments.Count > 0;
    }

    // The part registry of an archive (packs/base/models/metapeds_<x>): the game's own, every pack's parts added.
    static Rpf9Redirect ListParts(Rpf9Archive original, string packsPath, Rpf9Keys keys, string archive, IReadOnlyList<Gta6ModelPack> packs, List<string> log)
    {
        string path = Gta6PedAssembly.ModelsPath + archive;
        ulong hash = Rpf9Names.Hash(path);
        var file = original.Extract(original.Entries.First(e => !e.IsArchive && !e.IsResource && e.NameHash == hash));
        var listed = Gta6TextureRegistry.Slots(file, Gta6TextureRegistry.PartMap).Select(s => s.Key).ToHashSet();
        var parts = packs.SelectMany(pack => pack.Manifest.Parts.Where(part => part.Archive == archive)
                .Select(part => (Template: BaseName(part.Entry), Name: BaseName(part.Name ?? PartName(pack.Manifest.Name, part.Entry))))).Distinct()
            .Where(x => listed.Contains(Rpf9Names.Hash(x.Template))).ToList();
        var (redirect, _) = Gta6AddonParts.RedirectFile(packsPath, keys, path, parts.Count == 0 ? file : Gta6TextureRegistry.AddParts(file, parts));
        log.Add($"{path}: {parts.Count} parts listed.");
        return redirect;
    }

    // Every texture of the packs under a name of its own (models built on the same template from GTA V peds share texture
    // names like head_diff_000_a: the first one in would dress them all).
    static List<(Gta6ModelPack Pack, Gta6PackTexture Texture)> TexturesOf(IEnumerable<Gta6ModelPack> packs) =>
        [.. packs.SelectMany(pack => pack.Manifest.Textures.Select(texture => (Pack: pack,
            Texture: texture with { Name = TextureName(pack.Manifest.Name, texture.Name) }))).DistinctBy(t => t.Texture.Name)];

    // The packs' textures into the texture databases, each in the shard its hash picks. A shard that has addon textures
    // already (its shift file is there) takes them beside those.
    internal static void AddTextures(string gameFolder, string modsFolder, IEnumerable<Gta6ModelPack> packs, List<string> log, CancellationToken cancellation,
        Gta6ChangeUndo? undo = null)
    {
        var textures = TexturesOf(packs);
        var normals = textures.Where(t => t.Texture.Normal).Select(t => Rpf9Names.Hash(t.Texture.Name)).ToHashSet();
        foreach (var shard in textures.GroupBy(t => ShardOf(t.Texture)))
        {
            cancellation.ThrowIfCancellationRequested();
            string relative = Gta6TextureBackups.Database(shard.Key);
            undo?.TextureDatabase(relative);
            string shiftFile = Gta6ModsPaths.TextureBackup(modsFolder, relative, Gta6AddonParts.AddonShiftSuffix), copy = Path.Combine(modsFolder, relative);
            var earlier = File.Exists(shiftFile) && File.Exists(copy)
                ? File.ReadAllText(shiftFile).Split(' ').Select(value => long.Parse(value, CultureInfo.InvariantCulture)).ToArray() : null;
            if (earlier == null)
                copy = Gta6ImportManifest.EnsureCopy(gameFolder, modsFolder, relative);
            Gta6TextureBackups.KeepOnce(modsFolder, relative);
            long before = Gta6AddonParts.DataStart(copy);
            // (A pack is a zip: one reader at a time.)
            byte[] Read(Gta6ModelPack pack, string file)
            {
                lock (pack)
                    return pack.Read(file);
            }
            var list = shard.Select(t => (Rpf9Names.Hash(t.Texture.Name), new Func<byte[]>(() => Read(t.Pack, t.Texture.File)), t.Texture.Width, t.Texture.Height)).ToList();
            log.AddRange(Gta6TexturePack.AddTextures(copy, list, normals, hash => shard.First(t => Rpf9Names.Hash(t.Texture.Name) == hash).Texture.Name));
            long shift = Gta6AddonParts.DataStart(copy) - before;
            if (shift > 0)
            {
                var importManifest = Gta6ImportManifest.Load(modsFolder);
                importManifest.Slots = [.. importManifest.Slots.Select(slot => slot.File == Gta6ImportManifest.Normalize(relative) && slot.Offset >= before
                    ? slot with { Offset = slot.Offset + shift } : slot)];
                importManifest.Save(modsFolder);
            }
            File.WriteAllText(shiftFile, string.Create(CultureInfo.InvariantCulture, $"{earlier?[0] ?? before} {(earlier?[1] ?? 0) + shift}"));
        }
    }

    // The texture registries the changed packs' textures are in: the game's own, every pack's textures added. One with none
    // left isn't written: its redirect goes in `emptied`.
    static List<Rpf9Redirect> ListTextures(Rpf9Archive original, string packsPath, Rpf9Keys keys, IReadOnlyList<Gta6ModelPack> packs, IReadOnlyList<Gta6ModelPack> changed,
        List<string> log, HashSet<string>? emptied = null)
    {
        // The head archives (metapeds_head_fr ...) have no registry of their own: their parts' textures are listed in
        // another one.
        var files = original.Entries.Where(e => !e.IsArchive && !e.IsResource).GroupBy(e => e.NameHash).ToDictionary(g => g.Key, g => g.First());
        string RegistryOf(string archive) =>
            files.ContainsKey(Rpf9Names.Hash(Gta6TextureRegistry.FileOf(archive))) ? Gta6TextureRegistry.FileOf(archive) : Gta6TextureRegistry.FileOf(FallbackRegistry);
        var redirects = new List<Rpf9Redirect>();
        var listed = TexturesOf(packs).ToLookup(t => RegistryOf(t.Texture.Archive), t => t.Texture);
        foreach (string registry in TexturesOf(changed).Select(t => RegistryOf(t.Texture.Archive)).Distinct())
        {
            if (emptied != null && !listed.Contains(registry))
            {
                emptied.Add(Gta6AddonParts.RedirectKey(original, registry));
                continue;
            }
            var file = original.Extract(files.TryGetValue(Rpf9Names.Hash(registry), out var found) ? found
                : throw new InvalidDataException($"packs.rpf has no texture registry {registry}."));
            var textures = listed[registry].Select(texture => new Gta6TextureRegistry.ListedTexture(Rpf9Names.Hash(texture.Name), texture.Colour, texture.Normal)).ToList();
            file = Gta6TextureRegistry.AddTextures(file, textures);
            redirects.Add(Gta6AddonParts.RedirectFile(packsPath, keys, registry, file).Redirect);
            log.Add($"{registry}: {textures.Count} textures listed.");
        }
        return redirects;
    }

    // The shared kit library: the game's own with the garments in it.
    static Rpf9Redirect DressLibrary(string gameFolder, string packsPath, Rpf9Keys keys, IReadOnlyList<Gta6PackGarment> garments, List<string> log)
    {
        byte[] library;
        using (var original = Rpf9Archive.Open(Path.Combine(gameFolder, "packs.rpf"), keys))
            library = original.Extract(original.Entries.First(e => !e.IsArchive && !e.IsResource && e.NameHash == Rpf9Names.Hash(Gta6ClothingKits.LibraryPath)));
        return Gta6AddonParts.RedirectFile(packsPath, keys, Gta6ClothingKits.LibraryPath, Gta6ClothingInstall.Dress(library, garments, log)).Redirect;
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

    static (Rpf9Addition Addition, int Edits, IReadOnlyDictionary<uint, uint> Kits) InstallKit(string gameFolder, Gta6NestedArchives archives, Rpf9Keys keys, Gta6PackManifest manifest)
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
        var addition = Gta6AddonParts.AddEntry(archives, Gta6PedAssembly.SharedKitsPath,
            archive => archive.Entries.First(e => e.NameHash == modelHash && e.IsResource), manifest.Name, kit, flags, kind, joaat: true);
        return (addition, edits, renamed);
    }
}
