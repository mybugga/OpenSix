using System.IO;
using System.Windows;
using System.Windows.Media;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;
using OpenSix.Core.Mods;

namespace OpenSix.App.Tools;

/// <summary>Application preferences. Every change is saved at once.</summary>
public partial class OptionsWindow : Window
{
    sealed record GameChoice(string Label, string Folder, GameKind? Kind = null, Rpf7Platform? Platform = null);

    readonly AppSettings settings;
    readonly List<GameInstallation> installations;
    bool loading = true;

    public GameInstallation? SelectedGame { get; private set; }

    public OptionsWindow(AppSettings settings, ModsFolder? mods, bool modsPage, GameInstallation? game = null)
    {
        InitializeComponent();
        this.settings = settings;
        InterfaceLanguage.ItemsSource = LanguageItems();
        InterfaceLanguage.SelectedValue = InterfaceLocalization.AvailableLanguage(settings.InterfaceLanguage);
        InterfaceLanguage.SelectionChanged += (_, _) => ApplyInterfaceLanguage();
        installations = GameInstallations.Detect(settings);
        SelectedGame = game;
        GameTab.Visibility = game == null ? Visibility.Collapsed : Visibility.Visible;
        UpdateGameChoices();
        ShowSelectGame.IsChecked = settings.ShowGameSelectOnStartup;
        WorkMode.SelectedIndex = settings.StartInEditMode ? 0 : 1;
        TextureExport.SelectedValue = Enum.IsDefined(settings.DefaultTextureExportFormat)
            ? settings.DefaultTextureExportFormat : TextureImageFormat.Dds;
        OtdImageFormat.SelectedValue = Enum.IsDefined(settings.OpenFormatsTextureExportFormat)
            ? settings.OpenFormatsTextureExportFormat : TextureImageFormat.Dds;
        AlwaysOpenAfterRebuild.IsChecked = settings.AlwaysOpenArchiveAfterRebuild;
        ClearFilterOnArchiveOpen.IsChecked = settings.ClearFilterOnArchiveOpen;
        RestoreLastSession.IsChecked = settings.RestoreLastSession;
        ConfirmExit.IsChecked = settings.ConfirmExit;
        CloseArchivesWhenLaunchingGame.IsChecked = settings.CloseArchivesWhenLaunchingGame;
        MinimizeWhenLaunchingGame.IsChecked = settings.MinimizeWhenLaunchingGame;
        CheckForUpdatesOnStartup.IsChecked = settings.CheckForUpdatesOnStartup;
        CheckForUpdatesOnStartup.IsEnabled = ReleaseUpdates.FeedAddress != null;
        if (!CheckForUpdatesOnStartup.IsEnabled)
            CheckForUpdatesOnStartup.SetResourceReference(FrameworkElement.ToolTipProperty, "Ui.Options.NoReleaseFeed");
        InstallUpdatesAutomatically.IsChecked = settings.InstallUpdatesAutomatically;
        InstallUpdatesAutomatically.IsEnabled = ReleaseUpdates.CanInstall;
        if (!InstallUpdatesAutomatically.IsEnabled)
            InstallUpdatesAutomatically.SetResourceReference(FrameworkElement.ToolTipProperty,
                ReleaseUpdates.HasSignedFeed ? "Ui.Options.UpdatesNeedSetup" : "Ui.Options.SignedUpdateFeedRequired");
        AlwaysOpenExtendedItemMenu.IsChecked = settings.AlwaysOpenExtendedItemMenu;
        UseAlternateFolderDrop.IsChecked = settings.UseAlternateFolderDrop;
        DeleteConfirmation.IsChecked = settings.DisplayDeleteConfirmationDialog;
        RecycleBin.IsChecked = settings.UseRecycleBinForRealFiles;
        KeepEncryption.IsChecked = settings.KeepGameEncryption;
        PackageInstallConfirmation.IsChecked = settings.PackageInstallerShowConfirmDialog;
        KeepOtdTexturesBesideDescriptor.IsChecked = settings.KeepOtdTexturesBesideDescriptor;
        ProtectMeshesByDefault.IsChecked = settings.ProtectMeshesOnImport;
        Appearance.SelectedValue = Enum.IsDefined(settings.Appearance) ? settings.Appearance : AppAppearance.Dark;
        Appearance.SelectionChanged += (_, _) => ApplyAppearance();
        EditorColors.SelectedValue = Enum.IsDefined(settings.TextEditorColors) ? settings.TextEditorColors : TextEditorColors.Application;
        EditorColors.SelectionChanged += (_, _) => ApplyEditorColors();
        AudioPlaybackMode.SelectedValue = Enum.IsDefined(settings.AudioPlaybackMode) ? settings.AudioPlaybackMode : AwcPlaybackMode.Stereo;
        AudioPlaybackMode.SelectionChanged += (_, _) => ApplyAudioPlaybackMode();
        ShowMultichannelNote();
        InitializeModelViewerOptions();
        ScriptDecompilerPath.Text = settings.ScriptDecompilerPath ?? "";
        SaveScriptsAsDecompiledCode.IsChecked = settings.SaveScriptsAsDecompiledCode;
        UpdateScriptDecompilerStatus();
        ScriptDecompilerPath.TextChanged += (_, _) => ApplyScriptDecompilerPath();

        // As in OpenIV the mods page is always listed; its settings stay unavailable until a mods plugin is installed.
        if (mods == null)
        {
            NotifyOutsideMods.IsEnabled = OnlyInMods.IsEnabled = false;
            NotifyOutsideMods.IsChecked = settings.EditingOutOfModsFolderNotification;
            OnlyInMods.IsChecked = settings.AllowEditModeOnlyInModsFolder;
        }
        else
        {
            // GTA VI's "edit only in mods" doesn't wait for its plugin (the copy is offered with it, installing it then).
            bool plugin = mods.IsPluginInstalled || mods.LoadedByRunner;
            ModsNote.Visibility = plugin ? Visibility.Collapsed : Visibility.Visible;
            if (mods.LoadedByRunner)
            {
                Gta6EditTargetPanel.Visibility = Visibility.Visible;
                Gta6EditTarget.SelectedValue = Enum.IsDefined(settings.Gta6EditTarget) ? settings.Gta6EditTarget : Services.Gta6EditTarget.Ask;
                Gta6EditTarget.SelectionChanged += (_, _) => Save();
            }
            NotifyOutsideMods.IsChecked = settings.EditingOutOfModsFolderNotification;
            OnlyInMods.IsChecked = settings.AllowEditModeOnlyInModsFolder;
            NotifyOutsideMods.IsEnabled = plugin;
            OnlyInMods.IsEnabled = plugin && settings.EditingOutOfModsFolderNotification;
            if (modsPage)
                Tabs.SelectedItem = ModsTab;
        }

        foreach (var box in new[] { ShowSelectGame, AlwaysOpenAfterRebuild, ClearFilterOnArchiveOpen,
            RestoreLastSession, ConfirmExit, CloseArchivesWhenLaunchingGame, MinimizeWhenLaunchingGame, CheckForUpdatesOnStartup,
            InstallUpdatesAutomatically, DeleteConfirmation, RecycleBin,
            KeepEncryption, NotifyOutsideMods, OnlyInMods, PackageInstallConfirmation,
            AlwaysOpenExtendedItemMenu, UseAlternateFolderDrop, KeepOtdTexturesBesideDescriptor, ProtectMeshesByDefault,
            SaveScriptsAsDecompiledCode })
        {
            box.Checked += (_, _) => Save();
            box.Unchecked += (_, _) => Save();
        }
        WorkMode.SelectionChanged += (_, _) => Save();
        TextureExport.SelectionChanged += (_, _) => Save();
        OtdImageFormat.SelectionChanged += (_, _) => Save();
        DefaultGame.SelectionChanged += (_, _) => Save();
        loading = false;
    }

