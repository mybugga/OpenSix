using System.Collections.Concurrent;
using System.IO;
using OpenSix.App.Services;

namespace OpenSix.App.Browsing;

public enum NodeIcon
{
    Folder,
    Archive,
    File,
    Text,
    Image,
    Texture,
    Model,
    Collision,
    Map,
    Audio,
    Script,
    Data,
    // Folders OpenIV marks by name: a badge for well-known content folders, a color for the game's update and x64.
    FolderData,
    FolderLevels,
    FolderModels,
    FolderMovies,
    FolderTextures,
    FolderUpdate,
    FolderPlatform,
}

/// <summary>Display names and icons for file extensions seen in RAGE games.</summary>
public static class FileTypes
{
    /// <summary>
    /// OpenIV's folder icons: data, levels, models, movies and textures carry a badge wherever they are, and the game
    /// folder's own update and x64 folders are blue and teal.
    /// </summary>
    public static NodeIcon FolderIcon(string name, bool inGameFolder) => name.ToLowerInvariant() switch
    {
        "data" => NodeIcon.FolderData,
        "levels" => NodeIcon.FolderLevels,
        "models" => NodeIcon.FolderModels,
        "movies" => NodeIcon.FolderMovies,
        "textures" => NodeIcon.FolderTextures,
        "update" when inGameFolder => NodeIcon.FolderUpdate,
        "x64" when inGameFolder => NodeIcon.FolderPlatform,
        _ => NodeIcon.Folder,
    };

