using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App.Tools;

/// <summary>
/// Shows a port as it goes: each step of each model as the porter tells of it, one after the other. The steps stay to be
/// looked at again; choosing an earlier one stops following the port, choosing the last one follows it again.
/// </summary>
public partial class PortPreview : UserControl
{
    const int MostWaiting = 12;
    const long MostKept = 512L << 20;
    /// <summary>The most triangles that glide from one step to the next: all vertices are set anew for each picture.</summary>
    const int MostBlended = 100_000;
    /// <summary>A shorter way isn't marked as moved, in metres.</summary>
    const float LeastMarked = 0.001f;
    static readonly TimeSpan ShortestShown = TimeSpan.FromMilliseconds(250), LongestShown = TimeSpan.FromMilliseconds(900),
        BlendLength = TimeSpan.FromMilliseconds(500), FadeLength = TimeSpan.FromMilliseconds(200);

    /// <summary>A model of the port and what is known of its steps so far.</summary>
    sealed class Thing(string name)
    {
        public ObservableCollection<Step> Steps { get; } = [];

        public override string ToString() => name;
    }

    sealed record Step(Thing Of, Gta6PortStage Stage, string Name)
    {
        public override string ToString() => Name;
    }

    readonly ObservableCollection<Thing> things = [];
    readonly List<Step> waiting = [];
    readonly Dictionary<Gta6PortLook, TextureLookup> textures = new(ReferenceEqualityComparer.Instance);
    Step? shown;
    // Counts the ports and what was shown, so that what is late is left.
    int port, turn;
    // The colour and the level (0 the finest that turns smoothly) last chosen.
    int look, level;
    bool following = true, playing, choosing;

    public PortPreview()
    {
        InitializeComponent();
        Things.ItemsSource = things;
    }

    /// <summary>Gives the text of a key, with its numbers.</summary>
    internal Func<string, object[], string> Say { get; set; } = (key, _) => key;

    /// <summary>Raised when a port tells of its first step.</summary>
    public event Action? Started;

    internal void ApplySettings(AppSettings settings, bool alphaShows)
    {
        View.ApplySettings(settings);
        View.AlphaShows = alphaShows;
    }

    /// <summary>Forgets the last port. Gives what the new one tells of its steps, from any thread.</summary>
    internal Action<Gta6PortStage> Begin()
    {
        int current = ++port;
        turn++;
        things.Clear();
        waiting.Clear();
        lock (textures)
            textures.Clear();
        shown = null;
        following = true;
        look = level = 0;
        Steps.ItemsSource = null;
        Levels.Visibility = Looks.Visibility = Visibility.Collapsed;
        Caption.Text = "";
        View.Clear();
        return stage => Dispatcher.BeginInvoke(() =>
        {
            if (current == port)
                Add(stage);
        });
    }

    void Add(Gta6PortStage stage)
    {
        if (things.LastOrDefault() is not { } thing || thing.Steps[0].Stage.Thing != stage.Thing || stage.Step == Gta6PortStep.Read)
        {
            thing = new Thing(stage.Thing);
            if (things.Count == 0)
                Started?.Invoke();
        }
        var step = new Step(thing, stage, Say($"Step.{stage.Step}", []));
        thing.Steps.Add(step);
        if (thing.Steps.Count == 1)
            things.Add(thing);
        Drop();
        if (!following)
            return;
        waiting.Add(step);
        // The port is far ahead: steps in between are left out, never a finished model.
        if (waiting.Count > MostWaiting && waiting.Find(other => other.Stage.Step != Gta6PortStep.Finished) is { } skipped)
            waiting.Remove(skipped);
        if (!playing)
            Play();
    }

    async void Play()
    {
        playing = true;
        while (waiting.Count > 0)
        {
            var step = waiting[0];
            waiting.RemoveAt(0);
            var clock = Stopwatch.StartNew();
            await Show(step, live: true);
            var length = LongestShown * (1 - (double)Math.Min(waiting.Count, MostWaiting) / MostWaiting);
            if ((length < ShortestShown ? ShortestShown : length) - clock.Elapsed is { Ticks: > 0 } rest)
                await Task.Delay(rest);
        }
        playing = false;
    }

    // Lets go of the first models when the steps take much memory.
    void Drop()
    {
        while (things.Count > 1 && things.SelectMany(thing => thing.Steps).Sum(SizeOf) > MostKept && things.FirstOrDefault(thing => thing != shown?.Of) is { } first
            && first != things[^1])
        {
            things.Remove(first);
            waiting.RemoveAll(step => step.Of == first);
            lock (textures)
                foreach (var gone in first.Steps.SelectMany(step => step.Stage.Looks))
                    textures.Remove(gone);
        }
    }

    static long SizeOf(Step step)
    {
        long meshes = step.Stage.Levels.SelectMany(level => level.Lods[0]).Sum(geometry => (long)geometry.Vertices.Length + geometry.Indices.Length * 2);
        bool sameLooks = step.Of.Steps.TakeWhile(other => other != step).Any(other => ReferenceEquals(other.Stage.Looks, step.Stage.Looks));
        return sameLooks ? meshes : meshes + step.Stage.Looks.SelectMany(look => look.Textures).Select(texture => texture.Data).Distinct().Sum(data => (long)data.Length);
    }

    // ------------------------------------------------------------------ showing