    void Save()
    {
        if (loading)
            return;
        settings.ShowGameSelectOnStartup = ShowSelectGame.IsChecked == true;
        if (DefaultGame.SelectedItem is GameChoice choice)
        {
            settings.DefaultGameFolder = choice.Folder.Length == 0 ? null : choice.Folder;
            settings.DefaultGameKind = choice.Kind;
            settings.DefaultGamePlatform = choice.Platform;
        }
        settings.StartInEditMode = WorkMode.SelectedIndex == 0;
        if (TextureExport.SelectedValue is TextureImageFormat format)
            settings.DefaultTextureExportFormat = format;
        if (OtdImageFormat.SelectedValue is TextureImageFormat otdFormat)
            settings.OpenFormatsTextureExportFormat = otdFormat;
        settings.AlwaysOpenArchiveAfterRebuild = AlwaysOpenAfterRebuild.IsChecked == true;
        settings.ClearFilterOnArchiveOpen = ClearFilterOnArchiveOpen.IsChecked == true;
        settings.RestoreLastSession = RestoreLastSession.IsChecked == true;
        if (!settings.RestoreLastSession)
            settings.LastSession = null;
        settings.ConfirmExit = ConfirmExit.IsChecked == true;
        settings.CloseArchivesWhenLaunchingGame = CloseArchivesWhenLaunchingGame.IsChecked == true;
        settings.MinimizeWhenLaunchingGame = MinimizeWhenLaunchingGame.IsChecked == true;
        settings.CheckForUpdatesOnStartup = CheckForUpdatesOnStartup.IsChecked == true;
        settings.InstallUpdatesAutomatically = InstallUpdatesAutomatically.IsChecked == true;
        settings.AlwaysOpenExtendedItemMenu = AlwaysOpenExtendedItemMenu.IsChecked == true;
        settings.UseAlternateFolderDrop = UseAlternateFolderDrop.IsChecked == true;
        settings.DisplayDeleteConfirmationDialog = DeleteConfirmation.IsChecked == true;
        settings.UseRecycleBinForRealFiles = RecycleBin.IsChecked == true;
        settings.KeepGameEncryption = KeepEncryption.IsChecked == true;
        settings.PackageInstallerShowConfirmDialog = PackageInstallConfirmation.IsChecked == true;
        settings.KeepOtdTexturesBesideDescriptor = KeepOtdTexturesBesideDescriptor.IsChecked == true;
        settings.ProtectMeshesOnImport = ProtectMeshesByDefault.IsChecked == true;
        settings.SaveScriptsAsDecompiledCode = SaveScriptsAsDecompiledCode.IsChecked == true;
        if (ModsTab.Visibility == Visibility.Visible)
        {
            settings.EditingOutOfModsFolderNotification = NotifyOutsideMods.IsChecked == true;
            OnlyInMods.IsEnabled = NotifyOutsideMods.IsEnabled && settings.EditingOutOfModsFolderNotification;
            settings.AllowEditModeOnlyInModsFolder = OnlyInMods.IsChecked == true;
            if (Gta6EditTargetPanel.Visibility == Visibility.Visible && Gta6EditTarget.SelectedValue is Services.Gta6EditTarget target)
                settings.Gta6EditTarget = target;
        }
        settings.Save();
    }

