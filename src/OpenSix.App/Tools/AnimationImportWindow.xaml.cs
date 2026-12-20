using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using OpenSix.App.Services;
using OpenSix.Core.Animation;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Mods;
using OpenSix.Core.Tools;

namespace OpenSix.App.Tools;

/// <summary>
/// Imports animations from outside files onto Jason or Lucia as one GTA VI clip dictionary (<see cref="Gta6AnimationImporter"/>,
/// the same as <c>opensix gta6 import-anim</c>): builds it, plays each clip on the ped, then installs it into the mods folder
/// (the in-game menu lists its clips under Animations › Addons) or saves the .zcd.
/// </summary>
public partial class AnimationImportWindow : Window
{
    readonly string gameFolder;
    readonly Rpf9Keys keys;
    readonly AppSettings settings;
    readonly ToolJob job;
    readonly Dictionary<bool, Gta6Ped> peds = [];
    Built? built;

    sealed record Built(string Dictionary, byte[] Data, ulong Flags, IReadOnlyList<Gta6ImportedClip> Clips, Gta6ClipDictionary Clip, bool Female);

    public AnimationImportWindow(string gameFolder, Rpf9Keys keys, AppSettings settings)
    {
        InitializeComponent();
        this.gameFolder = gameFolder;
        this.keys = keys;
        this.settings = settings;
        job = new ToolJob(this, Status, Progress, Log, LogToggle, SetBusy);
        Preview.ApplySettings(settings);
        Preview.PoseFailed += message => PreviewStatus.Text = message;
        Transport.PositionChanged += time => Preview.ShowTime(time);
        Transport.Repeat = true;
        Transport.FollowsDisplay = true;
        ModsBox.Text = Path.Combine(gameFolder, ModsFolder.FolderName);
        foreach (string found in BlenderRunner.Find())
            BlenderBox.Items.Add(found);
        BlenderBox.Text = BlenderRunner.Resolve(settings.BlenderPath) ?? BlenderRunner.Find().FirstOrDefault() ?? "";
        GtavBox.Text = settings.SavedGameFolder(GameKind.GtaVLegacy, null)
            ?? GameInstallations.Detect(settings).FirstOrDefault(game => game.Kind == GameKind.GtaVLegacy)?.Folder ?? "";
    }

    // ------------------------------------------------------------------ files

    void AddPaths(IEnumerable<string> paths)
    {
        var supported = Gta6AnimationImporter.Inputs(paths);
        foreach (string file in supported.Where(file => !Files.Items.Contains(file)))
            Files.Items.Add(file);
        if (supported.Count == 0)
            Status.Text = "None of those are animation files OpenSix reads.";
        else if (DictionaryBox.Text == "my_animations" && Files.Items.Count == supported.Count)
            DictionaryBox.Text = SafeName(Path.GetFileNameWithoutExtension(supported[0]));
    }

    static string SafeName(string text)
    {
        var name = new string([.. text.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_')]).Trim('_');
        return name.Length == 0 ? "my_animations" : name;
    }

    void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var extensions = string.Join(";", Gta6AnimationReaders.NativeExtensions.Concat(Gta6AnimationReaders.BlenderExtensions).Select(x => "*" + x));
        var dialog = new OpenFileDialog { Title = "Add animation files", Multiselect = true, Filter = $"Animations ({extensions})|{extensions}|All files (*.*)|*.*" };
        if (dialog.ShowDialog(this) == true)
            AddPaths(dialog.FileNames);
    }

    void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Add every animation file in a folder" };
        if (dialog.ShowDialog(this) == true)
            AddPaths([dialog.FolderName]);
    }

