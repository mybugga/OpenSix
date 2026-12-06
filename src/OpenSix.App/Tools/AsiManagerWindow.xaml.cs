using System.IO;
using System.Windows;
using OpenSix.App.Services;
using OpenSix.Core.Mods;

namespace OpenSix.App.Tools;

public partial class AsiManagerWindow : Window
{
    readonly AsiManager manager;
    readonly ModsFolder mods;
    readonly AppSettings settings;

    public AsiManagerWindow(ModsFolder mods, AppSettings settings, string gameShortName = "GTA V")
    {
        InitializeComponent();
        Heading.Text = $"{gameShortName} - ASI Manager";
        PluginNote.Text = $"You need to install ASI Loader and OpenSix.asi plugin for your {gameShortName}, otherwise game will not load modified RPF archive.";
        this.mods = mods;
        this.settings = settings;
        manager = new AsiManager(mods);
        Refresh();
    }

    sealed class Panel(AsiComponent component, AsiState state)
    {
        public AsiComponent Component { get; } = component;
        public AsiState State { get; } = state;
        public string Title => Component.Title;
        public string Description => Component.Description;

        public string StateText => State switch
        {
            AsiState.Installed => "INSTALLED",
            AsiState.Disabled => "DISABLED",
            AsiState.UpdateRequired => "UPDATE REQUIRED",
            _ => "NOT INSTALLED",
        };

        public string ActionText => State switch
        {
            AsiState.Installed or AsiState.Disabled => "Uninstall",
            AsiState.UpdateRequired => "Update",
            _ => "Install",
        };

        public bool CanAct => State is AsiState.Installed or AsiState.Disabled || Component.HasPayload;

        public string Details
        {
            get
            {
                var parts = new List<string>();
                if (Component.IsPresent)
                    parts.Add($"Installed: {Component.InstalledPath}" + (Component.InstalledVersion.Length > 0 ? $" (version {Component.InstalledVersion})" : ""));
                if (Component.HasPayload && Component.OfferedVersion.Length > 0)
                    parts.Add($"Available: version {Component.OfferedVersion}");
                return string.Join("\n", parts);
            }
        }
    }

    void Refresh()
    {
        Panels.ItemsSource = manager.Components.Select(c => new Panel(c, manager.DisplayState(c))).ToList();
        OpenIvNote.Visibility = manager.IsOpenIvPluginPresent ? Visibility.Visible : Visibility.Collapsed;
        bool missing = manager.Components.Any(c => !c.HasPayload);
        PayloadNote.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
        PayloadNote.Text = $"Some plugin files are not included with this copy of OpenSix (expected in {AsiManager.PayloadFolder}). " +
                           "Build them from the plugins folder of the OpenSix source (see plugins/CMakeLists.txt) to install them from here.";
    }

    void Action_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is not Panel panel)
            return;
        var component = panel.Component;
        bool uninstall = panel.State is AsiState.Installed or AsiState.Disabled;
        try
        {
            if (uninstall)
                component.Uninstall();
            else
                component.Install();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppMessageBox.Show(this, (uninstall ? "Uninstalling failed.\n\n" : "Installing failed.\n\n") + ex.Message,
                "ASI Manager", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        Refresh();
        if (!uninstall && component == manager.ModsPlugin && component.IsPresent && !mods.Exists)
            OfferModsFolder();
    }

    /// <summary>After installing the mods plugin: offer to create the "mods" folder and pick the editing notification settings.</summary>
    void OfferModsFolder()
    {
        if (CreateModsFolderWindow.Ask(this) is not { } choice)
            return;
        try
        {
            Directory.CreateDirectory(mods.Root);
            settings.EditingOutOfModsFolderNotification = choice.Notify;
            settings.AllowEditModeOnlyInModsFolder = choice.Notify && choice.OnlyInMods;
            settings.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppMessageBox.Show(this, "Unable to create the \"mods\" folder.\n\n" + ex.Message, "ASI Manager", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();
}
