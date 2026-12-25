using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// The ported weapons' own pictures: the three a weapon's catalog item names (<see cref="Gta6ItemCatalog"/>), drawn from its
/// model (<see cref="Gta6WeaponPicture"/>) in the size and place of its donor's. The game's are in
/// <c>data/ttdb/ui/ttdb_ui.ttpf</c>, 845 MB; the pictures of one kind are spread over that and the packs' databases, so the
/// addons' go into a mods copy of the smallest (<see cref="Database"/>, 38 KB), each with the index description of its donor's
/// picture.
/// </summary>
public static class Gta6WeaponPictures
{
    /// <summary>The UI texture database the addons' pictures are added to.</summary>
    public const string Database = @"pack\core_restofworld001\data\ttdb\ui\ttdb_ui.ttpf";
    /// <summary>The one the game's weapon pictures are in.</summary>
    public const string GameDatabase = @"data\ttdb\ui\ttdb_ui.ttpf";
    /// <summary>The database as it was before the weapons' pictures; empty when the mods folder had no copy of it.</summary>
    const string BeforeSuffix = ".opensix-before-weapons";
    /// <summary>What a weapon's pictures are kept as, beside its model.</summary>
    internal static readonly string[] Files = ["picture_colour.png", "picture_grey.png", "picture_inhand.png"];

    /// <summary>The names of the pictures of the weapon spec <paramref name="spec"/>: the one in colour is named after the spec, as the game's are.</summary>
    public static Gta6CatalogPictures NamesOf(string spec) => new(spec.ToLowerInvariant(), spec.ToLowerInvariant() + "_o6_grey", spec.ToLowerInvariant() + "_o6_inhand");

    /// <summary>Draws the pictures of the weapon made of <paramref name="pieces"/> into <paramref name="folder"/>, framed as its donor's are.</summary>
    internal static void Draw(string gameFolder, string folder, IReadOnlyList<Gta6WeaponPiece> pieces, IReadOnlyList<Gta6CatalogPicture> donor)
    {
        var database = Gta6TexturePack.Open(Path.Combine(gameFolder, GameDatabase));
        var (source, surfaces) = Gta6WeaponModels.Gather(pieces, pieces[0].Name, []);
        var (wheel, inHand) = (FrameOf(database, Colour(donor)), FrameOf(database, InHand(donor)));
        var (colour, grey) = Gta6WeaponPicture.Draw(source, surfaces, wheel, inHand: false);
        var held = Gta6WeaponPicture.Draw(source, surfaces, inHand, inHand: true).Colour;
        Directory.CreateDirectory(folder);
        foreach (var (file, pixels, frame) in new[] { (Files[0], colour, wheel), (Files[1], grey, wheel), (Files[2], held, inHand) })
            File.WriteAllBytes(Path.Combine(folder, file), PngCodec.Write(pixels, frame.Width, frame.Height));
    }

    static ulong Colour(IReadOnlyList<Gta6CatalogPicture> pictures) =>
        pictures.FirstOrDefault(p => p.Kind == Gta6ItemCatalog.ColourPicture)?.Texture ?? throw new InvalidDataException("its donor has no picture for the wheel");

    static ulong InHand(IReadOnlyList<Gta6CatalogPicture> pictures) =>
        pictures.FirstOrDefault(p => p.Kind is not (Gta6ItemCatalog.ColourPicture or Gta6ItemCatalog.GreyPicture))?.Texture
            ?? throw new InvalidDataException("its donor has no picture in hand");

    static Gta6WeaponPictureFrame FrameOf(Gta6TexturePack database, ulong picture)
    {
        var entry = database.Find(picture) ?? throw new InvalidDataException($"the game's UI textures lack 0x{picture:X16}");
        var texture = database.ReadTexture(entry, $"{picture:X16}", out int first);
        if (first != 0)
            throw new InvalidDataException($"0x{picture:X16} can't be read at its full size");
        return Gta6WeaponPictureFrame.Of(BcDecoder.DecodeToBgra(texture), entry.Width, entry.Height);
    }

    /// <summary>
    /// Adds the pictures kept in each weapon's folder to the mods copy of <see cref="Database"/> (which <see cref="Restore"/> has
    /// put back to what it was before), in the shapes of its donor's. The grey one takes that of the one in colour: the game's is
    /// BC3, which there is no encoder for.
    /// </summary>
    internal static IReadOnlyList<string> Install(string gameFolder, string modsFolder, IReadOnlyList<(string Spec, string Folder, IReadOnlyList<Gta6CatalogPicture> Donor)> weapons)
    {
        var game = Gta6TexturePack.Open(Path.Combine(gameFolder, GameDatabase));
        Gta6TextureShape ShapeOf(ulong picture) => game.ShapeOf(picture) ?? throw new InvalidDataException($"the game's UI textures lack 0x{picture:X16}");
        var textures = new List<(ulong, byte[], int, int)>();
        var shapes = new Dictionary<ulong, Gta6TextureShape>();
        foreach (var (spec, folder, donor) in weapons)
        {
            var names = NamesOf(spec);
            foreach (var (file, name, like) in new[] { (Files[0], names.Colour, Colour(donor)), (Files[1], names.Grey, Colour(donor)), (Files[2], names.InHand, InHand(donor)) })
            {
                var (pixels, width, height) = PngCodec.Read(File.ReadAllBytes(Path.Combine(folder, file)));
                ulong hash = Rpf9Names.Hash(name);
                textures.Add((hash, pixels, width, height));
                shapes[hash] = ShapeOf(like);
            }
        }
        string copy = Path.Combine(modsFolder, Database), before = Gta6ModsPaths.TextureBackup(modsFolder, Database, BeforeSuffix);
        if (File.Exists(copy))
            File.Copy(copy, before, overwrite: true);
        else
        {
            File.WriteAllBytes(before, []);
            Gta6ImportManifest.EnsureCopy(gameFolder, modsFolder, Database);
        }
        var log = Gta6TexturePack.AddTextures(copy, textures, shapes: shapes);
        return [$"Weapon pictures: {weapons.Count} weapon(s) shown by their own. {log[^1]}"];
    }

    /// <summary>
    /// The textures in the mods copy of <see cref="Database"/> (none without a copy): a weapon whose picture is among them shows its own.
    /// Not told by the backup <see cref="Install"/> keeps: users delete the backups folder, and every weapon would lose its pictures.
    /// </summary>
    internal static IReadOnlySet<ulong> Installed(string modsFolder) =>
        Path.Combine(modsFolder, Database) is var copy && File.Exists(copy) ? Gta6TexturePack.Open(copy).Hashes.ToHashSet() : new HashSet<ulong>();

    /// <summary>Puts the mods copy of <see cref="Database"/> back to what it was before the weapons' pictures: another mod's, or none.</summary>
    internal static void Restore(string modsFolder)
    {
        string copy = Path.Combine(modsFolder, Database), before = Gta6ModsPaths.TextureBackup(modsFolder, Database, BeforeSuffix);
        if (!File.Exists(before))
            return;
        if (new FileInfo(before).Length > 0)
            File.Copy(before, copy, overwrite: true);
        else if (File.Exists(copy))
            File.Delete(copy);
        File.Delete(before);
    }
}