    // English type names from OpenIV 4.1's Resources/Languages/en_GB/Description.xml, so the list reads the same.
    static readonly Dictionary<string, (string Name, NodeIcon Icon)> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["patch"] = ("Patch (XML)", NodeIcon.Text),
        ["meta"] = ("Meta (XML)", NodeIcon.Text),
        ["db"] = ("Data Base", NodeIcon.Data),
        ["sc"] = ("Script (text)", NodeIcon.Script),
        ["gfx"] = ("Scaleform flash", NodeIcon.File),
        ["ugc"] = ("User generated content (JSON)", NodeIcon.Text),
        ["bnd"] = ("Collision bound", NodeIcon.Collision),
        ["pso"] = ("Metadata (PSO/RSC)", NodeIcon.Data),
        ["ymt"] = ("Metadata (PSO/RSC)", NodeIcon.Data),
        ["psin"] = ("Metadata (PSO)", NodeIcon.Data),
        ["xmt"] = ("Metadata (PSO/RSC)", NodeIcon.Data),
        ["cmt"] = ("Metadata (PSO/RSC)", NodeIcon.Data),
        ["omt"] = ("Metadata (PSO/RSC)", NodeIcon.Data),
        ["ymf"] = ("Metadata (PSO/RSC)", NodeIcon.Data),
        ["xmf"] = ("Metadata (PSO/RSC)", NodeIcon.Data),
        ["cmf"] = ("Metadata (PSO/RSC)", NodeIcon.Data),
        ["omf"] = ("Metadata (PSO/RSC)", NodeIcon.Data),
        ["ypt"] = ("Particle effect", NodeIcon.Model),
        ["xpt"] = ("Particle effect", NodeIcon.Model),
        ["cpt"] = ("Particle effect", NodeIcon.Model),
        ["opt"] = ("Particle effect", NodeIcon.Model),
        ["ywr"] = ("Waypoint record", NodeIcon.Data),
        ["xwr"] = ("Waypoint record", NodeIcon.Data),
        ["cwr"] = ("Waypoint record", NodeIcon.Data),
        ["owr"] = ("Waypoint record", NodeIcon.Data),
        ["json"] = ("JavaScript Object Notation", NodeIcon.Text),
        ["ymap"] = ("Map (PSO/RSC)", NodeIcon.Map),
        ["xmap"] = ("Map (PSO/RSC)", NodeIcon.Map),
        ["cmap"] = ("Map (PSO/RSC)", NodeIcon.Map),
        ["omap"] = ("Map (PSO/RSC)", NodeIcon.Map),
        ["ytyp"] = ("Definition Entries (PSO/RSC)", NodeIcon.Map),
        ["xtyp"] = ("Definition Entries (PSO/RSC)", NodeIcon.Map),
        ["ctyp"] = ("Definition Entries (PSO/RSC)", NodeIcon.Map),
        ["otyp"] = ("Definition Entries (PSO/RSC)", NodeIcon.Map),
        ["nametable"] = ("Name table", NodeIcon.Text),
        ["srl"] = ("Streaming", NodeIcon.Data),
        ["oiv"] = ("OpenIV Mod Package", NodeIcon.Archive),
        ["o6mod"] = ("OpenSix GTA VI Mod Package", NodeIcon.Archive),
        ["rpf"] = ("Rage Package File", NodeIcon.Archive),
        ["img"] = ("GTA Image File", NodeIcon.Archive),
        ["zip"] = ("ZIP Archive", NodeIcon.Archive),
        ["7z"] = ("7Z Archive", NodeIcon.Archive),
        ["rar"] = ("WinRAR Archive", NodeIcon.Archive),
        ["png"] = ("Portable Network Graphics", NodeIcon.Image),
        ["bmp"] = ("Bitmap image", NodeIcon.Image),
        ["gif"] = ("GIF Image", NodeIcon.Image),
        ["jpeg"] = ("JPEG Image", NodeIcon.Image),
        ["jpg"] = ("JPEG Image", NodeIcon.Image),
        ["ico"] = ("Icon", NodeIcon.Image),
        ["tga"] = ("Truevision TGA Image", NodeIcon.Image),
        ["dds"] = ("DirectDraw Surface", NodeIcon.Image),
        ["bik"] = ("Bink Video", NodeIcon.File),
        ["bk2"] = ("Bink Video", NodeIcon.File),
        ["wmv"] = ("Windows Media Audio/Video file", NodeIcon.File),
        ["wma"] = ("Windows Media Audio/Video file", NodeIcon.File),
        ["wav"] = ("Wave sound", NodeIcon.Audio),
        ["mp4"] = ("MP4 Video File", NodeIcon.File),
        ["html"] = ("HTML file", NodeIcon.Text),
        ["htm"] = ("HTML file", NodeIcon.Text),
        ["swf"] = ("Shockwave Flash", NodeIcon.File),
        ["xsc"] = ("Script resource", NodeIcon.Script),
        ["csc"] = ("Script resource", NodeIcon.Script),
        ["wsc"] = ("Script resource", NodeIcon.Script),
        ["ysc"] = ("Script resource", NodeIcon.Script),
        ["osc"] = ("Script resource", NodeIcon.Script),
        ["zscript"] = ("Script resource", NodeIcon.Script),
        ["xst"] = ("String table", NodeIcon.Text),
        ["cst"] = ("String table", NodeIcon.Text),
        ["wst"] = ("String table", NodeIcon.Text),
        ["yst"] = ("String table", NodeIcon.Text),
        ["ost"] = ("String table", NodeIcon.Text),
        ["xtx"] = ("Texture resource", NodeIcon.Texture),
        ["ctx"] = ("Texture resource", NodeIcon.Texture),
        ["wtx"] = ("Texture resource", NodeIcon.Texture),
        ["ytx"] = ("Texture resource", NodeIcon.Texture),
        ["otx"] = ("Texture resource", NodeIcon.Texture),
        ["xat"] = ("Action tracks", NodeIcon.Data),
        ["cat"] = ("Action tracks", NodeIcon.Data),
        ["wat"] = ("Action tracks", NodeIcon.Data),
        ["yat"] = ("Action tracks", NodeIcon.Data),
        ["oat"] = ("Action tracks", NodeIcon.Data),
        ["xnm"] = ("Nav mesh", NodeIcon.Collision),
        ["cnm"] = ("Nav mesh", NodeIcon.Collision),
        ["wnm"] = ("Nav mesh", NodeIcon.Collision),
        ["ynm"] = ("Nav mesh", NodeIcon.Collision),
        ["onm"] = ("Nav mesh", NodeIcon.Collision),
        ["xsi"] = ("Sector info", NodeIcon.Data),
        ["csi"] = ("Sector info", NodeIcon.Data),
        ["wsi"] = ("Sector info", NodeIcon.Data),
        ["ysi"] = ("Sector info", NodeIcon.Data),
        ["osi"] = ("Sector info", NodeIcon.Data),
        ["xvd"] = ("Volume data", NodeIcon.Data),
        ["cvd"] = ("Volume data", NodeIcon.Data),
        ["wvd"] = ("Volume data", NodeIcon.Data),
        ["yvd"] = ("Volume data", NodeIcon.Data),
        ["ovd"] = ("Volume data", NodeIcon.Data),
        ["xtb"] = ("Terrain collision", NodeIcon.Collision),
        ["ctb"] = ("Terrain collision", NodeIcon.Collision),
        ["wtb"] = ("Terrain collision", NodeIcon.Collision),
        ["ytb"] = ("Terrain collision", NodeIcon.Collision),
        ["otb"] = ("Terrain collision", NodeIcon.Collision),
        ["wtd"] = ("Texture dictionary", NodeIcon.Texture),
        ["xtd"] = ("Texture dictionary", NodeIcon.Texture),
        ["ctd"] = ("Texture dictionary", NodeIcon.Texture),
        ["ytd"] = ("Texture dictionary", NodeIcon.Texture),
        ["otd"] = ("Texture dictionary", NodeIcon.Texture),
        ["wad"] = ("Animation dictionary", NodeIcon.Data),
        ["xad"] = ("Animation dictionary", NodeIcon.Data),
        ["cad"] = ("Animation dictionary", NodeIcon.Data),
        ["yad"] = ("Animation dictionary", NodeIcon.Data),
        ["oad"] = ("Animation dictionary", NodeIcon.Data),
        ["wbd"] = ("Collision dictionary", NodeIcon.Collision),
        ["xbd"] = ("Collision dictionary", NodeIcon.Collision),
        ["cbd"] = ("Collision dictionary", NodeIcon.Collision),
        ["ybd"] = ("Collision dictionary", NodeIcon.Collision),
        ["obd"] = ("Collision dictionary", NodeIcon.Collision),
        ["wdd"] = ("Drawable dictionary", NodeIcon.Model),
        ["xdd"] = ("Drawable dictionary", NodeIcon.Model),
        ["cdd"] = ("Drawable dictionary", NodeIcon.Model),
        ["ydd"] = ("Drawable dictionary", NodeIcon.Model),
        ["odd"] = ("Drawable dictionary", NodeIcon.Model),
        ["wdr"] = ("Drawable object", NodeIcon.Model),
        ["xdr"] = ("Drawable object", NodeIcon.Model),
        ["cdr"] = ("Drawable object", NodeIcon.Model),
        ["ydr"] = ("Drawable object", NodeIcon.Model),
        ["odr"] = ("Drawable object", NodeIcon.Model),
        ["wft"] = ("Fragment object", NodeIcon.Model),
        ["xft"] = ("Fragment object", NodeIcon.Model),
        ["cft"] = ("Fragment object", NodeIcon.Model),
        ["yft"] = ("Fragment object", NodeIcon.Model),
        ["oft"] = ("Fragment object", NodeIcon.Model),
        ["whm"] = ("HTML object", NodeIcon.File),
        ["xhm"] = ("HTML object", NodeIcon.File),
        ["chm"] = ("HTML object", NodeIcon.File),
        ["yhm"] = ("HTML object", NodeIcon.File),
        ["ohm"] = ("HTML object", NodeIcon.File),
        ["wbn"] = ("Static collision", NodeIcon.Collision),
        ["xbn"] = ("Static collision", NodeIcon.Collision),
        ["cbn"] = ("Static collision", NodeIcon.Collision),
        ["ybn"] = ("Static collision", NodeIcon.Collision),
        ["obn"] = ("Static collision", NodeIcon.Collision),
        ["wnv"] = ("Nav mesh", NodeIcon.Collision),
        ["xnv"] = ("Nav mesh", NodeIcon.Collision),
        ["cnv"] = ("Nav mesh", NodeIcon.Collision),
        ["ynv"] = ("Nav mesh", NodeIcon.Collision),
        ["onv"] = ("Nav mesh", NodeIcon.Collision),
        ["wbs"] = ("Blendshapes", NodeIcon.Model),
        ["xbs"] = ("Blendshapes", NodeIcon.Model),
        ["cbs"] = ("Blendshapes", NodeIcon.Model),
        ["ybs"] = ("Blendshapes", NodeIcon.Model),
        ["obs"] = ("Blendshapes", NodeIcon.Model),
        ["wpfl"] = ("Particle effects library", NodeIcon.Model),
        ["xpfl"] = ("Particle effects library", NodeIcon.Model),
        ["cpfl"] = ("Particle effects library", NodeIcon.Model),
        ["ypfl"] = ("Particle effects library", NodeIcon.Model),
        ["opfl"] = ("Particle effects library", NodeIcon.Model),
        ["xvr"] = ("Vehicles records", NodeIcon.Data),
        ["cvr"] = ("Vehicles records", NodeIcon.Data),
        ["wvr"] = ("Vehicles records", NodeIcon.Data),
        ["yvr"] = ("Vehicles records", NodeIcon.Data),
        ["ovr"] = ("Vehicles records", NodeIcon.Data),
        ["xpr"] = ("Ped records", NodeIcon.Data),
        ["cpr"] = ("Ped records", NodeIcon.Data),
        ["wpr"] = ("Ped records", NodeIcon.Data),
        ["ypr"] = ("Ped records", NodeIcon.Data),
        ["opr"] = ("Ped records", NodeIcon.Data),
        ["xnd"] = ("Path node", NodeIcon.Map),
        ["cnd"] = ("Path node", NodeIcon.Map),
        ["wnd"] = ("Path node", NodeIcon.Map),
        ["ynd"] = ("Path node", NodeIcon.Map),
        ["ond"] = ("Path node", NodeIcon.Map),
        ["xcd"] = ("Clip dictionary", NodeIcon.Data),
        ["ccd"] = ("Clip dictionary", NodeIcon.Data),
        ["wcd"] = ("Clip dictionary", NodeIcon.Data),
        ["ycd"] = ("Clip dictionary", NodeIcon.Data),
        ["ocd"] = ("Clip dictionary", NodeIcon.Data),
        ["xed"] = ("Expressions dictionary", NodeIcon.Data),
        ["ced"] = ("Expressions dictionary", NodeIcon.Data),
        ["wed"] = ("Expressions dictionary", NodeIcon.Data),
        ["yed"] = ("Expressions dictionary", NodeIcon.Data),
        ["oed"] = ("Expressions dictionary", NodeIcon.Data),
        ["xsd"] = ("Blendshapes dictionary", NodeIcon.Model),
        ["csd"] = ("Blendshapes dictionary", NodeIcon.Model),
        ["wsd"] = ("Blendshapes dictionary", NodeIcon.Model),
        ["ysd"] = ("Blendshapes dictionary", NodeIcon.Model),
        ["osd"] = ("Blendshapes dictionary", NodeIcon.Model),
        ["xld"] = ("Cloth dictionary", NodeIcon.Data),
        ["cld"] = ("Cloth dictionary", NodeIcon.Data),
        ["wld"] = ("Cloth dictionary", NodeIcon.Data),
        ["yld"] = ("Cloth dictionary", NodeIcon.Data),
        ["old"] = ("Cloth dictionary", NodeIcon.Data),
        ["wan"] = ("Animation resource", NodeIcon.Data),
        ["awc"] = ("Audio Wave Container", NodeIcon.Audio),
        ["rage_sound_bank"] = ("Sound Bank", NodeIcon.Audio),
        ["rage_audio_file"] = ("Audio File", NodeIcon.Audio),
        ["exe"] = ("Application", NodeIcon.File),
        ["xex"] = ("Executable (XBOX 360)", NodeIcon.File),
        ["dll"] = ("Dynamic-link library", NodeIcon.File),
        ["asi"] = ("ASI Plugin (Dynamic-link library)", NodeIcon.File),
        ["bin"] = ("Binary data", NodeIcon.Data),
        ["py"] = ("Python script", NodeIcon.Script),
        ["txt"] = ("Plain text", NodeIcon.Text),
        ["mtl"] = ("Material", NodeIcon.Text),
        ["tr"] = ("Text Rules", NodeIcon.Text),
        ["cutsub"] = ("Cutscene Subtitle", NodeIcon.Text),
        ["ctp"] = ("Texture Conversion Params", NodeIcon.Text),
        ["tcp"] = ("Texture Conversion Params", NodeIcon.Text),
        ["sps"] = ("Shader preset", NodeIcon.Text),
        ["gxt"] = ("GTA text table", NodeIcon.Text),
        ["gxt2"] = ("GTA text table", NodeIcon.Text),
        ["xml"] = ("XML text", NodeIcon.Text),
        ["ini"] = ("Config text", NodeIcon.Text),
        ["sco"] = ("Compiled script", NodeIcon.Script),
        ["ide"] = ("Item Definition Entries", NodeIcon.Text),
        ["ipl"] = ("Item Placement Lists", NodeIcon.Map),
        ["rrr"] = ("Car Recordings", NodeIcon.Data),
        ["dat"] = ("Data", NodeIcon.Text),
        ["datnew"] = ("Data", NodeIcon.Text),
        ["cut"] = ("CUT scene", NodeIcon.Data),
        ["xpl"] = ("eXtended Placement Lists", NodeIcon.Map),
        ["wpl"] = ("eXtended Placement Lists", NodeIcon.Map),
        ["list"] = ("List", NodeIcon.Text),
        ["xlist"] = ("List", NodeIcon.Text),
        ["lst"] = ("List", NodeIcon.Text),
        ["csv"] = ("Comma Separated Values", NodeIcon.Text),
        ["xls"] = ("List Microsoft Office Excel 97-2003", NodeIcon.File),
        ["cli"] = ("GTAIV Clip", NodeIcon.File),
        ["pak"] = ("GTAIV hash pack file", NodeIcon.File),
        ["cfg"] = ("Config", NodeIcon.Text),
        ["tag"] = ("GTAIV Clip Thumbs image", NodeIcon.File),
        ["anim"] = ("Animation", NodeIcon.File),
        ["nod"] = ("Paths", NodeIcon.Map),
        ["cmb"] = ("Combat information", NodeIcon.Text),
        ["ped"] = ("Ped information", NodeIcon.Text),
        ["zon"] = ("Zone", NodeIcon.Text),
        ["fxc"] = ("Compiled shader", NodeIcon.File),
        ["cgx"] = ("Compiled shader (cell/ps3)", NodeIcon.File),
        ["dat4"] = ("Audio Metadata", NodeIcon.Audio),
        ["dat5"] = ("Audio Metadata", NodeIcon.Audio),
        ["dat6"] = ("Audio Metadata", NodeIcon.Audio),
        ["dat7"] = ("Audio Metadata", NodeIcon.Audio),
        ["dat8"] = ("Audio Metadata", NodeIcon.Audio),
        ["dat9"] = ("Audio Metadata", NodeIcon.Audio),
        ["dat10"] = ("Audio Metadata", NodeIcon.Audio),
        ["dat11"] = ("Audio Metadata", NodeIcon.Audio),
        ["dat12"] = ("Audio Metadata", NodeIcon.Audio),
        ["dat13"] = ("Audio Metadata", NodeIcon.Audio),
        ["dat14"] = ("Audio Metadata", NodeIcon.Audio),
        ["dat15"] = ("Audio Metadata", NodeIcon.Audio),
        ["dat16"] = ("Audio Metadata", NodeIcon.Audio),
        ["dat19"] = ("Audio Metadata", NodeIcon.Audio),
        ["dat20"] = ("Audio Metadata", NodeIcon.Audio),
        ["dat22"] = ("Audio Metadata", NodeIcon.Audio),
        ["dat29"] = ("Audio Metadata", NodeIcon.Audio),
        ["dat30"] = ("Audio Metadata", NodeIcon.Audio),
        ["dat40"] = ("Audio Metadata", NodeIcon.Audio),
        ["dat45"] = ("Audio Metadata", NodeIcon.Audio),
        ["dat46"] = ("Audio Metadata", NodeIcon.Audio),
        ["dat54"] = ("Audio Metadata", NodeIcon.Audio),
        ["dat98"] = ("Audio Metadata", NodeIcon.Audio),
        ["dat149"] = ("Audio Metadata", NodeIcon.Audio),
        ["dat150"] = ("Audio Metadata", NodeIcon.Audio),
        ["dat151"] = ("Audio Metadata", NodeIcon.Audio),
        ["dat324"] = ("Audio Metadata", NodeIcon.Audio),
        ["dat325"] = ("Audio Metadata", NodeIcon.Audio),
        ["bat"] = ("Batch file", NodeIcon.Text),
        ["cmd"] = ("Windows Command Script", NodeIcon.Text),
        ["expr"] = ("Expressions", NodeIcon.Text),
        ["tune"] = ("Tune", NodeIcon.Text),
        ["ifx"] = ("Image FX", NodeIcon.Text),
        ["vdf"] = ("Steam script file", NodeIcon.Text),
    };

    public const string FolderTypeName = "Folder";
    public const string NoValue = "No";

    /// <summary>
    /// OpenIV's description for a file name. Unknown extensions read "EXT File", or "EXT Resource" for a resource entry.
    /// </summary>
    public static (string Name, NodeIcon Icon) Describe(string fileName, bool resource = false)
    {
        var ext = Path.GetExtension(fileName.AsSpan()).TrimStart('.');
        if (KnownByExtension.TryGetValue(ext, out var known))
            return known;
        // Other extensions are described once each, as the list sorts and groups by type: a folder can hold tens of
        // thousands of files of a few types.
        var described = resource ? UnknownResources : UnknownFiles;
        if (described.TryGetValue(ext, out known))
            return known;
        string label = ext.ToString().ToUpperInvariant();
        known = (resource ? $"{label} Resource" : ext.Length == 0 ? "File" : $"{label} File", NodeIcon.File);
        described.TryAdd(ext, known);
        return known;
    }

    static readonly Dictionary<string, (string Name, NodeIcon Icon)>.AlternateLookup<ReadOnlySpan<char>> KnownByExtension =
        Known.GetAlternateLookup<ReadOnlySpan<char>>();
    // Read and added to from the UI thread and from background searches.
    static readonly ConcurrentDictionary<string, (string Name, NodeIcon Icon)>.AlternateLookup<ReadOnlySpan<char>>
        UnknownFiles = new ConcurrentDictionary<string, (string Name, NodeIcon Icon)>(StringComparer.Ordinal).GetAlternateLookup<ReadOnlySpan<char>>(),
        UnknownResources = new ConcurrentDictionary<string, (string Name, NodeIcon Icon)>(StringComparer.Ordinal).GetAlternateLookup<ReadOnlySpan<char>>();

    /// <summary>
    /// A GTA VI resource's type. The game names its resource types with "z" where GTA V and RDR2 have "y" (<c>zdr</c>,
    /// <c>ztd</c>, <c>zcd</c>), so those are described as GTA V's are; types new in GTA VI are shown as resources.
    /// </summary>
    public static (string Name, NodeIcon Icon) DescribeGtaViResource(string fileName)
    {
        var ext = Path.GetExtension(fileName).TrimStart('.');
        if (ext.Length > 1 && ext[0] is 'z' or 'Z' && Known.TryGetValue("y" + ext[1..], out var known))
            return known;
        return Describe(fileName, resource: true);
    }

    /// <summary>Exact size as OpenIV's status bar shows it: "62 bytes", "793.33 KB", "3.69 MB".</summary>
    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes:N0} bytes",
        < 1024 * 1024 => $"{bytes / 1024.0:0.00} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.00} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.00} GB",
    };

    /// <summary>
    /// The file list's size column: kilobytes rounded to the nearest whole number with digit grouping ("46,355 KB").
    /// Like OpenIV, any non-empty file shows at least 1 KB.
    /// </summary>
    public static string FormatListSize(long bytes) =>
        $"{(bytes == 0 ? 0 : Math.Max(1, (long)Math.Round(bytes / 1024.0, MidpointRounding.ToEven))):N0} KB";

    /// <summary>The size column for a folder: its direct item count ("10 items", and "1 items" as OpenIV writes it).</summary>
    public static string FormatItemCount(int count) => $"{count} items";

    /// <summary>OpenIV's attribute list for an archive entry, each flag followed by a semicolon, or "No" without flags.</summary>
    /// <param name="changed">What to say of a file that isn't as the game has it.</param>
    /// <summary>What the Attributes column says of a file of GTA VI that the user or a mod changed.</summary>
    public static string ChangedText(bool byUser) => InterfaceLocalization.Text(byUser ? "Ui.Browser.Changed" : "Ui.Browser.ChangedByMod");

    public static string FormatAttributes(bool resource, int? resourceVersion, bool compressed, bool encrypted, string? changed = null)
    {
        string kind = resource
            ? resourceVersion is int version ? $"Resource [Version: {version}];" : "Resource;"
            : compressed ? "Compressed;" : "";
        string text = kind + (encrypted ? "Encrypted;" : "") + (changed == null ? "" : changed + ";");
        return text.Length == 0 ? NoValue : text;
    }
}
