using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gltf;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>One source mesh and the GTA VI part it takes the place of.</summary>
/// <param name="Mesh">The glTF mesh's name (the converter's fit stage names them <c>&lt;drawable&gt;_mesh</c>).</param>
/// <param name="Target">The GTA VI part (<c>tshirtcrewneck_mr1_012_regular_cc_un_short_full</c>); every entry of it is built:
/// the part, its <c>+hi</c>/<c>+lo</c> levels and its cut-away variants.</param>
public sealed record Gta6AddonPartMap(string Mesh, string Target);

/// <summary>A built part entry: where it goes and its resource.</summary>
public sealed record Gta6BuiltPart(string Archive, string Entry, string File, ulong Flags, uint Kind, int Vertices, int Triangles);

/// <summary>The colour texture a built part wears: the GTA VI part, and the GTA V texture (its .ytd and name).</summary>
/// <param name="NormalFile">The GTA V drawable (.ydd) embedding the part's normal map, and its name; null when it has none.</param>
public sealed record Gta6BuiltColour(string Part, string TextureFile, string TextureName, string? NormalFile = null, string? NormalName = null);

/// <summary>
/// Custom ped parts with no size limit, from a skinned glTF (the converter's fitted model, GTA V bone names): each mesh
/// becomes every entry of the GTA VI part it replaces (<see cref="Build"/>), converted on the legacy ped template, which
/// samples a diffuse texture the part embeds; <see cref="Install"/> appends them to <c>mods\packs.rpf</c> and has the larp
/// plugin redirect the replaced entries to them at run time (<see cref="Rpf9Redirect"/>).
/// </summary>
public static class Gta6AddonParts
{
    public const string BuildManifest = "parts.json", ColourManifest = "colours.json";

