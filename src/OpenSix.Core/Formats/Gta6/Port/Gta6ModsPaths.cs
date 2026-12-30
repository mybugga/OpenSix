namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// Where OpenSix keeps its own files in a GTA VI mods folder: all under <c>mods\opensix</c>, so the mods folder itself holds
/// only the files the game reads in place of its own, and Legacy copies. The in-game menu reads the lists in <see cref="State"/>,
/// and the larp plugin reads <see cref="VehicleNames"/>, the manifests (<see cref="Archives.Rpf9.Rpf9Manifest.Folder"/>) and the
/// research switches in <see cref="Dev"/> from here too (plugins/larp/larp_mods.cpp).
/// </summary>
public static class Gta6ModsPaths
{
    public const string Root = "opensix";
    public const string State = @"opensix\state";
    public const string PedState = @"opensix\state\peds.json";
    public const string VehicleState = @"opensix\state\vehicles.json";
    /// <summary>How the installed vehicles' bodies were compressed, so a rebuild needn't again (<see cref="Gta6KeptBodies"/>).</summary>
    public const string VehicleBodies = @"opensix\state\vehicle-bodies.json";
    public const string WeaponState = @"opensix\state\weapons.json";
    /// <summary>The addon weapons' built models (a folder per weapon), added to models/weapons.rpf at every rebuild.</summary>
    public const string WeaponModels = @"opensix\weapons";
    public const string ObjectState = @"opensix\state\objects.json";
    /// <summary>The addon objects' built models, added to a prop archive at every rebuild.</summary>
    public const string ObjectModels = @"opensix\objects";
    public const string Edits = @"opensix\state\edits.json";
    public const string PedImport = @"opensix\state\ped-import.json";
    /// <summary>The installed animations by dictionary and clip, with their menu labels, for the in-game menu.</summary>
    public const string AnimationCatalog = @"opensix\state\animations.json";
    /// <summary>How the Scene Builder's installed animations stand together, for the in-game console: <c>&lt;dictionary&gt;.txt</c> (<see cref="Gta6SceneFile"/>).</summary>
    public const string Scenes = @"opensix\scenes";
    /// <summary>The installed clothes by kit, with their menu labels, for the in-game menu and console.</summary>
    public const string ClothingCatalog = @"opensix\state\clothing.json";
    /// <summary>The installed props, particle effects and sounds, with their menu labels, for the in-game menu.</summary>
    public const string AssetCatalog = @"opensix\state\assets.json";
    /// <summary>Where the larp plugin last ran from and its version, written by the plugin at every start (larp_mods.cpp).</summary>
    public const string LoaderRecord = @"opensix\state\loader.txt";
    /// <summary>The installed model and vehicle packs (.o6ped, .o6veh).</summary>
    public const string Packs = @"opensix\packs";
    /// <summary>The installed mod packages (.o6mod), each as <c>&lt;id&gt;.o6mod</c>.</summary>
    public const string PackageFiles = @"opensix\packages";
    /// <summary>The installed mod packages and what each of their items made (Packages.Gta6PackageInstaller).</summary>
    public const string PackageState = @"opensix\state\packages.json";
    /// <summary>The contents of Edit mode's replacements, kept so they can be written again.</summary>
    public const string EditData = @"opensix\edits";
    /// <summary>The replaced textures of the texture databases (<see cref="Gta6TextureEdits"/>), and what each of them needs.</summary>
    public const string TextureEdits = @"opensix\state\textures.json";
    public const string TextureEditData = EditData + @"\textures";
    /// <summary>The addon vehicles' names the plugin registers on their donors.</summary>
    public const string VehicleNames = @"opensix\vehicles.txt";
    public const string Backups = @"opensix\backups";
    /// <summary>What texture databases were before mods added to them (<see cref="TextureBackup(string, string)"/>).</summary>
    public const string TextureBackups = Backups + @"\ttdb";
    /// <summary>Research switches the plugin reads (watch.txt, vehicles-ownlook.txt): off unless the file exists.</summary>
    public const string Dev = @"opensix\dev";
    /// <summary>
    /// The in-game console's folder (plugins/larp/larp_console.cpp): console.ini (its key), and the binds.cfg, history.txt and
    /// autoexec.cfg the console keeps and reads.
    /// </summary>
    public const string Console = @"opensix\console";
    public const string ConsoleSettings = @"opensix\console\console.ini";
    /// <summary>Names of the game's own that the console knows (<see cref="Mods.Gta6Console.WriteNames"/>).</summary>
    public const string ConsoleNames = @"opensix\console\names.txt";
    /// <summary>An unfinished move of other tools' data (<see cref="Gta6ModsRewind"/>), finished the next time the folder is used.</summary>
    public const string Rewind = @"opensix\state\rewind";
    /// <summary>What a conversion took out of the mods folder, each file at the path it had there (<see cref="Gta6LegacySwitch"/>).</summary>
    public const string Legacy = @"opensix\legacy";
    /// <summary>The conversion whose old copies wait there, or that is under way.</summary>
    public const string LegacyState = @"opensix\state\legacy.json";
    /// <summary>What a conversion puts into the mods folder, until all of it is there.</summary>
    public const string LegacyNew = @"opensix\state\legacy-new";
    /// <summary>Held by the OpenSix that converts the folder.</summary>
    public const string LegacyLock = @"opensix\state\converting.lock";

    public static string In(string modsFolder, string relative) => Path.Combine(modsFolder, relative);

    /// <summary>
    /// What the texture database at <paramref name="relative"/> in the mods folder was before mods added textures to it
    /// (<see cref="Gta6TextureBackups"/>): under backups\ttdb at the same path, with the suffix.
    /// </summary>
    public static string TextureBackup(string modsFolder, string relative, string suffix)
    {
        string path = Path.Combine(modsFolder, TextureBackup(relative, suffix));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }

    /// <summary>The path of that record in the mods folder; makes no folder for it.</summary>
    public static string TextureBackup(string relative, string suffix) => Path.Combine(TextureBackups, relative + suffix);
}
