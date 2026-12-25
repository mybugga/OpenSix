using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App.Tools;

/// <summary>
/// What is typed into the window's fields, and changes that take their time: they are for the part, the bone and the frame they
/// were started on, and are made to the animation as it is by then, since an AI may work on it meanwhile.
/// </summary>
public partial class AnimationBuilderWindow
{
    /// <summary>A field that has the keyboard, and what it was about when it got that or was last written.</summary>
    /// <param name="Text">What it showed then: as long as it does, nothing was typed.</param>
    sealed record FieldInUse(TextBox Box, string Text, Type Kind, string Who, string? Bone, int Frame, Gta6Hold? Hold, int Revision)
    {
        public bool IsTyped => Box.Text != Text;
    }

    sealed class Ending(Action end) : IDisposable
    {
        public void Dispose() => end();
    }

    // What was typed is for what the window shows anyway.
    static readonly IDisposable AsPicked = new Ending(() => { });

    FieldInUse? inUse;
    // The frame of what is being taken from a field, while that is for something else than the window shows.
    int? typedAt;
    // The last change that was made by an edit: one that loads something may still be at it.
    Task<bool> making = Task.FromResult(true);
    bool closesLater;
    // Goes up when another animation takes this one's place: an AI's edits are for the one it knows.
    int opened;
    // Parts that got another name, each with the change it came by.
    readonly List<(string From, string To, int Revision)> renames = [];

    bool IsDragging => Skeleton.IsDragging || Timeline.IsDragging || IsCameraDragged;

    // The user is at something that is about what is picked now: another part or frame doesn't take its place meanwhile.
    bool IsUserChoosing => inUse is { IsTyped: true } || OwnedWindows.Count > 0 || Keyboard.FocusedElement is ComboBoxItem or MenuItem or System.Windows.Controls.ContextMenu or ComboBox { IsDropDownOpen: true }
        or TextBox { TemplatedParent: ComboBox { IsDropDownOpen: true } };

