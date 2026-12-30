using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6.Packages;
using OpenSix.Core.Imaging;
using OpenSix.Core.Mods;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>A texture of one of the game's texture databases that was replaced in place (see <see cref="Gta6TextureEdits"/>).</summary>
/// <param name="Database">The database, relative to the game folder, with <c>\</c> between its folders.</param>
/// <param name="Texture">The texture's name hash: <c>0x</c> and 16 digits.</param>
/// <param name="Data">What the database holds of it then (<see cref="Gta6TexturePack.StoredRange"/>): a file, relative to the mods folder.</param>
/// <param name="Image">The picture the user gave, for when that no longer fits: another such file. Null when it isn't the
/// user's or wasn't given as one.</param>
/// <param name="Owner">Whose it is when it isn't the user's, as for the files of archives (<see cref="Gta6ModsEdit.Owner"/>).</param>
/// <param name="Layer">That owner's layer.</param>
/// <param name="Original">SHA-256 of what the database held of the texture without any edit, when this one was made.</param>
/// <param name="Before">That itself, for a texture that a mod added, which the game's own file doesn't have: another such file.</param>
/// <param name="Made">When the texture was given.</param>
/// <param name="Waits">The game has another version of the database now than the one this was in, or the Legacy copy that it was
/// in is gone, so it is out of the game until it is put in again (<see cref="Gta6TextureEdits.Renew(string, string)"/>).</param>
public sealed record Gta6TextureEdit(string Database, string Texture, string Data, string? Image = null, string? Owner = null, Rpf9ManifestLayer? Layer = null,
    string? Original = null, string? Before = null, DateTime? Made = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Waits = false)
{
    [JsonIgnore]
    public ulong Hash => ulong.Parse(Texture.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
}

/// <summary>
/// The textures of the game's texture databases (<c>data/ttdb/**/*.ttpf</c>) that the user or a mod replaced in place: whose
/// each is, and all it takes to take it back, or to put it in again once a database was made anew because of another mod or a
/// game update. As with the files of archives (<see cref="Gta6ModsEdits"/>) every owner can have one of a texture, and the
/// highest layer's shows, of those that don't wait. The database in the mods folder (<see cref="Gta6LooseFile"/>) always holds
/// that one, or without any what the game or a mod gave the texture.
/// </summary>
public static class Gta6TextureEdits
{
    const string DataExtension = ".bin", ImageExtension = ".png";

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static IReadOnlyList<Gta6TextureEdit> Load(string modsFolder)
    {
        string path = Path.Combine(modsFolder, Gta6ModsPaths.TextureEdits);
        return File.Exists(path) ? JsonSerializer.Deserialize<List<Gta6TextureEdit>>(File.ReadAllText(path), Json) ?? [] : [];
    }

    // As Load, but those in databases that the game has other versions of now wait, and those in a copy that is gone.
    static List<Gta6TextureEdit> LoadNow(string modsFolder)
    {
        var edits = Load(modsFolder);
        var left = edits.Select(edit => edit.Database).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(database => Path.Combine(modsFolder, database) is var path && (!Gta6LooseFile.Exists(path) || Gta6LooseFile.IsOutdated(path))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. edits.Select(edit => left.Contains(edit.Database) ? edit with { Waits = true } : edit)];
    }

    static void Save(string modsFolder, List<Gta6TextureEdit> edits)
    {
        string path = Path.Combine(modsFolder, Gta6ModsPaths.TextureEdits);
        if (edits.Count > 0)
            WholeFile.Write(path, TextOf(edits));
        else if (File.Exists(path))
            File.Delete(path);
    }

    internal static string TextOf(IReadOnlyList<Gta6TextureEdit> edits) => JsonSerializer.Serialize(edits, Json);

    /// <summary>The owner an edit is listed under.</summary>
    internal static string OwnerOf(Gta6TextureEdit edit) => edit.Owner ?? Gta6ModsEdits.Owner;

    static Rpf9ManifestLayer LayerOf(Gta6TextureEdit edit) => edit.Layer ?? Rpf9ManifestLayer.Edits;

    /// <summary>The owners the list has edits of.</summary>
    internal static IReadOnlySet<string> Owners(string modsFolder) => Load(modsFolder).Select(OwnerOf).ToHashSet();

    /// <summary>The edits that wait to be put in again.</summary>
    internal static IEnumerable<Gta6TextureEdit> Waiting(string modsFolder) => LoadNow(modsFolder).Where(edit => edit.Waits);

    /// <summary>The edits that are the user's to take back.</summary>
    public static IReadOnlyList<Gta6TextureEdit> Users(string modsFolder) => [.. LoadNow(modsFolder).Where(edit => Gta6ModsEdits.IsUsers(OwnerOf(edit)))];

    /// <summary>The owner of the edit that shows of a texture; null when it has none.</summary>
    public static string? ChangedBy(string modsFolder, string database, ulong texture) =>
        LoadNow(modsFolder).Where(edit => !edit.Waits && IsOf(edit, database, texture)).OrderBy(LayerOf).Select(OwnerOf).LastOrDefault();

    /// <summary>
    /// Whether the user changed a texture database that is shown by this path, as the game loads it (<see cref="Gta6ModsArchive.LoadedPath"/>);
    /// false when only mods did, null when nobody.
    /// </summary>
    public static bool? IsChangedByUser(string path)
    {
        if (Gta6ModsArchive.FindGameRoot(path) is not { } game)
            return null;
        string mods = Path.Combine(game, ModsFolder.FolderName), loaded = Gta6ModsArchive.LoadedPath(path);
        return Load(mods).Any(edit => Gta6ModsEdits.IsUsers(OwnerOf(edit)) && loaded.Equals(Path.Combine(mods, edit.Database), StringComparison.OrdinalIgnoreCase)) ? true
            : Gta6LooseFile.IsDirect(loaded) ? false : null;
    }

    /// <summary>A database's name as edits have it: some know it with <c>/</c> between its folders.</summary>
    internal static string DatabaseOf(string name) => name.Replace('/', '\\');

    static bool IsIn(Gta6TextureEdit edit, string database) => edit.Database.Equals(DatabaseOf(database), StringComparison.OrdinalIgnoreCase);

    static bool IsOf(Gta6TextureEdit edit, string database, ulong texture) => IsIn(edit, database) && edit.Hash == texture;

    /// <summary>
    /// Replaces a texture's pixels (<see cref="Gta6TexturePack.ReplaceTexture(string, ulong, byte[], int, int, int)"/>). It is the
    /// user's edit unless <paramref name="owner"/> and <paramref name="layer"/> say otherwise, and takes the place of that
    /// owner's earlier one only. The picture is kept beside what became of it for the user's alone: a mod has its own.
    /// </summary>
    public static int[] Replace(string gameFolder, string modsFolder, string database, ulong texture, byte[] bgra, int width, int height,
        string owner = Gta6ModsEdits.Owner, Rpf9ManifestLayer layer = Rpf9ManifestLayer.Edits) =>
        Change(gameFolder, modsFolder, database, texture, path => Gta6TexturePack.ReplaceTexture(path, texture, bgra, width, height),
            Gta6ModsEdits.IsUsers(owner) ? PngCodec.Write(bgra, width, height) : null, owner, layer);

    /// <summary>
    /// Changes a texture in place with <paramref name="write"/>, which gets the database. One that can't be written changes
    /// nothing.
    /// </summary>
    /// <param name="image">The picture it gets, as a PNG file.</param>
    internal static T Change<T>(string gameFolder, string modsFolder, string database, ulong texture, Func<string, T> write, byte[]? image, string owner, Rpf9ManifestLayer layer)
    {
        database = DatabaseOf(database);
        Gta6ModsArchive.Need(modsFolder, database);
        Gta6ModsLayout.Prepare(modsFolder);
        string path = Gta6ModsArchive.ReadyTextures(gameFolder, modsFolder, database);
        TextureFile? file = null;
        byte[]? before = null;
        try
        {
            file = new TextureFile(Path.Combine(gameFolder, database), path);
            before = file.Read(texture);
            var edits = Load(modsFolder).ToList();
            var earlier = edits.Where(edit => IsOf(edit, database, texture)).ToList();
            var (original, kept) = Unedited(modsFolder, file, texture, earlier);
            Gta6TextureEdit New(string by, Rpf9ManifestLayer below, byte[] data, byte[]? picture) => new(database, NameOf(texture), Keep(modsFolder, data, DataExtension),
                picture == null ? null : Keep(modsFolder, picture, ImageExtension), by == Gta6ModsEdits.Owner ? null : by, by == Gta6ModsEdits.Owner ? null : below, HashOf(original), kept, DateTime.Now);
            // Changed by an OpenSix that kept no list.
            if (earlier.Count == 0 && !before.AsSpan().SequenceEqual(original))
                edits.Add(New(Gta6ModsEdits.LegacyOwner, Rpf9ManifestLayer.Base, before, null));
            // (What stays of it is taken from what is there: the user has seen that, a mod's author the game's own.)
            if (!Gta6ModsEdits.IsUsers(owner))
                file.Write(texture, original);
            var result = write(path);
            edits.RemoveAll(edit => IsOf(edit, database, texture) && OwnerOf(edit) == owner);
            edits.Add(New(owner, layer, file.Read(texture), image));
            Show(modsFolder, file, edits, database, texture, original, []);
            Save(modsFolder, edits);
            return result;
        }
        catch
        {
            if (before != null)
                file!.Write(texture, before);
            DeleteUnchanged(path);
            throw;
        }
        finally
        {
            Collect(modsFolder);
        }
    }

    /// <summary>Takes edits back: their textures show the edit below, or what the game or a mod gave them. Gives what couldn't be shown.</summary>
    public static IReadOnlyList<string> Remove(string gameFolder, string modsFolder, params IReadOnlyCollection<Gta6TextureEdit> gone)
    {
        var log = new List<string>();
        foreach (string database in gone.Select(edit => edit.Database).Distinct(StringComparer.OrdinalIgnoreCase))
            LetGo(modsFolder, database);
        var edits = Load(modsFolder).ToList();
        foreach (var group in gone.GroupBy(edit => edit.Database, StringComparer.OrdinalIgnoreCase))
        {
            string own = Path.Combine(gameFolder, group.Key), path = Path.Combine(modsFolder, group.Key);
            var textures = group.Select(edit => edit.Hash).Distinct().ToList();
            var file = Open(own, path);
            var originals = textures.Where(texture => file?.Find(texture) != null)
                .ToDictionary(texture => texture, texture => Unedited(modsFolder, file!, texture, edits.Where(edit => IsOf(edit, group.Key, texture))).Data);
            edits.RemoveAll(edit => group.Any(other => IsOf(edit, other.Database, other.Hash) && OwnerOf(edit) == OwnerOf(other)));
            if (file == null && File.Exists(path))
                log.Add($"{group.Key}: its Legacy copy isn't from this version of the game, so what was replaced in it stays there.");
            foreach (var (texture, original) in originals)
                Show(modsFolder, file!, edits, group.Key, texture, original, log);
            // What the database was before mods added to it is what it is made anew from, with the edits that are left put in.
            foreach (var earlier in Gta6TextureBackups.Of(group.Key).Select(name => Open(own, Path.Combine(modsFolder, name))).OfType<TextureFile>())
                foreach (ulong texture in textures.Where(earlier.IsGames))
                    earlier.Write(texture, earlier.ReadGames(texture));
            if (file == null || edits.Any(edit => IsIn(edit, group.Key)))
                continue;
            DeleteUnchanged(path);
            // A Legacy copy that nothing is changed in any more.
            if (File.Exists(path) && Gta6ImportManifest.SameFile(own, path))
            {
                File.Delete(path);
                Gta6ImportManifest.RemoveEmptyFolders(Path.GetDirectoryName(path)!, modsFolder);
            }
        }
        Save(modsFolder, edits);
        Collect(modsFolder);
        return log;
    }

    /// <summary>Takes every edit of an owner back.</summary>
    public static IReadOnlyList<string> RemoveOwner(string gameFolder, string modsFolder, string owner) =>
        Remove(gameFolder, modsFolder, [.. Load(modsFolder).Where(edit => OwnerOf(edit) == owner)]);

    /// <summary>
    /// Puts the edits of a database in again that isn't there or was made anew. Those of textures that a mod added wait while
    /// that isn't installed. What could not be put in is told to <paramref name="log"/>.
    /// </summary>
    internal static void PutIn(string gameFolder, string modsFolder, string database, List<string> log)
    {
        var edits = Load(modsFolder).ToList();
        var textures = edits.Where(edit => IsIn(edit, database)).Select(edit => edit.Hash).Distinct().ToList();
        if (textures.Count == 0)
            return;
        string own = Path.Combine(gameFolder, database), path = Path.Combine(modsFolder, database);
        if (!Gta6LooseFile.Exists(path) && File.Exists(own))
            Gta6LooseFile.Begin(modsFolder, database, own);
        if (Open(own, path) is not { } file)
        {
            log.Add($"{database}: {textures.Count} texture(s) that were replaced in it were left out, as the game has no such file of this version.");
            return;
        }
        foreach (ulong texture in textures)
        {
            if (file.Find(texture) == null)
            {
                log.AddRange(edits.Where(edit => edit.Waits && IsOf(edit, database, texture)).Select(edit => $"{database}: {edit.Texture} was changed by {ByWhom(modsFolder, edit)}, but the game has "
                    + (edit is { Original: not null, Before: null } ? "no such texture any more." : "it only with the mod that added it. The change comes back with that.")));
                continue;
            }
            var (original, kept) = Unedited(modsFolder, file, texture, edits.Where(edit => IsOf(edit, database, texture)));
            edits = [.. edits.Select(edit => IsOf(edit, database, texture) ? edit with { Before = kept } : edit)];
            Show(modsFolder, file, edits, database, texture, original, log);
        }
        Save(modsFolder, edits);
        DeleteUnchanged(path);
    }

    /// <summary>
    /// Deletes a database when the game's own file isn't the one any more that it was made of (a game update): nothing can read
    /// it. Gives whether that was so. Its edits wait then, as do those in a copy that is gone, whatever happens before they are
    /// put in again.
    /// </summary>
    internal static bool LetGo(string modsFolder, string database)
    {
        string path = Path.Combine(modsFolder, database);
        bool isOutdated = Gta6LooseFile.IsOutdated(path);
        if (isOutdated || (!Gta6LooseFile.Exists(path) && Load(modsFolder).Any(edit => !edit.Waits && IsIn(edit, database))))
            Save(modsFolder, LoadNow(modsFolder));
        if (isOutdated)
            Gta6LooseFile.Delete(path);
        return isOutdated;
    }

    /// <summary>
    /// Makes a database anew that the game has another version of now, or that is gone, with the edits put in again that wait.
    /// What mods added to it comes back with those.
    /// </summary>
    internal static void Renew(string gameFolder, string modsFolder, string database, List<string> log)
    {
        LetGo(modsFolder, database);
        if (Load(modsFolder).Any(edit => edit.Waits && IsIn(edit, database)))
            PutIn(gameFolder, modsFolder, database, log);
    }

    /// <summary>
    /// Puts all edits in again that wait. Gives those that are in now, and what there is to tell of the others, which go on
    /// waiting.
    /// </summary>
    public static (IReadOnlyList<Gta6TextureEdit> PutIn, IReadOnlyList<string> Log) Renew(string gameFolder, string modsFolder)
    {
        var waiting = Waiting(modsFolder).ToList();
        var log = new List<string>();
        foreach (string database in waiting.Select(edit => edit.Database).Distinct(StringComparer.OrdinalIgnoreCase))
            Renew(gameFolder, modsFolder, database, log);
        Collect(modsFolder);
        var left = Load(modsFolder).Where(edit => edit.Waits).ToList();
        return ([.. waiting.Where(edit => !left.Any(other => IsOf(other, edit.Database, edit.Hash) && OwnerOf(other) == OwnerOf(edit)))], log);
    }

    // What a texture has without any edit, and the file that keeps it when that isn't the game's own.
    static (byte[] Data, string? Kept) Unedited(string modsFolder, TextureFile file, ulong texture, IEnumerable<Gta6TextureEdit> edits)
    {
        if (file.IsGames(texture))
            return (file.ReadGames(texture), null);
        byte[] now = file.Read(texture);
        string shown = FileOf(now, DataExtension);
        // It is as the mod added it unless it shows an edit.
        return edits.Any(edit => edit.Data == shown) && edits.FirstOrDefault(edit => edit.Before != null)?.Before is { } before && ReadKept(modsFolder, before) is { } data
            ? (data, before) : (now, Keep(modsFolder, now, DataExtension));
    }

    // Has a file show the highest edit of a texture that fits what is there without any. Those that don't wait.
    static void Show(string modsFolder, TextureFile file, List<Gta6TextureEdit> edits, string database, ulong texture, byte[] original, List<string> log)
    {
        byte[] shown = original;
        foreach (var (index, edit) in edits.Index().Where(x => IsOf(x.Item, database, texture)).OrderBy(x => LayerOf(x.Item)).ToList())
        {
            string why = "";
            try
            {
                if (Fit(modsFolder, file, edit, original) is var (fitting, data))
                {
                    (edits[index], shown) = (fitting with { Waits = false }, data);
                    continue;
                }
            }
            catch (Exception error) when (error is Gta6TextureDoesNotFitException or NotSupportedException or InvalidDataException)
            {
                why = $" ({error.Message})";
            }
            edits[index] = edit with { Waits = true };
            log.Add($"{database}: {edit.Texture} was changed by {ByWhom(modsFolder, edit)}, but it isn't the texture any more that it was then, and the change doesn't fit it{why}. "
                + (Gta6ModsEdits.IsUsers(OwnerOf(edit)) ? "Replace it again." : "Install that again."));
        }
        file.Write(texture, shown);
    }

    // An edit for what a texture has without any, and what the database holds then: made anew from its picture when it was for
    // something else, null without one.
    static (Gta6TextureEdit Edit, byte[] Data)? Fit(string modsFolder, TextureFile file, Gta6TextureEdit edit, byte[] original)
    {
        // (An older OpenSix didn't note what it was for.)
        if (ReadKept(modsFolder, edit.Data) is { } data && data.Length == original.Length && (edit.Original ?? HashOf(original)) == HashOf(original))
            return (edit, data);
        if (edit.Image == null || ReadKept(modsFolder, edit.Image) is not { } image)
            return null;
        file.Write(edit.Hash, original);
        var (bgra, width, height) = PngCodec.Read(image);
        var shape = file.Find(edit.Hash)!;
        if ((width, height) != (shape.Width, shape.Height))
            bgra = ImageFile.Resize(bgra, width, height, shape.Width, shape.Height);
        Gta6TexturePack.ReplaceTexture(file.Path, edit.Hash, bgra, shape.Width, shape.Height);
        byte[] made = file.Read(edit.Hash);
        return (edit with { Data = Keep(modsFolder, made, DataExtension), Original = HashOf(original) }, made);
    }

    static string ByWhom(string modsFolder, Gta6TextureEdit edit) => Gta6ModsOwners.Describe(modsFolder, OwnerOf(edit));

    /// <summary>
    /// Lists what a texture is now as an edit that was made by an OpenSix which noted those elsewhere; nothing, when the
    /// database isn't there any more.
    /// </summary>
    /// <param name="hash">What it was then; when it isn't that any more, the user has changed it since.</param>
    internal static void List(string modsFolder, string database, ulong texture, string owner, Rpf9ManifestLayer layer, string? hash = null)
    {
        string path = Path.Combine(modsFolder, database);
        if (!Gta6LooseFile.Exists(path) || Gta6LooseFile.IsOutdated(path) || Gta6TexturePack.Open(path) is not { } pack || pack.Find(texture) == null)
            return;
        byte[] data = Read(pack, texture);
        if (hash != null && hash != HashOf(data))
            (owner, layer) = (Gta6ModsEdits.LegacyOwner, Rpf9ManifestLayer.Base);
        string? original = Gta6ModsArchive.FindGameRoot(path) is { } game && Open(Path.Combine(game, database), path) is { } file && file.IsGames(texture)
            ? HashOf(file.ReadGames(texture)) : null;
        Save(modsFolder, [.. Load(modsFolder).Where(edit => !(IsOf(edit, database, texture) && OwnerOf(edit) == owner)),
            new Gta6TextureEdit(DatabaseOf(database), NameOf(texture), Keep(modsFolder, data, DataExtension), Owner: owner, Layer: layer, Original: original)]);
    }

    /// <summary>The edits of a database that a Legacy copy of it doesn't have, although they don't wait: it was put over what had them.</summary>
    internal static IReadOnlyList<Gta6TextureEdit> NotIn(string gameFolder, string modsFolder, string database)
    {
        var copy = new TextureFile(Path.Combine(gameFolder, database), Path.Combine(modsFolder, database));
        bool IsShown(IGrouping<ulong, Gta6TextureEdit> texture) =>
            copy.Find(texture.Key) != null && FileOf(copy.Read(texture.Key), DataExtension) is var shown && texture.Any(edit => edit.Data == shown);
        return [.. Load(modsFolder).Where(edit => !edit.Waits && IsIn(edit, database)).GroupBy(edit => edit.Hash).Where(texture => !IsShown(texture)).SelectMany(texture => texture)];
    }

    /// <summary>
    /// The textures of a Legacy copy that aren't the game's and that it has no listed edit of, as edits: an OpenSix that kept no
    /// list changed them.
    /// </summary>
    /// <param name="segments">What the copy is made of (<see cref="Gta6TexturePack.ChangesOf"/>).</param>
    /// <param name="missing">The listed edits that it doesn't have (<see cref="NotIn"/>).</param>
    internal static IEnumerable<Gta6TextureEdit> Unlisted(string gameFolder, string modsFolder, string database, IReadOnlyList<Gta6LooseFile.Segment> segments, IReadOnlyList<Gta6TextureEdit> missing)
    {
        string path = Path.Combine(modsFolder, database);
        var file = new TextureFile(Path.Combine(gameFolder, database), path);
        var listed = Load(modsFolder).Where(edit => IsIn(edit, database)).Except(missing).Select(edit => edit.Hash).ToHashSet();
        var changed = segments.Where(segment => segment.Path == path).ToList();
        foreach (ulong texture in changed.Count == 0 ? [] : file.Hashes.Where(hash => !listed.Contains(hash) && file.IsGames(hash)))
        {
            if (file.RangeOf(texture) is not var (offset, length) || !changed.Any(segment => segment.Offset < offset + length && offset < segment.Offset + segment.Length))
                continue;
            byte[] original = file.ReadGames(texture), now = file.Read(texture);
            if (!now.AsSpan().SequenceEqual(original))
                yield return new Gta6TextureEdit(DatabaseOf(database), NameOf(texture), Keep(modsFolder, now, DataExtension), Owner: Gta6ModsEdits.LegacyOwner, Layer: Rpf9ManifestLayer.Base,
                    Original: HashOf(original));
        }
    }

    /// <summary>Deletes what no edit and no database uses any more. Not while a change can still be taken back.</summary>
    internal static void Collect(string modsFolder)
    {
        Rpf9Overlay.DeleteOthers(Path.Combine(modsFolder, Gta6ModsPaths.TextureEditData), Load(modsFolder).SelectMany(edit => new[] { edit.Data, edit.Image, edit.Before }).Select(Path.GetFileName));
        Gta6LooseFile.Collect(modsFolder);
    }

    static void DeleteUnchanged(string path)
    {
        if (Gta6LooseFile.IsUnchanged(path))
            Gta6LooseFile.Delete(path);
    }

    static string NameOf(ulong texture) => string.Create(CultureInfo.InvariantCulture, $"0x{texture:X16}");

    static string HashOf(ReadOnlySpan<byte> data) => Convert.ToHexString(SHA256.HashData(data));

    static string FileOf(byte[] data, string extension) => Path.Combine(Gta6ModsPaths.TextureEditData, HashOf(data) + extension);

    // Files are named by what is in them, so the same is kept once.
    static string Keep(string modsFolder, byte[] data, string extension)
    {
        string file = FileOf(data, extension);
        if (!File.Exists(Path.Combine(modsFolder, file)))
            WholeFile.Write(Path.Combine(modsFolder, file), data);
        return file;
    }

    // (Users clean up folders.)
    static byte[]? ReadKept(string modsFolder, string file) => File.Exists(Path.Combine(modsFolder, file)) ? File.ReadAllBytes(Path.Combine(modsFolder, file)) : null;

    static byte[] Read(Gta6TexturePack pack, ulong texture)
    {
        var (offset, length) = pack.StoredRange(texture);
        var data = new byte[length];
        using var file = Gta6LooseFile.OpenRead(pack.Path);
        file.Position = offset;
        file.ReadExactly(data);
        return data;
    }

    // Null for one that isn't there, or isn't the game's with textures added and replaced.
    static TextureFile? Open(string own, string path) =>
        File.Exists(own) && Gta6LooseFile.Exists(path) && !Gta6LooseFile.IsOutdated(path) && Gta6TexturePack.BlocksAdded(own, path) != null ? new TextureFile(own, path) : null;

    // A database as mods change it, beside the game's own. Replacing textures doesn't move any.
    sealed class TextureFile(string own, string path)
    {
        readonly Gta6TexturePack games = Gta6TexturePack.Open(own), now = Gta6TexturePack.Open(path);

        public string Path => path;
        public IReadOnlyList<ulong> Hashes => now.Hashes;

        public Gta6PackedTexture? Find(ulong texture) => now.Find(texture);

        /// <summary>Whether a texture is where the game's own file has it, not one that a mod added.</summary>
        public bool IsGames(ulong texture) => games.Find(texture) is { } own && own.Page == now.Find(texture)?.Page;

        /// <summary>Where a texture's data is; null for a format that isn't known.</summary>
        public (long Offset, long Length)? RangeOf(ulong texture)
        {
            try
            {
                return now.StoredRange(texture);
            }
            catch (Exception error) when (error is InvalidDataException or NotSupportedException)
            {
                return null;
            }
        }

        public byte[] ReadGames(ulong texture) => Gta6TextureEdits.Read(games, texture);

        public byte[] Read(ulong texture) => Gta6TextureEdits.Read(now, texture);

        public void Write(ulong texture, byte[] data)
        {
            if (Read(texture).AsSpan().SequenceEqual(data))
                return;
            using var file = Gta6LooseFile.OpenWrite(path);
            file.Position = now.StoredRange(texture).Offset;
            file.Write(data);
        }
    }
}
