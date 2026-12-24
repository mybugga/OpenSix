using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Microsoft.Win32;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Animation;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App.Tools;

/// <summary>
/// Makes a GTA VI animation by hand (<see cref="Gta6AnimationProject"/>): Jason or Lucia is posed bone by bone at the frames
/// that matter, the frames between are filled in, and the result is installed as a clip or saved as a .zcd.
/// </summary>
public partial class AnimationBuilderWindow : Window
{
    const int MostUndoSteps = 200;
    // A list of edits from outside is shown one by one, this long each, but in this time at most (milliseconds).
    const int StepTime = 180, LongestShow = 4000;
    const string TurnFormat = "0.#", MoveFormat = "0.###";
    const string ProjectFilter = "Animation project (*" + Gta6AnimationProject.Extension + ")|*" + Gta6AnimationProject.Extension;

    sealed record BoneRow(string Name)
    {
        public string Label => PoseOverlay.BoneLabel(Name);
    }

    readonly string gameFolder;
    readonly Rpf9Keys keys;
    readonly ToolJob job;
    readonly Dictionary<bool, Gta6Ped> peds = [];
    readonly LinkedList<Gta6AnimationProject> undo = [];
    readonly Stack<Gta6AnimationProject> redo = [];
    Gta6AnimationProject project = new();
    Gta6TargetSkeleton? skeleton;
    bool shownFemale;
    string? path, bone;
    bool changed, updating, showingEdits;
    // Goes up with every change, by the user or from outside: who watches the animation sees that it changed.
    int revision;
    string? changedBy;
    readonly CancellationTokenSource closed = new();
    IReadOnlyDictionary<string, Gta6PoseKey>? copiedPose;
    // The picked bone's pose when a drag of its handles started.
    Gta6PoseKey dragFrom = Gta6PoseKey.Rest;

    public AnimationBuilderWindow(string gameFolder, Rpf9Keys keys, AppSettings settings)
    {
        InitializeComponent();
        this.gameFolder = gameFolder;
        this.keys = keys;
        job = new ToolJob(this, Status, Progress, Log, LogToggle, SetBusy);
        Preview.ApplySettings(settings);
        Preview.PoseFailed += message => Status.Text = message;
        Skeleton.Attach(Preview);
        Skeleton.BonePicked += PickBone;
        Skeleton.DragStarted += StartDrag;
        Skeleton.Turned += (axis, angle) => Drag(dragFrom with { Rotation = dragFrom.Rotation * Quaternion.CreateFromAxisAngle(axis, angle) });
        Skeleton.Moved += (axis, distance) => Drag(dragFrom with { Offset = dragFrom.Offset + axis * distance });
        Timeline.FrameRequested += GoTo;
        Timeline.BonePicked += PickBone;
        Timeline.SelectionChanged += UpdateButtons;
        Timeline.KeysMoved += by => Edit(() => Timeline.Select(project.MoveKeys([.. Timeline.Selection], by)));
        Transport.Repeat = true;
        Transport.FollowsDisplay = true;
        Transport.PositionChanged += _ => ShowPose();
        Transport.PlayingChanged += _ => ShowPose();
        ShowTimeline(0);
        ShowProject();
    }

    int CurrentFrame => Math.Min(project.LastFrame, (int)Math.Round(Transport.Position * project.FramesPerSecond));
    Gta6KeyPlace Here => new(bone!, CurrentFrame);

    // ------------------------------------------------------------------ ped

