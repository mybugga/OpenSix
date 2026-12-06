using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Data;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using Microsoft.Win32;

namespace OpenSix.App.Tools;

public partial class FileAssociationsWindow : Window
{
    sealed class Choice(ShellFileAssociations.FileType fileType, bool isRegistered)
    {
        public string Extension => fileType.Extension;
        public string Description { get; } = FileTypes.Describe("file" + fileType.Extension).Name;
        public string Group { get; } = InterfaceLocalization.Text($"Ui.Associations.{fileType.Group}");
        public string Games { get; } = string.Join(", ", fileType.Games.Select(game => GameLabel(game, fileType.ConsoleFormats)));
        public bool IsRegistered { get; set; } = isRegistered;

        static string GameLabel(GameKind game, IReadOnlyList<ShellFileAssociations.ConsoleResource> formats) => game switch
        {
            GameKind.GtaVLegacy => "GTA V Legacy",
            GameKind.GtaVEnhanced => "GTA V Enhanced",
            GameKind.GtaVConsole => formats.Count == 0 ? "GTA V (PS3, Xbox 360, PS4)" :
                $"GTA V ({string.Join(", ", formats.Select(format => ConsoleGameFolder.Label(format.Platform)).Distinct())})",
            GameKind.GtaIv => "GTA IV",
            GameKind.Eflc => "EFLC",
            GameKind.MaxPayne3 => "Max Payne 3",
            GameKind.Rdr2 => "RDR2",
            GameKind.GtaVi => "GTA VI (Xbox Series)",
            _ => throw new ArgumentOutOfRangeException(nameof(game)),
        };
    }

    readonly List<Choice> choices;

    public FileAssociationsWindow()
    {
        InitializeComponent();
        using var classes = Registry.CurrentUser.OpenSubKey(ShellFileAssociations.UserClasses);
        choices = ShellFileAssociations.FileTypes
            .Select(type => new Choice(type, classes != null && ShellFileAssociations.IsRegistered(classes, type.Extension)))
            .ToList();
        var grouped = new ListCollectionView(choices);
        grouped.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Choice.Group)));
        Associations.ItemsSource = grouped;
    }

    void Apply_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string command = ShellFileAssociations.OpenCommand();
            using var classes = Registry.CurrentUser.CreateSubKey(ShellFileAssociations.UserClasses);
            foreach (var item in choices)
                ShellFileAssociations.SetRegistered(classes, item.Extension, item.Description, item.IsRegistered, command);
            ShellFileAssociations.NotifyExplorer();
            DialogResult = true;
        }
        catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppMessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
