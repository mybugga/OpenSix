using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using OpenSix.App.Services;
using OpenSix.Core.Archives.Rpf7;

namespace OpenSix.App;

public partial class GameSelectWindow : Window
{
    sealed record GameChoice(string Title, string PlatformName, GameKind Kind, Rpf7Platform Platform, GameInstallation? Installation)
    {
        public string? Folder => Installation?.Folder;
        /// <summary>The installation folder, or the prompt to choose one when the platform is not set up.</summary>
        public string Hint => Folder ?? InterfaceLocalization.Text("Ui.Game.Browse");
    }

    /// <summary>One picker row: a game and the platforms it can be opened for, in OpenIV's order.</summary>
    sealed record GameRow(string Title, string Picture, IReadOnlyList<GameChoice> Platforms)
    {
        public Uri PictureUri => GamePicture(Picture);
    }

    static Uri GamePicture(string picture) => new($"pack://application:,,,/OpenSix.App;component/Assets/Games/{picture}.png", UriKind.Absolute);

    /// <summary>A Recent entry: a game with its folder, or a folder or archive with its full path.</summary>
    sealed record RecentRow(RecentLocation Location, string Name, ImageSource? Icon, bool Exists)
    {
        /// <summary>The path shortened in the middle, so the drive and the innermost folders stay visible.</summary>
        public string ShownPath => CompactPath(Location.Path, 46);
        public string Hint => Exists ? Location.Path
            : string.Format(CultureInfo.CurrentUICulture, InterfaceLocalization.Text("Ui.Game.RecentMissing"), Location.Path);
        public override string ToString() => Name;
    }

    /// <summary>
    /// OpenIV's game rows, alphabetical by title, with GTA V's editions and consoles together. Unlike OpenIV, Episodes from
    /// Liberty City shares GTA IV's row: it runs on the same engine and formats, and the Complete Edition installs both together.
    /// </summary>
    static readonly (string Title, string Picture, (GameKind Kind, Rpf7Platform Platform, string Name)[] Platforms)[] Rows =
    [
        ("Grand Theft Auto IV", "iv", [(GameKind.GtaIv, Rpf7Platform.Pc, "Windows"), (GameKind.Eflc, Rpf7Platform.Pc, "Episodes from Liberty City")]),
        ("Grand Theft Auto V", "five", [(GameKind.GtaVLegacy, Rpf7Platform.Pc, "Windows"), (GameKind.GtaVEnhanced, Rpf7Platform.Pc, "Enhanced"),
            (GameKind.GtaVConsole, Rpf7Platform.Xbox360, "Xbox 360"), (GameKind.GtaVConsole, Rpf7Platform.PlayStation3, "PS3"),
            (GameKind.GtaVConsole, Rpf7Platform.PlayStation4, "PS4")]),
        ("Grand Theft Auto VI", "gta6", [(GameKind.GtaVi, Rpf7Platform.Pc, "Xbox Series")]),
        ("Max Payne 3", "mp3", [(GameKind.MaxPayne3, Rpf7Platform.Pc, "Windows")]),
        ("Red Dead Redemption 2", "rdr2", [(GameKind.Rdr2, Rpf7Platform.Pc, "Windows")]),
    ];

    readonly AppSettings settings;
    readonly bool welcome;
    readonly GameKind requiredKind;
    readonly Rpf7Platform? requiredPlatform;
    readonly IReadOnlyList<GameKind>? compatibleGames;
    readonly string? browseFolder;
    readonly IReadOnlyList<GameInstallation> installs;
    readonly GameInstallation? preferred;

    public GameInstallation? Selected { get; private set; }

    /// <summary>A folder or archive to open with <see cref="Selected"/>, chosen with Open folder or from the Recent list.</summary>
    public string? OpenTarget { get; private set; }