    async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        Listen();
        await ShowPed();
    }

    async Task<Gta6Ped> LoadPed(bool female, CancellationToken cancellation = default)
    {
        if (!peds.TryGetValue(female, out var ped))
            peds[female] = ped = await Task.Run(() => Gta6PedAssembly.LoadDefault(gameFolder, keys, female, Gta6BoneNames.TryLoad(Gta6BoneNames.DefaultFile)), cancellation);
        return ped;
    }

    async Task ShowPed()
    {
        bool female = project.Female;
        if (skeleton != null && shownFemale == female)
            return;
        AnimationModel? model = null;
        Gta6TargetSkeleton? target = null;
        string name = female ? "Lucia" : "Jason";
        bool loaded = await job.Run($"Loading {name}", async (_, cancellation) =>
        {
            var ped = await LoadPed(female, cancellation);
            target = Gta6TargetSkeleton.From(ped.ViewSkeleton);
            model = MainViewModel.Gta6AnimationModel(ped, name, null);
        });
        if (!loaded || model == null || target == null)
            return;
        skeleton = target;
        shownFemale = female;
        Preview.ShowModel(model);
        Preview.SetMotion((elapsed, pose) => project.Pose(target.Bones, elapsed * project.FramesPerSecond, pose));
        Transport.IsEnabled = true;
        ListBones();
        if (bone == null || !target.Bones.Contains(bone))
            bone = null;
        ShowProject();
        SetBusy(false);
        Status.Text = "Pick a bone in the view or the list, go to a frame, then drag its rings. Each change sets a key at that frame.";
    }

    void ListBones()
    {
        string filter = BoneFilter.Text.Trim();
        updating = true;
        Bones.ItemsSource = skeleton?.Bones.Where(Gta6AnimationProject.IsPosable).Select(name => new BoneRow(name))
            .Where(row => row.Label.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
        updating = false;
        ShowBone();
    }

    void BoneFilter_Changed(object sender, TextChangedEventArgs e) => ListBones();

    void Bones_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!updating && Bones.SelectedItem is BoneRow row)
            PickBone(row.Name);
    }

    void PickBone(string name)
    {
        bone = name;
        ShowProject();
    }

    // ------------------------------------------------------------------ showing

    // Everything after a change of the project or the picked bone.
    void ShowProject()
    {
        updating = true;
        Write(NameBox, project.Name);
        PedBox.SelectedIndex = project.Female ? 1 : 0;
        Write(LengthBox, project.LastFrame.ToString(CultureInfo.CurrentCulture));
        Write(FpsBox, project.FramesPerSecond.ToString(CultureInfo.CurrentCulture));
        FootStepsBox.IsChecked = project.FootSteps;
        updating = false;
        Title = $"{(path == null ? project.Name : Path.GetFileNameWithoutExtension(path))}{(changed ? "*" : "")} - Animation Builder";
        Timeline.Show(project, bone);
        ShowBone();
        ShowPose();
        UpdateButtons();
    }

    void ShowBone()
    {
        updating = true;
        Bones.SelectedItem = Bones.Items.OfType<BoneRow>().FirstOrDefault(row => row.Name == bone);
        if (Bones.SelectedItem != null)
            Bones.ScrollIntoView(Bones.SelectedItem);
        updating = false;
        Skeleton.Select(bone);
    }

    void ShowPose()
    {
        float frame = (float)(Transport.Position * project.FramesPerSecond);
        Preview.ShowTime(Transport.Position);
        Timeline.ShowFrame(frame);
        if (skeleton != null)
        {
            var (rotation, position) = project.Place(skeleton, frame);
            Skeleton.SetPose(skeleton, rotation, position);
        }
        if (!Transport.IsPlaying)
            ShowFields();
    }

    void ShowFields()
    {
        bool root = bone == Gta6AnimationProject.RootBone;
        BoneFields.IsEnabled = bone != null;
        BoneTitle.Text = bone == null ? "No bone picked" : $"{PoseOverlay.BoneLabel(bone)} at frame {CurrentFrame}{(project.KeyAt(Here) == null ? "" : " (key)")}";
        MoveLabel.Visibility = MoveX.Visibility = MoveY.Visibility = MoveZ.Visibility = root ? Visibility.Visible : Visibility.Collapsed;
        var key = bone == null ? Gta6PoseKey.Rest : project.Sample(bone, CurrentFrame);
        updating = true;
        Write([TurnX, TurnY, TurnZ], Gta6AnimationProject.ToAngles(key.Rotation), TurnFormat);
        Write([MoveX, MoveY, MoveZ], key.Offset, MoveFormat);
        EaseBox.SelectedIndex = (int)key.Ease;
        EaseBox.IsEnabled = bone != null && project.KeyAt(Here) != null;
        updating = false;
    }

    // A field being typed in keeps its text when the animation is changed from outside.
    void Write(TextBox box, string text)
    {
        if (!showingEdits || !box.IsKeyboardFocused)
            box.Text = text;
    }

    void Write(TextBox[] boxes, Vector3 value, string format)
    {
        for (int i = 0; i < boxes.Length; i++)
            Write(boxes[i], Shown(value[i], format));
    }

    static string Shown(float value, string format)
    {
        string text = value.ToString(format, CultureInfo.CurrentCulture);
        // Without a minus on what rounds to zero.
        return text == "-0" ? "0" : text;
    }

    static Vector3? Read(TextBox[] boxes)
    {
        var value = Vector3.Zero;
        for (int i = 0; i < boxes.Length; i++)
        {
            if (!ReadNumber(boxes[i], out float number))
                return null;
            value[i] = number;
        }
        return value;
    }

    static bool ReadNumber(TextBox box, out float number) =>
        float.TryParse(box.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out number) && float.IsFinite(number);

    void UpdateButtons()
    {
        UndoButton.IsEnabled = undo.Count > 0;
        RedoButton.IsEnabled = redo.Count > 0;
        KeyButton.IsEnabled = bone != null;
        DeleteButton.IsEnabled = Timeline.Selection.Count > 0;
        PasteButton.IsEnabled = copiedPose != null;
    }

    void GoTo(int frame)
    {
        Transport.Pause();
        Transport.Seek(frame / (double)project.FramesPerSecond);
    }

    // ------------------------------------------------------------------ editing

    // One step of undo.
    void Edit(Action change)
    {
        Remember();
        change();
        ShowProject();
    }

    void Remember()
    {
        undo.AddLast(project.Clone());
        if (undo.Count > MostUndoSteps)
            undo.RemoveFirst();
        redo.Clear();
        NoteChange("user");
    }

    void NoteChange(string by)
    {
        changed = true;
        changedBy = by;
        revision++;
    }

    void SetPose(Gta6PoseKey key) => project.SetKey(Here, key);

    void StartDrag()
    {
        Transport.Pause();
        Remember();
        dragFrom = project.Sample(bone!, CurrentFrame);
    }

    void Drag(Gta6PoseKey key)
    {
        SetPose(key);
        NoteChange("user");
        ShowProject();
    }

    void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (undo.Last is not { } last)
            return;
        undo.RemoveLast();
        redo.Push(project);
        NoteChange("user");
        Restore(last.Value);
    }

    void Redo_Click(object sender, RoutedEventArgs e)
    {
        if (!redo.TryPop(out var next))
            return;
        undo.AddLast(project);
        NoteChange("user");
        Restore(next);
    }

    async void Restore(Gta6AnimationProject restored)
    {
        project = restored;
        ShowTimeline();
        ShowProject();
        await ShowPed();
    }

    void SetKey_Click(object sender, RoutedEventArgs e)
    {
        if (bone != null)
            Edit(() => SetPose(project.Sample(bone, CurrentFrame)));
    }

    void KeyPose_Click(object sender, RoutedEventArgs e) => Edit(() => project.PastePose(project.CopyPose(CurrentFrame), CurrentFrame));

    void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (Timeline.Selection.Count > 0)
            Edit(() => project.RemoveKeys([.. Timeline.Selection]));
    }

    void CopyPose_Click(object sender, RoutedEventArgs e)
    {
        copiedPose = project.CopyPose(CurrentFrame);
        Status.Text = $"Copied the pose at frame {CurrentFrame} ({copiedPose.Count} bones).";
        UpdateButtons();
    }

    void PastePose_Click(object sender, RoutedEventArgs e)
    {
        if (copiedPose is { } pose)
            Edit(() => project.PastePose(pose, CurrentFrame));
    }

    void ResetBone_Click(object sender, RoutedEventArgs e)
    {
        if (bone != null)
            Edit(() => SetPose(Gta6PoseKey.Rest));
    }

    void Pose_Changed(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (updating || bone == null)
            return;
        var now = project.Sample(bone, CurrentFrame);
        TextBox[] turn = [TurnX, TurnY, TurnZ], move = [MoveX, MoveY, MoveZ];
        if (Read(turn) is not { } angles || Read(move) is not { } offset)
        {
            Status.Text = "Turn and move are numbers: degrees and metres.";
            ShowFields();
            return;
        }
        // Only what was typed: the fields show rounded values.
        bool moves = move.Contains(sender);
        int axis = Array.IndexOf(moves ? move : turn, (TextBox)sender);
        if (((TextBox)sender).Text == (moves ? Shown(now.Offset[axis], MoveFormat) : Shown(Gta6AnimationProject.ToAngles(now.Rotation)[axis], TurnFormat)))
            return;
        Edit(() => SetPose(moves ? now with { Offset = offset } : now with { Rotation = Gta6AnimationProject.FromAngles(angles) }));
    }

    void Ease_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!updating && bone != null && project.KeyAt(Here) is { } key && EaseBox.SelectedIndex >= 0)
            Edit(() => SetPose(key with { Ease = (Gta6KeyEase)EaseBox.SelectedIndex }));
    }

    async void Settings_Changed(object sender, RoutedEventArgs e)
    {
        if (updating)
            return;
        var edited = project.Clone();
        int frame = CurrentFrame;
        try
        {
            edited.Name = NameBox.Text.Trim();
            edited.Female = PedBox.SelectedIndex == 1;
            edited.FootSteps = FootStepsBox.IsChecked == true;
            edited.LastFrame = int.TryParse(LengthBox.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int last) ? last : 0;
            edited.FramesPerSecond = ReadNumber(FpsBox, out float fps) ? fps : 0;
        }
        catch (ArgumentOutOfRangeException)
        {
            Status.Text = $"The last frame is 1 to {Gta6AnimationProject.MostFrames - 1}, and frames per second 1 to 240.";
            ShowProject();
            return;
        }
        if (edited.Name.Length == 0)
            edited.Name = project.Name;
        if ((edited.Name, edited.Female, edited.FootSteps, edited.LastFrame, edited.FramesPerSecond) ==
            (project.Name, project.Female, project.FootSteps, project.LastFrame, project.FramesPerSecond))
            return;
        Edit(() => project = edited);
        ShowTimeline(frame);
        await ShowPed();
    }

    void ShowTimeline(int? frame = null)
    {
        int at = Math.Min(frame ?? CurrentFrame, project.LastFrame);
        Transport.SetTimeline(project.Name, AnimationTimeline.FromKeyFrames(project.Duration, project.LastFrame + 1), at / (double)project.FramesPerSecond);
        ShowPose();
    }

    // ------------------------------------------------------------------ project files

    // False when the user wants to go on with the project they have.
    bool LeaveProject()
    {
        CommitField();
        if (!changed)
            return true;
        var answer = AppMessageBox.Show(this, $"Save the changes to {project.Name}?", "Animation Builder", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return answer == MessageBoxResult.No || answer == MessageBoxResult.Yes && SaveProject(path);
    }

    async Task Start(Gta6AnimationProject started, string? file)
    {
        Transport.Stop();
        undo.Clear();
        redo.Clear();
        project = started;
        path = file;
        NoteChange("user");
        changed = false;
        Timeline.Select([]);
        ShowTimeline(0);
        ShowProject();
        await ShowPed();
    }

    async void New_Click(object sender, RoutedEventArgs e)
    {
        if (LeaveProject())
            await Start(new Gta6AnimationProject { Female = project.Female }, null);
    }

    async void Open_Click(object sender, RoutedEventArgs e)
    {
        if (!LeaveProject())
            return;
        var dialog = new OpenFileDialog { Title = "Open an animation project", Filter = ProjectFilter };
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            await Start(Gta6AnimationProject.Load(File.ReadAllText(dialog.FileName)), dialog.FileName);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            AppMessageBox.Show(this, error.Message, "Animation Builder", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    void Save_Click(object sender, RoutedEventArgs e) => SaveProject(path);

    void SaveAs_Click(object sender, RoutedEventArgs e) => SaveProject(null);

    bool SaveProject(string? file)
    {
        CommitField();
        if (file == null)
        {
            var dialog = new SaveFileDialog { Title = "Save the animation project", FileName = project.Name + Gta6AnimationProject.Extension, Filter = ProjectFilter };
            if (dialog.ShowDialog(this) != true)
                return false;
            file = dialog.FileName;
        }
        try
        {
            WriteProject(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppMessageBox.Show(this, error.Message, "Animation Builder", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        return true;
    }

    void WriteProject(string file)
    {
        File.WriteAllText(file, project.Save());
        path = file;
        changed = false;
        ShowProject();
        Status.Text = $"Saved {Path.GetFileName(file)}.";
    }

    // ------------------------------------------------------------------ clip

    async Task<BuiltClipDictionary?> Build()
    {
        CommitField();
        if (skeleton is not { } target)
            return null;
        if (project.Keys.Count == 0)
        {
            AppMessageBox.Show(this, "The animation has no keys yet: pick a bone and turn it first.", "Animation Builder", MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }
        var made = project.Clone();
        BuiltClipDictionary? built = null;
        await job.Run($"Building {made.Name}", async (_, cancellation) =>
        {
            string dictionary = made.DictionaryName;
            var (data, flags, clip) = await Task.Run(() => Gta6AnimationImporter.Build(dictionary, made, target), cancellation);
            job.Write($"{clip.Name}: {clip.Frames} frames, {clip.Seconds:0.00} s, {clip.Mapped} bones with keys -> {dictionary}");
            built = new BuiltClipDictionary(dictionary, data, flags, [clip]);
        });
        return built;
    }

    async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (await Build() is not { } built || !ClipDictionaryOutput.ConfirmCopy(this, gameFolder))
            return;
        if (await job.Run($"Installing {built.Name}", (progress, cancellation) => ClipDictionaryOutput.Install(job, gameFolder, keys, built,
                Gta6AnimationImporter.Catalog(built.Clips, "", ""), progress, cancellation)))
            Status.Text = $"Installed. Restart the game, then find {built.Clips[0].Name} in the menu under Animations > Addons.";
    }

    async void SaveClip_Click(object sender, RoutedEventArgs e)
    {
        if (await Build() is { } built && ClipDictionaryOutput.Save(this, job, built) is { } saved)
            Status.Text = $"Saved {saved}.";
    }

    // ------------------------------------------------------------------ window

    // A field takes its text when it loses the keyboard.
    void CommitField()
    {
        if (Keyboard.FocusedElement is TextBox)
            Timeline.Focus();
    }

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (job.IsRunning || showingEdits)
            return;
        bool typing = e.OriginalSource is TextBoxBase;
        if (typing && e.Key == Key.Enter)
        {
            CommitField();
            e.Handled = true;
            return;
        }
        RoutedEventHandler? command = (Keyboard.Modifiers, e.Key) switch
        {
            (ModifierKeys.Control, Key.S) => Save_Click,
            (ModifierKeys.Control, Key.O) => Open_Click,
            _ when typing => null,
            (ModifierKeys.Control, Key.Z) => Undo_Click,
            (ModifierKeys.Control, Key.Y) or (ModifierKeys.Control | ModifierKeys.Shift, Key.Z) => Redo_Click,
            (ModifierKeys.Control, Key.C) => CopyPose_Click,
            (ModifierKeys.Control, Key.V) => PastePose_Click,
            (ModifierKeys.None, Key.K) => SetKey_Click,
            (ModifierKeys.Shift, Key.K) => KeyPose_Click,
            (ModifierKeys.None, Key.Delete) => Delete_Click,
            _ => null,
        };
        if (command == null)
        {
            Transport.HandleKey(e);
            return;
        }
        command(this, e);
        e.Handled = true;
    }

    void SetBusy(bool busy)
    {
        CancelButton.IsEnabled = busy;
        Editor.IsEnabled = !busy;
        InstallButton.IsEnabled = SaveClipButton.IsEnabled = !busy && skeleton != null;
    }

    void LogToggle_Changed(object sender, RoutedEventArgs e) => job.ShowLog();

    void Cancel_Click(object sender, RoutedEventArgs e) => job.Cancel();

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!LeaveProject())
        {
            e.Cancel = true;
            return;
        }
        closed.Cancel();
        Transport.Stop();
        job.Cancel();
    }
}
