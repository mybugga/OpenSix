using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>Where a GTA V ped import is, for a progress window.</summary>
public sealed record Gta6ImportProgress(string Message, double Fraction)
{
    /// <summary>Whether cancelling still stops the work.</summary>
    public bool Cancellable { get; init; } = true;
}

/// <summary>A GTA VI skin tone as the shared hand and feet kits' variants give it: the albedos and their average colour.</summary>
public sealed record Gta6SkinTone(string Name, ulong Hand, ulong Feet, Vector3 Colour);

/// <summary>What an import or uninstall did.</summary>
public sealed class Gta6ImportResult
{
    public List<string> Log { get; } = [];
    public List<string> Failures { get; } = [];
    public int EntriesWritten { get; set; }
    public int TexturesWritten { get; set; }
    public bool Verified { get; set; }
    public TimeSpan Elapsed { get; set; }
    /// <summary>The files written (relative to the mods folder).</summary>
    public List<string> Files { get; } = [];
}

/// <summary>
/// Imports a GTA V ped onto a GTA VI ped, in place in copies of the game's files under <c>mods</c>: garments converted to
/// fit the slots of the parts they replace (<see cref="Gta6PedPartConverter.ConvertToFit"/>), the head reshaped and its face
/// texture repainted (<see cref="Gta6HeadFit"/>), the skin tone swapped in the ped's kits, the iris recoloured, and grooms
/// given the shortest grooms' strands. Every entry keeps its slot, page flags and each of its zlib streams' place and
/// length, so the archives' tables and trailers stay as they are; the texture database files keep their block tables.
/// What was written is recorded (<see cref="Gta6ImportManifest"/>) so <see cref="Uninstall"/> can undo it, and checked
/// after writing.
/// </summary>
public static class Gta6PedImporter
{
    const ulong PlaceholderAlbedo = 0xD2288F458AC8C7E2;
    const string PacksFile = "packs.rpf";

    /// <summary>
    /// GTA VI's male skin tones: the variants (kit property 0x0E56E910) of the shared hand and feet kits NPCs wear, lightest
    /// first, with the average colour the texture sets record for each.
    /// </summary>
    public static readonly IReadOnlyList<Gta6SkinTone> MaleSkinTones =
    [
        new("light (0xBCD99747)", 0x371CB9204FBA243A, 0xB5B17003B6FDF6CA, new(177, 135, 122)),
        new("medium (0x9311440F)", 0x2061A740C81946D2, 0xD1A558C7FA70219A, new(152, 119, 98)),
        new("brown (0xA15AE0A2)", 0xDA2741DABFC8C76D, 0x56AD5C05AB16B81B, new(97, 68, 57)),
        new("dark (0x727202D1)", 0x2A8CB6BBF72B14E5, 0xF31276B2741CC2E5, new(76, 55, 46)),
    ];

    static readonly string[] SkinMeshes = ["hand_mr1_000_nude_cull", "feet_mr1_000_nude_cull"];

    /// <summary>The dark brown an iris takes for dark skin tones.</summary>
    public static readonly Vector3 DarkBrownIris = new(88, 58, 38);

    // ------------------------------------------------------------------ the target

    /// <summary>
    /// Reads what an import can change on a GTA VI ped model (<c>player_story000_01</c> for Jason): the garments, grooms,
    /// head and skin of its default outfit, or of every outfit it has.
    /// </summary>
    public static Gta6PedTarget ReadTarget(string gameFolder, Rpf9Keys keys, Rpf9Names? names, string model, bool allOutfits,
        IProgress<Gta6ImportProgress>? progress = null)
    {
        using var packs = Rpf9Archive.Open(Path.Combine(gameFolder, PacksFile), keys, names);
        progress?.Report(new($"Reading {model}'s outfits", 0));
        var outfits = Gta6PedAssembly.OutfitsOf(packs, model);
        if (outfits.Count == 0)
            throw new InvalidDataException($"kitped_definitions.psin lists no outfit for {model}.");
        var chosen = allOutfits ? outfits.Select(outfit => outfit.Outfit).Distinct().ToList() : [outfits[0].Outfit];
        var kits = Gta6PedAssembly.ReadModelKits(packs, model, chosen, out byte[] kitData);
        var parts = chosen.SelectMany(kits.Resolve).Distinct().ToList();

        // Every drawable of the part archives, by path hash, and each archive's entry names.
        progress?.Report(new("Indexing the ped part archives", 0.3));
        var drawables = new Dictionary<ulong, (string Archive, string Name)>();
        var entryNames = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (string archiveName in Gta6PedAssembly.PartArchiveNames)
        {
            using var archive = Gta6PedAssembly.OpenNestedArchive(packs, Gta6PedAssembly.ModelsPath + archiveName);
            if (archive == null)
                continue;
            var namesHere = entryNames[archiveName] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in archive.Entries)
            {
                if (entry.Path is not { } path || !entry.IsResource)
                    continue;
                string file = Path.GetFileName(path);
                namesHere.Add(file);
                if (entry.NameHash is ulong hash && Gta6DrawableFile.IsDrawableKind(entry.Flags))
                    drawables.TryAdd(hash, (archiveName, Path.GetFileNameWithoutExtension(file)));
            }
        }

        var targetParts = new Dictionary<(string, string), Gta6TargetPart>();
        var groomNames = new Dictionary<string, (string Archive, Gta6ImportKind Kind)>(StringComparer.Ordinal);
        foreach (var part in parts)
        {
            if (!drawables.TryGetValue(part.Drawable, out var located))
                continue;
            var kind = Gta6PedImportPlan.KindOf(located.Name);
            if (kind is Gta6ImportKind.Hair or Gta6ImportKind.Beard)
                groomNames.TryAdd(located.Name, (located.Archive, kind.Value));
            else if (kind != null && !targetParts.ContainsKey((located.Archive, located.Name)))
                targetParts[(located.Archive, located.Name)] = new Gta6TargetPart(located.Archive, located.Name, kind.Value,
                    Variants(entryNames[located.Archive], located.Name));
        }
        // Grooms the ped's kits name anywhere (a saved game may pick any of them, not only its outfits').
        for (int at = 0; at + 8 <= kitData.Length; at += 8)
            if (drawables.TryGetValue(BinaryPrimitives.ReadUInt64LittleEndian(kitData.AsSpan(at)), out var located) &&
                Gta6PedImportPlan.KindOf(located.Name) is Gta6ImportKind.Hair or Gta6ImportKind.Beard)
                groomNames.TryAdd(located.Name, (located.Archive, Gta6PedImportPlan.KindOf(located.Name)!.Value));