    async Task Show(Step step, bool live)
    {
        int current = ++turn;
        var before = shown;
        shown = step;
        Offer(step);
        var stage = step.Stage;
        int part = LevelOf(stage), triangles = Triangles(stage.Levels[part]);
        Caption.Text = Describe(stage, triangles);
        if (triangles > Gta6PortStage.MostTurned)
        {
            View.Clear(stage.Thing);
            Caption.Text += " " + Say("Preview.TooMany", []);
            return;
        }
        var from = part == 0 && stage.Moved != null ? step.Of.Steps[step.Of.Steps.IndexOf(step) - 1].Stage : null;
        bool blends = live && from != null && before?.Stage == from && triangles <= MostBlended && RenderCapability.Tier > 0;
        int colour = ColourOf(stage);
        try
        {
            var (model, change) = await Task.Run(() => (ModelOf(stage, part, colour), from == null ? null : ChangeOf(stage, blends ? from : stage)));
            if (current != turn)
                return;
            View.ShowModel(model, change, keepView: before?.Of == step.Of);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // A mesh or texture that can't be shown is no reason to stop a port, or the app.
            if (current == turn)
            {
                View.Clear(stage.Thing);
                Caption.Text += " " + error.Message;
            }
            return;
        }
        if (blends)
            await Blend(current);
        else if (live)
            View.FadeIn(FadeLength);
    }

    async Task Blend(int current)
    {
        var clock = Stopwatch.StartNew();
        while (current == turn && clock.Elapsed < BlendLength)
        {
            double part = clock.Elapsed / BlendLength;
            View.Blend(part * part * (3 - 2 * part));
            await Task.Delay(15);
        }
        if (current == turn)
            View.Blend(1);
    }

    AnimationModel ModelOf(Gta6PortStage stage, int part, int colour)
    {
        var drawable = stage.Levels[part];
        TextureLookup? lookup = null;
        lock (textures)
        {
            if (stage.Looks.Count > 0 && !textures.TryGetValue(stage.Looks[colour], out lookup))
            {
                textures[stage.Looks[colour]] = lookup = new TextureLookup([]);
                foreach (var same in stage.Looks[colour].Textures.GroupBy(texture => texture.Data, ReferenceEqualityComparer.Instance))
                    foreach (var texture in same)
                        lookup.Add(texture.Name, same.First());
                // Decoded here, not on the interface thread.
                foreach (var texture in stage.Looks[colour].Textures)
                    lookup.FindComponent(texture.Name, drawable, drawable);
            }
        }
        return new AnimationModel(stage.Thing, [drawable], lookup ?? new TextureLookup([]), new Skeleton());
    }

    // Only fitting and drawing in reshape a model; it is moved as a whole before.
    static ModelChange ChangeOf(Gta6PortStage stage, Gta6PortStage from) => new(
        [.. from.Levels[0].Lods[0].SelectMany(geometry => geometry.Positions())],
        stage.Step is Gta6PortStep.Fitted or Gta6PortStep.Settled ? [.. stage.Moved!.Select(way => way > LeastMarked)] : null);

    string Describe(Gta6PortStage stage, int triangles)
    {
        string text = Say($"Step.{stage.Step}.Says", []) + " " + Say("Preview.Triangles", [triangles]);
        if (stage.Step is Gta6PortStep.Fitted or Gta6PortStep.Settled && stage.Moved is { Count: > 0 } moved && moved.Count(way => way > LeastMarked) is > 0 and var marked)
            text += " " + Say("Preview.Moved", [(double)marked / moved.Count, moved.Max() * 1000]);
        return text;
    }

    static int Triangles(Drawable level) => level.Lods[0].Sum(geometry => geometry.Indices.Length / 3);

    // The level chosen, or the finest that turns smoothly.
    int LevelOf(Gta6PortStage stage)
    {
        if (stage.Levels.Count > 1 && level > 0)
            return Math.Min(level, stage.Levels.Count) - 1;
        return Math.Max(0, stage.Levels.ToList().FindIndex(other => Triangles(other) <= Gta6PortStage.MostTurned));
    }

    int ColourOf(Gta6PortStage stage) => Math.Clamp(look, 0, Math.Max(0, stage.Looks.Count - 1));

    // ------------------------------------------------------------------ choosing

    // The model's steps, levels and colours, with what is shown chosen.
    void Offer(Step step)
    {
        choosing = true;
        Things.SelectedItem = step.Of;
        if (Steps.ItemsSource != step.Of.Steps)
            Steps.ItemsSource = step.Of.Steps;
        Steps.SelectedItem = step;
        Steps.ScrollIntoView(step);
        Looks.ItemsSource = step.Stage.Looks.Select(other => Say("Preview.LookName", [other.Name])).ToList();
        Looks.SelectedIndex = ColourOf(step.Stage);
        Looks.Visibility = step.Stage.Looks.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        Levels.ItemsSource = step.Stage.Levels.Select((other, i) => Say("Preview.LevelName", [i + 1, Triangles(other)])).Prepend(Say("Preview.LevelAuto", [])).ToList();
        Levels.SelectedIndex = Math.Min(level, step.Stage.Levels.Count);
        Levels.Visibility = step.Stage.Levels.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        choosing = false;
    }

    void Things_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!choosing && Things.SelectedItem is Thing thing)
            Choose(thing.Steps[^1]);
    }

    void Steps_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!choosing && Steps.SelectedItem is Step step)
            Choose(step);
    }

    void Look_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (choosing || shown == null)
            return;
        if (sender == Looks)
            look = Looks.SelectedIndex;
        else
            level = Levels.SelectedIndex;
        _ = Show(shown, live: false);
    }

    void Choose(Step step)
    {
        waiting.Clear();
        following = step == things[^1].Steps[^1];
        _ = Show(step, live: false);
    }
}
