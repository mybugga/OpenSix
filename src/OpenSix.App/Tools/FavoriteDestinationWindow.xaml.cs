using System.Collections.ObjectModel;
using System.Windows;
using OpenSix.App.Services;

namespace OpenSix.App.Tools;

public partial class FavoriteDestinationWindow : Window
{
    sealed record FolderChoice(string Name, ObservableCollection<Favorite> Contents);

    readonly bool enteringName;

    internal ObservableCollection<Favorite> Destination => ((FolderChoice)FolderBox.SelectedItem).Contents;
    internal string FavoriteName => NameBox.Text.Trim();

    internal FavoriteDestinationWindow(ObservableCollection<Favorite> favorites, string? initialName, Favorite? moving = null)
    {
        InitializeComponent();
        enteringName = initialName != null;
        Title = enteringName ? "Add to favorites" : "Move favorite";
        NamePanel.Visibility = enteringName ? Visibility.Visible : Visibility.Collapsed;
        NameBox.Text = initialName ?? "";
        if (enteringName)
        {
            Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
            NameBox.TextChanged += (_, _) => Accept.IsEnabled = FavoriteName.Length > 0;
            Accept.IsEnabled = FavoriteName.Length > 0;
        }
        else
        {
            Loaded += (_, _) => FolderBox.Focus();
        }
        FolderBox.ItemsSource = new[] { new FolderChoice("Top level", favorites) }
            .Concat(Folders(favorites, "", moving)).ToArray();
        FolderBox.SelectedIndex = 0;
    }

    static IEnumerable<FolderChoice> Folders(IEnumerable<Favorite> favorites, string prefix, Favorite? excluded)
    {
        foreach (var item in favorites)
        {
            if (item == excluded || item.Children is not { } contents)
                continue;
            string name = prefix + item.Name;
            yield return new FolderChoice(name, contents);
            foreach (var nested in Folders(contents, name + " / ", excluded))
                yield return nested;
        }
    }

    void Accept_Click(object sender, RoutedEventArgs e)
    {
        if (FolderBox.SelectedItem != null && (!enteringName || FavoriteName.Length > 0))
            DialogResult = true;
    }
}