        // The hair asset map links grooms to their hair setups.
        progress?.Report(new("Reading the hair asset map", 0.6));
        Gta6SecondaryMotionAssetMap? map = null;
        using (var maps = Gta6PedAssembly.OpenNestedArchive(packs, Gta6PedAssembly.HairAssetMapPath))
            if (maps?.Entries.FirstOrDefault(entry => entry.IsResource && entry.Flags == Gta6SecondaryMotionAssetMap.ResourceKind) is { } mapEntry)
                map = Gta6SecondaryMotionAssetMap.Load(maps.Extract(mapEntry), mapEntry.ResourceFlags!.Value);
        Gta6TargetGroom? Groom(string name, string archive, Gta6ImportKind kind) =>
            map?.SetupsOf(Rpf9Names.Hash(name)) is { Count: > 0 } setups ? new Gta6TargetGroom(archive, name, kind, setups) : null;
        // The donors: the model's own buzz cut, else any; the shortest (length 01) stubble.
        Gta6TargetGroom? Donor(Gta6ImportKind kind, params Func<string, bool>[] preferences)
        {
            foreach (var preference in preferences)
                foreach (var (_, (archive, name)) in drawables.OrderBy(pair => pair.Value.Name, StringComparer.Ordinal))
                    if (name.EndsWith("_full", StringComparison.Ordinal) && preference(name) && Groom(name, archive, kind) is { } groom)
                        return groom;
            return null;
        }
        var hairDonor = Donor(Gta6ImportKind.Hair, name => name.StartsWith(model + "_hairbuzzcut_", StringComparison.Ordinal),
            name => name.StartsWith("hairbuzzcut_mr1_", StringComparison.Ordinal));
        var beardDonor = Donor(Gta6ImportKind.Beard, name => name.StartsWith("beardstubble_mr1_", StringComparison.Ordinal) && name.Contains("_l01_"),
            name => name.StartsWith("beardstubble_", StringComparison.Ordinal));
        var grooms = groomNames.Where(pair => pair.Key != hairDonor?.Name && pair.Key != beardDonor?.Name)
            .Select(pair => Groom(pair.Key, pair.Value.Archive, pair.Value.Kind)).OfType<Gta6TargetGroom>().ToList();

        // The head: the outfit's eyes name it (<head>_eyes); the head kit gives the base head the face texture.
        Gta6TargetHead? head = null;
        foreach (var part in parts)
            if (drawables.TryGetValue(part.Drawable, out var located) && located.Name.EndsWith("_eyes", StringComparison.Ordinal) &&
                entryNames[located.Archive].Contains(located.Name[..^"_eyes".Length] + "+hi.zdd"))
            {
                ulong face = parts.FirstOrDefault(other => other.Face != 0 && other.Albedo != 0).Albedo;
                head = new Gta6TargetHead(located.Archive, located.Name[..^"_eyes".Length], face, part.Albedo);
                break;
            }

