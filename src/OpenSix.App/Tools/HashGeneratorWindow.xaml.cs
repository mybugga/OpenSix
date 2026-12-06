using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using OpenSix.App.Infrastructure;
using OpenSix.App.Services;
using OpenSix.Core.Hashing;
using Microsoft.Win32;

namespace OpenSix.App.Tools;

public partial class HashGeneratorWindow : Window
{
    readonly AppSettings settings;
    bool loading = true;

    public HashGeneratorWindow(AppSettings settings)
    {
        this.settings = settings;
        InitializeComponent();
        WindowDimensions.Apply(this, settings.HashGeneratorWidth, settings.HashGeneratorHeight);
        Algorithm.SelectedIndex = ValidIndex(Algorithm, settings.HashGeneratorAlgorithm);
        OutputFormat.SelectedIndex = ValidIndex(OutputFormat, settings.HashGeneratorOutputFormat);
        AutoGenerate.IsChecked = settings.HashGeneratorAutoGenerate;
        loading = false;
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        var bounds = RestoreBounds;
        if (e.Cancel || !IsLoaded || bounds.IsEmpty)
            return;
        settings.HashGeneratorWidth = bounds.Width;
        settings.HashGeneratorHeight = bounds.Height;
        settings.Save();
    }

    static int ValidIndex(ComboBox box, int index) => index >= 0 && index < box.Items.Count ? index : 0;

    void Generate()
    {
        if (Output == null)
            return;
        var sb = new StringBuilder();
        foreach (var line in Input.Text.Split('\n'))
        {
            var text = line.TrimEnd('\r');
            if (text.Length == 0)
            {
                sb.AppendLine();
                continue;
            }
            uint hash = Algorithm.SelectedIndex switch
            {
                1 => GtaHash.JoaatCaseSensitive(text),
                2 => GtaHash.AwcStreamId(text),
                _ => GtaHash.Joaat(text),
            };
            sb.AppendLine(OutputFormat.SelectedIndex switch
            {
                1 => hash.ToString(),
                2 => unchecked((int)hash).ToString(),
                _ => "0x" + hash.ToString("X8"),
            });
        }
        Output.Text = sb.ToString().TrimEnd('\r', '\n');
    }

    void Input_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!loading && AutoGenerate.IsChecked == true)
            Generate();
    }

    void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (loading)
            return;
        settings.HashGeneratorAlgorithm = Algorithm.SelectedIndex;
        settings.HashGeneratorOutputFormat = OutputFormat.SelectedIndex;
        settings.HashGeneratorAutoGenerate = AutoGenerate.IsChecked == true;
        settings.Save();
        if (sender != AutoGenerate || settings.HashGeneratorAutoGenerate)
            Generate();
    }

    void Generate_Click(object sender, RoutedEventArgs e) => Generate();

    void Load_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*" };
        if (dialog.ShowDialog(this) == true)
            Input.Text = File.ReadAllText(dialog.FileName);
        Generate();
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "Text files (*.txt)|*.txt", FileName = "hashes.txt" };
        if (dialog.ShowDialog(this) == true)
            File.WriteAllText(dialog.FileName, Output.Text);
    }
}
