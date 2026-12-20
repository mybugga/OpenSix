using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using OpenSix.App.Services;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App.Tools;

/// <summary>
/// The steps that make addon sounds play in GTA VI (<see cref="Gta6AssetAddons"/>, the same as <c>opensix gta6
/// audio-bank-register</c>, <c>sound-rel-fix</c> and <c>sound-rel-order</c>): the new wave banks registered in the
/// audioconfig, and the Sounds REL that names them made playable. The banks' sounds can be played first.
/// </summary>
public partial class AddonSoundsWindow : Window
{
    readonly string gameFolder;
    readonly AppSettings settings;
    readonly ToolJob job;
    readonly ObservableCollection<Bank> banks = [];

    sealed record Bank(string Name, string File);

    public AddonSoundsWindow(string gameFolder, AppSettings settings)
    {
        InitializeComponent();
        this.gameFolder = gameFolder;
        this.settings = settings;
        job = new ToolJob(this, Status, Progress, Log, LogToggle, SetBusy);
        Banks.ItemsSource = banks;
    }

    // ------------------------------------------------------------------ banks

    void AddBanks(IEnumerable<string> files)
    {
        foreach (string file in files.Where(f => f.EndsWith(".awc", StringComparison.OrdinalIgnoreCase)))
            if (!banks.Any(bank => string.Equals(bank.File, file, StringComparison.OrdinalIgnoreCase)))
                banks.Add(new Bank(Path.GetFileNameWithoutExtension(file), file));
    }

