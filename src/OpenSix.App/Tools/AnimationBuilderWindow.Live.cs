using System.IO;
using System.Windows;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App.Tools;

/// <summary>
/// The window's side of <see cref="Gta6AnimationLive"/>: an AI (or a script) works on the animation with
/// <c>opensix gta6 anim-... live</c> while the user watches and works on it too. Its edits come between the user's drags,
/// show one after the other, and are one step of undo. What the user changes between them stays.
/// </summary>
public partial class AnimationBuilderWindow
{
    async void Listen()
    {
        try
        {
            await Gta6AnimationLive.Listen(request => Dispatcher.InvokeAsync(() => Answer(request)).Task.Unwrap(), closed.Token);
        }
        catch (OperationCanceledException)
        {
            // The window closed.
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            job.Write($"Commands from outside can't reach this window: {error.Message}");
        }
    }

    async Task<Gta6LiveReply> Answer(Gta6LiveRequest request)
    {
        switch (request.Command)
        {
            case Gta6LiveCommand.State:
                return new Gta6LiveReply(State());
            case Gta6LiveCommand.View:
            {
                var options = request.Picture ?? throw new ArgumentException("Say which frames to draw.");
                var shown = project.Clone();
                foreach (bool female in shown.Peds.Select(ped => ped.Female).Distinct())
                    await LoadPed(female, closed.Token);
                return new Gta6LiveReply(State(), await Task.Run(() => Gta6PosePicture.Draw(female => peds[female], models, shown, options, assets.Clips, assets.Effects), closed.Token));
            }
        }
        await UntilIdle();
        switch (request.Command)
        {
            case Gta6LiveCommand.Edit:
                await ShowEdits(request.Edits is { Count: > 0 } edits ? edits : throw new ArgumentException("There are no edits."));
                break;
            case Gta6LiveCommand.GoTo:
                int frame = request.Frame ?? CurrentFrame;
                if (frame < 0 || frame > project.LastFrame)
                    throw new ArgumentException($"The animation has frames 0 to {project.LastFrame}.");
                if (IsUserChoosing)
                    throw new InvalidOperationException("The user is typing or choosing something in the window, so it stays where it is. Try again in a moment.");
                if (request.Who != null)
                {
                    PickPart(project.Part(request.Who)?.Name ?? throw new ArgumentException($"The scene has no \"{request.Who}\"."));
                    ShowProject();
                }
                if (request.Bone != null)
                    PickBone(Gta6AnimationEdit.FindBone(Part, request.Bone, assets));
                GoTo(frame);
                break;
            case Gta6LiveCommand.Play:
                Transport.Play(1);
                break;
            case Gta6LiveCommand.Pause:
                Transport.Pause();
                break;
            case Gta6LiveCommand.Undo or Gta6LiveCommand.Redo:
                bool undoes = request.Command == Gta6LiveCommand.Undo;
                if ((undoes ? undo.Count : redo.Count) == 0)
                    throw new InvalidOperationException($"There is nothing to {(undoes ? "undo" : "redo")}.");
                (undoes ? UndoButton : RedoButton).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                changedBy = "cli";
                break;
            case Gta6LiveCommand.Save:
                WriteProject(request.File ?? path ?? throw new InvalidOperationException("The animation has no file yet: give one with --out."));
                break;
        }
        return new Gta6LiveReply(State());
    }

    Gta6LiveState State() => new(project.Save(), path, changed, CurrentFrame, Part.Name, bone, [.. Timeline.Selection], Transport.IsPlaying, revision, changedBy);

    // Waits for the window's own work and for the user to let go of what they drag.
    async Task UntilIdle()
    {
        while (job.IsRunning || showingEdits || IsDragging)
            await Task.Delay(50, closed.Token);
        if (!IsReady)
            throw new InvalidOperationException("The Scene Builder window could not load its peds; its log says why.");
    }

    async Task ShowEdits(IReadOnlyList<Gta6AnimationEdit> edits)
    {
        showingEdits = true;
        Editor.IsHitTestVisible = false;
        try
        {
            int animation = opened, pause = Math.Min(StepTime, LongestShow / edits.Count), done = 0;
            // The change that the steps go on from.
            int? known = null;
            bool remembered = false;
            var steps = new Queue<(Gta6AnimationProject Project, Gta6EditResult Result)>();
            while (done < edits.Count)
            {
                if (opened != animation)
                    throw new InvalidOperationException($"The user opened another animation: {done} of the {edits.Count} edits were made to the one before.");
                if (known != revision)
                {
                    // At first, and when the user changed something since: what is left is made to the animation as it is now.
                    (known, remembered) = (revision, false);
                    steps = new(await Steps(edits, done));
                    continue;
                }
                if (!remembered)
                    Remember();
                remembered = true;
                var (step, result) = steps.Dequeue();
                string? named = edits[done] is { Op: Gta6EditKind.Set, Who: { } name, Name: not null } ? project.Part(name)?.Name : null;
                project = step;
                // Each is a change of its own to what the user has started meanwhile.
                NoteChange("cli");
                known = revision;
                if (named != null && result.Who != null)
                    Renamed(named, result.Who);
                done++;
                Show(result);
                if (edits.Count > 1)
                    await Task.Delay(pause, closed.Token);
            }
        }
        finally
        {
            showingEdits = false;
            Editor.IsHitTestVisible = true;
        }
    }

    // The animation after each of the edits from one of them on. All or none: a list with a mistake in it changes nothing.
    async Task<IReadOnlyList<(Gta6AnimationProject Project, Gta6EditResult Result)>> Steps(IReadOnlyList<Gta6AnimationEdit> edits, int from)
    {
        var (now, left) = (project.Clone(), edits.Skip(from).ToArray());
        try
        {
            return await Task.Run(() =>
            {
                var steps = Gta6AnimationEdit.Steps(now, left, assets);
                foreach (var (step, _) in steps)
                    new Gta6Scene(step, assets).ReadWeapons();
                return steps;
            }, closed.Token);
        }
        catch (ArgumentException error) when (from > 0)
        {
            throw new ArgumentException($"{from} of the {edits.Count} edits are made. Then the user changed the animation, and what is left can't be made to it: {(error.InnerException ?? error).Message}", error);
        }
    }

    void Show(Gta6EditResult result)
    {
        // The preview takes over who and what is there before anything is posed.
        ShowProject();
        if (FollowBox.IsChecked == true && !IsUserChoosing)
        {
            if (result.Who != null && result.Who != Part.Name)
                PickPart(result.Who);
            bone = result.Bone ?? bone;
            if (result.Frame is { } frame && !Transport.IsPlaying)
                GoTo(frame);
        }
        ShowProject();
        Status.Text = $"AI: {result.Text}.";
        job.Write(Status.Text);
    }

    void CopyAiInstructions_Click(object sender, RoutedEventArgs e)
    {
        string beside = Path.Combine(AppContext.BaseDirectory, "cli", "opensix.exe");
        string command = File.Exists(beside) ? $"& \"{beside}\"" : "opensix";
        Clipboard.SetText($"""
            I have OpenSix's Scene Builder open and want to make a GTA VI animation together with you. You can see and change the
            animation in my window from the command line (PowerShell), and I see every change live. Start by reading:
              {command} gta6 anim-help
            then look at what is there with:
              {command} gta6 anim-show live
            Check your poses with anim-view and look at the pictures. Ask me before you install anything.
            What I want:
            """ + " ");
        Status.Text = "Copied. Paste it to an AI that can run commands on this PC, and say what you want to make.";
    }
}