        // The hand and feet skin albedos the kits give (skipping the placeholder).
        var skin = new List<ulong>();
        foreach (string mesh in SkinMeshes)
            foreach (int at in Occurrences(kitData, Rpf9Names.Hash(mesh)))
                if (at + 16 <= kitData.Length && BinaryPrimitives.ReadUInt64LittleEndian(kitData.AsSpan(at + 8)) is var albedo and not 0 and not PlaceholderAlbedo &&
                    !skin.Contains(albedo))
                    skin.Add(albedo);
        progress?.Report(new("Read the target", 1));
        // A part whose entries another part's variants already take (an alternate the outfits name on its own) goes.
        var kept = new List<Gta6TargetPart>();
        foreach (var part in targetParts.Values.OrderByDescending(part => part.Entries.Count).ThenBy(part => part.Name, StringComparer.Ordinal))
            if (!kept.Any(other => other.Archive == part.Archive && part.Entries.All(other.Entries.Contains)))
                kept.Add(part);
        return new Gta6PedTarget
        {
            Model = model,
            Parts = kept,
            Head = head,
            SkinAlbedos = skin,
            Grooms = grooms,
            HairDonor = hairDonor,
            BeardDonor = beardDonor,
        };
    }

    /// <summary>
    /// The entries a part takes in its archive: the drawable and its <c>+hi</c>/<c>+lo</c> levels, and the variants sharing
    /// its name up to <c>_full</c> (cut away under other garments, <c>_cull_00</c>; alternates, <c>_alt_01</c>).
    /// </summary>
    public static IReadOnlyList<string> Variants(IEnumerable<string> archiveEntries, string part)
    {
        string stem = part.EndsWith("_full", StringComparison.Ordinal) ? part[..^"_full".Length] + "_" : part;
        return [.. archiveEntries.Where(entry => entry.EndsWith(".zdd", StringComparison.OrdinalIgnoreCase))
            .Where(entry =>
            {
                string name = Path.GetFileNameWithoutExtension(entry);
                if (name.EndsWith("+hi", StringComparison.Ordinal) || name.EndsWith("+lo", StringComparison.Ordinal))
                    name = name[..^3];
                return name == part || stem != part && name.StartsWith(stem, StringComparison.Ordinal);
            })
            .Order(StringComparer.Ordinal)];
    }

    static IEnumerable<int> Occurrences(byte[] data, ulong value)
    {
        Span<byte> pattern = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(pattern, value);
        var found = new List<int>();
        for (int at = 0; ;)
        {
            int i = data.AsSpan(at).IndexOf(pattern);
            if (i < 0)
                break;
            found.Add(at + i);
            at += i + 1;
        }
        return found;
    }

    // ------------------------------------------------------------------ the source

    /// <summary>The source's skin colour (mean RGB of its skin texture's mid-bright texels), or null when it has none.</summary>
    public static Vector3? SkinColour(Gta6PedSource source)
    {
        var component = source.First("hand") ?? source.First("head");
        if (component?.TexturePath is not { } path)
            return null;
        var texture = TextureDictionary.Load(File.ReadAllBytes(path)).Textures.FirstOrDefault();
        if (texture == null)
            return null;
        var bgra = Imaging.BcDecoder.DecodeToBgra(texture, 0);
        Vector3 sum = Vector3.Zero;
        long count = 0;
        for (int i = 0; i < bgra.Length; i += 4)
        {
            int luma = (bgra[i] + bgra[i + 1] + bgra[i + 2]) / 3;
            // Skin is redder than it is blue; nails, hair and the background are left out by brightness.
            if (bgra[i + 3] > 128 && luma is > 25 and < 225 && bgra[i + 2] > bgra[i])
            {
                sum += new Vector3(bgra[i + 2], bgra[i + 1], bgra[i]);
                count++;
            }
        }
        return count > 0 ? sum / count : null;
    }

    /// <summary>The GTA VI skin tone nearest a colour (index into <see cref="MaleSkinTones"/>).</summary>
    public static int NearestSkinTone(Vector3 colour)
    {
        int best = 0;
        for (int i = 1; i < MaleSkinTones.Count; i++)
            if (Vector3.DistanceSquared(colour, MaleSkinTones[i].Colour) < Vector3.DistanceSquared(colour, MaleSkinTones[best].Colour))
                best = i;
        return best;
    }

    // ------------------------------------------------------------------ importing

    sealed record PendingEdit(int Archive, int Entry, string ArchiveName, string EntryName, byte[] Data, ulong Flags, uint Kind);

    /// <summary>
    /// Carries out a plan's enabled rows: everything is converted and fitted first, then <c>packs.rpf</c> (copied into
    /// <paramref name="modsFolder"/> the first time, checked against the original) is written in place once, then read back
    /// and checked. Texture database files are copied into the mods folder at the same relative path the first time and
    /// written in place. Cancellation stops before <c>packs.rpf</c> is written.
    /// </summary>
    public static Gta6ImportResult Import(Gta6PedSource source, Gta6PedTarget target, IReadOnlyList<Gta6ImportRow> rows, string gameFolder,
        string modsFolder, Rpf9Keys keys, Rpf9Names? names, IProgress<Gta6ImportProgress>? progress = null, CancellationToken cancellation = default,
        bool fullCheck = false)
    {
        var clock = Stopwatch.StartNew();
        var result = new Gta6ImportResult();
        var manifest = Gta6ImportManifest.Load(modsFolder);
        var enabled = rows.Where(row => row.Enabled).ToList();
        string originalPacks = Path.Combine(gameFolder, PacksFile);
        var pending = new List<PendingEdit>();
        using (var packs = Rpf9Archive.Open(originalPacks, keys, names))
        {
            var archives = new Dictionary<string, (Rpf9Entry Entry, Rpf9Archive Archive)>(StringComparer.Ordinal);
            (Rpf9Entry Entry, Rpf9Archive Archive) Nested(string path)
            {
                if (archives.TryGetValue(path, out var open))
                    return open;
                ulong hash = Rpf9Names.Hash(path);
                var entry = packs.Entries.FirstOrDefault(entry => entry.IsArchive && entry.NameHash == hash)
                    ?? throw new InvalidDataException($"packs.rpf has no {path}.rpf.");
                return archives[path] = (entry, packs.OpenNested(entry));
            }
            try
            {
                // Garments: every entry of every chosen part, converted in parallel.
                var garmentRows = enabled.Where(row => row.Part != null && row.Component != null).ToList();
                if (garmentRows.Count > 0)
                    ConvertGarments(garmentRows, source, gameFolder, keys, Nested, pending, result, progress, cancellation);
                cancellation.ThrowIfCancellationRequested();
                if (enabled.FirstOrDefault(row => row.Kind == Gta6ImportKind.Head) is { Component: { } headSource } && target.Head is { } head)
                    ImportHead(headSource, source, head, gameFolder, modsFolder, Nested, pending, manifest, result, progress, cancellation);
                cancellation.ThrowIfCancellationRequested();
                int? tone = null;
                if (enabled.Any(row => row.Kind == Gta6ImportKind.Skin) && SkinColour(source) is { } colour)
                {
                    tone = NearestSkinTone(colour);
                    SwapSkin(target, MaleSkinTones[tone.Value], Nested, pending, result, colour);
                }
                if (enabled.Any(row => row.Kind == Gta6ImportKind.Eyes) && target.Head is { EyeTexture: not 0 } eyes)
                    RecolourIris(eyes.EyeTexture, DarkBrownIris, gameFolder, modsFolder, manifest, result, progress, cancellation);
                var groomRows = enabled.Where(row => row.Groom != null).ToList();
                if (groomRows.Count > 0)
                    ReplaceGrooms(groomRows, target, Nested, pending, result, progress, cancellation);
            }
            finally
            {
                foreach (var (_, archive) in archives.Values)
                    archive.Dispose();
            }
        }
        cancellation.ThrowIfCancellationRequested();
        if (pending.Count > 0)
            WritePacks(pending, gameFolder, modsFolder, keys, names, manifest, result, progress, cancellation, fullCheck);
        manifest.Save(modsFolder);
        result.Elapsed = clock.Elapsed;
        result.Log.Add($"Done in {clock.Elapsed.TotalSeconds:F1} s: {result.EntriesWritten} entries and {result.TexturesWritten} textures written, " +
            $"{result.Failures.Count} failures.");
        return result;
    }

    static void ConvertGarments(List<Gta6ImportRow> rows, Gta6PedSource source, string gameFolder, Rpf9Keys keys,
        Func<string, (Rpf9Entry Entry, Rpf9Archive Archive)> nested, List<PendingEdit> pending, Gta6ImportResult result,
        IProgress<Gta6ImportProgress>? progress, CancellationToken cancellation)
    {
        progress?.Report(new("Reading the body", 0.02));
        var body = Gta6PedAssembly.LoadBodySkeleton(gameFolder, keys, Gta6ClipMatch.DefaultMaleBody);
        var skin = Gta6PedAssembly.LoadBodySkin(gameFolder, keys, false);
        var sourceSkeleton = source.SkeletonPath is { } yft ? Drawable.LoadAll(File.ReadAllBytes(yft), Path.GetFileName(yft)).FirstOrDefault()?.Skeleton : null;
        var drawables = new Dictionary<string, Drawable>(StringComparer.OrdinalIgnoreCase);
        // The templates (each replaced entry) are read first; the conversions then run side by side.
        var jobs = new List<(Gta6ImportRow Row, string ArchivePath, Rpf9Entry ArchiveEntry, Rpf9Entry Entry, byte[] Data, IReadOnlyList<Rpf9Stream> Streams, Drawable Source)>();
        foreach (var row in rows)
        {
            var component = row.Component!;
            if (!drawables.TryGetValue(component.DrawablePath, out var drawable))
                drawables[component.DrawablePath] = drawable = Drawable.LoadAll(File.ReadAllBytes(component.DrawablePath), Path.GetFileName(component.DrawablePath))[0];
            var (archiveEntry, archive) = nested(Gta6PedAssembly.ModelsPath + row.Part!.Archive);
            foreach (string name in row.Part.Entries)
            {
                if (FindEntry(archive, name) is not { } entry)
                {
                    result.Failures.Add($"{row.Part.Archive}/{name}: not found.");
                    continue;
                }
                // Parts may share variants: each entry is converted once.
                if (jobs.Any(job => job.ArchiveEntry.Index == archiveEntry.Index && job.Entry.Index == entry.Index))
                    continue;
                try
                {
                    jobs.Add((row, row.Part.Archive, archiveEntry, entry, archive.Extract(entry), archive.ResourceStreams(entry), drawable));
                }
                catch (Exception error) when (error is InvalidDataException or NotSupportedException)
                {
                    result.Failures.Add($"{row.Part.Archive}/{name}: {error.Message}");
                }
            }
        }
        int done = 0;
        var converted = new PendingEdit?[jobs.Count];
        var errors = new string?[jobs.Count];
        var partial = new bool[jobs.Count];
        Parallel.For(0, jobs.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 6), CancellationToken = cancellation }, i =>
        {
            var job = jobs[i];
            var entry = job.Entry;
            try
            {
                var skeleton = job.Source.Skeleton ?? sourceSkeleton ?? throw new InvalidDataException("The source has no skeleton (.yft).");
                Gta6PedPartConversion conversion;
                try
                {
                    conversion = Gta6PedPartConverter.ConvertToFit(job.Data, entry.ResourceFlags!.Value, entry.Flags, job.Source, skeleton, body,
                        new Gta6PedPartOptions { BodySurfaces = skin }, entry.ResourceFlags!.Value, job.Streams);
                }
                catch (Gta6PartDoesNotFitException)
                {
                    // The smallest slots (the +lo levels) may take only the source's main geometry.
                    var largest = job.Source.Lods[0].OrderByDescending(geometry => geometry.VertexCount).FirstOrDefault();
                    conversion = Gta6PedPartConverter.ConvertToFit(job.Data, entry.ResourceFlags!.Value, entry.Flags, job.Source, skeleton, body,
                        new Gta6PedPartOptions { BodySurfaces = skin, IncludeGeometry = geometry => ReferenceEquals(geometry, largest) },
                        entry.ResourceFlags!.Value, job.Streams);
                    partial[i] = true;
                }
                var check = Gta6DrawableFile.Load(conversion.Data, conversion.ResourceFlags, conversion.Kind);
                if (check.Issues.Count > 0 || conversion.ResourceFlags != entry.ResourceFlags)
                    throw new InvalidDataException($"the converted part does not read back cleanly ({string.Join("; ", check.Issues)}).");
                converted[i] = new PendingEdit(job.ArchiveEntry.Index, entry.Index, job.ArchivePath, Path.GetFileName(entry.Path ?? $"0x{entry.NameHash:X16}"),
                    conversion.Data, conversion.ResourceFlags, conversion.Kind);
            }
            catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
            {
                errors[i] = error.Message;
            }
            int now = Interlocked.Increment(ref done);
            progress?.Report(new($"Converted {now} of {jobs.Count}: {job.Row.Source} -> {job.ArchivePath}/{Path.GetFileName(entry.Path)}", 0.05 + 0.6 * now / jobs.Count));
        });
        for (int i = 0; i < jobs.Count; i++)
        {
            string what = $"{jobs[i].ArchivePath}/{Path.GetFileName(jobs[i].Entry.Path)}";
            if (converted[i] is { } edit)
            {
                pending.Add(edit);
                result.Log.Add($"{jobs[i].Row.Source} -> {what}: converted to fit its slot{(partial[i] ? " (only the source's main geometry fits it)" : "")}.");
            }
            else
                result.Failures.Add($"{jobs[i].Row.Source} -> {what}: {errors[i]}");
        }
    }

    static Rpf9Entry? FindEntry(Rpf9Archive archive, string name)
    {
        var byPath = archive.Entries.FirstOrDefault(entry => entry.Path is { } path && string.Equals(Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase));
        if (byPath != null)
            return byPath;
        // Without names: by hash (a drawable shares its hash with its facial rig, so the kind tells them apart).
        ulong hash = Rpf9Names.Hash(Path.GetFileNameWithoutExtension(name));
        bool drawable = name.EndsWith(".zdd", StringComparison.OrdinalIgnoreCase);
        return archive.Entries.FirstOrDefault(entry => entry.NameHash == hash && entry.IsResource && Gta6DrawableFile.IsDrawableKind(entry.Flags) == drawable);
    }

    // ------------------------------------------------------------------ the head

    static void ImportHead(Gta6SourceComponent component, Gta6PedSource source, Gta6TargetHead head, string gameFolder, string modsFolder,
        Func<string, (Rpf9Entry Entry, Rpf9Archive Archive)> nested, List<PendingEdit> pending, Gta6ImportManifest manifest, Gta6ImportResult result,
        IProgress<Gta6ImportProgress>? progress, CancellationToken cancellation)
    {
        progress?.Report(new("Fitting the head", 0.67));
        var (archiveEntry, archive) = nested(Gta6PedAssembly.ModelsPath + head.Archive);
        (Rpf9Entry Entry, byte[] Data) Read(string name) => FindEntry(archive, name) is { } entry ? (entry, archive.Extract(entry))
            : throw new InvalidDataException($"{head.Archive}/{name} was not found.");
        try
        {
            // The target's detailed mesh (its most detailed level's first geometry, the skin) and its eye centres.
            var (hiEntry, hiData) = Read(head.Name + "+hi.zdd");
            var hiPositions = Gta6MeshReshape.ReadPositions(hiData, hiEntry.ResourceFlags!.Value, hiEntry.Flags);
            var hiModel = Gta6DrawableFile.Load(hiData, hiEntry.ResourceFlags!.Value, hiEntry.Flags).Drawables[0].Model;
            var hiGeometry = hiModel.Lods[0][0];
            var targetPositions = hiPositions[0][0];
            if (targetPositions.Length != hiGeometry.VertexCount)
                throw new InvalidDataException("The head's positions and its geometry disagree.");
            var (eyesEntry, eyesData) = Read(head.EyesEntry);
            var eyePoints = Gta6MeshReshape.ReadPositions(eyesData, eyesEntry.ResourceFlags!.Value, eyesEntry.Flags)[0].SelectMany(points => points).ToArray();
            var (targetLeft, targetRight) = Gta6HeadFit.EyeFronts(eyePoints);
            var targetTriangles = hiGeometry.Indices.Select(index => (int)index).ToArray();
            var targetMesh = new Gta6HeadMesh(targetPositions, targetTriangles, hiGeometry.TexCoords() ?? new Vector2[targetPositions.Length], targetLeft, targetRight);

            // The source head: its largest geometry; its eyes (often only painted on) found on it from the target's.
            var sourceDrawable = Drawable.LoadAll(File.ReadAllBytes(component.DrawablePath), Path.GetFileName(component.DrawablePath))[0];
            var geometry = sourceDrawable.Lods[0].OrderByDescending(candidate => candidate.VertexCount).First();
            var sourcePositions = geometry.Positions();
            var sourceTriangles = geometry.Indices.Select(index => (int)index).ToArray();
            var sourceTexCoords = geometry.TexCoords() ?? new Vector2[sourcePositions.Length];
            Texture? sourceTexture = component.TexturePath is { } texturePath ? TextureDictionary.Load(File.ReadAllBytes(texturePath)).Textures.FirstOrDefault() : null;
            var sourcePixels = sourceTexture != null ? Imaging.BcDecoder.DecodeToBgra(sourceTexture, 0) : null;
            var (sourceLeft, sourceRight) = Gta6HeadFit.LocateEyes(sourcePositions, sourceTriangles, sourceTexCoords, sourcePixels,
                sourceTexture?.Width ?? 0, sourceTexture?.Height ?? 0, targetLeft, targetRight, targetPositions);
            var sourceMesh = new Gta6HeadMesh(sourcePositions, sourceTriangles, sourceTexCoords, sourceLeft, sourceRight);
            var fit = new Gta6HeadFit(targetMesh, sourceMesh);
            result.Log.AddRange(fit.Notes.Select(note => $"Head: {note}"));
            cancellation.ThrowIfCancellationRequested();

            // The three meshes, every level and geometry, take the offsets; then the four facial identities (on the base head).
            foreach (string name in head.MeshEntries)
            {
                var (entry, data) = Read(name);
                var positions = Gta6MeshReshape.ReadPositions(data, entry.ResourceFlags!.Value, entry.Flags);
                var moved = positions.Select(lod => lod.Select(points => points.Zip(fit.Carry(points), (p, offset) => p + offset).ToArray()).ToArray()).ToArray();
                bool detailed = name.Contains("+hi", StringComparison.Ordinal);
                var reshaped = Fitted(archive, entry, data, strength => Gta6MeshReshape.WithPositions(data, entry.ResourceFlags!.Value, entry.Flags,
                    Scaled(positions, moved, strength), detailed ? 5e-5f : 1e-4f, detailed ? 1.5f : 30f), out float used);
                if (reshaped == null)
                {
                    result.Failures.Add($"Head {name}: the reshaped mesh does not compress into its slot.");
                    continue;
                }
                pending.Add(new PendingEdit(archiveEntry.Index, entry.Index, head.Archive, name, reshaped, entry.ResourceFlags!.Value, entry.Flags));
                result.Log.Add($"Head {name}: reshaped{(used < 1 ? $" at {used:P0} of the fit, to fit its slot" : "")}.");
            }
            string baseHead = BaseHeadName(head.Name);
            var bases = new Dictionary<string, Vector3[][][]>();
            Vector3[][][] BasePositions(string suffix)
            {
                if (bases.TryGetValue(suffix, out var found))
                    return found;
                var (baseArchiveEntry, baseArchive) = nested(Gta6PedAssembly.ModelsPath + Gta6PedAssembly.PartArchives(baseHead)[0]);
                var entry = FindEntry(baseArchive, baseHead + suffix + ".zdd") ?? throw new InvalidDataException($"The base head {baseHead}{suffix} was not found.");
                return bases[suffix] = Gta6MeshReshape.ReadPositions(baseArchive.Extract(entry), entry.ResourceFlags!.Value, entry.Flags);
            }
            foreach (var (identity, suffix, lod, precision) in new[] { ("", "+hi", 0, 5e-5f), ("_lod", "", 0, 3e-4f), ("_lod2", "", 1, 3e-4f), ("_lod3", "+lo", 0, 1e-3f) })
            {
                string name = head.Name + identity + ".zfid";
                var (entry, data) = Read(name);
                var vectors = Gta6MeshReshape.ReadIdentity(data, entry.ResourceFlags!.Value);
                var basePoints = BasePositions(suffix)[lod][0];
                if (basePoints.Length != vectors.Length)
                {
                    result.Failures.Add($"Head {name}: {vectors.Length} vectors but the base head has {basePoints.Length} vertices.");
                    continue;
                }
                var offsets = fit.Carry(basePoints);
                var rewritten = Fitted(archive, entry, data, strength => Gta6MeshReshape.WithIdentity(data, entry.ResourceFlags!.Value,
                    [.. vectors.Select((v, i) => v + offsets[i] * strength)], precision), out float used);
                if (rewritten == null)
                {
                    result.Failures.Add($"Head {name}: the identity does not compress into its slot.");
                    continue;
                }
                pending.Add(new PendingEdit(archiveEntry.Index, entry.Index, head.Archive, name, rewritten, entry.ResourceFlags!.Value, entry.Flags));
                result.Log.Add($"Head {name}: identity updated{(used < 1 ? $" at {used:P0}" : "")}.");
            }

            // The face texture, repainted from the source's.
            if (component.TexturePath != null && head.FaceTexture != 0)
                RepaintFace(fit, component.TexturePath, head.FaceTexture, gameFolder, modsFolder, manifest, result, progress, cancellation);
        }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException or Gta6TextureDoesNotFitException)
        {
            result.Failures.Add($"Head: {error.Message}");
        }
    }

    // The data at full strength if it fits the entry's streams, else at three quarters, then half; null when none fits.
    static byte[]? Fitted(Rpf9Archive archive, Rpf9Entry entry, byte[] original, Func<float, byte[]> build, out float used)
    {
        var streams = archive.ResourceStreams(entry);
        foreach (float strength in new[] { 1f, 0.85f, 0.7f, 0.55f, 0.4f, 0.28f, 0.18f, 0.1f })
        {
            var data = build(strength);
            if (data.Length == original.Length && Rpf9Archive.FitsStreams(data, streams))
            {
                used = strength;
                return data;
            }
        }
        used = 0;
        return null;
    }

    static Vector3[][][] Scaled(Vector3[][][] before, Vector3[][][] after, float strength) =>
        strength == 1 ? after : [.. before.Select((lod, l) => lod.Select((points, g) => points.Select((p, i) => p + (after[l][g][i] - p) * strength).ToArray()).ToArray())];

    /// <summary>The base head a shaped head is built on: <c>head_mr1_base_000_m_full</c> for <c>..._head_mr1_cau_000_m</c>.</summary>
    public static string BaseHeadName(string head)
    {
        int at = head.IndexOf("head_", StringComparison.Ordinal);
        string rest = at >= 0 ? head[(at + "head_".Length)..] : head;
        string body = rest.Split('_')[0];
        return $"head_{body}_base_000_m_full";
    }

    static Vector3 Mean(IEnumerable<Vector3> points)
    {
        var sum = Vector3.Zero;
        int count = 0;
        foreach (var p in points)
        {
            sum += p;
            count++;
        }
        return count > 0 ? sum / count : Vector3.Zero;
    }

    static void RepaintFace(Gta6HeadFit fit, string sourceTexturePath, ulong faceTexture, string gameFolder, string modsFolder, Gta6ImportManifest manifest,
        Gta6ImportResult result, IProgress<Gta6ImportProgress>? progress, CancellationToken cancellation)
    {
        progress?.Report(new("Repainting the face texture", 0.72));
        var database = new Gta6TextureDatabase(gameFolder);
        if (database.Find(faceTexture) is not var (pack, entry))
        {
            result.Failures.Add($"Face texture 0x{faceTexture:X16}: not in the texture database.");
            return;
        }
        var texture = pack.ReadTexture(entry, $"0x{faceTexture:X16}", out int first);
        if (first != 0)
        {
            result.Failures.Add($"Face texture 0x{faceTexture:X16}: its largest mips are not readable (BCPack).");
            return;
        }
        var own = Imaging.BcDecoder.DecodeToBgra(texture, 0);
        var sourceTexture = TextureDictionary.Load(File.ReadAllBytes(sourceTexturePath)).Textures[0];
        var sourcePixels = Imaging.BcDecoder.DecodeToBgra(sourceTexture, 0);
        var painted = fit.Repaint(own, texture.Width, texture.Height, sourcePixels, sourceTexture.Width, sourceTexture.Height, out string note);
        result.Log.Add($"Head: {note}");
        cancellation.ThrowIfCancellationRequested();
        string relative = Path.GetRelativePath(gameFolder, pack.Path);
        string copy = Gta6ImportManifest.EnsureCopy(gameFolder, modsFolder, relative, progress, cancellation);
        manifest.Restore(gameFolder, modsFolder, relative, $"face texture 0x{faceTexture:X16}");
        var written = new List<(long Offset, long Length)>();
        var steps = Gta6TexturePack.ReplaceTexture(copy, faceTexture, painted, texture.Width, texture.Height, written: written);
        foreach (var (offset, length) in written)
            manifest.Add(relative, offset, length, $"face texture 0x{faceTexture:X16}");
        manifest.Save(modsFolder);
        result.TexturesWritten++;
        AddFile(result, relative);
        result.Log.Add($"Face texture 0x{faceTexture:X16} written into mods/{Gta6ImportManifest.Normalize(relative)}" +
            (steps.Any(step => step > 0) ? $" (softened per mip: {string.Join(",", steps)})." : "."));
    }

    static void AddFile(Gta6ImportResult result, string relative)
    {
        string normalized = Gta6ImportManifest.Normalize(relative);
        if (!result.Files.Contains(normalized))
            result.Files.Add(normalized);
    }

    // ------------------------------------------------------------------ skin, eyes, grooms

    static void SwapSkin(Gta6PedTarget target, Gta6SkinTone tone, Func<string, (Rpf9Entry Entry, Rpf9Archive Archive)> nested, List<PendingEdit> pending,
        Gta6ImportResult result, Vector3 colour)
    {
        var (archiveEntry, archive) = nested(Gta6PedAssembly.SharedKitsPath);
        ulong hash = Rpf9Names.Hash(target.Model);
        var entry = archive.Entries.FirstOrDefault(entry => entry.NameHash == hash && entry.IsResource);
        if (entry == null)
        {
            result.Failures.Add($"Skin: {target.Model} has no kit file.");
            return;
        }
        // The kit file may already be pending (no other row edits it, but keep one edit per entry).
        var existing = pending.FirstOrDefault(edit => edit.Archive == archiveEntry.Index && edit.Entry == entry.Index);
        var data = existing?.Data ?? archive.Extract(entry);
        int changed = 0;
        for (int mesh = 0; mesh < SkinMeshes.Length; mesh++)
        {
            ulong albedo = mesh == 0 ? tone.Hand : tone.Feet;
            foreach (int at in Occurrences(data, Rpf9Names.Hash(SkinMeshes[mesh])))
            {
                if (at % 8 != 0 || at + 16 > data.Length)
                    continue;
                ulong current = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(at + 8));
                if (current is 0 or PlaceholderAlbedo || current == albedo)
                    continue;
                BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(at + 8), albedo);
                changed++;
            }
        }
        if (!Rpf9Archive.FitsStreams(data, archive.ResourceStreams(entry)))
        {
            result.Failures.Add("Skin: the kit file does not compress into its slot.");
            return;
        }
        if (existing != null)
            pending.Remove(existing);
        pending.Add(new PendingEdit(archiveEntry.Index, entry.Index, "character_kits_streamed", Path.GetFileName(entry.Path ?? target.Model + ".zkit"),
            data, entry.ResourceFlags!.Value, entry.Flags));
        result.Log.Add($"Skin: the source's skin (RGB {colour.X:F0}, {colour.Y:F0}, {colour.Z:F0}) is nearest GTA VI's {tone.Name} tone; " +
            $"{changed} hand and feet albedos in {target.Model}'s kits swapped to it.");
    }

    static void RecolourIris(ulong eyeTexture, Vector3 colour, string gameFolder, string modsFolder, Gta6ImportManifest manifest, Gta6ImportResult result,
        IProgress<Gta6ImportProgress>? progress, CancellationToken cancellation)
    {
        progress?.Report(new("Recolouring the iris", 0.78));
        var database = new Gta6TextureDatabase(gameFolder);
        if (database.Find(eyeTexture) is not var (pack, entry))
        {
            result.Failures.Add($"Eyes: the texture 0x{eyeTexture:X16} is not in the texture database.");
            return;
        }
        try
        {
            // The iris's mean colour (its opaque, not black texels) scaled to the wanted one.
            var texture = pack.ReadTexture(entry, $"0x{eyeTexture:X16}", out _);
            var pixels = Imaging.BcDecoder.DecodeToBgra(texture, 0);
            var sum = Vector3.Zero;
            long count = 0;
            for (int i = 0; i < pixels.Length; i += 4)
                if (pixels[i + 3] > 128 && pixels[i] + pixels[i + 1] + pixels[i + 2] > 150)
                {
                    sum += new Vector3(pixels[i + 2], pixels[i + 1], pixels[i]);
                    count++;
                }
            if (count == 0)
            {
                result.Failures.Add("Eyes: the texture shows no iris.");
                return;
            }
            var mean = sum / count;
            cancellation.ThrowIfCancellationRequested();
            string relative = Path.GetRelativePath(gameFolder, pack.Path);
            string copy = Gta6ImportManifest.EnsureCopy(gameFolder, modsFolder, relative, progress, cancellation);
            manifest.Restore(gameFolder, modsFolder, relative, $"iris texture 0x{eyeTexture:X16}");
            var written = new List<(long Offset, long Length)>();
            var (top, smaller) = Gta6TexturePack.ScaleTextureColours(copy, eyeTexture, colour.X / mean.X, colour.Y / mean.Y, colour.Z / mean.Z, written: written);
            foreach (var (offset, length) in written)
                manifest.Add(relative, offset, length, $"iris texture 0x{eyeTexture:X16}");
            manifest.Save(modsFolder);
            result.TexturesWritten++;
            AddFile(result, relative);
            result.Log.Add($"Eyes: iris 0x{eyeTexture:X16} recoloured from RGB {mean.X:F0}, {mean.Y:F0}, {mean.Z:F0} to {colour.X:F0}, {colour.Y:F0}, {colour.Z:F0}" +
                (smaller > 1 ? $" (smaller mips in steps of {smaller} to fit)." : "."));
        }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException or Gta6TextureDoesNotFitException)
        {
            result.Failures.Add($"Eyes: {error.Message}");
        }
    }

    static void ReplaceGrooms(List<Gta6ImportRow> rows, Gta6PedTarget target, Func<string, (Rpf9Entry Entry, Rpf9Archive Archive)> nested,
        List<PendingEdit> pending, Gta6ImportResult result, IProgress<Gta6ImportProgress>? progress, CancellationToken cancellation)
    {
        progress?.Report(new("Replacing the grooms", 0.82));
        var (archiveEntry, setups) = nested(Gta6PedAssembly.HairSetupsPath);
        var byHash = new Dictionary<ulong, Rpf9Entry>();
        foreach (var entry in setups.Entries)
            if (entry.NameHash is ulong hash && entry.IsResource)
                byHash.TryAdd(hash, entry);
        // A donor's hair setups (the strands), read once.
        var donors = new Dictionary<string, List<(byte[] Data, ulong Flags)>>(StringComparer.Ordinal);
        List<(byte[] Data, ulong Flags)> HairOf(Gta6TargetGroom groom)
        {
            if (donors.TryGetValue(groom.Name, out var list))
                return list;
            list = [];
            foreach (ulong setup in groom.Setups)
                if (byHash.TryGetValue(setup, out var entry) && setups.Extract(entry) is var data && Gta6HairSetup.IsHair(data))
                    list.Add((data, entry.ResourceFlags!.Value));
            return donors[groom.Name] = list;
        }
        var replaced = new HashSet<int>();
        foreach (var row in rows)
        {
            cancellation.ThrowIfCancellationRequested();
            var groom = row.Groom!;
            var donor = groom.Kind == Gta6ImportKind.Hair ? target.HairDonor : target.BeardDonor;
            if (donor == null)
                continue;
            var donorHair = HairOf(donor);
            if (donorHair.Count == 0)
            {
                result.Failures.Add($"{groom.Name}: the donor {donor.Name} has no hair setups.");
                continue;
            }
            // The groom's hair layers (setups shared with a groom already done are left as they are now).
            var layers = new List<(ulong Setup, Rpf9Entry Entry, byte[] Data)>();
            foreach (ulong setup in groom.Setups)
                if (byHash.TryGetValue(setup, out var entry) && !replaced.Contains(entry.Index) && setups.Extract(entry) is var data && Gta6HairSetup.IsHair(data))
                    layers.Add((setup, entry, data));
            if (layers.Count == 0)
                continue;
            // First choice: every layer takes a donor layer's data (in turn when the groom has more layers than the donor).
            var edits = new List<PendingEdit>();
            var problems = new List<string>();
            for (int i = 0; i < layers.Count; i++)
            {
                var (setup, entry, _) = layers[i];
                var (donorData, donorFlags) = donorHair[i % donorHair.Count];
                var padded = PadResource(donorData, donorFlags, entry.ResourceFlags!.Value, out string? why);
                if (padded == null || !Rpf9Archive.FitsStreams(padded, setups.ResourceStreams(entry)))
                {
                    problems.Add(why ?? "does not compress into its slot");
                    continue;
                }
                edits.Add(new PendingEdit(archiveEntry.Index, entry.Index, "characters_secondary_motion", Path.GetFileName(entry.Path ?? $"0x{setup:X16}.zsm"),
                    padded, entry.ResourceFlags!.Value, entry.Flags));
            }
            if (edits.Count == layers.Count)
            {
                pending.AddRange(edits);
                replaced.UnionWith(layers.Select(layer => layer.Entry.Index));
                result.Log.Add($"{groom.Name}: its {layers.Count} hair layers take {donor.Name}'s strands.");
                continue;
            }
            // Otherwise the donor's data does not fit the groom's slots (a short groom's setups are dense): the groom's own
            // strands are cut to the donor's length, in place.
            float length = donorHair.Select(hair => Gta6HairSetup.Read(hair.Data, hair.Flags)!.MedianStrandLength()).Average();
            length = Math.Clamp(length, 0.002f, 0.02f);
            int cut = 0, written = 0;
            var failed = new List<string>();
            foreach (var (setup, entry, data) in layers)
            {
                var shorter = Gta6HairSetup.WithStrandLength(data, entry.ResourceFlags!.Value, length, out int shortened);
                if (shorter == null || !Rpf9Archive.FitsStreams(shorter, setups.ResourceStreams(entry)))
                {
                    failed.Add(Path.GetFileName(entry.Path ?? $"0x{setup:X16}"));
                    continue;
                }
                pending.Add(new PendingEdit(archiveEntry.Index, entry.Index, "characters_secondary_motion", Path.GetFileName(entry.Path ?? $"0x{setup:X16}.zsm"),
                    shorter, entry.ResourceFlags!.Value, entry.Flags));
                replaced.Add(entry.Index);
                cut += shortened;
                written++;
            }
            string reason = problems.Distinct().FirstOrDefault() ?? "";
            if (written > 0)
                result.Log.Add($"{groom.Name}: {donor.Name}'s strands do not fit its slots ({reason}), so its own {cut:N0} strands were cut to " +
                    $"{length * 1000:F0} mm (the donor's length) in {written} of {layers.Count} layers.");
            if (failed.Count > 0)
                result.Failures.Add($"{groom.Name}: {failed.Count} hair layers do not compress into their slots even cut ({string.Join(", ", failed)}).");
        }
    }

    /// <summary>
    /// A resource laid into larger sections: its system and graphics sections, each padded with zeros to the target page
    /// flags' sizes (pointers are offsets into their own section, so they stay valid), its page map's chunk counts set for
    /// the new sizes. Null (with the reason) when a section is larger than the target's, the flags' version nibbles differ,
    /// or a chunk boundary of the target's would cut through the resource's data.
    /// </summary>
    public static byte[]? PadResource(byte[] data, ulong flags, ulong targetFlags, out string? reason)
    {
        long system = (long)(flags & 0xFFFFFFF0), graphics = (long)(flags >> 32 & 0xFFFFFFF0);
        long targetSystem = (long)(targetFlags & 0xFFFFFFF0), targetGraphics = (long)(targetFlags >> 32 & 0xFFFFFFF0);
        reason = null;
        if ((flags & 0xF) != (targetFlags & 0xF) || (flags >> 32 & 0xF) != (targetFlags >> 32 & 0xF))
            reason = "the page flags' versions differ";
        else if (system > targetSystem || graphics > targetGraphics)
            reason = $"the donor's sections ({system:N0} + {graphics:N0} bytes) are larger than the slot's ({targetSystem:N0} + {targetGraphics:N0})";
        else if (!ChunksHold(system, targetSystem) || !ChunksHold(graphics, targetGraphics))
            reason = "the slot's memory chunks would cut through the donor's data";
        else if (data.Length < system + graphics)
            reason = "the donor's data is shorter than its page flags say";
        if (reason != null)
            return null;
        var padded = new byte[targetSystem + targetGraphics];
        data.AsSpan(0, (int)system).CopyTo(padded);
        data.AsSpan((int)system, (int)graphics).CopyTo(padded.AsSpan((int)targetSystem));
        ulong pageMap = BinaryPrimitives.ReadUInt64LittleEndian(padded.AsSpan(8));
        if (pageMap >> 28 == 5 && (long)(pageMap & 0x0FFFFFFF) + 10 <= targetSystem)
        {
            long at = (long)(pageMap & 0x0FFFFFFF);
            padded[at + 8] = (byte)Rpf9Archive.ResourceChunks(targetSystem).Count;
            padded[at + 9] = (byte)Rpf9Archive.ResourceChunks(targetGraphics).Count;
        }
        return padded;
    }

    // Whether data laid out in chunks for `size` bytes still crosses no chunk boundary in a section of `target` bytes: every
    // boundary of the target's inside the data must be one of the data's own.
    static bool ChunksHold(long size, long target)
    {
        var own = new HashSet<long>();
        long at = 0;
        foreach (long chunk in Rpf9Archive.ResourceChunks(size))
            own.Add(at += chunk);
        at = 0;
        foreach (long chunk in Rpf9Archive.ResourceChunks(target))
        {
            at += chunk;
            if (at < size && !own.Contains(at))
                return false;
        }
        return true;
    }

    // ------------------------------------------------------------------ writing and checking

    static void WritePacks(List<PendingEdit> pending, string gameFolder, string modsFolder, Rpf9Keys keys, Rpf9Names? names, Gta6ImportManifest manifest,
        Gta6ImportResult result, IProgress<Gta6ImportProgress>? progress, CancellationToken cancellation, bool fullCheck)
    {
        string original = Path.Combine(gameFolder, PacksFile);
        string copy = Gta6ImportManifest.EnsureCopy(gameFolder, modsFolder, PacksFile, progress, cancellation);
        cancellation.ThrowIfCancellationRequested();
        // The slots (absolute) are recorded before anything is written, so an interrupted write can still be undone.
        var streams = new Dictionary<PendingEdit, IReadOnlyList<Rpf9Stream>>();
        var slots = new List<(long Offset, long Length)>();
        using (var packs = Rpf9Archive.Open(original, keys, names))
        {
            foreach (var group in pending.GroupBy(edit => edit.Archive))
            {
                var nestedEntry = packs.Entries[group.Key];
                using var nested = packs.OpenNested(nestedEntry);
                foreach (var edit in group)
                {
                    var entry = nested.Entries[edit.Entry];
                    manifest.Add(PacksFile, nestedEntry.Offset + entry.Offset, entry.StoredSize, $"{edit.ArchiveName}/{edit.EntryName}");
                    slots.Add((nestedEntry.Offset + entry.Offset, entry.StoredSize));
                    streams[edit] = nested.ResourceStreams(entry);
                }
            }
        }
        manifest.Save(modsFolder);
        // Each slot first gets the original's bytes back (an earlier import may have written it): the data was fitted to the
        // original's streams, whose blocks the in-place write reuses.
        using (var input = new FileStream(original, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var output = new FileStream(copy, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
            foreach (var (offset, length) in slots)
            {
                var bytes = new byte[length];
                input.Position = offset;
                input.ReadExactly(bytes);
                output.Position = offset;
                output.Write(bytes);
            }
        progress?.Report(new($"Writing {pending.Count} entries into mods/packs.rpf", 0.88));
        var watch = Stopwatch.StartNew();
        Rpf9Archive.EditInPlace(copy, keys, [.. pending.Select(edit => new Rpf9EntryEdit([edit.Archive, edit.Entry],
            Rpf9Replacement.FromResource(edit.Data, edit.Flags, edit.Kind)))]);
        result.EntriesWritten = pending.Count;
        AddFile(result, PacksFile);
        result.Log.Add($"packs.rpf: {pending.Count} entries written in place in {watch.Elapsed.TotalSeconds:F1} s.");

        // Read back: each entry's data, and each of its streams where and as long as the original's.
        progress?.Report(new("Checking what was written", 0.94));
        int good = 0;
        var touched = new List<(long Offset, long Length)>();
        using (var packs = Rpf9Archive.Open(copy, keys, names))
            foreach (var group in pending.GroupBy(edit => edit.Archive))
            {
                var nestedEntry = packs.Entries[group.Key];
                touched.Add((nestedEntry.Offset, nestedEntry.StoredSize));
                using var nested = packs.OpenNested(nestedEntry);
                foreach (var edit in group)
                {
                    var entry = nested.Entries[edit.Entry];
                    var now = nested.ResourceStreams(entry);
                    bool sameStreams = now.Count == streams[edit].Count && now.Zip(streams[edit]).All(pair => pair.First.Start == pair.Second.Start &&
                        pair.First.Length == pair.Second.Length && pair.First.Inflated == pair.Second.Inflated);
                    bool sameData = nested.Extract(entry).AsSpan().SequenceEqual(edit.Data);
                    if (sameStreams && sameData)
                        good++;
                    else
                        result.Failures.Add($"Check: {edit.ArchiveName}/{edit.EntryName}: {(sameStreams ? "" : "streams moved; ")}{(sameData ? "" : "reads back differently")}");
                }
            }
        // Nothing outside the recorded slots differs from the original in the archives written (all of packs.rpf when asked).
        var allowed = manifest.Slots.Where(slot => slot.File == PacksFile).Select(slot => (slot.Offset, slot.Length)).ToList();
        long outside = 0;
        if (fullCheck)
            outside = Gta6ImportManifest.DifferencesOutside(original, copy, 0, new FileInfo(original).Length, allowed, cancellation);
        else
            foreach (var (offset, length) in touched)
                outside += Gta6ImportManifest.DifferencesOutside(original, copy, offset, length, allowed, cancellation);
        result.Verified = good == pending.Count && outside == 0;
        result.Log.Add($"Check: {good} of {pending.Count} entries read back as written with every stream where and as long as the game's; " +
            $"{outside:N0} bytes differ from the original outside the import's slots ({(fullCheck ? "whole file" : $"in the {touched.Count} archives written")}).");
        if (outside > 0)
            result.Failures.Add($"Check: {outside:N0} bytes outside the import's slots differ from the original (other mods' changes, or a write outside a slot).");
    }

    /// <summary>Undoes every import recorded in a mods folder (see <see cref="Gta6ImportManifest.Uninstall"/>).</summary>
    public static Gta6ImportResult Uninstall(string gameFolder, string modsFolder, IProgress<Gta6ImportProgress>? progress = null,
        CancellationToken cancellation = default)
    {
        var clock = Stopwatch.StartNew();
        var result = new Gta6ImportResult();
        result.Log.AddRange(Gta6ImportManifest.Uninstall(gameFolder, modsFolder, progress, cancellation));
        result.Elapsed = clock.Elapsed;
        return result;
    }
}
