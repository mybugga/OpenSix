using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;
using Microsoft.Win32;

namespace OpenSix.App.Viewers;

internal sealed record WadActorPreview(string Name, Drawable Model, WadActorAnimation? Binding, TextureLookup Textures,
    bool Assembled = false, string? Details = null, WadModelMotion? ModelMotion = null,
    IReadOnlyList<WadUvAnimation>? MaterialAnimations = null, string? ArchiveEntry = null)
{
    public string Summary
    {
        get
        {
            string summary = Model.Name;
            if (Binding != null)
                summary += $" · {Binding.MatchedTrackCount:N0} matched bone tracks";
            if (ModelMotion != null)
                summary += " · Model motion";
            if (MaterialAnimations is { Count: > 0 } materials)
                summary += $" · {materials.Count:N0} animated {(materials.Count == 1 ? "material" : "materials")}";
            if (Assembled)
                summary += $" · {Model.Parts.Count + 1:N0} components";
            if (Binding is { UnmatchedBlockCount: > 0 })
                summary += $" · {Binding.UnmatchedBlockCount:N0} blocks with unmatched bone tags";
            if (Binding is { UnsupportedBlockCount: > 0 })
                summary += $" · {Binding.UnsupportedBlockCount:N0} unsupported bone blocks";
            if (Binding is { NonBoneBlockCount: > 0 })
                summary += $" · {Binding.NonBoneBlockCount:N0} non-bone blocks skipped";
            return Details == null ? summary : $"{summary} · {Details}";
        }
    }
}

/// <param name="Interactive">Resolving asks the user, so the choice is never made automatically.</param>
internal sealed record WadActorChoice(string Name, string? ArchivePath, Func<Window, WadAnimation, string?, WadActorPreview?> Resolve,
    bool Interactive = false);