    public GameSelectWindow(IReadOnlyList<GameInstallation> installs, GameInstallation? preferred, AppSettings settings,
        bool welcome = false, GameKind requiredKind = GameKind.Unknown, Rpf7Platform? requiredPlatform = null,
        IReadOnlyList<GameKind>? compatibleGames = null)
    {
        InitializeComponent();
        this.settings = settings;
        this.welcome = welcome;
        this.requiredKind = requiredKind;
        this.requiredPlatform = requiredPlatform;
        this.compatibleGames = compatibleGames;
        this.preferred = preferred;
        browseFolder = preferred?.Folder ?? settings.SavedGameFolder(requiredKind, requiredPlatform) ?? settings.LastGameFolder;
        var choices = preferred == null || GameInstallations.Find(installs, preferred.Folder, preferred.Kind, preferred.ArchivePlatform) != null
            ? installs : [preferred, .. installs];
        bool Allows(GameKind kind, Rpf7Platform platform) =>
            (requiredKind == GameKind.Unknown || kind == requiredKind) && (requiredPlatform == null || platform == requiredPlatform) &&
            (compatibleGames == null || compatibleGames.Contains(kind));
        // The preferred installation wins when a platform has several, as the picker opens the one shown in Options.
        var installed = choices.Where(game => Allows(game.Kind, game.ArchivePlatform))
            .OrderBy(game => game.Kind != preferred?.Kind || game.ArchivePlatform != preferred?.ArchivePlatform ||
                !game.Folder.Equals(preferred?.Folder, StringComparison.OrdinalIgnoreCase))
            .ToList();
        Games.ItemsSource = Rows.Select(row => new GameRow(row.Title, row.Picture, row.Platforms
                .Where(platform => Allows(platform.Kind, platform.Platform))
                .Select(platform => new GameChoice(row.Title, platform.Name, platform.Kind, platform.Platform,
                    installed.FirstOrDefault(game => game.Kind == platform.Kind && game.ArchivePlatform == platform.Platform)))
                .ToList()))
            .Where(row => row.Platforms.Count > 0)
            .ToArray();
        this.installs = installed;
        // Opening a folder or a recent entry picks its own game, so it is offered only when the picker is not limited to
        // the games a startup target needs.
        if (requiredKind == GameKind.Unknown && requiredPlatform == null && compatibleGames == null)
            ShowRecent();
        else
            OpenFolderLink.Visibility = Visibility.Collapsed;
        var version = ReleaseUpdates.CurrentVersion;
        VersionLabel.Text = $"Version {version.Major}.{version.Minor}";
        if (welcome)
        {
            SetResourceReference(TitleProperty, "Ui.Game.Welcome");
            WelcomeLanguage.ItemsSource = InterfaceLocalization.Languages;
            WelcomeLanguage.SelectedValue = InterfaceLocalization.AvailableLanguage(settings.InterfaceLanguage);
            WelcomeSettings.Visibility = Visibility.Visible;
        }
    }