    void Remove_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in Files.SelectedItems.Cast<object>().ToList())
            Files.Items.Remove(item);
    }

    void Clear_Click(object sender, RoutedEventArgs e) => Files.Items.Clear();

    void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && !job.IsRunning ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && !job.IsRunning)
            AddPaths(paths);
        e.Handled = true;
    }

    void BrowseBlender_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Choose blender.exe", Filter = "Blender (blender.exe)|blender.exe" };
        if (dialog.ShowDialog(this) == true)
            BlenderBox.Text = dialog.FileName;
    }

    void BrowseGtav_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose the GTA V game folder (its ped skeleton plays .ycd clips)" };
        if (dialog.ShowDialog(this) == true)
            GtavBox.Text = dialog.FolderName;
    }

    // ------------------------------------------------------------------ build and preview

    async void Build_Click(object sender, RoutedEventArgs e)
    {
        var inputs = Files.Items.Cast<string>().ToList();
        string dictionary = DictionaryBox.Text.Trim();
        if (inputs.Count == 0 || dictionary.Length == 0)
        {
            AppMessageBox.Show(this, "Add at least one animation file and give the dictionary a name.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!float.TryParse(FpsBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float fps) || fps is <= 0 or > 240)
        {
            AppMessageBox.Show(this, "Frames per second must be a number between 1 and 240.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        bool female = PedBox.SelectedIndex == 1;
        var options = new Gta6RetargetOptions(fps, InPlaceBox.IsChecked == true, RestFramesBox.IsChecked == true);
        string? blender = BlenderBox.Text.Trim() is { Length: > 0 } path ? path : null;
        string clipPrefix = ClipPrefixBox.Text.Trim(), gtav = GtavBox.Text.Trim();
        Built? result = null;
        await job.Run($"Building {dictionary}", async (progress, cancellation) =>
        {
            progress.Report(new($"Loading {(female ? "Lucia" : "Jason")}'s skeleton", 0.1));
            var ped = await Task.Run(() => Ped(female), cancellation);
            var target = Gta6TargetSkeleton.From(ped.ViewSkeleton);
            progress.Report(new($"Retargeting {inputs.Count} file(s) onto {ped.Name}", 0.3));
            var (data, flags, clips) = await Task.Run(() => Gta6AnimationImporter.Build(dictionary, inputs, target, options, blender, clipPrefix,
                () => Gta6AnimationReaders.LoadGtavSkeleton(gtav.Length > 0 ? gtav
                    : throw new InvalidOperationException("A GTA V .ycd plays on GTA V's ped skeleton: choose the GTA V game folder."), female)), cancellation);
            foreach (var clip in clips)
            {
                job.Write($"{clip.Name}: {clip.Frames} frames, {clip.Seconds:0.00} s, {clip.Mapped} bones matched <- {clip.Source}");
                if (clip.Mapped < 12)
                    job.Write($"  few bones matched; not recognised: {string.Join(", ", clip.Unmapped.Take(16))}");
            }
            result = new Built(dictionary, data, flags, clips, Gta6ClipDictionary.Load(data, flags), female);
        });
        if (result == null)
            return;
        built = result;
        if (blender != null && settings.BlenderPath != blender)
        {
            settings.BlenderPath = blender;
            settings.Save();
        }
        ShowBuilt(result);
    }

    // Jason or Lucia, assembled once (their skeleton is what the clips are retargeted onto, and the preview poses them).
    Gta6Ped Ped(bool female)
    {
        lock (peds)
        {
            if (!peds.TryGetValue(female, out var ped))
                peds[female] = ped = Gta6PedAssembly.LoadDefault(gameFolder, keys, female, Gta6BoneNames.TryLoad(Gta6BoneNames.DefaultFile));
            return ped;
        }
    }

    void ShowBuilt(Built result)
    {
        var model = MainViewModel.Gta6AnimationModel(Ped(result.Female), result.Female ? "Lucia" : "Jason", null);
        Preview.ShowModel(model);
        PreviewPlaceholder.Visibility = Visibility.Collapsed;
        Clips.ItemsSource = result.Clips;
        Clips.SelectedIndex = result.Clips.Count > 0 ? 0 : -1;
        InstallButton.IsEnabled = SaveButton.IsEnabled = true;
        Status.Text = $"{result.Dictionary}: {result.Clips.Count} clip(s), {result.Data.Length:N0} bytes. Pick a clip to preview it, then Install to mods.";
    }

    void Clips_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        Transport.Stop();
        if (built == null || Clips.SelectedItem is not Gta6ImportedClip row || Preview.Model is not { } model)
            return;
        var clip = built.Clip.Clips.FirstOrDefault(c => c.Name == row.Name);
        if (clip == null)
        {
            Preview.SetMotion(null);
            PreviewStatus.Text = $"{row.Name} is not in the built dictionary.";
            return;
        }
        var motion = clip.DecodeMotion();
        var tracks = Gta6ClipMatch.Bind(motion, model.Skeleton);
        var fit = Gta6ClipMatch.Fit(clip, model.Skeleton);
        float duration = clip.Duration;
        Preview.SetMotion(tracks.Count == 0 ? null : (elapsed, pose) => Gta6ClipMatch.Sample(motion, tracks, Math.Clamp(elapsed, 0, duration), pose), duration);
        Transport.SetTimeline(clip.Name, AnimationTimeline.FromKeyFrames(duration, Math.Max(1, clip.FrameCount)));
        Transport.IsEnabled = tracks.Count > 0;
        PreviewStatus.Text = tracks.Count == 0
            ? $"{clip.Name} drives none of {model.Name}'s bones: its rig's bone names weren't recognised."
            : $"Playing {clip.Name} on {model.Name}: {fit.MatchedBones:N0} of {fit.AnimatedBones:N0} animated bones matched.";
        if (tracks.Count > 0)
            Transport.Play(1);
    }

    // ------------------------------------------------------------------ install and save

    async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (built is not { } result)
            return;
        string mods = ModsBox.Text, anim = Path.Combine(mods, "anim.rpf");
        if (!File.Exists(anim) && AppMessageBox.Show(this,
                $"The mods folder has no copy of anim.rpf yet. Copy the game's (about {new FileInfo(Path.Combine(gameFolder, "anim.rpf")).Length / (double)(1L << 30):N1} GB) " +
                "into it now? The game's own file stays as it is.", Title, MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;
        var catalog = Gta6AnimationImporter.Catalog(result.Clips, LabelPrefixBox.Text, ClipPrefixBox.Text.Trim());
        await job.Run($"Installing {result.Dictionary}", async (progress, cancellation) =>
        {
            if (!File.Exists(anim))
                await Task.Run(() => new ModsFolder(gameFolder).CopyToMods("anim.rpf",
                    new Progress<double>(fraction => progress.Report(new("Copying anim.rpf into the mods folder", fraction))), cancellation), cancellation);
            progress.Report(new($"Adding {result.Dictionary} to anim.rpf", 0.9));
            job.WriteAll(await Task.Run(() => Gta6AnimationImporter.Install(mods, keys, result.Dictionary, result.Data, result.Flags, catalog), cancellation));
            job.Write("Restart the game to load it.");
        });
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        if (built is not { } result)
            return;
        var dialog = new SaveFileDialog { Title = "Save the clip dictionary", FileName = result.Dictionary + ".zcd", Filter = "GTA VI clip dictionary (*.zcd)|*.zcd" };
        if (dialog.ShowDialog(this) != true)
            return;
        File.WriteAllBytes(dialog.FileName, result.Data);
        job.Write($"Wrote {dialog.FileName} ({result.Data.Length:N0} bytes, page flags {result.Flags:X16}).");
        Status.Text = $"Saved {Path.GetFileName(dialog.FileName)}.";
    }

    // ------------------------------------------------------------------ window

    void SetBusy(bool busy)
    {
        CancelButton.IsEnabled = busy;
        BuildButton.IsEnabled = Form.IsEnabled = !busy;
        InstallButton.IsEnabled = SaveButton.IsEnabled = !busy && built != null;
    }

    void LogToggle_Changed(object sender, RoutedEventArgs e) => job.ShowLog();

    void Cancel_Click(object sender, RoutedEventArgs e) => job.Cancel();

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Window_Closing(object? sender, CancelEventArgs e)
    {
        Transport.Stop();
        job.Cancel();
    }
}