    void ChangeGameFolder_Click(object sender, RoutedEventArgs e)
    {
        if (GameInstallations.Browse(this, SelectedGame?.Folder,
                preferredKind: SelectedGame?.Kind ?? GameKind.Unknown, preferredPlatform: SelectedGame?.ArchivePlatform) is not { } game ||
            (game.Kind == SelectedGame?.Kind && game.ArchivePlatform == SelectedGame?.ArchivePlatform &&
             game.Folder.Equals(SelectedGame?.Folder, StringComparison.OrdinalIgnoreCase)))
            return;
        string? current = CurrentGameFolder.Text.Length > 0 ? CurrentGameFolder.Text : SelectedGame?.Folder;
        SelectedGame = game;
        UpdateGameChoices();
        GameChangeNote.Visibility = Visibility.Visible;
        // OpenIV's "Current directory:" names the folder OpenSix is using until Options closes.
        CurrentGameFolder.Text = current ?? "";
        CurrentGamePanel.Visibility = string.IsNullOrEmpty(current) ? Visibility.Collapsed : Visibility.Visible;
    }

    void UpdateGameChoices()
    {
        if (SelectedGame is { } game)
        {
            string shortTitle = GameInstallations.ShortTitle(game.Kind) is { Length: > 0 } name ? name : game.Title;
            GameTitle.Text = string.Format(InterfaceLocalization.Text("Ui.Options.GameDirectory"), shortTitle);
            GameExecutableNote.Text = string.Format(InterfaceLocalization.Text("Ui.Options.ExecutableNote"),
                game.IsConsole ? Path.GetFileName(game.SetupFile) : game.Executable);
            GameFolder.Text = game.Folder;
            if (GameInstallations.Find(installations, game.Folder, game.Kind, game.ArchivePlatform) == null)
                installations.Add(game);
        }
        var choices = installations.Select(game =>
        {
            // OpenIV lists "Grand Theft Auto V - Windows"; the folder tells apart two copies of the same game.
            string title = $"{game.Title} - {game.Platform}";
            bool duplicate = installations.Count(other => other.Kind == game.Kind && other.ArchivePlatform == game.ArchivePlatform) > 1;
            return new GameChoice(duplicate ? $"{title} ({game.Folder})" : title, game.Folder, game.Kind, game.ArchivePlatform);
        }).ToList();
        choices.Insert(0, new GameChoice(InterfaceLocalization.Text("Ui.Options.LastGame"), ""));
        var selected = choices.FirstOrDefault(choice =>
            string.Equals(choice.Folder, settings.DefaultGameFolder ?? "", StringComparison.OrdinalIgnoreCase) &&
            (settings.DefaultGameKind is null or GameKind.Unknown || choice.Kind == settings.DefaultGameKind) &&
            (settings.DefaultGamePlatform == null || choice.Platform == settings.DefaultGamePlatform));
        if (selected == null && settings.DefaultGameFolder is { Length: > 0 } folder)
        {
            selected = new GameChoice(string.Format(InterfaceLocalization.Text("Ui.Options.UnavailableGame"), folder), folder,
                settings.DefaultGameKind, settings.DefaultGamePlatform);
            choices.Add(selected);
        }
        bool wasLoading = loading;
        loading = true;
        DefaultGame.ItemsSource = choices;
        DefaultGame.SelectedItem = selected ?? choices[0];
        loading = wasLoading;
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void ApplyAppearance()
    {
        if (Appearance.SelectedValue is not AppAppearance appearance || settings.Appearance == appearance)
            return;
        if (Application.Current is App app)
            app.ApplyAppearance(appearance);
        settings.Appearance = appearance;
        settings.Save();
        foreach (var editor in Application.Current.Windows.OfType<TextViewerWindow>())
            editor.ApplyColorScheme();
    }

    void FileAssociations_Click(object sender, RoutedEventArgs e) => new FileAssociationsWindow { Owner = this }.ShowDialog();

    void ApplyScriptDecompilerPath()
    {
        if (loading)
            return;
        string path = ScriptDecompilerPath.Text.Trim();
        settings.ScriptDecompilerPath = path.Length == 0 ? null : path;
        settings.Save();
        UpdateScriptDecompilerStatus();
    }

    /// <summary>Says which GTA V Script Decompiler "Decompile script" runs, or that the feature is unavailable without one.</summary>
    void UpdateScriptDecompilerStatus()
    {
        bool configured = !string.IsNullOrWhiteSpace(ScriptDecompilerPath.Text);
        string? executable = configured ? ScriptDecompiler.Resolve(ScriptDecompilerPath.Text) : ScriptDecompiler.Detect();
        ScriptDecompilerStatus.Text = executable == null
            ? InterfaceLocalization.Text("Ui.Options.ScriptDecompilerMissing")
            : string.Format(InterfaceLocalization.Text(configured ? "Ui.Options.ScriptDecompilerFound" : "Ui.Options.ScriptDecompilerDetected"),
                executable);
    }

    void BrowseScriptDecompiler_Click(object sender, RoutedEventArgs e)
    {
        string? current = settings.FindScriptDecompiler();
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = InterfaceLocalization.Text("Ui.Options.ScriptDecompilerChoose"),
            Filter = $"{ScriptDecompiler.ExecutableName}|{ScriptDecompiler.ExecutableName}|*.exe|*.exe",
            InitialDirectory = current == null ? "" : Path.GetDirectoryName(current) ?? "",
        };
        if (dialog.ShowDialog(this) == true)
            ScriptDecompilerPath.Text = dialog.FileName;
    }

