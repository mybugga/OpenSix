using System.Globalization;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using OpenSix.Core.Formats.Gta6;
using Quaternion = System.Numerics.Quaternion;

namespace OpenSix.App.Tools;

/// <summary>The scene's particle effects: which of the game's or one's own each is, what it is on, and when it plays.</summary>
public partial class AnimationBuilderWindow
{
    readonly Gta6ParticleLibrary effects;
    // The copy of the scene that the preview's effects are played in, and what it was made of: each change needs another one.
    ((Gta6AnimationProject Project, int Revision, Func<bool, Gta6ClipPoses>? Meanwhile) Of, Gta6Scene? Scene) playedIn;

    // ------------------------------------------------------------------ adding and changing

    Gta6AnimationEdit NewEffect
    {
        get
        {
            var edit = new Gta6AnimationEdit { Op = Gta6EditKind.Add, What = Gta6SceneThing.Effect, From = CurrentFrame };
            // On the hand or part that is picked; without one it is put before the first ped.
            return bone is { } spot && spot != Gta6SceneObject.Track && !IsShotPicked && Part.CarriesEffects ? edit with { On = Part.Name, Spot = spot } : edit;
        }
    }

    void AddEffect()
    {
        var (added, since) = (NewEffect, revision);
        if (IsReady && EffectPickerWindow.Pick(this, effects, null) is var (dictionary, effect))
            Do(added with { Effect = $"{dictionary}/{effect}" }, since);
    }

    void AddOwnEffect()
    {
        if (!IsReady)
            return;
        var (added, since) = (NewEffect, revision);
        var dialog = new OpenFileDialog { Title = "An effect made in the Particle Builder", Filter = ParticleBuilderWindow.ProjectFilter };
        if (dialog.ShowDialog(this) == true)
            Do(added with { Effect = dialog.FileName }, since);
    }

    void PickEffect_Click(object sender, RoutedEventArgs e)
    {
        var (change, since) = (ChangePart, revision);
        if (Part is Gta6SceneEffect { Particles: var now } && EffectPickerWindow.Pick(this, effects, (now.Dictionary, now.Effect)) is var (dictionary, effect))
            Do(change with { Effect = $"{dictionary}/{effect}" }, since);
    }

    // Changes a copy of the game's effect, or one's own wherever the scene has it.
    void EditEffect_Click(object sender, RoutedEventArgs e)
    {
        if (Part is not Gta6SceneEffect { Name: var name } effect)
            return;
        int since = revision;
        var start = effect.IsOwn ? effect.Particles : effect.Particles with { Name = NewEffectName(name) };
        if (ParticleBuilderWindow.Change(this, gameFolder, keys, effects, start) is not { } made)
            return;
        // An AI goes on working on the scene meanwhile.
        name = NameNow(name, since)!;
        if (project.Effect(name) is not { } now)
        {
            Status.Text = $"{name} is no longer in the scene.";
            return;
        }
        Edit(() => project.SetParticles(now, made, true, assets));
        Status.Text = $"{name} plays {made.Name}, which is installed with the scene.";
    }

    // The game has every installed effect under one name, so the animation's is in it.
    string NewEffectName(string effect)
    {
        string name = Gta6AnimationImporter.ClipName($"{project.Name}_{effect}");
        return Enumerable.Range(1, Gta6AnimationProject.MostEffects + 1).Select(n => n == 1 ? name : $"{name}{n}").First(free => project.OwnEffects.All(own => own.Name != free));
    }

    // ------------------------------------------------------------------ the picked effect

    void ShowEffect(Gta6SceneEffect effect)
    {
        var particles = effect.Particles;
        EffectText.Text = effect.IsOwn ? particles.Label ?? particles.Name : particles.Effect;
        EffectText.ToolTip = effect.IsOwn ? $"{particles.Name}, made from {particles.Dictionary}/{particles.Effect}" : $"{particles.Dictionary}/{particles.Effect}";
        EditEffectButton.ToolTip = effect.IsOwn ? "Change it in the Particle Builder, wherever the scene plays it" : "Make one of your own from it in the Particle Builder: other colours, sizes, amounts...";
        OnRow[] targets = [new(null, "This place"), .. project.Parts.Where(part => part.CarriesEffects).Select(part => new OnRow(part.Name, part.Name))];
        EffectOnBox.ItemsSource = targets;
        EffectOnBox.SelectedItem = targets.FirstOrDefault(row => row.On == effect.On);
        ShowSpotsOf(EffectSpotBox, effect, "The whole of it");
        foreach (var (box, text) in FieldsOf(effect))
            Write(box, text);
        var parts = IsReady ? assets.Made(effect) : null;
        EffectTo.IsEnabled = parts?.Effect.Loops == true;
        string ends = parts?.Effect.Loops == false ? "It ends by itself; the game can't stop it before. " : effect.To == null ? "It goes on until the animation is over. " : "";
        string missing = parts != null && Gta6ParticlePreview.NotShown(parts) is { Count: > 0 } kinds ? $"Not shown here: {string.Join(", ", kinds)}. " : "";
        EffectHint.Text = $"{ends}{missing}Shown roughly, and before everything else; in the game what stands before it hides it.";
    }