    void Choose(GameInstallation game, bool remember)
    {
        try
        {
            using var setupFile = File.Open(game.SetupFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            SetupStatus.Text = string.Format(CultureInfo.CurrentUICulture, InterfaceLocalization.Text("Ui.Game.SetupAccess"), game.Folder);
            SetupStatus.Visibility = Visibility.Visible;
            return;
        }
        if (welcome && WelcomeLanguage.SelectedValue is string language)
            settings.InterfaceLanguage = language;
        if (remember)
            settings.RememberGameFolder(game);
        Selected = game;
        settings.Save();
        DialogResult = true;
    }

    void Game_Click(object sender, RoutedEventArgs e)
    {
        var choice = (GameChoice)((FrameworkElement)sender).Tag;
        if (choice.Installation is { } installed)
            Choose(installed, remember: false);
        else
            Browse(settings.SavedGameFolder(choice.Kind, choice.Platform) ?? browseFolder, choice.Kind, choice.Platform);
    }

    void Browse(string? folder, GameKind kind, Rpf7Platform? platform)
    {
        if (GameInstallations.Browse(this, folder, kind, platform, compatibleGames: compatibleGames) is { } game)
            Choose(game, remember: true);
    }

    void ShowRecent()
    {
        var rows = (settings.RecentLocations ?? []).Select(RecentEntry).OfType<RecentRow>().ToArray();
        if ((preferred ?? installs.FirstOrDefault()) is { } fallback)
            OpenFolderLink.ToolTip = string.Format(CultureInfo.CurrentUICulture, InterfaceLocalization.Text("Ui.Game.OpenFolderHint"),
                GameTitle(fallback.Kind, fallback.ArchivePlatform));
        if (rows.Length == 0)
            return;
        Recent.ItemsSource = rows;
        RecentPanel.Visibility = Visibility.Visible;
        Width += RecentPanel.Width + RecentPanel.Margin.Right;
    }

    RecentRow? RecentEntry(RecentLocation location)
    {
        if (string.IsNullOrWhiteSpace(location.Path))
            return null;
        if (location.Kind == RecentLocationKind.Game)
        {
            var row = Rows.FirstOrDefault(candidate => candidate.Platforms.Any(platform => platform.Kind == location.Game &&
                platform.Platform == location.Platform));
            if (row.Title == null)
                return null;
            return new RecentRow(location, GameTitle(location.Game, location.Platform), new BitmapImage(GamePicture(row.Picture)),
                Directory.Exists(location.Path));
        }
        bool folder = location.Kind == RecentLocationKind.Folder;
        string name = Path.GetFileName(location.Path) is { Length: > 0 } file ? file : location.Path;
        return new RecentRow(location, name, TryFindResource(folder ? "FileIcon.Folder" : "FileIcon.Archive") as ImageSource,
            folder ? Directory.Exists(location.Path) : File.Exists(location.Path));
    }

    static string CompactPath(string path, int length)
    {
        if (path.Length <= length)
            return path;
        string root = Path.GetPathRoot(path) ?? "";
        var parts = path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        string tail = parts[^1];
        for (int i = parts.Length - 2; i >= 0 && root.Length + parts[i].Length + tail.Length + 3 <= length; i--)
            tail = parts[i] + Path.DirectorySeparatorChar + tail;
        return $"{root}…{Path.DirectorySeparatorChar}{tail}";
    }

    /// <summary>The game's picker row title and platform, such as "Grand Theft Auto V - Enhanced".</summary>
    static string GameTitle(GameKind kind, Rpf7Platform platform) =>
        Rows.SelectMany(row => row.Platforms.Select(entry => (row.Title, entry)))
            .Where(item => item.entry.Kind == kind && item.entry.Platform == platform)
            .Select(item => $"{item.Title} - {item.entry.Name}").FirstOrDefault() ?? kind.ToString();

    void Recent_Click(object sender, RoutedEventArgs e)
    {
        var location = ((RecentRow)((FrameworkElement)sender).Tag).Location;
        var game = installs.FirstOrDefault(candidate => candidate.Kind == location.Game &&
            candidate.ArchivePlatform == location.Platform &&
            (location.Kind != RecentLocationKind.Game || candidate.Folder.Equals(location.Path, StringComparison.OrdinalIgnoreCase)));
        if (location.Kind == RecentLocationKind.Game)
        {
            // A game whose folder is no longer detected or saved is set up again from its folder.
            if ((game ?? GameInstallations.TryCreate(location.Path, location.Game, location.Platform)) is { } listed)
                Choose(listed, remember: game == null);
            else
                Browse(location.Path, location.Game, location.Platform);
            return;
        }
        // A folder or archive reopens with the game it was opened with, when that game is still set up.
        OpenWithGame(location.Path, game ?? installs.FirstOrDefault(candidate => candidate.Kind == location.Game &&
            candidate.ArchivePlatform == location.Platform));
    }

    void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = InterfaceLocalization.Text("Ui.Game.OpenFolderTitle") };
        if (settings.RecentLocations?.FirstOrDefault(item => item.Kind == RecentLocationKind.Folder &&
            Directory.Exists(item.Path)) is { } last)
            dialog.InitialDirectory = last.Path;
        if (dialog.ShowDialog(this) == true)
            OpenWithGame(dialog.FolderName, null);
    }

    /// <summary>
    /// Opens a folder or archive with the given game; otherwise with the game installed at that path or that its files
    /// belong to, as a path on the command line, falling back to the game the picker shows first.
    /// </summary>
    void OpenWithGame(string path, GameInstallation? game)
    {
        game ??= StartupGameTarget.Select(path, preferred, installs).Installation ?? preferred ?? installs.FirstOrDefault();
        if (game == null)
        {
            SetupStatus.Text = InterfaceLocalization.Text("Ui.Game.OpenNeedsGame");
            SetupStatus.Visibility = Visibility.Visible;
            return;
        }
        OpenTarget = path;
        Choose(game, remember: false);
        if (Selected == null)
            OpenTarget = null;
    }

    void WelcomeLanguage_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (WelcomeLanguage.SelectedValue is string language)
            InterfaceLocalization.Apply(Application.Current, language);
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        if (welcome && Selected == null)
            InterfaceLocalization.Apply(Application.Current, settings.InterfaceLanguage);
    }
}
