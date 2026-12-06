using System.IO;
using System.Windows;
using System.Windows.Input;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using Microsoft.Win32;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    const string TextFileTool = "Ui.OpenIn.Text";
    const string TextureFileTool = "Ui.OpenIn.Textures";

    static readonly Dictionary<string, string[]> looseFileTypes = new()
    {
        [TextureFileTool] = [".ytd", ".wtd", ".ctd", ".xtd", ".otd"],
        ["Ui.OpenIn.Drawables"] = [".ydr", ".ydd", ".wdr", ".wdd", ".xdr", ".xdd", ".odr", ".odd"],
        ["Ui.OpenIn.Fragments"] = [".yft", ".wft", ".oft", ".xft"],
        ["Ui.OpenIn.Collision"] = [".ybn", ".ybd", ".wbn", ".wbd", ".cbn", ".cbd", ".xbn", ".xbd"],
        ["Ui.OpenIn.Navmesh"] = [".ynv", ".wnv"],
        ["Ui.OpenIn.Audio"] = [".awc", ".ivaud", ".rage_audio_file", ".rage_sound_bank"],
        ["Ui.OpenIn.TextTables"] = [".gxt", ".gxt2", ".yldb"],
        ["Ui.OpenIn.Animation"] = [".ycd", ".wad", ".cut"],
        ["Ui.OpenIn.Particles"] = [".ypt", ".opt", ".xpt", ".wpfl"],
        [TextFileTool] = [".txt", ".xml", ".meta", ".ide", ".ipl", ".dat", ".cfg", ".ini", ".csv", ".json", ".log",
            ".tune", ".bat", ".cmd", ".sps", ".dcl", ".ymt", ".ymf", ".ymap", ".ytyp", ".yas", ".ych", ".pso",
            ".wpl", ".oxt", ".opl"],
    };

    public ICommand OpenLooseFileCommand { get; }

    IEnumerable<string> LooseToolExtensions(string tool)
    {
        if (!looseFileTypes.TryGetValue(tool, out var extensions))
            return [];

        var installation = Game;
        return extensions.Where(extension => ShellFileAssociations.Find(extension) is not { } type || installation == null ||
            (type.Games.Contains(installation.Kind) && (!installation.IsConsole ||
                type.ConsoleFormats.Any(format => format.Platform == installation.ArchivePlatform))));
    }

    bool CanOpenLooseFile(object? parameter) => !IsBusy && parameter is string tool && LooseToolExtensions(tool).Any();

    void OpenLooseFile(object? parameter)
    {
        if (IsBusy || parameter is not string tool)
            return;
        string[] extensions = LooseToolExtensions(tool).ToArray();
        if (extensions.Length == 0)
            return;

        string title = InterfaceLocalization.Text(tool);
        var filters = extensions.Select(extension =>
            $"{FileTypes.Describe("file" + extension).Name} (*{extension})|*{extension}");
        string supported = string.Join(';', extensions.Select(extension => "*" + extension));
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = $"{title} ({supported})|{supported}|" + string.Join('|', filters),
        };
        if (dialog.ShowDialog(Application.Current.MainWindow) != true)
            return;

        var file = new FileInfo(dialog.FileName);
        if (!extensions.Contains(file.Extension, StringComparer.OrdinalIgnoreCase))
        {
            StatusMessage = InterfaceLocalization.Text("Ui.OpenIn.Unsupported") + " " + file.Name;
            return;
        }

        // The viewer needs its directory for companion files and the active sessions for game-specific names.
        // Files opened this way can stay outside the visible browser tree.
        var item = FindNode(file.FullName) as DiskFileNode ??
            new DiskFileNode(file, new DiskFolderNode(file.DirectoryName!, null, archiveSession: Rdr2,
                legacySession: LegacyArchives, consoleRoot: Game is { IsConsole: true } console ? console.Folder : null));
        if (tool == TextFileTool && item.Icon == NodeIcon.Text)
            ViewAs(item, hex: false, edit: true);
        else
            Open(item, edit: tool is TextFileTool or TextureFileTool);
    }
}