public partial class WadAnimationWindow
{
    Func<WadAnimation, WadActorPreview, ModelViewerWindow>? createActorViewer;
    bool hideOnClose;
    int openPlayers;

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // Opened from a player, the inspector is its clip list: closing it hides it so the player can show it again.
        if (hideOnClose && openPlayers > 0)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnClosing(e);
    }
    WadActorPreference? preferredActor;
    Action<WadActorPreference>? rememberActor;

    internal void ConfigureActorPreview(IEnumerable<BrowserNode> siblings,
        IEnumerable<WadActorChoice> actors, Func<WadAnimation, BrowserNode, WadActorPreview> resolve,
        Func<WadAnimation, WadActorPreview, ModelViewerWindow> createViewer, WadActorPreference? preferred,
        Action<WadActorPreference> remember)
    {
        createActorViewer = createViewer;
        preferredActor = preferred;
        rememberActor = remember;
        var choices = siblings.OrderBy(node => node.Name, StringComparer.OrdinalIgnoreCase)
            .Select(node => new WadActorChoice(node.Name, null, (_, animation, _) => resolve(animation, node)))
            .Concat(actors)
            .Append(new WadActorChoice("Browse for a model…", null, Browse, Interactive: true)).ToArray();
        ActorModels.ItemsSource = choices;
        ActorModels.SelectedItem = choices.FirstOrDefault(MatchesPreferredArchive) ?? choices[0];
        ActorPreviewPanel.Visibility = Visibility.Visible;
        UpdateActorSelection((Animations.SelectedItem as AnimationRow)?.Animation);

        WadActorPreview? Browse(Window owner, WadAnimation animation, string? _)
        {
            var dialog = new OpenFileDialog { Filter = "GTA IV and EFLC models (*.wdr;*.wdd;*.wft)|*.wdr;*.wdd;*.wft" };
            if (dialog.ShowDialog(owner) != true)
                return null;
            var node = new DiskFileNode(new FileInfo(dialog.FileName), new DiskFolderNode(Path.GetDirectoryName(dialog.FileName)!, null));
            return resolve(animation, node);
        }
    }

    bool MatchesPreferredArchive(WadActorChoice choice) => choice.ArchivePath != null &&
        choice.ArchivePath.Equals(preferredActor?.ArchivePath, StringComparison.OrdinalIgnoreCase);

    WadActorPreview? ResolveActor(WadActorChoice choice, Window owner, WadAnimation animation) =>
        choice.Resolve(owner, animation, MatchesPreferredArchive(choice) ? preferredActor!.EntryName : null);

    void RememberActor(WadActorChoice choice, WadActorPreview actor)
    {
        if (choice.ArchivePath == null)
            return;
        var selected = new WadActorPreference(choice.ArchivePath, actor.ArchiveEntry);
        if (selected == preferredActor)
            return;
        preferredActor = selected;
        rememberActor?.Invoke(selected);
    }

    void UpdateActorSelection(WadAnimation? animation)
    {
        PreviewActor.IsEnabled = animation is { FrameCount: > 0, Duration: > 0, Sequences.Count: > 0 };
        ActorStatus.Text = animation == null || PreviewActor.IsEnabled ? "" : "This clip has no playable actor sequences.";
    }

    void PreviewActor_Click(object sender, RoutedEventArgs e)
    {
        if (createActorViewer == null || Animations.SelectedItem is not AnimationRow clip || ActorModels.SelectedItem is not WadActorChoice choice)
            return;

        try
        {
            OpenActorViewer(choice, clip.Animation);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or OverflowException or ArgumentException)
        {
            ActorStatus.Text = $"Can't preview {choice.Name.TrimEnd('…')}: {error.Message}";
        }
    }

    /// <summary>Plays a clip on an actor in the model viewer; false when the actor has no matching bones.</summary>
    bool OpenActorViewer(WadActorChoice choice, WadAnimation animation)
    {
        if (createActorViewer == null || ResolveActor(choice, this, animation) is not { } actor)
            return false;
        RememberActor(choice, actor);
        ActorStatus.Text = actor.Summary;
        if (actor.Binding is not { MatchedTrackCount: > 0 })
            return false;
        var viewer = createActorViewer(animation, actor);
        var choices = ActorModels.Items.Cast<WadActorChoice>().ToArray();
        viewer.ConfigureWadClips(dictionary, animation);
        viewer.ConfigureClipList(() =>
        {
            Show();
            Activate();
        });
        openPlayers++;
        viewer.Closed += (_, _) =>
        {
            // An inspector that only served as the players' clip list goes with the last of them.
            if (--openPlayers == 0 && hideOnClose && !IsVisible)
            {
                hideOnClose = false;
                Close();
            }
        };
        viewer.ConfigureWadActorPicker(current =>
        {
            string? name = ChooseActor(viewer, "Change animation model", choices.Select(candidate => candidate.Name).ToArray(), choice.Name);
            if (name == null)
                return null;
            var candidate = choices.First(item => item.Name == name);
            var selected = ResolveActor(candidate, viewer, current);
            if (selected is { Binding.MatchedTrackCount: > 0 })
            {
                choice = candidate;
                ActorModels.SelectedItem = candidate;
                RememberActor(candidate, selected);
            }
            return selected;
        });
        viewer.Show();
        return true;
    }

    /// <summary>
    /// Opening a WAD plays its first playable clip straight away on the remembered actor, a model beside the dictionary or
    /// a registered player, as long as one of them fits without asking. False leaves this inspector to choose.
    /// </summary>
    internal bool TryOpenPlayer()
    {
        if (createActorViewer == null || entries.Select(row => row.Animation)
                .FirstOrDefault(animation => animation is { FrameCount: > 0, Duration: > 0, Sequences.Count: > 0 }) is not { } animation)
            return false;
        var choices = ActorModels.Items.Cast<WadActorChoice>().Where(choice => !choice.Interactive).ToArray();
        foreach (var choice in choices.Where(MatchesPreferredArchive).Concat(choices.Where(choice => !MatchesPreferredArchive(choice))))
        {
            try
            {
                if (OpenActorViewer(choice, animation))
                {
                    hideOnClose = true;
                    ActorModels.SelectedItem = choice;
                    Animations.SelectedItem = entries.FirstOrDefault(row => row.Animation == animation);
                    return true;
                }
            }
            catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or OverflowException or ArgumentException)
            {
                System.Diagnostics.Trace.WriteLine($"{choice.Name} can't play {animation.Name}. {error.Message}");
            }
        }
        return false;
    }

    internal static string? ChooseActor(Window owner, string title, IReadOnlyList<string> paths, string? current = null)
    {
        var dialog = new Window
        {
            Title = title,
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 460,
            Height = 500,
            MinWidth = 320,
            MinHeight = 260,
        };
        var filter = new TextBox { Margin = new Thickness(0, 0, 0, 8) };
        var models = new ListBox { ItemsSource = paths };
        var preview = new Button { Content = current == null ? "Preview" : "Use model", IsDefault = true, MinWidth = 88, Margin = new Thickness(8, 0, 0, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 88 };
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 8, 0, 0),
        };
        AutomationProperties.SetName(filter, current == null ? "Filter component actors" : "Filter models");
        AutomationProperties.SetName(models, current == null ? "Component actors" : "Animation models");
        actions.Children.Add(cancel);
        actions.Children.Add(preview);
        var layout = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(filter, Dock.Top);
        DockPanel.SetDock(actions, Dock.Bottom);
        layout.Children.Add(filter);
        layout.Children.Add(actions);
        layout.Children.Add(models);
        dialog.Content = layout;

        void SelectActor()
        {
            if (models.SelectedItem is string)
                dialog.DialogResult = true;
        }

        preview.Click += (_, _) => SelectActor();
        models.MouseDoubleClick += (_, _) => SelectActor();
        models.SelectionChanged += (_, _) => preview.IsEnabled = models.SelectedItem != null;
        filter.TextChanged += (_, _) =>
        {
            models.ItemsSource = paths.Where(path => path.Contains(filter.Text, StringComparison.OrdinalIgnoreCase)).ToArray();
            models.SelectedIndex = models.Items.Count == 0 ? -1 : 0;
        };
        if (current != null)
            models.SelectedItem = current;
        if (models.SelectedIndex < 0)
            models.SelectedIndex = 0;
        dialog.Loaded += (_, _) => filter.Focus();
        return dialog.ShowDialog() == true ? models.SelectedItem as string : null;
    }
}
