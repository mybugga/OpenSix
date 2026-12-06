using System.IO;

namespace OpenSix.App.Tools;

/// <summary>
/// The kinds of file the search can be limited to, beyond OpenIV's files-and-folders and audio-track searches. Each
/// lists the extensions of every supported game: GTA IV and Max Payne 3 (<c>w</c>), GTA V and RDR2 on PC (<c>y</c>),
/// Xbox 360 (<c>x</c>), PS3 (<c>c</c>), PS4 (<c>o</c>) and GTA VI (<c>z</c>), so one category covers whichever game is
/// searched.
/// </summary>
public sealed class SearchCategory
{
    readonly HashSet<string> extensions;

    SearchCategory(string key, IEnumerable<string> extensions)
    {
        Key = key;
        this.extensions = new(extensions, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The localization key of the category's caption.</summary>
    public string Key { get; }

    public bool Contains(string fileName) => extensions.Contains(Path.GetExtension(fileName).TrimStart('.'));

    const string Platforms = "wyxcoz";

    /// <summary>The resource extension on every platform: "dr" gives wdr, ydr, xdr, cdr, odr and zdr.</summary>
    static IEnumerable<string> Resource(params string[] suffixes) =>
        suffixes.SelectMany(suffix => Platforms.Select(platform => platform + suffix));

    public static IReadOnlyList<SearchCategory> All { get; } =
    [
        // GTA VI's vertex streams, face identities and face-engine graphs, and its ray-tracing BVHs, belong to models.
        new("Ui.Search.Models", [.. Resource("dr", "dd", "ft", "bs", "sd"), "zvert", "zfid", "ztsl", "zcg", "zcgc", "zcps", "zbdr",
            "zbdd", "zbft"]),
        new("Ui.Search.Textures", [.. Resource("td", "tx"), "ttpf", "dds"]),
        new("Ui.Search.Animations", [.. Resource("ad", "cd", "ed", "an", "fd"), "anim", "cut", "zpm", "zpmd", "zmmd", "zsm", "zsmam",
            "zjd", "zrd", "zas", "zascd"]),
        new("Ui.Search.Collisions", [.. Resource("bn", "bd", "tb"), "bnd"]),
        new("Ui.Search.Navigation", [.. Resource("nv", "nm", "nd"), "nod", "zsp", "zcov"]),
        new("Ui.Search.Maps", [.. Resource("map", "typ", "pl"), "ipl", "ide"]),
        new("Ui.Search.Metadata", [.. Resource("mt", "mf"), "meta", "pso", "psin", "zkit", "xml"]),
        new("Ui.Search.Scripts", [.. Resource("sc"), "sc", "sco", "zscript"]),
        new("Ui.Search.AudioFiles", ["awc", "wav", "rage_sound_bank", "rage_audio_file", .. Enumerable.Range(4, 322).Select(n => $"dat{n}")]),
        new("Ui.Search.Videos", ["bik", "bk2", "wmv", "mp4"]),
        new("Ui.Search.TextTables", [.. Resource("st", "ldb"), "gxt", "gxt2", "zldbmt"]),
        new("Ui.Search.Particles", [.. Resource("pt", "pfl")]),
        new("Ui.Search.Archives", ["rpf", "img"]),
    ];
}