    void AddBanks_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Add wave banks", Multiselect = true, Filter = "Wave banks (*.awc)|*.awc" };
        if (dialog.ShowDialog(this) == true)
            AddBanks(dialog.FileNames);
    }

    void RemoveBank_Click(object sender, RoutedEventArgs e)
    {
        if (Banks.SelectedItem is Bank bank)
            banks.Remove(bank);
    }

    void MoveUp_Click(object sender, RoutedEventArgs e)
    {
        if (Banks.SelectedIndex > 0)
        {
            int at = Banks.SelectedIndex;
            banks.Move(at, at - 1);
            Banks.SelectedIndex = at - 1;
        }
    }

    void Banks_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        RemoveButton.IsEnabled = PreviewButton.IsEnabled = UpButton.IsEnabled = Banks.SelectedItem != null;

    void Banks_DoubleClick(object sender, MouseButtonEventArgs e) => Preview_Click(sender, e);

    // A bank's sounds in the audio viewer, decoded as the game would (GTA VI's banks, or a GTA V one before it is converted).
    void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (Banks.SelectedItem is not Bank bank)
            return;
        try
        {
            byte[] bytes = File.ReadAllBytes(bank.File);
            var audio = Gta6Awc.IsGta6(bytes) ? Gta6Awc.Load(bytes, XmaDecoder.Find()) : AwcContainer.Load(bytes, null);
            new Viewers.AudioViewerWindow(Path.GetFileName(bank.File), audio, settings) { Owner = this }.Show();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
        {
            AppMessageBox.Show(this, $"{Path.GetFileName(bank.File)} can't be played.\n\n{error.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ------------------------------------------------------------------ files

    void BrowseInput_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is not string name || FindName(name) is not TextBox box)
            return;
        var dialog = new OpenFileDialog { Title = "Choose the file, extracted from the game with OpenSix", Filter = "All files (*.*)|*.*" };
        if (dialog.ShowDialog(this) != true)
            return;
        box.Text = dialog.FileName;
        SuggestOutput(box);
    }

    void Input_LostFocus(object sender, RoutedEventArgs e) => SuggestOutput((TextBox)sender);

    // New copies go next to the file they are made from, until the user chooses another place.
    void SuggestOutput(TextBox box)
    {
        string input = box.Text.Trim();
        if (input.Length == 0 || Path.GetDirectoryName(input) is not { Length: > 0 } folder)
            return;
        if (box == ConfigBox && RegisterOutBox.Text.Length == 0)
            RegisterOutBox.Text = Path.Combine(folder, "registered");
        if (box == SoundsBox && SoundsOutBox.Text.Length == 0)
            SoundsOutBox.Text = Path.Combine(folder, "fixed", Path.GetFileName(input));
    }

    void BrowseRegisterOut_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose where the registered copies go" };
        if (dialog.ShowDialog(this) == true)
            RegisterOutBox.Text = dialog.FolderName;
    }

    void BrowseSoundsOut_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Title = "Write the playable Sounds REL to", FileName = Path.GetFileName(SoundsBox.Text), Filter = "Sounds REL (*.rel)|*.rel|All files (*.*)|*.*" };
        if (dialog.ShowDialog(this) == true)
            SoundsOutBox.Text = dialog.FileName;
    }

    void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && !job.IsRunning ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && !job.IsRunning)
            AddBanks(paths);
        e.Handled = true;
    }

    // ------------------------------------------------------------------ steps

    async void Register_Click(object sender, RoutedEventArgs e)
    {
        string config = ConfigBox.Text.Trim(), names = NamesBox.Text.Trim(), folder = RegisterOutBox.Text.Trim(), pack = PackBox.Text.Trim(), like = LikeBox.Text.Trim();
        if (banks.Count == 0 || config.Length == 0 || names.Length == 0 || folder.Length == 0)
        {
            AppMessageBox.Show(this, "Add the wave banks, choose the audioconfig and bank names files, and where the new copies go.", Title,
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        string outConfig = Path.Combine(folder, Path.GetFileName(config)), outNames = Path.Combine(folder, Path.GetFileName(names));
        if (File.Exists(outConfig) || File.Exists(outNames))
        {
            AppMessageBox.Show(this, $"{folder} already has copies of those files. Choose an empty folder.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var list = banks.Select(bank => (bank.Name, bank.File)).ToList();
        await job.Run("Registering the banks", async (_, cancellation) =>
        {
            Directory.CreateDirectory(folder);
            job.WriteAll(await Task.Run(() => Gta6AssetAddons.RegisterAudioBanks(config, names, outConfig, outNames, pack, like, list), cancellation));
            job.Write($"Wrote {outConfig} and {outNames}.");
        });
    }

    async void Fix_Click(object sender, RoutedEventArgs e)
    {
        string input = SoundsBox.Text.Trim(), output = SoundsOutBox.Text.Trim(), pack = PackBox.Text.Trim();
        if (input.Length == 0 || output.Length == 0)
        {
            AppMessageBox.Show(this, "Choose the Sounds REL and where the playable copy goes.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (File.Exists(output))
        {
            AppMessageBox.Show(this, $"{output} already exists. Choose another name.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var bankNames = banks.Select(bank => $"{pack}\\{bank.Name}").ToList();
        string category = CategoryBox.Text.Trim() is { Length: > 0 } c ? c : "frontend_game";
        string? module = ModuleBox.Text.Trim() is { Length: > 0 } m ? m : null;
        await job.Run("Making the sounds playable", async (_, cancellation) =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            job.WriteAll(await Task.Run(() => Gta6AssetAddons.FixSoundModule(input, output, gameFolder, module, bankNames, category), cancellation));
            job.Write($"Wrote {output}.");
        });
    }

    async void Check_Click(object sender, RoutedEventArgs e)
    {
        string input = SoundsBox.Text.Trim();
        if (input.Length == 0)
        {
            AppMessageBox.Show(this, "Choose the Sounds REL to check.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        bool inOrder = false;
        await job.Run("Checking the order", async (_, cancellation) =>
        {
            var (log, ordered) = await Task.Run(() => Gta6AssetAddons.OrderSoundModule(input, null), cancellation);
            job.WriteAll(log);
            inOrder = ordered;
        });
        Status.Text = inOrder ? $"{Path.GetFileName(input)} is in the order the game looks names up in."
            : $"{Path.GetFileName(input)} is out of order: Make playable writes a fixed copy.";
    }

    // ------------------------------------------------------------------ window

    void SetBusy(bool busy)
    {
        CancelButton.IsEnabled = busy;
        Form.IsEnabled = !busy;
    }

    void LogToggle_Changed(object sender, RoutedEventArgs e) => job.ShowLog();

    void Cancel_Click(object sender, RoutedEventArgs e) => job.Cancel();

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Window_Closing(object? sender, CancelEventArgs e) => job.Cancel();
}
