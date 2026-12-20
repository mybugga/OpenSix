namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// Where OpenSix keeps its own files in a GTA VI mods folder: all under <c>mods\opensix</c>, so the mods folder itself holds
/// only the archive copies the game reads (and the two catalogs the in-game menu reads, which stay where it looks). The
/// larp plugin reads <see cref="VehicleNames"/>, the manifests (<see cref="Archives.Rpf9.Rpf9Manifest.Folder"/>) and the
/// research switches in <see cref="Dev"/> from here too (plugins/larp/larp_mods.cpp).
/// </summary>
public static class Gta6ModsPaths
{
    public const string Root = "opensix";
    public const string State = @"opensix\state";
    public const string PedState = @"opensix\state\peds.json";
    public const string VehicleState = @"opensix\state\vehicles.json";
    public const string Edits = @"opensix\state\edits.json";
    public const string PedImport = @"opensix\state\ped-import.json";
    /// <summary>The installed model and vehicle packs (.o6ped, .o6veh).</summary>
    public const string Packs = @"opensix\packs";
    /// <summary>The contents of Edit mode's replacements, kept so they can be written again.</summary>
    public const string EditData = @"opensix\edits";
    /// <summary>The addon vehicles' names the plugin registers on their donors.</summary>
    public const string VehicleNames = @"opensix\vehicles.txt";
    public const string Backups = @"opensix\backups";
    /// <summary>Research switches the plugin reads (watch.txt, vehicles-ownlook.txt): off unless the file exists.</summary>
    public const string Dev = @"opensix\dev";
    /// <summary>An unfinished move of other tools' data (<see cref="Gta6ModsRewind"/>), finished the next time the folder is used.</summary>
    public const string Rewind = @"opensix\state\rewind";

    public static string In(string modsFolder, string relative) => Path.Combine(modsFolder, relative);
}
