using System.IO;
using System.Windows;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App.Tools;

/// <summary>
/// The window's side of <see cref="Gta6AnimationLive"/>: an AI (or a script) works on the animation with
/// <c>opensix gta6 anim-... live</c> while the user watches and works on it too. Its edits come between the user's drags,
/// show one after the other, and are one step of undo.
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
                var ped = await LoadPed(shown.Female, closed.Token);
                return new Gta6LiveReply(State(), await Task.Run(() => Gta6PosePicture.Draw(ped, shown, options), closed.Token));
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
                if (request.Bone != null)
                    PickBone(Gta6AnimationEdit.FindBone(skeleton!, request.Bone));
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

    Gta6LiveState State() => new(project.Save(), path, changed, CurrentFrame, bone, [.. Timeline.Selection], Transport.IsPlaying, revision, changedBy);

    // Waits for the window's own work and for the user to let go of what they drag.
    async Task UntilIdle()
    {
        while (job.IsRunning || showingEdits || Skeleton.IsDragging || Timeline.IsDragging)
            await Task.Delay(50, closed.Token);
        if (skeleton == null)
            throw new InvalidOperationException("The Animation Builder window could not load its ped; its log says why.");
    }

    async Task ShowEdits(IReadOnlyList<Gta6AnimationEdit> edits)
    {
        showingEdits = true;
        Editor.IsHitTestVisible = false;
        try
        {
            await LoadPed(project.Female, closed.Token);
            foreach (var ped in edits.Select(edit => edit.Ped).OfType<Gta6PlayerPed>().Distinct())
                await LoadPed(ped == Gta6PlayerPed.Lucia, closed.Token);
            // All or none: a list with a mistake in it changes nothing.
            Gta6AnimationEdit.ApplyAll(project, edits, SkeletonOf);
            Remember();
            changedBy = "cli";
            int pause = Math.Min(StepTime, LongestShow / edits.Count);
            foreach (var edit in edits)
            {
                Show(edit.Apply(project, SkeletonOf), edit.Op == Gta6EditKind.Set);
                if (edits.Count > 1)
                    await Task.Delay(pause, closed.Token);
            }
        }
        finally
        {
            showingEdits = false;
            Editor.IsHitTestVisible = true;
        }
        await ShowPed();
    }

    Gta6TargetSkeleton SkeletonOf(bool female) => Gta6TargetSkeleton.From(peds[female].ViewSkeleton);

    void Show(Gta6EditResult result, bool settings)
    {
        if (settings)
            ShowTimeline();
        if (FollowBox.IsChecked == true)
        {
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
            I have OpenSix's Animation Builder open and want to make a GTA VI animation together with you. You can see and change the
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
