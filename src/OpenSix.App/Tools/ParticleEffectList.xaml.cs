using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App.Tools;

/// <summary>The game's particle effects, of which one is found by words of its name.</summary>
public partial class ParticleEffectList : UserControl
{
    sealed record Row(string Dictionary, string Effect);

    IReadOnlyList<Row> effects = [];
    Row? shown;
    bool updating;

    public ParticleEffectList() => InitializeComponent();

    /// <summary>The user picked another effect: its dictionary and its name.</summary>
    public event Action<string, string>? Picked;

    /// <summary>The user double-clicked the picked effect.</summary>
    public event Action? Chosen;

    public bool IsEmpty => effects.Count == 0;

    /// <summary>
    /// Lists the effects that make something by themselves. Says how many it leaves out: those that draw models, when they aren't wanted, and those
    /// that make nothing until the game sets one of their values, such as a pressure.
    /// </summary>
    public (int DrawModels, int Silent) Fill(IEnumerable<Gta6ParticleEffects> dictionaries, bool withModels)
    {
        var all = dictionaries.SelectMany(dictionary => dictionary.EffectRules.Select(effect => (Row: new Row(dictionary.Name, effect.Name),
            Models: !withModels && DrawsModels(dictionary, effect), Shows: Gta6ParticlePreview.ShowsAnything(dictionary, effect)))).ToList();
        effects = [.. all.Where(effect => effect.Shows && !effect.Models).Select(effect => effect.Row).OrderBy(row => row.Effect, StringComparer.OrdinalIgnoreCase)];
        List();
        return (all.Count(effect => effect.Models), all.Count(effect => !effect.Models && !effect.Shows));
    }

    static bool DrawsModels(Gta6ParticleEffects dictionary, Gta6ParticleEffectRule effect) => dictionary.ParticleRules.Any(particle =>
        particle.Models.Count > 0 && effect.Emitters.Any(emitter => emitter.ParticleRule.Equals(particle.Name, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Picks an effect in the list without telling so.</summary>
    public void Select(string dictionary, string effect)
    {
        shown = effects.FirstOrDefault(row => row.Effect.Equals(effect, StringComparison.OrdinalIgnoreCase) && row.Dictionary.Equals(dictionary, StringComparison.OrdinalIgnoreCase));
        if (shown == Effects.SelectedItem as Row)
            return;
        updating = true;
        Effects.SelectedItem = Effects.Items.Contains(shown) ? shown : null;
        if (Effects.SelectedItem is { } picked)
            Effects.ScrollIntoView(picked);
        updating = false;
    }

    /// <summary>Has the user type words to look for.</summary>
    public void Search() => Words.Focus();

    void List()
    {
        string[] words = Words.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var found = effects.Where(row => words.All(word => row.Effect.Contains(word, StringComparison.OrdinalIgnoreCase) || row.Dictionary.Contains(word, StringComparison.OrdinalIgnoreCase))).ToList();
        updating = true;
        Effects.ItemsSource = found;
        updating = false;
        Found.Text = $"{found.Count:N0} of {effects.Count:N0} effects";
        if (shown is { } still)
            Select(still.Dictionary, still.Effect);
    }

    void Words_Changed(object sender, TextChangedEventArgs e) => List();

    void Effects_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updating || Effects.SelectedItem is not Row row || row == shown)
            return;
        shown = row;
        Picked?.Invoke(row.Dictionary, row.Effect);
    }

    void Effects_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { DataContext: Row })
            Chosen?.Invoke();
    }
}