    // Lists the spots of what an effect or a camera goes with. An effect is always on one bone of a ped.
    void ShowSpotsOf(ComboBox box, Gta6TurnedPart part, string whole)
    {
        var on = part.On == null ? null : project.Part(part.On);
        var wanted = (part.On, (on as Gta6SceneObject)?.Model, on is Gta6ScenePed { Female: true });
        if (!wanted.Equals(box.Tag) || box.ItemsSource == null)
        {
            box.Tag = wanted;
            SpotRow[] all = part is Gta6SceneEffect && on is Gta6ScenePed ? [] : [new(null, whole)];
            box.ItemsSource = !IsReady ? null : on switch
            {
                Gta6ScenePed => (SpotRow[])[.. all, .. Carriers, .. assets.Bones(on).Where(name => Carriers.All(row => row.Spot != name)).Select(name => new SpotRow(name, PoseOverlay.BoneLabel(name)))],
                Gta6SceneObject thing => [.. all, .. assets.Model(thing).Spots.Keys.Order(StringComparer.OrdinalIgnoreCase).Select(name => new SpotRow(name, name.Replace('_', ' ')))],
                _ => [],
            };
        }
        box.SelectedItem = box.Items.OfType<SpotRow>().FirstOrDefault(row => string.Equals(row.Spot, part.Spot, StringComparison.OrdinalIgnoreCase));
        box.IsEnabled = on != null;
    }

    // The effect's own fields and what each shows.
    (TextBox Box, string Text)[] FieldsOf(Gta6SceneEffect effect)
    {
        var turn = Gta6AnimationProject.ToAngles(effect.Placed.Turn);
        return
        [
            (EffectTurnX, Shown(turn.X, TurnFormat)), (EffectTurnY, Shown(turn.Y, TurnFormat)), (EffectTurnZ, Shown(turn.Z, TurnFormat)), (EffectScale, Shown(effect.Scale, "0.##")),
            (EffectFrom, effect.From.ToString(CultureInfo.CurrentCulture)), (EffectTo, effect.To?.ToString(CultureInfo.CurrentCulture) ?? ""),
        ];
    }

    void EffectOn_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!updating && EffectOnBox.SelectedItem is OnRow row)
            Do(ChangePart with { On = row.On ?? "" });
    }

    void EffectSpot_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!updating && Part is Gta6SceneEffect { On: { } on } && EffectSpotBox.SelectedItem is SpotRow row)
            Do(ChangePart with { On = on, Spot = row.Spot ?? "" });
    }

    void EffectField_Changed(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (updating)
            return;
        using var typed = Typed(sender);
        // Only what was typed: the fields show rounded values.
        if (typed == null || Part is not Gta6SceneEffect effect || FieldsOf(effect).First(field => field.Box == sender) is var (box, text) && box.Text == text)
            return;
        if (box == EffectTo && box.Text.Trim().Length == 0)
        {
            Do(ChangePart with { To = -1 });
            return;
        }
        TextBox[] turn = [EffectTurnX, EffectTurnY, EffectTurnZ];
        bool frame = box == EffectFrom || box == EffectTo;
        if (!ReadNumber(box, out float number) || frame && (number < 0 || number != MathF.Round(number)))
        {
            ShowProject();
            Status.Text = frame ? "An effect starts and stops at frames of the animation." : "Turns are numbers of degrees, and the size is how many times larger it is.";
            return;
        }
        if (box == EffectFrom)
            Do(ChangePart with { From = (int)number });
        else if (box == EffectTo)
            Do(ChangePart with { To = (int)number });
        else if (box == EffectScale)
            Do(ChangePart with { Scale = number });
        else
        {
            var angles = Gta6AnimationProject.ToAngles(effect.Placed.Turn);
            angles[Array.IndexOf(turn, box)] = number;
            Do(ChangePart with { Heading = 0, Turn = [angles.X, angles.Y, angles.Z] });
        }
    }

    // ------------------------------------------------------------------ in the view

    // The effects at a frame. They are worked out beside the window, so what they are played in is a copy that nothing changes.
    void ShowEffects(float frame)
    {
        var now = (project, revision, Meanwhile);
        if (playedIn.Of != now)
            playedIn = (now, Scene.HasEffects ? new Gta6Scene(project.Clone(), assets, now.Meanwhile) : null);
        EffectsView.Show(playedIn.Scene, frame);
    }

    // The frames an effect makes particles in.
    (int From, int To) PlaysFor(Gta6SceneEffect effect)
    {
        int from = Math.Min(effect.From, project.LastFrame);
        if (!IsReady)
            return (from, from);
        float ends = Scene.StopFrame(effect) ?? effect.From + assets.Made(effect).Effect.Duration.Most * project.FramesPerSecond;
        return (from, (int)Math.Clamp(ends, from, project.LastFrame));
    }
}