    void InitializeFields()
    {
        // The fields' own handlers come before these.
        Editor.AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, e) =>
        {
            if (e.OriginalSource is not TextBox box || box == BoneFilter)
                return;
            // They don't follow while it plays.
            if (Transport.IsPlaying)
                ShowFields();
            inUse = InUse(box, box.Text);
        }));
        Editor.AddHandler(Keyboard.LostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, e) =>
        {
            if (inUse?.Box == e.OriginalSource)
                inUse = null;
        }));
        // These don't take the keyboard from a field: what was typed is taken before they go on.
        foreach (UIElement other in new UIElement[] { Skeleton, Transport })
            other.PreviewMouseDown += (_, _) => CommitField();
        foreach (var panel in new[] { SettingsPanel, ScenePanel })
            panel.PreviewMouseWheel += ScrollOverLists;
    }

    // ------------------------------------------------------------------ typing

    FieldInUse InUse(TextBox box, string text) => new(box, text, Part.GetType(), Part.Name, bone, CurrentFrame, (Holds.SelectedItem as HoldRow)?.Hold, revision);

    // Whether something was typed into a field that has lost the keyboard: only then it changes anything.
    bool IsTyped(object? sender)
    {
        if (inUse is not { } field || field.Box != sender)
            return true;
        inUse = null;
        if (field.IsTyped)
            return true;
        // It was typed and taken back, and kept from showing what an AI changed meanwhile.
        if (field.Revision != revision)
            ShowProject();
        return false;
    }

    // Until it is disposed, what a field was typed for is what is picked. Null when nothing was typed, or when that is gone.
    IDisposable? Typed(object? sender)
    {
        var field = inUse;
        if (!IsTyped(sender))
            return null;
        if (field == null || field.Box != sender)
            return AsPicked;
        string of = NameNow(field.Who, field.Revision)!;
        string? gone = project.Part(of) is not { } part || part.GetType() != field.Kind ? $"{of} is no longer in the scene."
            : field.Bone != null && BoneFields.IsAncestorOf(field.Box) && !assets.Bones(part).Contains(field.Bone) ? $"{of} has no {PoseOverlay.BoneLabel(field.Bone)} any more." : null;
        if (gone != null)
        {
            ShowProject();
            Status.Text = gone;
            return null;
        }
        if ((of, field.Bone, field.Frame) == (Part.Name, bone, CurrentFrame))
            return AsPicked;
        var (name, picked) = (who, bone);
        (who, bone, typedAt) = (of, field.Bone, field.Frame);
        return new Ending(() =>
        {
            // Its name may be what was typed.
            (who, bone, typedAt) = (name == of ? who : name, picked, null);
            ShowProject();
        });
    }

    // A part has another name: it is still the one that is picked and looked through, and that something was started for.
    void Renamed(string from, string to)
    {
        renames.Add((from, to, revision));
        if (who == from)
            who = to;
        if (seen.Camera == from)
            seen = Through(to);
    }

    // What a part is called by now that had this name after an earlier change. A new name may be undone.
    string? NameNow(string? name, int since)
    {
        string? now = renames.Where(renamed => renamed.Revision > since).Aggregate(name, (at, renamed) => at == renamed.From ? renamed.To : at);
        return now != null && project.Part(now) == null ? name : now;
    }

    // ------------------------------------------------------------------ changes that take their time

    // How the game plays it as the user left that, with what an AI changed of it while they were asked.
    static Gta6PlaySettings Merged(Gta6PlaySettings before, Gta6PlaySettings asked, Gta6PlaySettings now)
    {
        static T Later<T>(T before, T asked, T now) => Equals(before, asked) ? now : asked;
        return new Gta6PlaySettings
        {
            Part = Later(before.Part, asked.Part, now.Part), Loops = Later(before.Loops, asked.Loops, now.Loops), KeepsPose = Later(before.KeepsPose, asked.KeepsPose, now.KeepsPose),
            StopsWhenMoving = Later(before.StopsWhenMoving, asked.StopsWhenMoving, now.StopsWhenMoving), Speed = Later(before.Speed, asked.Speed, now.Speed),
            BlendIn = Later(before.BlendIn, asked.BlendIn, now.BlendIn), BlendOut = Later(before.BlendOut, asked.BlendOut, now.BlendOut), Extra = Later(before.Extra, asked.Extra, now.Extra),
        };
    }

    // Takes what was typed and waits for what that loads. False when it couldn't be made, which the status says.
    async Task<bool> Finish()
    {
        if (making.IsCompleted)
            making = Task.FromResult(true);
        CommitField();
        return await making;
    }

    async void CloseWhen(Task<bool> finished)
    {
        if (closesLater)
            return;
        closesLater = true;
        bool made = await finished;
        closesLater = false;
        if (made)
            Close();
    }

    // As one step of undo. Things that would have each other in a ring can't be placed: that is said, and changes nothing.
    void ChangeHold(Gta6Hold hold, Gta6Hold other)
    {
        var (before, picked) = (project, pickedHold);
        string? problem = null;
        project = before.Clone();
        try
        {
            ReplaceHold(hold, other);
            Scene.Check();
        }
        catch (ArgumentException error)
        {
            (problem, pickedHold) = (error.Message, picked);
        }
        var edited = project;
        project = before;
        if (problem == null)
        {
            Edit(() => project = edited);
            return;
        }
        ShowProject();
        Status.Text = problem;
    }

    // ------------------------------------------------------------------ panels

    // A list that has the keyboard would go to its next entry by the wheel, and change the scene, instead of the panel being scrolled.
    static void ScrollOverLists(object sender, MouseWheelEventArgs e)
    {
        if (e.Source is not ComboBox { IsDropDownOpen: false })
            return;
        e.Handled = true;
        ((UIElement)sender).RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
    }
}