    /// <summary>A language tile: OpenIV's flag over the native name, grouped as Actual or Outdated.</summary>
    sealed record LanguageItem(string Code, string NativeName, ImageSource? Flag, string Group);

    static System.ComponentModel.ICollectionView LanguageItems()
    {
        var flags = new ResourceDictionary { Source = new Uri("pack://application:,,,/Themes/Flags.xaml") };
        var items = InterfaceLocalization.Languages.Select(choice => new LanguageItem(choice.Code, choice.NativeName,
            flags[$"Flag.{choice.Code}"] as ImageSource,
            InterfaceLocalization.IsComplete(choice.Code) ? "Actual languages" : "Outdated languages")).ToList();
        var view = new System.Windows.Data.ListCollectionView(items);
        view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(LanguageItem.Group)));
        return view;
    }

    void ApplyInterfaceLanguage()
    {
        if (loading || InterfaceLanguage.SelectedValue is not string language)
            return;
        settings.InterfaceLanguage = language;
        InterfaceLocalization.Apply(Application.Current, language);
        loading = true;
        try { UpdateGameChoices(); }
        finally { loading = false; }
        settings.Save();
    }

    void ApplyEditorColors()
    {
        if (loading || EditorColors.SelectedValue is not TextEditorColors colors)
            return;
        settings.TextEditorColors = colors;
        settings.Save();
        foreach (var editor in Application.Current.Windows.OfType<TextViewerWindow>())
            editor.ApplyColorScheme();
    }

    /// <summary>As OpenIV, the surround sound note shows only while multichannel playback is chosen.</summary>
    void ShowMultichannelNote() => MultichannelNote.Visibility =
        AudioPlaybackMode.SelectedValue is AwcPlaybackMode.Multichannel ? Visibility.Visible : Visibility.Collapsed;

    void ApplyAudioPlaybackMode()
    {
        ShowMultichannelNote();
        if (loading || AudioPlaybackMode.SelectedValue is not AwcPlaybackMode mode)
            return;
        settings.AudioPlaybackMode = mode;
        settings.Save();
        foreach (var viewer in Application.Current.Windows.OfType<AudioViewerWindow>())
            viewer.ApplyPlaybackOptions();
    }

    void InitializeModelViewerOptions()
    {
        ModelCameraLayout.SelectedValue = settings.ModelCameraLayout == CameraKeyboardLayout.Azerty
            ? CameraKeyboardLayout.Azerty : CameraKeyboardLayout.Qwerty;
        ModelAntialiasing.IsChecked = settings.ModelAntialiasing;
        RenderBackground.SelectedIndex = settings.UseCustomModelBackground ? 1 : 0;
        ModelBackgroundColor.Text = settings.ModelBackgroundColor;
        UpdateModelViewerOptions();
        ModelCameraLayout.SelectionChanged += (_, _) => UpdateModelViewerOptions();
        ModelAntialiasing.Checked += (_, _) => UpdateModelViewerOptions();
        ModelAntialiasing.Unchecked += (_, _) => UpdateModelViewerOptions();
        RenderBackground.SelectionChanged += (_, _) => UpdateModelViewerOptions();
        ModelBackgroundColor.TextChanged += (_, _) => UpdateModelViewerOptions();
    }

    void UpdateModelViewerOptions()
    {
        var cameraLayout = (CameraKeyboardLayout?)ModelCameraLayout.SelectedValue ?? CameraKeyboardLayout.Qwerty;
        bool antialiasing = ModelAntialiasing.IsChecked == true;
        bool custom = RenderBackground.SelectedIndex == 1;
        CustomBackgroundPanel.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        bool validColor = ModelViewerWindow.TryParseRgbColor(ModelBackgroundColor.Text, out Color color);
        ModelBackgroundError.Visibility = custom && !validColor ? Visibility.Visible : Visibility.Collapsed;
        if (validColor)
            ModelBackgroundSwatch.Background = new SolidColorBrush(color);

        string background = validColor ? $"#{color.R:X2}{color.G:X2}{color.B:X2}" : settings.ModelBackgroundColor;
        if (loading || (settings.ModelCameraLayout == cameraLayout && settings.ModelAntialiasing == antialiasing &&
            settings.UseCustomModelBackground == custom &&
            settings.ModelBackgroundColor == background))
            return;

        settings.ModelCameraLayout = cameraLayout;
        settings.ModelAntialiasing = antialiasing;
        settings.UseCustomModelBackground = custom;
        settings.ModelBackgroundColor = background;
        settings.Save();
        foreach (var viewer in Application.Current.Windows.OfType<ModelViewerWindow>())
            viewer.ApplyViewportSettings(settings);
        foreach (var viewer in Application.Current.Windows.OfType<SpatialViewerWindow>())
            viewer.ApplyViewportSettings(settings);
    }
}
