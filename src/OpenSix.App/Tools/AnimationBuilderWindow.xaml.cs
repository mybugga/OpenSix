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
using OpenSix.Core.Mods;

namespace OpenSix.App.Tools;

/// <summary>
/// Makes a GTA VI animation by hand (<see cref="Gta6AnimationProject"/>): Jason, Lucia or several peds are posed bone by bone at
/// the frames that matter, on their own or with a vehicle, prop or wall, the frames between are filled in, and the result is
/// installed as clips or saved as a .zcd.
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
    readonly AppSettings settings;
    readonly ToolJob job;
    readonly Dictionary<bool, Gta6Ped> peds = [];
    readonly Dictionary<bool, AnimationModel> looks = [];
    readonly Dictionary<bool, Gta6TargetSkeleton> skeletons = [];
    readonly Gta6SceneModels models;
    readonly Gta6ClipLibrary clips;
    readonly Gta6SceneAssets assets;
    readonly ScenePreview scenePreview;
    readonly LinkedList<Gta6AnimationProject> undo = [];
    readonly Stack<Gta6AnimationProject> redo = [];
    Gta6AnimationProject project = new();
    // The name, length and speed the transport bar has.
    (string Name, int LastFrame, float FramesPerSecond) timed;
    string? path, bone;
    (bool Ready, string Who, string? What, string Filter) listedBones;
    bool changed, updating, showingEdits;
    // Goes up with every change, by the user or from outside: who watches the animation sees that it changed.
    int revision;
    string? changedBy;
    readonly CancellationTokenSource closed = new();
    IReadOnlyDictionary<string, Gta6PoseKey>? copiedPose;
    // The picked bone's pose when a drag of its handles started.
    Gta6PoseKey dragFrom = Gta6PoseKey.Rest;
    // Where it was in the scene then.
    Vector3 dragPoint;
    // How Jason and Lucia walk, at the animation's speed.
    (float FramesPerSecond, Func<bool, Gta6ClipPoses> Poses)? walk;

    public AnimationBuilderWindow(string gameFolder, Rpf9Keys keys, AppSettings settings)
    {
        InitializeComponent();
        this.FitOnScreen();
        this.gameFolder = gameFolder;
        this.keys = keys;
        this.settings = settings;
        models = new Gta6SceneModels(gameFolder, keys, Path.Combine(gameFolder, ModsFolder.FolderName));
        clips = new Gta6ClipLibrary(gameFolder, keys);
        effects = new Gta6ParticleLibrary(gameFolder, keys);
        assets = new Gta6SceneAssets(female => skeletons[female], models.Load, (source, female) => clips.Read(source, female, skeletons[female]), effects.Read,
            new Gta6SeatClips(models, clips, new Gta6VehicleLayouts(gameFolder, keys), female => skeletons[female]).Find);
        scenePreview = new ScenePreview(Preview, () => Scene, assets, looks);
        job = new ToolJob(this, Status, Progress, Log, LogToggle, SetBusy);
        Preview.ApplySettings(settings);
        Preview.PoseFailed += message => Status.Text = message;
        EffectsView.Attach(Preview, assets);
        EffectsView.Failed += message => Status.Text = message;
        InitializeFields();
        Skeleton.Attach(Preview);
        Skeleton.BonePicked += PickBone;
        Skeleton.DragStarted += StartDrag;
        Skeleton.Turned += Turn;
        Skeleton.Moved += Move;
        Timeline.FrameRequested += GoTo;
        Timeline.BonePicked += PickBone;
        Timeline.SelectionChanged += UpdateButtons;
        Timeline.KeysMoved += by => Edit(() => Timeline.Select(Part.MoveKeys([.. Timeline.Selection], by)));
        Transport.Repeat = true;
        Transport.FollowsDisplay = true;
        Transport.PositionChanged += _ => ShowPose();
        Transport.PlayingChanged += _ => ShowPose();
        InitializeScene();
        InitializeHands();
        InitializeCameras();
        ShowProject();
    }

    // Both peds are loaded: until then nothing can be posed.
    bool IsReady => skeletons.Count == 2;
    int CurrentFrame => Math.Min(project.LastFrame, typedAt ?? (int)Math.Round(Transport.Position * project.FramesPerSecond));
    Gta6KeyPlace Here => new(bone!, CurrentFrame);

    // ------------------------------------------------------------------ peds

    async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        Listen();
        await job.Run("Loading Jason and Lucia", async (_, cancellation) =>
        {
            foreach (bool female in new[] { false, true })
                await LoadPed(female, cancellation);
        });
        if (!IsReady)
        {
            // Nothing in it works without them, nor would another animation.
            Editor.IsEnabled = false;
            Status.Text = "Jason and Lucia were not loaded, and nothing can be posed without them. Close this window and open it again.";
            return;
        }
        Transport.IsEnabled = true;
        ShowProject();
        SetBusy(false);
        Status.Text = "Pick a bone in the view or the list, go to a frame, then drag its rings or arrows. Each change sets a key at that frame.";
    }

    async Task<Gta6Ped> LoadPed(bool female, CancellationToken cancellation = default)
    {
        if (peds.TryGetValue(female, out var loaded))
            return loaded;
        var (ped, look) = await Task.Run(() =>
        {
            var assembled = Gta6PedAssembly.LoadDefault(gameFolder, keys, female, Gta6BoneNames.TryLoad(Gta6BoneNames.DefaultFile));
            return (assembled, MainViewModel.Gta6AnimationModel(assembled, female ? "Lucia" : "Jason", null));
        }, cancellation);
        looks[female] = look;
        skeletons[female] = Gta6TargetSkeleton.From(ped);
        return peds[female] = ped;
    }

    // The picked ped's bones, the picked object's parts or what the picked camera has keys for. Listed again when another one is picked, or what it is has changed.
    void ListBones()
    {
        var part = Part;
        BoneList.Visibility = part is Gta6SceneEffect ? Visibility.Hidden : Visibility.Visible;
        bool camera = part is Gta6SceneCamera;
        var wanted = (IsReady, part.Name, part is Gta6ScenePed ped ? ped.Female ? "Lucia" : "Jason" : (part as Gta6SceneObject)?.Model, camera ? "" : BoneFilter.Text.Trim());
        if (listedBones == wanted)
            return;
        listedBones = wanted;
        var bones = IsReady ? assets.Bones(part) : [];
        bool thing = part is Gta6SceneObject;
        BonesTitle.Text = camera ? "Camera" : thing ? "Parts" : "Bones";
        BoneFilter.Visibility = camera ? Visibility.Collapsed : Visibility.Visible;
        PartsHint.Text = camera ? "Without keys it stays where you put it. Key it (K) at one frame and move it at another, and it goes from there to there."
            : bones.Contains(Gta6SceneObject.Shot) ? "Place moves the whole of it. Shots has a key for each shot: drag it on the time line, or delete it."
            : bones.Count > 1 ? "Place moves the whole of it. The others move by themselves." : "It is in one piece: only the whole of it can be moved.";
        PartsHint.Visibility = thing || camera ? Visibility.Visible : Visibility.Collapsed;
        updating = true;
        Bones.ItemsSource = bones.Select(name => new BoneRow(name)).Where(row => row.Label.Contains(wanted.Item4, StringComparison.OrdinalIgnoreCase)).ToArray();
        updating = false;
    }

    void BoneFilter_Changed(object sender, TextChangedEventArgs e)
    {
        ListBones();
        ShowBone();
    }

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
        // What was typed for something else is being taken: the window shows its own again after that.
        if (typedAt != null)
            return;
        if (project.Part(who) == null)
            PickPart(project.Peds[0].Name);
        // Jason and Lucia have not quite the same bones, and another model has other parts.
        if (IsReady && bone != null && !assets.Bones(Part).Contains(bone))
            bone = WholeOfPart;
        ListBones();
        ShowViews();
        ShowLength();
        if (IsReady)
            scenePreview.Show();
        updating = true;
        Write(NameBox, project.Name);
        Write(LengthBox, project.LastFrame.ToString(CultureInfo.CurrentCulture));
        Write(FpsBox, project.FramesPerSecond.ToString(CultureInfo.CurrentCulture));
        Write(AuthorBox, project.Author ?? "");
        FootStepsBox.IsChecked = project.FootSteps;
        PlayText.Text = project.Play.Describe();
        WalkingBox.Visibility = project.Play.Part == Gta6PlayPart.Body ? Visibility.Collapsed : Visibility.Visible;
        updating = false;
        Title = $"{(path == null ? project.Name : Path.GetFileNameWithoutExtension(path))}{(changed ? "*" : "")} - Scene Builder";
        ShowParts();
        Timeline.Show(Part, project.LastFrame, bone, project.Cuts.Count == 0 ? [] : project.Film, Part is Gta6SceneEffect effect ? PlaysFor(effect) : null);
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
    }

    void ShowPose()
    {
        float frame = (float)(Transport.Position * project.FramesPerSecond);
        Preview.ShowTime(Transport.Position);
        Timeline.ShowFrame(frame);
        if (IsReady)
        {
            ShowCameras(frame);
            ShowEffects(frame);
            ShowHandles(frame);
        }
        if (!Transport.IsPlaying)
            ShowFields();
    }

    void ShowFields()
    {
        var part = Part;
        BoneFields.Visibility = part is Gta6SceneEffect ? Visibility.Collapsed : Visibility.Visible;
        if (part is Gta6SceneEffect)
            return;
        var camera = part as Gta6SceneCamera;
        bool zooms = bone == Gta6SceneCamera.Zoom;
        string? finger = FingerIs;
        BoneFields.IsEnabled = bone != null;
        PoseFields.Visibility = IsShotPicked ? Visibility.Collapsed : Visibility.Visible;
        PoseFields.IsEnabled = ResetButton.IsEnabled = finger == null && !IsShotPicked;
        BoneTitle.Text = bone == null ? "No bone picked" : $"{PoseOverlay.BoneLabel(bone)} {(Held is { On: { } holder } ? $"on {holder} " : "")}at frame {CurrentFrame}{(finger != null ? $": {finger}" : part.KeyAt(Here) == null ? "" : " (key)")}{LookLabel}";
        TurnLabel.Text = camera == null ? "Turn X Y Z (°)" : "Tilt, lean, pan (°)";
        TurnLabel.Visibility = TurnX.Visibility = TurnY.Visibility = TurnZ.Visibility = zooms ? Visibility.Collapsed : Visibility.Visible;
        MoveLabel.Text = zooms ? "Degrees" : camera == null ? "Move X Y Z (m)" : "Place X Y Z (m)";
        MoveLabel.Visibility = MoveX.Visibility = zooms || bone == part.MovingBone || part is Gta6SceneObject ? Visibility.Visible : Visibility.Collapsed;
        MoveY.Visibility = MoveZ.Visibility = zooms ? Visibility.Collapsed : MoveX.Visibility;
        SpinButton.IsEnabled = !zooms && ResetButton.IsEnabled;
        var key = bone == null ? Gta6PoseKey.Rest : Now;
        updating = true;
        Write([TurnX, TurnY, TurnZ], ToAngles(key.Rotation), TurnFormat);
        Write([MoveX, MoveY, MoveZ], key.Offset, MoveFormat);
        EaseBox.SelectedIndex = (int)key.Ease;
        EaseBox.IsEnabled = bone != null && part.KeyAt(Here) != null;
        if (camera != null)
            ShowCameraFields(camera);
        updating = false;
    }

    // As the fields have it. A camera's turn is the one its tripod makes.
    Vector3 ToAngles(Quaternion turn) => Part is Gta6SceneCamera ? Gta6CameraView.ToAngles(turn) : Gta6AnimationProject.ToAngles(turn);

    // What is being typed into a field stays there, whatever changes meanwhile.
    void Write(TextBox box, string text)
    {
        if (inUse?.Box == box)
        {
            if (inUse.IsTyped)
                return;
            inUse = InUse(box, text);
        }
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

    static bool ReadNumber(TextBox box, out float number) =>
        float.TryParse(box.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out number) && float.IsFinite(number);

    void UpdateButtons()
    {
        UndoButton.IsEnabled = undo.Count > 0;
        RedoButton.IsEnabled = redo.Count > 0;
        KeyButton.IsEnabled = bone != null;
        DeleteButton.IsEnabled = Timeline.Selection.Count > 0;
        PasteButton.IsEnabled = copiedPose != null;
        MirrorButton.IsEnabled = Part is Gta6ScenePed;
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

    void StartDrag()
    {
        Transport.Pause();
        Remember();
        dragFrom = Now;
        dragPoint = DragPoint();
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

    void Restore(Gta6AnimationProject restored)
    {
        project = restored;
        ShowProject();
    }

    void SetKey_Click(object sender, RoutedEventArgs e)
    {
        if (Part is Gta6SceneCamera)
            Do(KeyPart with { Bone = bone });
        else if (Shaping is { } hold)
            Status.Text = $"The hand has the shape {hold.HandPose!.Name} while it holds: keys for its fingers don't show there.";
        else if (Gripping is var (weapon, until))
            Status.Text = $"The hand is round {weapon} until frame {until}, as the game has its fingers there: keys for them don't show. Give that hold a shape under Hand to have them otherwise.";
        else if (IsShotPicked)
            Shoot(1, null);
        else if (bone != null)
            Edit(() => SetPose(Now));
    }

    void KeyPose_Click(object sender, RoutedEventArgs e)
    {
        if (Part is Gta6SceneCamera)
            Do(KeyPart);
        else if (Part.Keys.Count > 0)
            Edit(() => Part.PastePose(Part.CopyPose(CurrentFrame), CurrentFrame));
    }

    void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (Timeline.Selection.Count > 0)
            Edit(() => Part.RemoveKeys([.. Timeline.Selection]));
    }

    void CopyPose_Click(object sender, RoutedEventArgs e)
    {
        copiedPose = Part.CopyPose(CurrentFrame);
        Status.Text = $"Copied the pose at frame {CurrentFrame} ({copiedPose.Count} bones).";
        UpdateButtons();
    }

    void PastePose_Click(object sender, RoutedEventArgs e)
    {
        // A ped's pose fits any ped, but no object.
        if (!IsReady || copiedPose == null)
            return;
        var bones = assets.Bones(Part);
        if (copiedPose.Where(item => bones.Contains(item.Key)).ToDictionary() is { Count: > 0 } pose)
            Edit(() => Part.PastePose(pose, CurrentFrame));
    }

    void ResetBone_Click(object sender, RoutedEventArgs e)
    {
        if (bone == null)
            return;
        if (Part is Gta6SceneCamera camera)
        {
            Edit(() => camera.SetKey(Here, camera.Rest(bone)));
            return;
        }
        // In a hand, a thing is at rest as things are held there, and a finger as it hangs.
        var rest = Held is { } hold ? Scene.Grip((Gta6SceneObject)Part, hold.On, hold.Spot)
            : Part is Gta6ScenePed ped && assets.Skeleton(ped.Female).Hanging.TryGetValue(bone, out var hangs) ? new Gta6Placement(Vector3.Zero, hangs) : Gta6Placement.None;
        Edit(() => SetPose(new Gta6PoseKey(rest.Turn, rest.Position)));
    }

    void Spin_Click(object sender, RoutedEventArgs e)
    {
        if (bone == null)
            return;
        int from = CurrentFrame < project.LastFrame ? CurrentFrame : 0, since = revision;
        string what = $"{(bone == Part.MovingBone ? Part.Name : $"{Part.Name}'s {PoseOverlay.BoneLabel(bone)}")} turns, counterclockwise when what it turns about points at you.";
        if (SpinWindow.Ask(this, what, Part.Name, bone, from, project.LastFrame) is { } spin)
            Do(spin, since);
    }

    void Pose_Changed(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (updating)
            return;
        using var typed = Typed(sender);
        if (typed == null || bone == null)
            return;
        var now = Now;
        var box = (TextBox)sender;
        TextBox[] turn = [TurnX, TurnY, TurnZ], move = [MoveX, MoveY, MoveZ];
        // Only what was typed: the fields show rounded values.
        bool moves = move.Contains(box);
        int axis = Array.IndexOf(moves ? move : turn, box);
        Vector3 angles = ToAngles(now.Rotation), offset = now.Offset;
        if (box.Text == (moves ? Shown(offset[axis], MoveFormat) : Shown(angles[axis], TurnFormat)))
            return;
        if (!ReadNumber(box, out float number))
        {
            Status.Text = "Turn and move are numbers: degrees and metres.";
            ShowFields();
            return;
        }
        if (moves)
            offset[axis] = number;
        else
            angles[axis] = number;
        if (Part is Gta6SceneCamera)
            Do(!moves ? ChangeCamera with { Turn = [angles.X, angles.Y, angles.Z] } : bone == Gta6SceneCamera.Zoom ? ChangeCamera with { Fov = offset.X } : ChangeCamera with { At = [offset.X, offset.Y, offset.Z] });
        else
            Edit(() => SetPose(moves ? now with { Offset = offset } : now with { Rotation = Gta6AnimationProject.FromAngles(angles) }));
    }

    void Ease_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!updating && bone != null && Part.KeyAt(Here) is { } key && EaseBox.SelectedIndex >= 0)
            Edit(() => Part.SetKey(Here, key with { Ease = (Gta6KeyEase)EaseBox.SelectedIndex }));
    }

    void Settings_Changed(object sender, RoutedEventArgs e)
    {
        if (updating || !IsTyped(sender))
            return;
        var edited = project.Clone();
        try
        {
            edited.Name = NameBox.Text.Trim();
            edited.Author = AuthorBox.Text.Trim() is { Length: > 0 } author ? author : null;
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
        if ((edited.Name, edited.Author, edited.FootSteps, edited.LastFrame, edited.FramesPerSecond) ==
            (project.Name, project.Author, project.FootSteps, project.LastFrame, project.FramesPerSecond))
            return;
        Edit(() => project = edited);
    }

    void PlaySettings_Click(object sender, RoutedEventArgs e)
    {
        var before = project.Play;
        if (PlaySettingsWindow.Ask(this, before) is { } play)
            Edit(() => project.Play = Merged(before, play, project.Play));
    }

    // The walk is read from the game once, before it is shown.
    async void Walking_Click(object sender, RoutedEventArgs e)
    {
        if (WalkingBox.IsChecked != true || walk != null)
            return;
        var read = Gta6Scene.Walking(assets, project.FramesPerSecond);
        if (await job.Load("Loading a walk", (_, cancellation) => Task.Run(() =>
            {
                foreach (bool female in new[] { false, true })
                    read(female);
            }, cancellation)))
            walk = (project.FramesPerSecond, read);
        else
            WalkingBox.IsChecked = false;
    }

    // What the peds do besides while the animation plays; nothing when it doesn't, to see its keys.
    Func<bool, Gta6ClipPoses>? Meanwhile
    {
        get
        {
            if (walk is not { } known || !Transport.IsPlaying || WalkingBox.IsChecked != true)
                return null;
            if (known.FramesPerSecond != project.FramesPerSecond)
                walk = known = (project.FramesPerSecond, Gta6Scene.Walking(assets, project.FramesPerSecond));
            return known.Poses;
        }
    }

    // Gives the transport bar the animation's length; it stays at its frame.
    void ShowLength()
    {
        if (timed == (project.Name, project.LastFrame, project.FramesPerSecond))
            return;
        int frame = Math.Min(project.LastFrame, (int)Math.Round(Transport.Position * timed.FramesPerSecond));
        timed = (project.Name, project.LastFrame, project.FramesPerSecond);
        Transport.SetTimeline(project.Name, AnimationTimeline.FromKeyFrames(project.Duration, project.LastFrame + 1), frame / (double)project.FramesPerSecond);
    }

    // ------------------------------------------------------------------ project files

    // False when the user wants to go on with the project they have.
    bool LeaveProject()
    {
        CommitField();
        if (!changed)
            return true;
        var answer = AppMessageBox.Show(this, $"Save the changes to {project.Name}?", "Scene Builder", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return answer == MessageBoxResult.No || answer == MessageBoxResult.Yes && SaveProject(path);
    }

    // Loads what the project's objects and effects are, then shows it.
    async Task Start(Func<Gta6AnimationProject> make, string? file)
    {
        Gta6AnimationProject? made = null;
        if (!await job.Load("Loading the animation", async (_, cancellation) => made = await Task.Run(() =>
            {
                var project = make();
                foreach (var thing in project.Objects)
                    models.Load(thing);
                foreach (var effect in project.Effects)
                    assets.Made(effect);
                new Gta6Scene(project, assets).ReadWeapons();
                return project;
            }, cancellation)) || made is not { } started)
            return;
        Transport.Stop();
        undo.Clear();
        redo.Clear();
        project = started;
        opened++;
        seen = OwnView;
        path = file;
        NoteChange("user");
        changed = false;
        Timeline.Select([]);
        PickPart(started.Peds[0].Name);
        ShowProject();
    }

    async void StartNew(Gta6SceneTemplate? template)
    {
        if (!await Finish())
            return;
        bool female = project.Peds[0].Female;
        if (!LeaveProject())
            return;
        await Start(() =>
        {
            var started = template?.Create(assets) ?? new Gta6AnimationProject();
            if (template == null)
                started.Peds[0].Female = female;
            return started;
        }, null);
    }

    async void Open_Click(object sender, RoutedEventArgs e)
    {
        if (!await Finish() || !LeaveProject())
            return;
        int left = revision;
        var dialog = new OpenFileDialog { Title = "Open an animation project", Filter = ProjectFilter };
        // An AI may have gone on with this one meanwhile.
        if (dialog.ShowDialog(this) != true || revision != left && !LeaveProject())
            return;
        await Start(() => Gta6AnimationProject.Load(File.ReadAllText(dialog.FileName)), dialog.FileName);
    }

    async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (await Finish())
            SaveProject(path);
    }

    async void SaveAs_Click(object sender, RoutedEventArgs e)
    {
        if (await Finish())
            SaveProject(null);
    }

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
            AppMessageBox.Show(this, error.Message, "Scene Builder", MessageBoxButton.OK, MessageBoxImage.Error);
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
        if (!await Finish() || !IsReady)
            return null;
        if (!project.HasKeys)
        {
            AppMessageBox.Show(this, "The animation has no keys yet: pick a bone and turn it first.", "Scene Builder", MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }
        var made = project.Clone();
        BuiltClipDictionary? built = null;
        bool finished = await job.Load($"Building {made.Name}", async (_, cancellation) =>
        {
            string dictionary = made.DictionaryName;
            built = await Task.Run(() =>
            {
                var (data, flags, clips) = Gta6AnimationImporter.Build(dictionary, made, assets);
                return new BuiltClipDictionary(dictionary, data, flags, clips, Gta6SceneFile.Write(made, assets))
                {
                    Effects = [.. made.OwnEffects.Select(effect => (Gta6ParticleInstaller.Build(gameFolder, keys, effect), effect.Label ?? effect.Name))],
                };
            }, cancellation);
            foreach (var clip in built.Clips)
                job.Write($"{clip.Name}: {clip.Frames} frames, {clip.Seconds:0.00} s, {clip.Mapped} bones with keys -> {dictionary}");
            foreach (var (effect, _) in built.Effects)
                job.WriteAll(effect.Log);
        });
        return finished ? built : null;
    }

    async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (await Build() is not { } built || !ClipDictionaryOutput.ConfirmCopy(this, gameFolder) || built.Effects.Count > 0 && !ParticleOutput.ConfirmCopy(this, gameFolder))
            return;
        bool installed = await job.Run($"Installing {built.Name}", async (progress, cancellation) =>
        {
            await ClipDictionaryOutput.Install(job, gameFolder, keys, built, Gta6AnimationImporter.Catalog(built.Clips, "", ""), progress, cancellation);
            // It is installed by now: Cancel comes too late.
            await Task.Run(() => models.NameForConsole(Path.Combine(gameFolder, ModsFolder.FolderName)));
        });
        if (installed)
            Status.Text = $"Installed. Restart the game, then find {string.Join(" and ", built.Clips.Select(clip => clip.Name))} in the menu under Animations > Addons, or type animscene {built.Name} in the console.";
    }

    async void SaveClip_Click(object sender, RoutedEventArgs e)
    {
        if (await Build() is { } built && ClipDictionaryOutput.Save(this, job, built) is { } saved)
            Status.Text = $"Saved {saved}.{(built.Effects.Count > 0 ? " The scene's own effects are not in it: a .o6mod has them, and Install brings them into the game." : "")}";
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
        if (IsDragging)
        {
            // Undo, another frame or a button that has the keyboard would take away what is dragged.
            e.Handled = true;
            return;
        }
        if (job.IsRunning || !IsReady)
            return;
        bool typing = e.OriginalSource is TextBoxBase;
        if (typing && e.Key == Key.Enter)
        {
            CommitField();
            e.Handled = true;
            return;
        }
        if (showingEdits)
            return;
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
            (ModifierKeys.None, Key.F) => GoCloser_Click,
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
        InstallButton.IsEnabled = ShareButton.IsEnabled = SaveClipButton.IsEnabled = !busy && IsReady;
    }

    void LogToggle_Changed(object sender, RoutedEventArgs e) => job.ShowLog();

    void Cancel_Click(object sender, RoutedEventArgs e) => job.Cancel();

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Window_Closing(object? sender, CancelEventArgs e)
    {
        var finished = Finish();
        if (!finished.IsCompleted)
        {
            // It closes when what was typed is loaded.
            e.Cancel = true;
            CloseWhen(finished);
            return;
        }
        if (!finished.Result || !LeaveProject())
        {
            e.Cancel = true;
            return;
        }
        closed.Cancel();
        Transport.Stop();
        job.Cancel();
    }
}
