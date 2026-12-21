using System.Windows;
using System.Windows.Input;
using OpenSix.Core.Mods;

namespace OpenSix.App.Tools;

/// <summary>Asks which key opens the GTA VI plugin's in-game console (<see cref="Gta6Console"/>), or to leave it out.</summary>
public partial class ConsoleKeyWindow : Window
{
    readonly string? runnerFolder;
    string key;

    /// <summary>The key picked, or null for no console.</summary>
    public string? SelectedKey => LeaveOut.IsChecked == true ? null : key;

    public ConsoleKeyWindow(string? currentKey, bool leftOut, string? runnerFolder)
    {
        InitializeComponent();
        this.runnerFolder = runnerFolder;
        key = currentKey ?? Gta6Console.DefaultKey;
        LeaveOut.IsChecked = leftOut;
        ShowKey();
        Loaded += (_, _) => KeyBox.Focus();
    }

    void ShowKey()
    {
        KeyBox.Text = Gta6Console.Display(key);
        KeyBox.IsEnabled = LeaveOut.IsChecked != true;
        KeyNote.Text = LeaveOut.IsChecked == true
            ? "The plugin adds nothing to the game, and hooks nothing for it."
            : Gta6Console.Clash(key, runnerFolder) ?? "Esc closes it too. In the console, help lists the commands.";
    }

    void KeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var pressed = e.Key == Key.System ? e.SystemKey : e.Key;
        if (pressed is Key.Enter or Key.Escape or Key.Tab)
            return;
        e.Handled = true;
        if (Gta6Console.KeyName(KeyInterop.VirtualKeyFromKey(pressed)) is { } name)
        {
            key = name;
            ShowKey();
        }
        else
            KeyNote.Text = $"{pressed} can't open the console: use a function key, a letter, a digit, ` or a key such as Insert or Home.";
    }

    void LeaveOut_Changed(object sender, RoutedEventArgs e)
    {
        if (IsInitialized)
            ShowKey();
    }

    void Accept_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
