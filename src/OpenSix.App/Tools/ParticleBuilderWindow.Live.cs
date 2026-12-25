using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App.Tools;

/// <summary>
/// The window's side of <see cref="Gta6ParticleLive"/>: an AI (or a script) works on the effect with
/// <c>opensix gta6 effect-... live</c> while the user watches and works on it too. Its edits come between the user's drags
/// and are one step of undo.
/// </summary>
public partial class ParticleBuilderWindow
{
    // A change from the command line is being shown.
    bool fromOutside;

    async void Listen()
    {
        try
        {
            await Gta6ParticleLive.Listen(request => Dispatcher.InvokeAsync(() => Answer(request)).Task.Unwrap(), closed.Token);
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

    async Task<Gta6ParticleReply> Answer(Gta6ParticleRequest request)
    {
        if (request.Command == Gta6ParticleCommand.State)
            return new Gta6ParticleReply(State());
        // The window's own work comes first, and the user lets go of what they drag.
        while (job.IsRunning || sliding)
            await Task.Delay(50, closed.Token);
        fromOutside = true;
        try
        {
            switch (request.Command)
            {
                case Gta6ParticleCommand.Edit:
                    ShowEdits(request.Edits is { Count: > 0 } edits ? edits : throw new ArgumentException("There are no edits."));
                    break;
                case Gta6ParticleCommand.Undo:
                    if (undo.Count == 0)
                        throw new InvalidOperationException("There is nothing to undo.");
                    Undo("cli");
                    break;
                case Gta6ParticleCommand.Redo:
                    if (redo.Count == 0)
                        throw new InvalidOperationException("There is nothing to redo.");
                    Redo("cli");
                    break;
                case Gta6ParticleCommand.Save:
                    WriteProject(request.File ?? path ?? throw new InvalidOperationException("The effect has no file yet: give one with --out."));
                    break;
            }
        }
        finally
        {
            fromOutside = false;
        }
        return new Gta6ParticleReply(State());
    }

    Gta6ParticleState State() => new(project.Save(), path, changed, layer, revision, changedBy);

    // All or none: a list with a mistake in it changes nothing.
    void ShowEdits(IReadOnlyList<Gta6ParticleEdit> edits)
    {
        var edited = Gta6ParticleEdit.ApplyAll(project, edits, library.Read);
        // What the user types or chooses is for the layer that is picked now.
        if (FollowBox.IsChecked == true && OwnedWindows.Count == 0 && !(Keyboard.FocusedElement is TextBox box && IsTyped(box)))
        {
            var layers = Gta6ParticleAddon.Layers(Gta6ParticleEdit.FindEffect(library.Read(edited.Dictionary), edited.Effect));
            layer = edits[^1].Layer is { } last ? Gta6ParticleEdit.FindLayer(layers, last) : null;
        }
        Edit(edited, "cli");
        foreach (var edit in edits)
            job.Write($"AI: {edit.Describe()}.");
        Status.Text = edits.Count == 1 ? $"AI: {edits[0].Describe()}." : $"AI: {edits.Count} changes.";
    }

    void CopyAiInstructions_Click(object sender, RoutedEventArgs e)
    {
        string beside = Path.Combine(AppContext.BaseDirectory, "cli", "opensix.exe");
        string command = File.Exists(beside) ? $"& \"{beside}\"" : "opensix";
        Clipboard.SetText($"""
            I have OpenSix's Particle Builder open and want to make a GTA VI particle effect together with you. You can see and
            change the effect in my window from the command line (PowerShell), and I see every change live. Start by reading:
              {command} gta6 effect-help
            then look at what is there with:
              {command} gta6 effect-show live
            Check how it looks with effect-view and look at the picture. Ask me before you install anything.
            What I want:
            """ + " ");
        Status.Text = "Copied. Paste it to an AI that can run commands on this PC, and say what you want to make.";
    }
}