    /// <summary>
    /// Converts the meshes of <paramref name="gltfPath"/> named in <paramref name="map"/> into GTA VI part entries in
    /// <paramref name="outFolder"/> (a <c>.zdd</c> each, and <see cref="BuildManifest"/> listing them). Colour textures
    /// come from the <c>.ytd</c> files of <paramref name="textureFolder"/>, by the meshes' material names.
    /// </summary>
    public static IReadOnlyList<string> Build(string gltfPath, IReadOnlyList<Gta6AddonPartMap> map, string? textureFolder, string gameFolder,
        Rpf9Keys keys, string outFolder, bool retarget = true, IReadOnlyDictionary<string, string>? variants = null,
        IReadOnlyDictionary<string, int[]>? layers = null)
    {
        var log = new List<string>();
        var meshes = GltfSkinnedReader.Read(gltfPath);
        // Every part is skinned to the same rig, but a skin may list only the bones it uses (a hair part: 8), and the
        // retarget needs the whole chain (spine, neck) to place them: each mesh gets the fullest skeleton, its bone slots
        // remapped by name.
        var rig = meshes.MaxBy(m => m.Skeleton.Bones.Count)?.Skeleton;
        if (rig != null)
            meshes = [.. meshes.Select(m => m.Skeleton == rig ? m : OnRig(m, rig, log))];
        var body = Gta6PedAssembly.LoadBodySkeleton(gameFolder, keys, Gta6ClipMatch.DefaultMaleBody);
        var textures = new TextureFinder(textureFolder);
        string legacy = Gta6PedAssembly.LegacyPedPart(false);
        Directory.CreateDirectory(outFolder);
        var built = new List<Gta6BuiltPart>();
        var colours = new List<Gta6BuiltColour>();
        using var packs = Rpf9Archive.Open(Path.Combine(gameFolder, "packs.rpf"), keys, Rpf9Names.Shared());
        foreach (var (meshName, target) in map)
        {
            var mesh = meshes.FirstOrDefault(m => string.Equals(m.Name, meshName, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException($"{Path.GetFileName(gltfPath)} has no mesh {meshName} (it has {string.Join(", ", meshes.Select(m => m.Name))}).");
            // The part's colour: the texture of the material most of its vertices use.
            string material = mesh.Materials.Select((name, i) => (name, mesh.Drawable.Lods[0][i].VertexCount))
                .GroupBy(m => BaseName(m.name)).OrderByDescending(g => g.Sum(m => m.VertexCount)).Select(g => g.Key).FirstOrDefault() ?? "";
            // As the game picks them: the colour set of the drawable's own number and variant (the mesh is named after the
            // drawable), else the texture its material names.
            string drawable = meshName.EndsWith("_mesh", StringComparison.Ordinal) ? meshName[..^"_mesh".Length] : meshName;
            var (diffuse, diffuseFile) = textures.FindSet(drawable, variants?.GetValueOrDefault(drawable) ?? "a");
            if (diffuse == null)
                (diffuse, diffuseFile) = textures.Find(material);
            // Only the chosen material layers (hair is often stacked shells that need transparency: keep the scalp one).
            if (layers?.GetValueOrDefault(drawable) is { Length: > 0 } keep)
            {
                var only = new Drawable { Name = mesh.Drawable.Name, Skeleton = mesh.Drawable.Skeleton, BoundsMin = mesh.Drawable.BoundsMin, BoundsMax = mesh.Drawable.BoundsMax };
                only.Shaders.AddRange(mesh.Drawable.Shaders);
                only.Lods[0].AddRange(mesh.Drawable.Lods[0].Where((_, i) => keep.Contains(i)));
                log.Add($"{meshName}: layers {string.Join(", ", keep)} of {mesh.Drawable.Lods[0].Count} kept.");
                mesh = mesh with { Drawable = only, Materials = [.. mesh.Materials.Where((_, i) => keep.Contains(i))] };
            }
            // The part's own normal map, embedded in its .ydd (the shader's BumpSampler).
            var (normalFile, normalName) = textureFolder == null ? (null, null) : NormalMapOf(Path.Combine(textureFolder, drawable + ".ydd"));
            if (diffuse != null)
                colours.Add(new Gta6BuiltColour(target, diffuseFile!, diffuse.Name, normalFile, normalName));
            // Cut-out parts (hair cards, fringes) are see-through where their colour map's alpha is: the template draws
            // opaque, so those triangles are left out.
            if (diffuse != null && CutOut(mesh.Drawable, diffuse) is { } cut)
            {
                log.Add($"{meshName}: {cut.Dropped:N0} of {cut.Total:N0} triangles are see-through in its colour map's alpha and left out.");
                mesh = mesh with { Drawable = cut.Drawable };
            }
            log.Add($"{meshName} -> {target}: {mesh.Drawable.Lods[0].Sum(g => g.VertexCount):N0} vertices, colour " +
                (diffuse != null ? $"{diffuse.Name} ({diffuse.Width}x{diffuse.Height} {diffuse.Format})" : $"none found for '{material}'"));
            var (archiveName, archive, entries) = FindPart(packs, target);
            using (archive)
                foreach (var entry in entries)
                {
                    string entryName = EntryName(archive, entry, target);
                    string variant = entryName.EndsWith("+hi", StringComparison.Ordinal) ? "+hi" : entryName.EndsWith("+lo", StringComparison.Ordinal) ? "+lo" : "";
                    var replaced = Gta6DrawableFile.Load(archive.Extract(entry), entry.ResourceFlags!.Value, entry.Flags).Drawables[0];
                    var (templateData, templateFlags, templateKind) = Gta6PedAssembly.ExtractPart(gameFolder, keys, legacy + variant)
                        ?? Gta6PedAssembly.ExtractPart(gameFolder, keys, legacy) ?? throw new InvalidDataException($"The legacy ped template {legacy} was not found.");
                    var conversion = Gta6PedPartConverter.Convert(templateData, templateFlags, templateKind, mesh.Drawable, mesh.Skeleton, body,
                        new Gta6PedPartOptions
                        {
                            Retarget = retarget,
                            KeepToTemplateRegion = false,
                            FitOverTemplate = false,
                            TransferWeights = false,
                            UniformTemplateElements = true,
                            Replaced = replaced,
                            Name = replaced.Name,
                            Diffuse = diffuse == null ? null : diffuse with { Name = EmbeddedTextureName(target, diffuse.Name) },
                        });
                    var check = Gta6DrawableFile.Load(conversion.Data, conversion.ResourceFlags, conversion.Kind);
                    if (check.Issues.Count > 0)
                        throw new InvalidDataException($"{entryName}: the built part does not read back cleanly ({string.Join("; ", check.Issues)}).");
                    string file = entryName + ".zdd";
                    File.WriteAllBytes(Path.Combine(outFolder, file), conversion.Data);
                    built.Add(new Gta6BuiltPart(archiveName, entryName, file, conversion.ResourceFlags, conversion.Kind, conversion.Vertices, conversion.Triangles));
                    log.Add($"  {archiveName}/{entryName}: {conversion.Data.Length:N0} bytes, {conversion.Vertices:N0} vertices, {conversion.Triangles:N0} triangles");
                    log.AddRange(conversion.Notes.Skip(1).Select(note => "    " + note));
                }
        }
        File.WriteAllText(Path.Combine(outFolder, BuildManifest), JsonSerializer.Serialize(built, new JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(outFolder, ColourManifest), JsonSerializer.Serialize(colours, new JsonSerializerOptions { WriteIndented = true }));
        log.Add($"{built.Count} part entries built into {outFolder}.");
        return log;
    }

    /// <summary>
    /// Appends the parts built into <paramref name="builtFolder"/> to <paramref name="packsPath"/> (the mods copy) and
    /// writes the redirects that make the game read the replaced entries from them.
    /// </summary>
    public static IReadOnlyList<string> Install(string packsPath, Rpf9Keys keys, string builtFolder)
    {
        var log = new List<string>();
        var built = JsonSerializer.Deserialize<List<Gta6BuiltPart>>(File.ReadAllText(Path.Combine(builtFolder, BuildManifest)))
            ?? throw new InvalidDataException($"{BuildManifest} is empty.");
        var redirects = new List<Rpf9Redirect>();
        foreach (var part in built)
        {
            var data = File.ReadAllBytes(Path.Combine(builtFolder, part.File));
            var (redirect, at, chunks) = RedirectEntry(packsPath, keys, Gta6PedAssembly.ModelsPath + part.Archive,
                archive => FindEntry(archive, part.Entry), data, part.Flags, part.Kind);
            redirects.Add(redirect);
            log.Add($"{part.Archive}/{part.Entry}: {data.Length:N0} bytes appended at 0x{at:X} ({chunks} chunks)");
        }
        Rpf9Manifest.Merge(Path.GetDirectoryName(Path.GetFullPath(packsPath))!, Rpf9ManifestLayer.Dev, "dev:parts", redirects);
        log.Add($"{redirects.Count} redirects saved (owner dev:parts).");
        return log;
    }

    /// <summary>
    /// Appends a resource to <paramref name="packsPath"/> and gives the redirect that makes the game read the entry
    /// <paramref name="find"/> picks in the nested archive <paramref name="nestedPath"/> from it (any size; the entry's
    /// chunk list must have room for the new chunks: a resource has at most two per section).
    /// </summary>
    public static (Rpf9Redirect Redirect, long At, int Chunks) RedirectEntry(string packsPath, Rpf9Keys keys, string nestedPath,
        Func<Rpf9Archive, Rpf9Entry?> find, byte[] data, ulong flags, uint kind, bool wholeChunks = false)
    {
        var (chain, streams) = Chain(data, flags, wholeChunks);
        Rpf9Redirect redirect;
        long nestedStart;
        byte[] prefix;
        using (var packs = Rpf9Archive.Open(packsPath, keys, Rpf9Names.Shared()))
        {
            ulong hash = Rpf9Names.Hash(nestedPath);
            var archiveEntry = packs.Entries.FirstOrDefault(e => e.IsArchive && e.NameHash == hash)
                ?? throw new InvalidDataException($"packs.rpf has no {nestedPath}.");
            if (archiveEntry.Compression != Rpf9Compression.None || archiveEntry.IsEncrypted)
                throw new NotSupportedException($"{nestedPath} is not stored as it is in packs.rpf.");
            nestedStart = archiveEntry.Offset;
            using var archive = packs.OpenNested(archiveEntry);
            var entry = find(archive) ?? throw new InvalidDataException($"The entry was not found in {nestedPath}.");
            string label = entry.Path ?? $"0x{entry.NameHash:X16}";
            var place = archive.TablePlace(entry);
            if (place.ChunkRowAt < 0)
                throw new NotSupportedException($"{label} has no chunk list.");
            if (streams.Count > place.Items.Length / 8)
                throw new NotSupportedException($"{label}: the new data needs {streams.Count} chunks; the entry's list holds {place.Items.Length / 8}.");
            prefix = archive.ReadStored(entry.Offset - 16, 16);
            var record = new byte[Rpf9Archive.ResourceRecordSize];
            BinaryPrimitives.WriteUInt64LittleEndian(record, flags);
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(8), checked((uint)((16 + chain.Length) / 16)));
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(16), kind);
            var items = streams.SelectMany(s => Rpf9Redirect.ChunkItem(s.Inflated, s.Stored)).ToArray();
            redirect = new Rpf9Redirect(archive.Header.ArchiveId, place.RecordAt, place.ChunkRowAt, record, place.Row[7], items);
        }
        long at = Rpf9Redirect.Append(packsPath, [.. prefix, .. chain]);
        BinaryPrimitives.WriteUInt32LittleEndian(redirect.Record.AsSpan(12), checked((uint)((at - nestedStart) / 16)));
        return (redirect, at, streams.Count);
    }

    /// <summary>
    /// Appends <paramref name="data"/> (a resource) to <paramref name="archives"/>' file as a NEW entry <paramref name="name"/> of the nested archive
    /// <paramref name="nestedPath"/>, modelled on the entry <paramref name="template"/> finds there (its rows in the
    /// archive's other columns are copied, e.g. a part's size column), and gives the addition the larp plugin makes at run
    /// time (<see cref="Rpf9Addition"/>). Nothing of the archive's own entries changes. With <paramref name="joaat"/> the
    /// entry also gets a joaat row (what the game registers it under, in archives that have them, e.g. the kits').
    /// </summary>
    internal static Rpf9Addition AddEntry(Gta6NestedArchives archives, string nestedPath, Func<Rpf9Archive, Rpf9Entry?> template,
        string name, byte[] data, ulong flags, uint kind, bool joaat = false) =>
        AddEntry(archives, nestedPath, template, name, Chain(data, flags), flags, kind, joaat);

    /// <summary>The same with the resource already compressed (<see cref="Chain"/>).</summary>
    internal static Rpf9Addition AddEntry(Gta6NestedArchives archives, string nestedPath, Func<Rpf9Archive, Rpf9Entry?> template,
        string name, (byte[] Chain, List<(long Inflated, long Stored)> Streams) packed, ulong flags, uint kind, bool joaat = false) =>
        new EntryHost(archives, nestedPath, template).Add(name, packed, flags, kind, joaat);

    /// <summary>
    /// A nested archive that new entries are added to: what they need of it is read once, however many there are. Opening the
    /// file for each made a rebuild of 60 objects two minutes longer.
    /// </summary>
    internal sealed class EntryHost
    {
        readonly string packsPath, nestedPath;
        readonly long nestedStart;
        readonly byte[] prefix;
        readonly ulong archiveId;
        readonly byte rowKind;
        readonly List<(ulong Column, byte[] Value)> templateRows;
        readonly IReadOnlySet<ulong> own;

        public EntryHost(string packsPath, Rpf9Keys keys, string nestedPath, Func<Rpf9Archive, Rpf9Entry?> template)
        {
            (this.packsPath, this.nestedPath) = (packsPath, nestedPath);
            using var archives = new Gta6NestedArchives(packsPath, keys);
            (nestedStart, prefix, archiveId, rowKind, templateRows, own) = Read(archives, nestedPath, template);
        }

        /// <summary>The same in an archive that is open already.</summary>
        public EntryHost(Gta6NestedArchives archives, string nestedPath, Func<Rpf9Archive, Rpf9Entry?> template)
        {
            (packsPath, this.nestedPath) = (archives.FilePath, nestedPath);
            (nestedStart, prefix, archiveId, rowKind, templateRows, own) = Read(archives, nestedPath, template);
        }

        static (long NestedStart, byte[] Prefix, ulong ArchiveId, byte RowKind, List<(ulong Column, byte[] Value)> TemplateRows, IReadOnlySet<ulong> Own) Read(
            Gta6NestedArchives archives, string nestedPath, Func<Rpf9Archive, Rpf9Entry?> template)
        {
            var (archive, start, names) = archives.Open(nestedPath);
            var model = template(archive) ?? throw new InvalidDataException($"{nestedPath} has no entry to model new ones on.");
            var rows = archive.RowsOf(model).Where(row => row.Key is not (Rpf9Addition.NameColumn or Rpf9Addition.JoaatColumn or Rpf9Addition.ResourceColumn or Rpf9Addition.ChunkColumn))
                .Select(row => (row.Key, row.Value)).ToList();
            return (start, archive.ReadStored(model.Offset - 16, 16), archive.Header.ArchiveId,
                archive.TablePlace(model).Row is { Length: 8 } row ? row[7] : (byte)2, rows, names);
        }

        public Rpf9Addition Add(string name, (byte[] Chain, List<(long Inflated, long Stored)> Streams) packed, ulong flags, uint kind, bool joaat = false)
        {
            if (own.Contains(Rpf9Names.Hash(name)))
                throw new InvalidOperationException($"{nestedPath} already has an entry {name}.");
            var (chain, streams) = packed;
            long at = Rpf9Redirect.Append(packsPath, [.. prefix, .. chain]);
            var record = new byte[Rpf9Archive.ResourceRecordSize];
            BinaryPrimitives.WriteUInt64LittleEndian(record, flags);
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(8), checked((uint)((16 + chain.Length) / 16)));
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(12), checked((uint)((at - nestedStart) / 16)));
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(16), kind);
            var rows = templateRows.ToList();
            rows.Insert(0, (Rpf9Addition.NameColumn, BitConverter.GetBytes(Rpf9Names.Hash(name))));
            if (joaat)
                rows.Insert(1, (Rpf9Addition.JoaatColumn, BitConverter.GetBytes(GtaHash.Joaat(name))));
            rows.Add((Rpf9Addition.ResourceColumn, record));
            return new Rpf9Addition(archiveId, rowKind, [.. streams.SelectMany(s => Rpf9Redirect.ChunkItem(s.Inflated, s.Stored))], rows);
        }
    }

    /// <summary>
    /// Appends a new version of a zlib-stored file of <paramref name="packsPath"/> itself (not of a nested archive) and gives
    /// the redirect to it: one zlib stream per 64 KB, as the game stores files. The entry's chunk list must hold them.
    /// </summary>
    public static (Rpf9Redirect Redirect, long At) RedirectFile(string packsPath, Rpf9Keys keys, string path, byte[] data)
    {
        var (chain, items) = FileChain(data);
        Rpf9Redirect redirect;
        using (var packs = Rpf9Archive.Open(packsPath, keys))
        {
            ulong hash = Rpf9Names.Hash(path);
            var entry = packs.Entries.FirstOrDefault(e => !e.IsArchive && !e.IsResource && e.NameHash == hash)
                ?? throw new InvalidDataException($"{Path.GetFileName(packsPath)} has no {path}.");
            if (entry.Compression != Rpf9Compression.Zlib || entry.Encryption != null)
                throw new NotSupportedException($"{path} is not an unencrypted zlib file.");
            var place = packs.TablePlace(entry);
            // A longer chunk list than the entry's is the plugin's to hold (it puts the list in memory of its own), as for Edit
            // mode's replacements of any size: grown registries need it.
            if (place.ChunkRowAt < 0)
                throw new NotSupportedException($"{path} has no chunk list.");
            var record = packs.DecryptedTable().AsSpan(place.RecordAt, Rpf9Archive.RecordSize).ToArray();
            BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(8), (ulong)(chain.Length / 16));
            BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(16), (ulong)data.Length);
            redirect = new Rpf9Redirect(packs.Header.ArchiveId, place.RecordAt, place.ChunkRowAt, record, place.Row[7], [.. items]);
        }
        long offset = Rpf9Redirect.Append(packsPath, chain);
        ulong location = BinaryPrimitives.ReadUInt64LittleEndian(redirect.Record);
        BinaryPrimitives.WriteUInt64LittleEndian(redirect.Record, (location & ~0xFF_FFFF_FFFFUL) | (ulong)(offset / 16));
        return (redirect, offset);
    }

    /// <summary>What a manifest's lines call the redirect <see cref="RedirectFile"/> gives for this file (<see cref="Rpf9Manifest.EntryKey"/>).</summary>
    public static string RedirectKey(Rpf9Archive packs, string path)
    {
        ulong hash = Rpf9Names.Hash(path);
        var entry = packs.Entries.FirstOrDefault(e => !e.IsArchive && !e.IsResource && e.NameHash == hash) ?? throw new InvalidDataException($"packs.rpf has no {path}.");
        return Rpf9Manifest.EntryKey(new Rpf9Redirect(packs.Header.ArchiveId, packs.TablePlace(entry).RecordAt, -1, [], 0, []).ToLine());
    }

    /// <summary>
    /// Redirects a file of the nested archive <paramref name="nestedPath"/> (stored as it is in <paramref name="archivePath"/>,
    /// found by its path there) that is one raw deflate stream with no chunk list, as the story pack's item catalog is: its
    /// record alone points at <paramref name="data"/> deflated, encrypted with the entry's own key and IV when it is, and
    /// appended to <paramref name="archivePath"/> (record +8 the stored length in 16-byte units, +16 the inflated size).
    /// </summary>
    public static (Rpf9Redirect Redirect, long At) RedirectDeflatedFile(string archivePath, Rpf9Keys keys, string nestedPath, string path, byte[] data)
    {
        var deflated = new MemoryStream();
        using (var deflate = new DeflateStream(deflated, CompressionLevel.SmallestSize, leaveOpen: true))
            deflate.Write(data);
        var blob = new byte[(deflated.Length + 15) & ~15L];
        deflated.ToArray().CopyTo(blob, 0);
        Rpf9Redirect redirect;
        long nestedStart;
        using (var outer = Rpf9Archive.Open(archivePath, keys, Rpf9Names.Shared()))
        {
            var archiveEntry = outer.Find(nestedPath)
                ?? throw new InvalidDataException($"{Path.GetFileName(archivePath)} has no {nestedPath}.");
            if (archiveEntry.Compression != Rpf9Compression.None || archiveEntry.IsEncrypted)
                throw new NotSupportedException($"{nestedPath} is not stored as it is.");
            nestedStart = archiveEntry.Offset;
            using var archive = outer.OpenNested(archiveEntry);
            var entry = archive.Find(path)
                ?? throw new InvalidDataException($"{nestedPath} has no {path}.");
            var place = archive.TablePlace(entry);
            if (entry.Compression != Rpf9Compression.Deflate || place.ChunkRowAt >= 0)
                throw new NotSupportedException($"{path} is not one raw deflate stream.");
            if (entry.Encryption is { } encryption)
            {
                var cipher = keys.PayloadCipher(encryption.KeyId)
                    ?? throw new NotSupportedException($"{path} is encrypted with a key OpenSix doesn't have.");
                foreach (var (start, end) in encryption.Ranges(blob.LongLength, 0, blob.LongLength))
                    cipher.Apply(encryption.Iv, start, blob.AsSpan((int)start, (int)(end - start)));
            }
            var record = archive.DecryptedTable().AsSpan(place.RecordAt, Rpf9Archive.RecordSize).ToArray();
            BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(8), (ulong)(blob.Length / 16));
            BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(16), (ulong)data.Length);
            redirect = new Rpf9Redirect(archive.Header.ArchiveId, place.RecordAt, place.ChunkRowAt, record, place.Row.Length > 7 ? place.Row[7] : (byte)0, []);
        }
        long offset = Rpf9Redirect.Append(archivePath, blob);
        ulong location = BinaryPrimitives.ReadUInt64LittleEndian(redirect.Record);
        BinaryPrimitives.WriteUInt64LittleEndian(redirect.Record, (location & ~0xFF_FFFF_FFFFUL) | (ulong)((offset - nestedStart) / 16));
        return (redirect, offset);
    }

    /// <summary>
    /// <see cref="RedirectFile"/> for a zlib-stored file of the nested archive <paramref name="nestedPath"/> (stored as it is
    /// in <paramref name="archivePath"/>), found by its <paramref name="path"/> inside that archive (or by its hash, for
    /// a file the names list lacks).
    /// </summary>
    public static (Rpf9Redirect Redirect, long At) RedirectNestedFile(string archivePath, Rpf9Keys keys, string nestedPath, string path, byte[] data)
    {
        using var outer = Rpf9Archive.Open(archivePath, keys, Rpf9Names.Shared());
        return RedirectNestedFile(outer, archivePath, nestedPath, path, data);
    }

    /// <summary>The same with the archive open already.</summary>
    internal static (Rpf9Redirect Redirect, long At) RedirectNestedFile(Rpf9Archive outer, string archivePath, string nestedPath, string path, byte[] data)
    {
        var (chain, items) = FileChain(data);
        var archiveEntry = outer.Entries.FirstOrDefault(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(nestedPath))
            ?? throw new InvalidDataException($"{Path.GetFileName(archivePath)} has no {nestedPath}.");
        if (archiveEntry.Compression != Rpf9Compression.None || archiveEntry.IsEncrypted)
            throw new NotSupportedException($"{nestedPath} is not stored as it is.");
        long nestedStart = archiveEntry.Offset;
        using var archive = outer.OpenNested(archiveEntry);
        var entry = archive.Find(path) is { IsArchive: false, IsResource: false } file ? file
            : throw new InvalidDataException($"{nestedPath} has no {path}.");
        if (entry.Compression != Rpf9Compression.Zlib || entry.Encryption != null)
            throw new NotSupportedException($"{path} is not an unencrypted zlib file.");
        var place = archive.TablePlace(entry);
        // A longer chunk list than the entry's is the plugin's to hold (it puts the list in memory of its own), as for Edit
        // mode's replacements of any size: grown registries need it.
        if (place.ChunkRowAt < 0)
            throw new NotSupportedException($"{path} has no chunk list.");
        var record = archive.DecryptedTable().AsSpan(place.RecordAt, Rpf9Archive.RecordSize).ToArray();
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(8), (ulong)(chain.Length / 16));
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(16), (ulong)data.Length);
        var redirect = new Rpf9Redirect(archive.Header.ArchiveId, place.RecordAt, place.ChunkRowAt, record, place.Row[7], items);
        long offset = Rpf9Redirect.Append(archivePath, chain);
        ulong location = BinaryPrimitives.ReadUInt64LittleEndian(redirect.Record);
        BinaryPrimitives.WriteUInt64LittleEndian(redirect.Record, (location & ~0xFF_FFFF_FFFFUL) | (ulong)((offset - nestedStart) / 16));
        return (redirect, offset);
    }

    /// <summary>
    /// The file <paramref name="path"/> of the nested archive <paramref name="nestedPath"/> as the last of the manifest
    /// <paramref name="lines"/> redirecting it leaves it (what <see cref="RedirectNestedFile"/> appended to
    /// <paramref name="archivePath"/>); null when none does and the archive's own is in use.
    /// </summary>
    public static byte[]? RedirectedNestedFile(string archivePath, Rpf9Keys keys, string nestedPath, string path, IEnumerable<string> lines)
    {
        using var outer = Rpf9Archive.Open(archivePath, keys, Rpf9Names.Shared());
        var archiveEntry = outer.Entries.FirstOrDefault(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(nestedPath))
            ?? throw new InvalidDataException($"{Path.GetFileName(archivePath)} has no {nestedPath}.");
        using var archive = outer.OpenNested(archiveEntry);
        var entry = archive.Entries.FirstOrDefault(e => !e.IsArchive && !e.IsResource && e.NameHash == Rpf9Names.Hash(path))
            ?? throw new InvalidDataException($"{nestedPath} has no {path}.");
        int recordAt = archive.TablePlace(entry).RecordAt;
        var redirect = lines.Where(line => line.StartsWith("redirect ", StringComparison.Ordinal)).Select(Rpf9Redirect.Parse)
            .LastOrDefault(redirect => redirect.ArchiveId == archive.Header.ArchiveId && redirect.RecordAt == recordAt);
        if (redirect == null)
            return null;
        var range = Rpf9PayloadRange.Of(redirect.ToLine())!;
        byte[] stored = outer.ReadStored(archiveEntry.Offset + range.Offset, checked((int)range.Length));
        var data = new byte[BinaryPrimitives.ReadUInt64LittleEndian(redirect.Record.AsSpan(16))];
        int at = 0;
        for (int i = 0; i < redirect.Items.Length; i += 8)
        {
            // Rpf9Redirect.FileChunkItem: the codec, the start / 16 and the two sizes, negated (0 for a full 64 KB).
            ulong item = BinaryPrimitives.ReadUInt64LittleEndian(redirect.Items.AsSpan(i));
            int start = checked((int)((item >> 32 & 0xFFF_FFFF) * 16));
            int size = (int)(-(long)(item >> 16) & 0xFFFF), inflated = (int)(-(long)item & 0xFFFF);
            size = size == 0 ? 0x10000 : size;
            inflated = inflated == 0 ? 0x10000 : inflated;
            if ((item >> 60 & 3) == 0)
                stored.AsSpan(start, inflated).CopyTo(data.AsSpan(at));
            else
                using (var zlib = new ZLibStream(new MemoryStream(stored, start, size), CompressionMode.Decompress))
                    zlib.ReadExactly(data.AsSpan(at, inflated));
            at += inflated;
        }
        return at == data.Length ? data : throw new InvalidDataException($"The redirected {path} does not have the length its record gives.");
    }

    /// <summary>
    /// Appends <paramref name="data"/> (a file stored as it is, such as an AWC bank) to <paramref name="archivePath"/> as a NEW
    /// entry <paramref name="name"/> (with its extension) of the nested archive <paramref name="nestedPath"/>, its rows those
    /// of the uncompressed file <paramref name="template"/> finds there, and gives the addition the larp plugin makes at run
    /// time (<see cref="Rpf9Addition"/>), as asset staging adds wave banks.
    /// </summary>
    public static Rpf9Addition AddFile(string archivePath, Rpf9Keys keys, string nestedPath, Func<Rpf9Archive, Rpf9Entry?> template, string name, byte[] data)
    {
        const ulong offsetMask = 0xFF_FFFF_FFFF;
        byte[] padded = new byte[(data.Length + 15) & ~15];
        data.CopyTo(padded, 0);
        long nestedStart;
        ulong archiveId;
        Dictionary<ulong, byte[]> rows;
        using (var outer = Rpf9Archive.Open(archivePath, keys, Rpf9Names.Shared()))
        {
            var archiveEntry = outer.Entries.FirstOrDefault(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(nestedPath))
                ?? throw new InvalidDataException($"{Path.GetFileName(archivePath)} has no {nestedPath}.");
            if (archiveEntry.Compression != Rpf9Compression.None || archiveEntry.IsEncrypted)
                throw new NotSupportedException($"{nestedPath} is not stored as it is.");
            nestedStart = archiveEntry.Offset;
            using var archive = outer.OpenNested(archiveEntry);
            var model = template(archive) ?? throw new InvalidDataException($"The template entry for {name} was not found in {nestedPath}.");
            if (model.IsResource || model.Compression != Rpf9Compression.None || model.IsEncrypted)
                throw new NotSupportedException($"The template entry for {name} is not a file stored as it is.");
            if (archive.Entries.Any(e => e.NameHash == Rpf9Names.Hash(name)))
                throw new InvalidOperationException($"{nestedPath} already has an entry {name}.");
            archiveId = archive.Header.ArchiveId;
            rows = archive.RowsOf(model).ToDictionary(row => row.Key, row => (byte[])row.Value.Clone());
        }
        rows[Rpf9Addition.NameColumn] = BitConverter.GetBytes(Rpf9Names.Hash(name));
        if (rows.ContainsKey(Rpf9Addition.JoaatColumn))
            rows[Rpf9Addition.JoaatColumn] = BitConverter.GetBytes(GtaHash.Joaat(name));
        rows.Remove(Rpf9Addition.ChunkColumn);
        long at = Rpf9Redirect.Append(archivePath, padded);
        byte[] record = rows[Rpf9Addition.FileColumn];
        ulong location = BinaryPrimitives.ReadUInt64LittleEndian(record);
        BinaryPrimitives.WriteUInt64LittleEndian(record, (location & ~offsetMask) | checked((ulong)((at - nestedStart) / 16)));
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(8), (ulong)(padded.Length / 16));
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(16), (ulong)data.Length);
        return new Rpf9Addition(archiveId, 0, [], [.. rows.Select(row => (row.Key, row.Value))]);
    }

    /// <summary>
    /// Lists the textures of the parts built into <paramref name="builtFolder"/> in the texture registries of the parts'
    /// archives (<see cref="Gta6TextureRegistry"/>), so the game uses them, and redirects the edited registries.
    /// </summary>
    public static IReadOnlyList<string> RegisterTextures(string gameFolder, string packsPath, Rpf9Keys keys, string builtFolder)
    {
        var log = new List<string>();
        var built = JsonSerializer.Deserialize<List<Gta6BuiltPart>>(File.ReadAllText(Path.Combine(builtFolder, BuildManifest))) ?? [];
        var colours = JsonSerializer.Deserialize<List<Gta6BuiltColour>>(File.ReadAllText(Path.Combine(builtFolder, ColourManifest))) ?? [];
        var archiveOf = built.GroupBy(b => b.Entry.Replace("+hi", "").Replace("+lo", "")).ToDictionary(g => g.Key, g => g.First().Archive);
        var redirects = new List<Rpf9Redirect>();
        foreach (var registry in colours.Where(c => archiveOf.ContainsKey(c.Part)).GroupBy(c => Gta6TextureRegistry.FileOf(archiveOf[c.Part])))
        {
            byte[] file;
            using (var packs = Rpf9Archive.Open(Path.Combine(gameFolder, "packs.rpf"), keys))
            {
                ulong hash = Rpf9Names.Hash(registry.Key);
                file = packs.Extract(packs.Entries.First(e => !e.IsArchive && !e.IsResource && e.NameHash == hash));
            }
            var textures = new List<Gta6TextureRegistry.ListedTexture>();
            foreach (var colour in registry.DistinctBy(c => EmbeddedTextureName(c.Part, c.TextureName)))
            {
                var source = TextureFinder.Load(colour.TextureFile).First(t => t.Name == colour.TextureName);
                var pixels = Imaging.BcDecoder.DecodeToBgra(source, 0);
                long b = 0, g = 0, r = 0;
                for (int i = 0; i < pixels.Length; i += 4)
                    (b, g, r) = (b + pixels[i], g + pixels[i + 1], r + pixels[i + 2]);
                long n = Math.Max(1, pixels.Length / 4);
                uint abgr = 0xFF000000u | (uint)(b / n) << 16 | (uint)(g / n) << 8 | (uint)(r / n);
                textures.Add(new(Rpf9Names.Hash(EmbeddedTextureName(colour.Part, colour.TextureName)), abgr, Normal: false));
            }
            textures.Add(new(Rpf9Names.Hash(FlatNormal), 0, Normal: true));
            foreach (var colour in registry.Where(c => c.NormalName != null).DistinctBy(c => EmbeddedTextureName(c.Part, c.NormalName!)))
                textures.Add(new(Rpf9Names.Hash(EmbeddedTextureName(colour.Part, colour.NormalName!)), 0, Normal: true));
            var edited = Gta6TextureRegistry.AddTextures(file, textures);
            // In place when it fits (the plugin finds only nested archives' tables in memory, not packs.rpf's own),
            // else redirected.
            int index;
            using (var packs = Rpf9Archive.Open(packsPath, keys))
            {
                ulong hash = Rpf9Names.Hash(registry.Key);
                index = packs.Entries.First(e => !e.IsArchive && !e.IsResource && e.NameHash == hash).Index;
            }
            try
            {
                Rpf9Archive.EditInPlace(packsPath, keys, [new Rpf9EntryEdit([index], Rpf9Replacement.FromBytes(edited))]);
                log.Add($"{registry.Key}: {textures.Count} textures listed, written in place.");
            }
            catch (InvalidOperationException error)
            {
                var (redirect, at) = RedirectFile(packsPath, keys, registry.Key, edited);
                redirects.Add(redirect);
                log.Add($"{registry.Key}: {textures.Count} textures listed, redirected to 0x{at:X} ({error.Message}).");
            }
        }
        Rpf9Manifest.Merge(Path.GetDirectoryName(Path.GetFullPath(packsPath))!, Rpf9ManifestLayer.Dev, "dev:textures", redirects);
        return log;
    }

    /// <summary>The flat normal map every addon part's kit names (straight up: 128, 128 in BC5's two channels).</summary>
    public const string FlatNormal = "opensix_flat_normal";

    internal static (ulong Hash, byte[] Bgra, int Width, int Height) FlatNormalTexture()
    {
        const int size = 64;
        var bgra = new byte[size * size * 4];
        for (int i = 0; i < bgra.Length; i += 4)
            (bgra[i], bgra[i + 1], bgra[i + 2], bgra[i + 3]) = (255, 128, 128, 255);
        return (Rpf9Names.Hash(FlatNormal), bgra, size, size);
    }

    /// <summary>The name of the colour texture embedded in every entry of a built part (one name, so one kit hash names it).</summary>
    public static string EmbeddedTextureName(string part, string texture) => $"{part}_{Path.GetFileNameWithoutExtension(texture)}".ToLowerInvariant();

    /// <summary>
    /// Test: redirects <paramref name="model"/>'s kit (<c>.zkit</c>) to a copy in which the albedo the kit gives each listed
    /// part is replaced: by 0 (no albedo) or by the hash of the texture embedded in the built part. Shows in game whether
    /// a part's own texture is used when its kit names none.
    /// </summary>
    public static IReadOnlyList<string> KitAlbedoTest(string gameFolder, string packsPath, Rpf9Keys keys, string model,
        IReadOnlyDictionary<string, string> parts, string builtFolder, ulong? normal = null, ulong? material = null)
    {
        var log = new List<string>();
        var kitParts = Gta6PedAssembly.OutfitParts(gameFolder, keys, model);
        var colours = JsonSerializer.Deserialize<List<Gta6BuiltColour>>(File.ReadAllText(Path.Combine(builtFolder, ColourManifest))) ?? [];
        byte[] kit;
        ulong flags;
        uint kind;
        ulong modelHash = Rpf9Names.Hash(model);
        using (var packs = Rpf9Archive.Open(Path.Combine(gameFolder, "packs.rpf"), keys))
        using (var archive = Gta6PedAssembly.OpenNestedArchive(packs, Gta6PedAssembly.SharedKitsPath) ?? throw new InvalidDataException("No kit archive."))
        {
            var entry = archive.Entries.First(e => e.NameHash == modelHash && e.IsResource);
            kit = archive.Extract(entry);
            (flags, kind) = (entry.ResourceFlags!.Value, entry.Flags);
        }
        foreach (var (part, how) in parts)
        {
            ulong drawable = Rpf9Names.Hash(part);
            ulong value = how == "0" ? 0
                : how.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? ulong.Parse(how[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)
                : colours.FirstOrDefault(c => c.Part == part) is { } colour
                ? Rpf9Names.Hash(EmbeddedTextureName(part, colour.TextureName)) : throw new InvalidDataException($"{part} has no built colour.");
            // The part's normal map: the flat one; its material map: none (as heads have).
            foreach (var kitPart in kitParts.Where(k => k.Drawable == drawable && value != 0))
                foreach (var (old, now, what) in (ReadOnlySpan<(ulong, ulong, string)>)[(kitPart.Normal, normal ?? Rpf9Names.Hash(FlatNormal), "normal"), (kitPart.Material, material ?? 0UL, "material")])
                {
                    if (old == 0)
                        continue;
                    int replaced = Replace64(kit, old, now);
                    log.Add($"{part}: {what} 0x{old:X16} -> 0x{now:X16} ({replaced} place(s))");
                }
            foreach (ulong albedo in kitParts.Where(k => k.Drawable == drawable && k.Albedo != 0).Select(k => k.Albedo).Distinct())
            {
                int count = 0;
                for (int at = 0; at + 8 <= kit.Length; at += 8)
                    if (BinaryPrimitives.ReadUInt64LittleEndian(kit.AsSpan(at)) == albedo)
                    {
                        BinaryPrimitives.WriteUInt64LittleEndian(kit.AsSpan(at), value);
                        count++;
                    }
                log.Add($"{part}: albedo 0x{albedo:X16} -> 0x{value:X16} ({count} place(s) in {model}.zkit)");
            }
        }
        var (redirect, offset, _) = RedirectEntry(packsPath, keys, Gta6PedAssembly.SharedKitsPath,
            archive => archive.Entries.First(e => e.NameHash == modelHash && e.IsResource), kit, flags, kind);
        Rpf9Manifest.Merge(Path.GetDirectoryName(Path.GetFullPath(packsPath))!, Rpf9ManifestLayer.Dev, "dev:kit-albedo", [redirect]);
        log.Add($"{model}.zkit redirected to the edited copy at 0x{offset:X}.");
        return log;
    }

    /// <summary>The ped texture databases: shard n holds the textures whose hash % 4 is n (all 25,855 checked).</summary>
    public const string PedTextureShard = "data/ttdb/peds/ttdb_peds_{0}_3.ttpf";
    internal const int PedTextureShards = 4;

    /// <summary>
    /// Adds the colour texture of every part built into <paramref name="builtFolder"/> to the texture databases as a new
    /// texture named <see cref="EmbeddedTextureName"/> (in copies of the ped texture database shards under the mods folder),
    /// at the source's own size. No existing texture changes; a kit then names them (see <see cref="KitAlbedoTest"/>).
    /// </summary>
    public static IReadOnlyList<string> AddTextures(string gameFolder, string modsFolder, string builtFolder)
    {
        var colours = JsonSerializer.Deserialize<List<Gta6BuiltColour>>(File.ReadAllText(Path.Combine(builtFolder, ColourManifest))) ?? [];
        var textures = new List<(ulong, byte[], int, int)>();
        var log = new List<string>();
        foreach (var colour in colours.DistinctBy(c => EmbeddedTextureName(c.Part, c.TextureName)))
        {
            var source = TextureFinder.Load(colour.TextureFile).FirstOrDefault(t => t.Name == colour.TextureName)
                ?? throw new InvalidDataException($"{colour.TextureFile} no longer has {colour.TextureName}.");
            string name = EmbeddedTextureName(colour.Part, colour.TextureName);
            textures.Add((Rpf9Names.Hash(name), Imaging.BcDecoder.DecodeToBgra(source, 0), source.Width, source.Height));
            log.Add($"{name} (0x{Rpf9Names.Hash(name):X16}) from {Path.GetFileName(colour.TextureFile)}");
        }
        var normals = new HashSet<ulong>();
        foreach (var colour in colours.Where(c => c.NormalFile != null).DistinctBy(c => EmbeddedTextureName(c.Part, c.NormalName!)))
        {
            var drawable = Drawable.LoadAll(File.ReadAllBytes(colour.NormalFile!), Path.GetFileName(colour.NormalFile!))[0];
            var source = drawable.EmbeddedTextures!.Textures.First(t => string.Equals(t.Name, colour.NormalName, StringComparison.OrdinalIgnoreCase));
            string name = EmbeddedTextureName(colour.Part, colour.NormalName!);
            ulong hash = Rpf9Names.Hash(name);
            textures.Add((hash, NormalPixels(source), source.Width, source.Height));
            normals.Add(hash);
            log.Add($"{name} (0x{hash:X16}), normal map from {Path.GetFileName(colour.NormalFile)}");
        }
        var flat = FlatNormalTexture();
        textures.Add(flat);
        normals.Add(flat.Hash);
        log.Add($"{FlatNormal} (0x{flat.Hash:X16}), the parts' normal map");
        // The ped databases are shards: the game looks a texture up only in ttdb_peds_<hash % 4>_3.
        Gta6TextureBackups.Recover(gameFolder, modsFolder, log, textures.Select(t => (int)(t.Item1 % PedTextureShards)));
        foreach (var shard in textures.GroupBy(t => (int)(t.Item1 % PedTextureShards)))
        {
            string relative = Gta6TextureBackups.Database(shard.Key);
            // Back to before the addons first (a grown copy fails EnsureCopy's size check), then keep that state once.
            RestoreBeforeAddons(Path.Combine(modsFolder, relative), modsFolder, relative);
            string copy = Gta6ImportManifest.EnsureCopy(gameFolder, modsFolder, relative);
            Gta6TextureBackups.KeepOnce(modsFolder, relative);
            long before = DataStart(copy);
            log.AddRange(Gta6TexturePack.AddTextures(copy, [.. shard], normals));
            // When the block table outgrew its room the data moved down: so do the ranges the import manifest records.
            if (DataStart(copy) - before is > 0 and var shift)
            {
                var manifest = Gta6ImportManifest.Load(modsFolder);
                manifest.Slots = [.. manifest.Slots.Select(slot => slot.File == Gta6ImportManifest.Normalize(relative) && slot.Offset >= before
                    ? slot with { Offset = slot.Offset + shift } : slot)];
                manifest.Save(modsFolder);
            }
            File.WriteAllText(Gta6ModsPaths.TextureBackup(modsFolder, relative, AddonShiftSuffix),
                string.Create(CultureInfo.InvariantCulture, $"{before} {DataStart(copy) - before}"));
        }
        return log;
    }

    internal const string BeforeAddonsSuffix = ".opensix-before-addons", AddonShiftSuffix = ".opensix-addons";

    /// <summary>
    /// Makes a texture database copy what it was before any addon textures went in (kept in the backups the first time), so
    /// adding them again replaces them, and moves the import manifest's ranges back up by the shift the addons caused.
    /// </summary>
    internal static void RestoreBeforeAddons(string copy, string modsFolder, string relative)
    {
        string pristine = Gta6ModsPaths.TextureBackup(modsFolder, relative, BeforeAddonsSuffix),
            shiftFile = Gta6ModsPaths.TextureBackup(modsFolder, relative, AddonShiftSuffix);
        if (!File.Exists(pristine))
            return;
        File.Copy(pristine, copy, overwrite: true);
        if (File.Exists(shiftFile) && File.ReadAllText(shiftFile).Split(' ') is [var b, var s] &&
            long.Parse(s, CultureInfo.InvariantCulture) is > 0 and var shift)
        {
            long before = long.Parse(b, CultureInfo.InvariantCulture);
            var manifest = Gta6ImportManifest.Load(modsFolder);
            manifest.Slots = [.. manifest.Slots.Select(slot => slot.File == Gta6ImportManifest.Normalize(relative) && slot.Offset >= before + shift
                ? slot with { Offset = slot.Offset - shift } : slot)];
            manifest.Save(modsFolder);
        }
        File.Delete(shiftFile);
    }

    /// <summary>The normal and material maps the game's legacy peds (parts on the legacy template, kit 03fe2010) use.</summary>
    public const ulong LegacyNormal = 0x8C961E1FFEF172DB, LegacyMaterial = 0xE276C12DD2561C81;

    /// <summary>
    /// Points the donor's kit at the built parts' textures (redirecting an edited copy of its <c>.zkit</c>): each part's
    /// albedo becomes its own texture (<see cref="AddTextures"/>, <see cref="RegisterTextures"/>), its normal and material
    /// maps the legacy peds' (<see cref="LegacyNormal"/>, <see cref="LegacyMaterial"/>).
    /// </summary>
    public static IReadOnlyList<string> InstallKit(string gameFolder, string packsPath, Rpf9Keys keys, string donor, string builtFolder,
        bool ownNormals = false)
    {
        var colours = JsonSerializer.Deserialize<List<Gta6BuiltColour>>(File.ReadAllText(Path.Combine(builtFolder, ColourManifest))) ?? [];
        var log = new List<string>();
        var kitParts = Gta6PedAssembly.OutfitParts(gameFolder, keys, donor);
        byte[] kit;
        ulong flags;
        uint kind;
        ulong modelHash = Rpf9Names.Hash(donor);
        using (var packs = Rpf9Archive.Open(Path.Combine(gameFolder, "packs.rpf"), keys))
        using (var archive = Gta6PedAssembly.OpenNestedArchive(packs, Gta6PedAssembly.SharedKitsPath) ?? throw new InvalidDataException("No kit archive."))
        {
            var entry = archive.Entries.First(e => e.NameHash == modelHash && e.IsResource);
            kit = archive.Extract(entry);
            (flags, kind) = (entry.ResourceFlags!.Value, entry.Flags);
        }
        // A kit state is {drawable, albedo, normal, material} (u64 each): set the three after each of our parts' drawables.
        foreach (var colour in colours.DistinctBy(c => c.Part))
        {
            ulong drawable = Rpf9Names.Hash(colour.Part);
            ulong albedo = Rpf9Names.Hash(EmbeddedTextureName(colour.Part, colour.TextureName));
            // The legacy peds' normal map unless asked otherwise: a GTA V model's own (made for GTA V's shading) can make
            // faces into masks and low-poly parts faceted (this CJ's did).
            ulong normal = ownNormals && colour.NormalName != null ? Rpf9Names.Hash(EmbeddedTextureName(colour.Part, colour.NormalName)) : LegacyNormal;
            int states = 0;
            for (int at = 0; at + 32 <= kit.Length; at += 8)
            {
                if (BinaryPrimitives.ReadUInt64LittleEndian(kit.AsSpan(at)) != drawable ||
                    kitParts.All(k => k.Albedo != BinaryPrimitives.ReadUInt64LittleEndian(kit.AsSpan(at + 8))))
                    continue;
                // The legacy material for every part: material 0 (what the game's own heads have) turns a part on the legacy
                // template into a pale mask with dark eye sockets.
                ulong material = LegacyMaterial;
                BinaryPrimitives.WriteUInt64LittleEndian(kit.AsSpan(at + 8), albedo);
                BinaryPrimitives.WriteUInt64LittleEndian(kit.AsSpan(at + 16), normal);
                BinaryPrimitives.WriteUInt64LittleEndian(kit.AsSpan(at + 24), material);
                states++;
            }
            // Other states (variations) name the part's textures without its drawable: swap the donor's values everywhere.
            int others = 0;
            foreach (var kitPart in kitParts.Where(k => k.Drawable == drawable))
            {
                if (kitPart.Albedo != 0)
                    others += Replace64(kit, kitPart.Albedo, albedo);
                if (kitPart.Normal != 0)
                    others += Replace64(kit, kitPart.Normal, normal);
                if (kitPart.Material != 0)
                    others += Replace64(kit, kitPart.Material, LegacyMaterial);
            }
            log.Add($"{colour.Part}: {states} kit state(s) and {others} other place(s): albedo {colour.TextureName}, normal {(ownNormals ? colour.NormalName ?? "legacy" : "legacy")}");
        }
        var (redirect, offset, _) = RedirectEntry(packsPath, keys, Gta6PedAssembly.SharedKitsPath,
            archive => archive.Entries.First(e => e.NameHash == modelHash && e.IsResource), kit, flags, kind);
        Rpf9Manifest.Merge(Path.GetDirectoryName(Path.GetFullPath(packsPath))!, Rpf9ManifestLayer.Dev, "dev:kit:" + donor, [redirect]);
        log.Add($"{donor}.zkit redirected to the edited copy at 0x{offset:X}.");
        return log;
    }

    // A texture database's first data byte (block row 0's file offset).
    internal static long DataStart(string path)
    {
        using var file = File.OpenRead(path);
        Span<byte> row = stackalloc byte[8];
        file.Position = 16;
        file.ReadExactly(row);
        return (long)(BinaryPrimitives.ReadUInt64LittleEndian(row) & 0xFFFFFF) * 256;
    }

    /// <summary>Puts back every texture <see cref="Paint"/> painted over (the original bytes, from the import manifest).</summary>
    public static IReadOnlyList<string> Unpaint(string gameFolder, string modsFolder)
    {
        var manifest = Gta6ImportManifest.Load(modsFolder);
        var painted = manifest.Slots.Where(slot => slot.What.StartsWith("addon albedo ", StringComparison.Ordinal))
            .Select(slot => (slot.File, slot.What)).Distinct().ToList();
        foreach (var (file, what) in painted)
            manifest.Restore(gameFolder, modsFolder, file, what);
        manifest.Save(modsFolder);
        return [$"{painted.Count} painted textures restored."];
    }

    internal static int Replace64(byte[] data, ulong from, ulong to)
    {
        int count = 0;
        for (int at = 0; at + 8 <= data.Length; at += 8)
            if (BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(at)) == from)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(at), to);
                count++;
            }
        return count;
    }

    /// <summary>
    /// Paints the colour textures of the parts built into <paramref name="builtFolder"/> over the albedo textures that the
    /// donor's character kit gives those parts (GTA VI ped parts take their colour from the kit, not their drawable), in
    /// copies of the texture databases under the mods folder, in place. Recorded in the import manifest, so
    /// <c>uninstall-ped</c> restores them.
    /// </summary>
    public static IReadOnlyList<string> Paint(string gameFolder, string modsFolder, Rpf9Keys keys, string donor, string builtFolder)
    {
        var log = new List<string>();
        string colourFile = Path.Combine(builtFolder, ColourManifest);
        if (!File.Exists(colourFile))
            return ["No colour textures were built."];
        var colours = JsonSerializer.Deserialize<List<Gta6BuiltColour>>(File.ReadAllText(colourFile)) ?? [];
        var kitParts = Gta6PedAssembly.OutfitParts(gameFolder, keys, donor);
        var database = new Gta6TextureDatabase(gameFolder);
        var manifest = Gta6ImportManifest.Load(modsFolder);
        foreach (var colour in colours)
        {
            ulong drawable = Rpf9Names.Hash(colour.Part);
            var albedos = kitParts.Where(p => p.Drawable == drawable && p.Albedo != 0).Select(p => p.Albedo).Distinct().ToList();
            if (albedos.Count == 0)
            {
                log.Add($"{colour.Part}: {donor}'s kit gives it no albedo; the embedded texture is all it has.");
                continue;
            }
            var source = TextureFinder.Load(colour.TextureFile).FirstOrDefault(t => t.Name == colour.TextureName)
                ?? throw new InvalidDataException($"{colour.TextureFile} no longer has {colour.TextureName}.");
            var pixels = Imaging.BcDecoder.DecodeToBgra(source, 0);
            foreach (ulong albedo in albedos)
            {
                if (database.Find(albedo) is not var (pack, entry))
                {
                    log.Add($"{colour.Part}: its albedo 0x{albedo:X16} is not in the texture databases.");
                    continue;
                }
                string what = $"addon albedo 0x{albedo:X16}";
                string relative = Path.GetRelativePath(gameFolder, pack.Path);
                string copy = Gta6ImportManifest.EnsureCopy(gameFolder, modsFolder, relative);
                manifest.Restore(gameFolder, modsFolder, relative, what);
                var written = new List<(long Offset, long Length)>();
                try
                {
                    var steps = Gta6TexturePack.ReplaceTexture(copy, albedo, Resize(pixels, source.Width, source.Height, entry.Width, entry.Height),
                        entry.Width, entry.Height, written: written);
                    foreach (var (offset, length) in written)
                        manifest.Add(relative, offset, length, what);
                    log.Add($"{colour.Part}: {colour.TextureName} ({source.Width}x{source.Height}) painted over 0x{albedo:X16} " +
                        $"({entry.Width}x{entry.Height}) in mods/{Gta6ImportManifest.Normalize(relative)}" +
                        (steps.Any(step => step > 0) ? $", softened per mip {string.Join(",", steps)}" : ""));
                }
                catch (Exception error) when (error is Gta6TextureDoesNotFitException or NotSupportedException or InvalidOperationException or ArgumentException)
                {
                    log.Add($"{colour.Part}: 0x{albedo:X16} not painted: {error.Message}");
                }
            }
        }
        manifest.Save(modsFolder);
        return log;
    }

    // The normal map a GTA V drawable's shader samples (BumpSampler), when the .ydd embeds it.
    internal static (string? File, string? Name) NormalMapOf(string ydd)
    {
        if (!File.Exists(ydd))
            return (null, null);
        try
        {
            var drawable = Drawable.LoadAll(File.ReadAllBytes(ydd), Path.GetFileName(ydd))[0];
            uint bump = Hashing.GtaHash.Joaat("BumpSampler");
            foreach (var shader in drawable.Shaders)
                if (shader.Textures.TryGetValue(bump, out var name) && drawable.EmbeddedTextures?.Textures.Any(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)) == true)
                    return (ydd, name);
        }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException or ArgumentException)
        {
        }
        return (null, null);
    }

    /// <summary>A GTA V normal map as GTA VI's BC5 wants it (x in red, y in green), from either layout GTA V stores.</summary>
    internal static byte[] NormalPixels(Texture texture)
    {
        var bgra = Imaging.BcDecoder.DecodeToBgra(texture, 0);
        // An ordinary normal map is blue (z up); a "DXT5nm" one keeps x in alpha, red constant.
        long blue = 0, red = 0, redSpread = 0;
        for (int i = 0; i < bgra.Length; i += 4)
            (blue, red) = (blue + bgra[i], red + bgra[i + 2]);
        long n = bgra.Length / 4;
        for (int i = 0; i < bgra.Length; i += 4)
            redSpread += Math.Abs(bgra[i + 2] - red / n);
        bool alphaX = blue / n < 160 && redSpread / n < 8;
        var output = new byte[bgra.Length];
        for (int i = 0; i < bgra.Length; i += 4)
            (output[i], output[i + 1], output[i + 2], output[i + 3]) = (255, bgra[i + 1], alphaX ? bgra[i + 3] : bgra[i + 2], 255);
        return output;
    }

    // Leaves out the triangles whose colour map is see-through (alpha under half at their corners and centre); null when
    // the map is opaque or nothing is cut.
    internal static (Drawable Drawable, int Dropped, int Total)? CutOut(Drawable drawable, Texture diffuse, float threshold = 0.5f)
    {
        var pixels = Imaging.BcDecoder.DecodeToBgra(diffuse, 0);
        if (!AnyClear(pixels))
            return null;
        int dropped = 0, total = 0;
        var result = new Drawable { Name = drawable.Name, Skeleton = drawable.Skeleton, BoundsMin = drawable.BoundsMin, BoundsMax = drawable.BoundsMax };
        result.Shaders.AddRange(drawable.Shaders);
        for (int lod = 0; lod < drawable.Lods.Length; lod++)
            foreach (var geometry in drawable.Lods[lod])
            {
                var (kept, cut, triangles) = CutOut(geometry, pixels, diffuse.Width, diffuse.Height, threshold);
                (dropped, total) = (dropped + cut, total + triangles);
                if (kept != null)
                    result.Lods[lod].Add(kept);
            }
        return dropped == 0 || result.Lods[0].Count == 0 ? null : (result, dropped, total);
    }

    /// <summary>Whether a colour map (BGRA) has any see-through pixel (alpha under half).</summary>
    internal static bool AnyClear(byte[] bgra)
    {
        for (int i = 3; i < bgra.Length; i += 4)
            if (bgra[i] < 128)
                return true;
        return false;
    }

    /// <summary>
    /// One geometry without its triangles that are see-through in a colour map (BGRA, <paramref name="width"/> by
    /// <paramref name="height"/>): alpha under <paramref name="threshold"/> over its corners and centre. Null when every
    /// triangle is.
    /// </summary>
    internal static (DrawableGeometry? Kept, int Dropped, int Total) CutOut(DrawableGeometry geometry, byte[] pixels, int width, int height, float threshold = 0.5f)
    {
        var uvs = geometry.TexCoords(0);
        if (uvs == null)
            return (geometry, 0, 0);
        float Alpha(System.Numerics.Vector2 uv)
        {
            float u = uv.X - MathF.Floor(uv.X), v = uv.Y - MathF.Floor(uv.Y);
            int x = Math.Clamp((int)(u * width), 0, width - 1), y = Math.Clamp((int)(v * height), 0, height - 1);
            return pixels[(y * width + x) * 4 + 3] / 255f;
        }
        int dropped = 0, total = 0;
        var kept = new List<ushort>(geometry.Indices.Length);
        for (int t = 0; t + 2 < geometry.Indices.Length; t += 3)
        {
            var (a, b, c) = (uvs[geometry.Indices[t]], uvs[geometry.Indices[t + 1]], uvs[geometry.Indices[t + 2]]);
            float alpha = (Alpha(a) + Alpha(b) + Alpha(c) + 2 * Alpha((a + b + c) / 3)) / 5;
            total++;
            if (alpha < threshold)
            {
                dropped++;
                continue;
            }
            kept.AddRange([geometry.Indices[t], geometry.Indices[t + 1], geometry.Indices[t + 2]]);
        }
        if (dropped == 0)
            return (geometry, 0, total);
        if (kept.Count == 0)
            return (null, dropped, total);
        return (new DrawableGeometry
        {
            ShaderIndex = geometry.ShaderIndex,
            VertexCount = geometry.VertexCount,
            Stride = geometry.Stride,
            ComponentFlags = geometry.ComponentFlags,
            ComponentTypes = geometry.ComponentTypes,
            Vertices = geometry.Vertices,
            Indices = [.. kept],
            BonePalette = geometry.BonePalette,
            RigidBoneIndex = geometry.RigidBoneIndex,
        }, dropped, total);
    }

    internal static GltfSkinnedMesh OnRig(GltfSkinnedMesh mesh, Skeleton rig, List<string> log)
    {
        int InRig(int bone) => rig.Bones.FindIndex(b => string.Equals(b.Name, mesh.Skeleton.Bones[bone].Name, StringComparison.OrdinalIgnoreCase));
        // A bone the rig lacks (GTA V hair helpers, MH_Hair_Crown) gives its weight to its nearest ancestor the rig has.
        var place = new int[mesh.Skeleton.Bones.Count];
        for (int bone = 0; bone < place.Length; bone++)
        {
            int at = bone;
            while (at >= 0 && InRig(at) < 0)
                at = mesh.Skeleton.Bones[at].Parent;
            place[bone] = at >= 0 ? InRig(at) : -1;
        }
        if (place.Any(i => i < 0))
            return mesh;   // no ancestor in the rig: keep the mesh's own skeleton
        foreach (var geometry in mesh.Drawable.Lods.SelectMany(lod => lod))
            geometry.BonePalette = geometry.BonePalette.ToArray().Select(slot => (ushort)place[slot]).ToArray();
        log.Add($"{mesh.Name}: its {mesh.Skeleton.Bones.Count} bones put on the full {rig.Bones.Count}-bone rig.");
        var drawable = new Drawable { Name = mesh.Drawable.Name, Skeleton = rig, BoundsMin = mesh.Drawable.BoundsMin, BoundsMax = mesh.Drawable.BoundsMax };
        drawable.Shaders.AddRange(mesh.Drawable.Shaders);
        for (int lod = 0; lod < drawable.Lods.Length; lod++)
            drawable.Lods[lod].AddRange(mesh.Drawable.Lods[lod]);
        return mesh with { Drawable = drawable, Skeleton = rig };
    }

    // Bilinear resampling of BGRA pixels.
    internal static byte[] Resize(byte[] bgra, int width, int height, int newWidth, int newHeight)
    {
        if (width == newWidth && height == newHeight)
            return bgra;
        var result = new byte[newWidth * newHeight * 4];
        for (int y = 0; y < newHeight; y++)
        {
            float sy = Math.Clamp((y + 0.5f) * height / newHeight - 0.5f, 0, height - 1);
            int y0 = (int)sy, y1 = Math.Min(y0 + 1, height - 1);
            float fy = sy - y0;
            for (int x = 0; x < newWidth; x++)
            {
                float sx = Math.Clamp((x + 0.5f) * width / newWidth - 0.5f, 0, width - 1);
                int x0 = (int)sx, x1 = Math.Min(x0 + 1, width - 1);
                float fx = sx - x0;
                for (int c = 0; c < 4; c++)
                {
                    float top = bgra[(y0 * width + x0) * 4 + c] * (1 - fx) + bgra[(y0 * width + x1) * 4 + c] * fx;
                    float bottom = bgra[(y1 * width + x0) * 4 + c] * (1 - fx) + bgra[(y1 * width + x1) * 4 + c] * fx;
                    result[(y * newWidth + x) * 4 + c] = (byte)Math.Round(top * (1 - fy) + bottom * fy);
                }
            }
        }
        return result;
    }

    // The resource as the game stores it (Rpf9Archive.ResourceChain), with each stream's inflated and zlib sizes: a section
    // is its 64 KB multiple and its rest, as the game lays it out, so a new version takes no more chunk items than the
    // game's own. A stream's stored size is counted in 16-byte units in a u16 (1 MB at most): a part that compresses to
    // more is split in pieces of 64 KB multiples until each fits. With wholeChunks, each chunk is one stream however large
    // (vehicle bodies and text databases: their entries' chunk lists have room for no more, and the game reads them so).
    internal static (byte[] Chain, List<(long Inflated, long Stored)> Streams) Chain(byte[] data, ulong flags, bool wholeChunks = false)
    {
        long system = (long)(flags & 0xFFFFFFF0), graphics = (long)((flags >> 32) & 0xFFFFFFF0);
        if (system + graphics != data.LongLength)
            throw new InvalidDataException("The part's data does not match its page flags.");
        var output = new MemoryStream();
        var streams = new List<(long, long)>();
        long at = 0;
        foreach (long section in (long[])[system, graphics])
            foreach (long chunk in Rpf9Archive.ResourceChunks(section))
            {
                foreach (var packed in wholeChunks ? [(chunk, Deflate(data, at, chunk))] : Packed(data, at, chunk))
                {
                    streams.Add((packed.Inflated, packed.Stored.Length));
                    output.Write(packed.Stored);
                    output.Write(new byte[(16 - output.Length % 16) % 16]);
                }
                at += chunk;
            }
        return (output.ToArray(), streams);
    }

    const long MostStored = 0xFFFF * 16L;

    static byte[] Deflate(byte[] data, long at, long length)
    {
        var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.SmallestSize, leaveOpen: true))
            zlib.Write(data, (int)at, (int)length);
        return packed.ToArray();
    }

    // A part of a section as zlib streams of at most MostStored bytes each: whole when it fits, else in equal pieces of
    // 64 KB multiples (the last takes the rest), more pieces until every one fits.
    static List<(long Inflated, byte[] Stored)> Packed(byte[] data, long at, long length)
    {
        var whole = Deflate(data, at, length);
        if (whole.Length <= MostStored || length <= 0x10000)
            return [(length, whole)];
        for (long pieces = Math.Max(2, (whole.Length + MostStored - 1) / MostStored); ; pieces++)
        {
            long piece = Math.Max(0x10000, (length / pieces + 0xFFFF) & ~0xFFFFL);
            var result = new (long Size, byte[] Stored)[(length + piece - 1) / piece];
            // (One piece too large, and the others are for nothing.)
            var run = Parallel.For(0, result.Length, (i, state) =>
            {
                long size = Math.Min(piece, length - i * piece);
                result[i] = (size, Deflate(data, at + i * piece, size));
                if (result[i].Stored.Length > MostStored && size > 0x10000)
                    state.Stop();
            });
            if (run.IsCompleted)
                return [.. result];
        }
    }

    // A zlib-stored file as the game stores it: one stream per 64 KB (stored as it is when it doesn't get smaller), each
    // 16-byte aligned, and its chunk items.
    internal static (byte[] Chain, byte[] Items) FileChain(byte[] data)
    {
        var output = new MemoryStream();
        var items = new List<byte>();
        var chunks = new byte[(data.Length + 0xFFFF) / 0x10000][];
        Parallel.For(0, chunks.Length, i => chunks[i] = Deflate(data, i * 0x10000L, Math.Min(0x10000, data.Length - i * 0x10000)));
        for (int at = 0; at < data.Length; at += 0x10000)
        {
            int count = Math.Min(0x10000, data.Length - at);
            long start = output.Length;
            var packed = chunks[at / 0x10000];
            // A chunk that does not get smaller is stored as it is, as the game's files have them (encrypted name sections).
            bool compressed = packed.Length < count;
            if (compressed)
                output.Write(packed);
            else
                output.Write(data, at, count);
            items.AddRange(Rpf9Redirect.FileChunkItem(start, output.Length - start, count, compressed));
            output.Write(new byte[(16 - output.Length % 16) % 16]);
        }
        return (output.ToArray(), [.. items]);
    }

    internal static string BaseName(string material)
    {
        int dot = material.LastIndexOf('.');
        return dot > 0 && int.TryParse(material[(dot + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out _) ? material[..dot] : material;
    }

    // The archive a part lives in and every entry of it (the part, its levels and variants).
    internal static (string Name, Rpf9Archive Archive, List<Rpf9Entry> Entries) FindPart(Rpf9Archive packs, string part)
    {
        foreach (string archiveName in Gta6PedAssembly.PartArchives(part).Concat(Gta6PedAssembly.PartArchiveNames).Distinct())
        {
            var archive = Gta6PedAssembly.OpenNestedArchive(packs, Gta6PedAssembly.ModelsPath + archiveName);
            if (archive == null)
                continue;
            if (FindEntry(archive, part) == null)
            {
                archive.Dispose();
                continue;
            }
            var named = archive.Entries.Where(e => e.Path != null).Select(e => Path.GetFileName(e.Path!)).ToList();
            // A head's eyes are a part of their own that shares its name up to "_full".
            var names = named.Count > 0 ? Gta6PedImporter.Variants(named, part).Select(Path.GetFileNameWithoutExtension)
                    .Where(name => part.Contains("_eyes", StringComparison.Ordinal) || !name!.Contains("_eyes", StringComparison.Ordinal)).ToList()
                : [part, part + "+hi", part + "+lo"];
            var entries = names.Select(name => FindEntry(archive, name!)).OfType<Rpf9Entry>().Distinct().ToList();
            return (archiveName, archive, entries);
        }
        throw new InvalidDataException($"No metaped archive has the part {part}.");
    }

    internal static string EntryName(Rpf9Archive archive, Rpf9Entry entry, string part)
    {
        if (entry.Path != null)
            return Path.GetFileNameWithoutExtension(entry.Path);
        foreach (string name in (string[])[part, part + "+hi", part + "+lo"])
            if (entry.NameHash == Rpf9Names.Hash(name))
                return name;
        return $"0x{entry.NameHash:X16}";
    }

    // A part entry by name: entries are hashed without their extension, and a part shares its hash with its facial rig.
    internal static Rpf9Entry? FindEntry(Rpf9Archive archive, string name)
    {
        ulong hash = Rpf9Names.Hash(name);
        return archive.Entries.FirstOrDefault(e => e.NameHash == hash && e.IsResource && Gta6DrawableFile.IsDrawableKind(e.Flags));
    }

    /// <summary>Colour textures of a GTA V ped folder by name (<c>uppr_diff_000_a_uni</c>), from its <c>.ytd</c> files.</summary>
    internal sealed class TextureFinder(string? folder)
    {
        Dictionary<string, (Texture, string)>? all;

        public (Texture? Texture, string? File) Find(string name)
        {
            if (folder == null || name.Length == 0)
                return (null, null);
            string direct = Path.Combine(folder, name + ".ytd");
            if (File.Exists(direct))
            {
                // Mods often name the texture inside otherwise: then its first that isn't a normal or specular map.
                var inside = Load(direct);
                if ((inside.FirstOrDefault(t => Same(t.Name, name)) ?? inside.FirstOrDefault(t => !IsDetailMap(t.Name))) is { } found)
                    return (found, direct);
            }
            LoadAll();
            return all!.TryGetValue(Path.GetFileNameWithoutExtension(name), out var hit) ? hit : (null, null);
        }

        // Every texture of the folder's .ytd files, by name.
        void LoadAll()
        {
            if (all != null || folder == null)
                return;
            all = new(StringComparer.OrdinalIgnoreCase);
            foreach (string file in Directory.EnumerateFiles(folder, "*.ytd"))
                foreach (var texture in Load(file))
                    all.TryAdd(Path.GetFileNameWithoutExtension(texture.Name), (texture, file));
        }

        internal static bool IsDetailMap(string name)
        {
            string lower = Path.GetFileNameWithoutExtension(name).ToLowerInvariant();
            return lower.Contains("normal") || lower.EndsWith("_n") || lower.Contains("_spec") || lower.EndsWith("_s");
        }

        static bool Same(string a, string b) => string.Equals(Path.GetFileNameWithoutExtension(a), Path.GetFileNameWithoutExtension(b), StringComparison.OrdinalIgnoreCase);

        /// <summary>A drawable's colour set (uppr_001_u, variant a: uppr_diff_001_a_*.ytd) and its colour texture.</summary>
        public (Texture? Texture, string? File) FindSet(string drawable, string variant)
        {
            var pieces = drawable.Split('_');
            if (folder == null || pieces.Length < 2)
                return (null, null);
            string prefix = $"{pieces[0]}_diff_{pieces[1]}_{variant}_";
            string? file = Directory.EnumerateFiles(folder, "*.ytd")
                .Where(f => Path.GetFileName(f).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Order().FirstOrDefault();
            if (file == null)
            {
                // A single-file ped keeps every texture in one .ytd: the set by its texture's name.
                LoadAll();
                var hit = all!.Where(t => t.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !IsDetailMap(t.Key))
                    .OrderBy(t => t.Key, StringComparer.OrdinalIgnoreCase).Select(t => t.Value).FirstOrDefault();
                return hit == default ? (null, null) : hit;
            }
            var inside = Load(file);
            return (inside.FirstOrDefault(t => Same(t.Name, Path.GetFileNameWithoutExtension(file))) ?? inside.FirstOrDefault(t => !IsDetailMap(t.Name)), file);
        }

        public static IReadOnlyList<Texture> Load(string path)
        {
            try
            {
                return TextureDictionary.Load(File.ReadAllBytes(path)).Textures;
            }
            catch (Exception error) when (error is InvalidDataException or NotSupportedException or ArgumentException)
            {
                return [];
            }
        }
    }
}
