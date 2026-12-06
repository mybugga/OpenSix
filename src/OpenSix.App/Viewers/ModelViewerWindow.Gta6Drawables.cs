using OpenSix.App.Services;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App.Viewers;

public partial class ModelViewerWindow
{
    // The viewer draws mips no larger than this (see TextureLookup.Find), so larger ones are not read from the database.
    internal const int Gta6DatabaseTextureSize = 512;

    /// <summary>
    /// Shows the drawables of a GTA VI .zdr, .zft or .zdd, read-only, with the textures they embed and those read from the
    /// install's texture database (<see cref="ReadGta6DatabaseTextures"/>).
    /// </summary>
    internal ModelViewerWindow(string fileName, Gta6DrawableFile file, AppSettings settings, TextureDictionary? databaseTextures = null)
        : this(fileName, file.Models, Gta6Textures(databaseTextures), settings)
    {
        InitializeConsoleDrawableViewer($"{fileName} - GTA VI Model Viewer", file.Issues);
        ConfigureDrawableCollisionView(file.CollisionBounds);
    }

    static TextureLookup Gta6Textures(TextureDictionary? databaseTextures)
    {
        var lookup = new TextureLookup([]);
        if (databaseTextures != null)
            lookup.Add(databaseTextures);
        return lookup;
    }

    /// <summary>
    /// The diffuse textures of a file's drawables that the texture database (data/ttdb) holds, decoded for the viewer. Most
    /// GTA VI models embed few or none of their textures.
    /// </summary>
    internal static TextureDictionary ReadGta6DatabaseTextures(Gta6DrawableFile file, Gta6TextureDatabase database) =>
        ReadGta6DatabaseTextures(file.Drawables, database);

    /// <summary>The diffuse textures the texture database holds for these drawables, such as the parts of a ped.</summary>
    internal static TextureDictionary ReadGta6DatabaseTextures(IEnumerable<Gta6Drawable> drawables, Gta6TextureDatabase database)
    {
        var dictionary = new TextureDictionary();
        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var drawable in drawables)
            foreach (var shader in drawable.Model.Shaders)
                if (shader.DiffuseTexture is { } name && done.Add(name) && drawable.DatabaseTextures.TryGetValue(name, out ulong hash) &&
                    database.TryRead(hash, name, Gta6DatabaseTextureSize) is { } texture)
                    dictionary.Textures.Add(texture);
        return dictionary;
    }
}
