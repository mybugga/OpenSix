using System.ComponentModel;
using System.Windows;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App.Tools;

/// <summary>Finds one of the game's particle effects by words of its name, and plays it roughly to see what it is like.</summary>
public partial class EffectPickerWindow : Window
{
    readonly Gta6ParticleLibrary library;
    readonly PickerLoad load;
    (string Dictionary, string Effect)? picked;

    EffectPickerWindow(Gta6ParticleLibrary library, (string Dictionary, string Effect)? now)
    {
        InitializeComponent();
        this.FitOnScreen();
        (this.library, picked) = (library, now);
        load = new PickerLoad(Status, TakeButton);
    }

    /// <summary>Lets the user pick an effect; null when they don't.</summary>
    /// <param name="now">The one that is picked at first.</param>
    internal static (string Dictionary, string Effect)? Pick(Window owner, Gta6ParticleLibrary library, (string Dictionary, string Effect)? now)
    {
        var window = new EffectPickerWindow(library, now) { Owner = owner };
        return window.ShowDialog() == true ? window.picked : null;
    }

    async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (await load.Run("Reading the game's particle effects...", library.ReadAll) is not { } read)
            return;
        Effects.Fill(read, withModels: true);
        Status.Text = "Type words of its name, such as smoke or water splash, and pick one to see it.";
        if (picked is var (dictionary, effect))
        {
            Effects.Select(dictionary, effect);
            Effects_Picked(dictionary, effect);
        }
        Effects.Search();
    }

    void Effects_Picked(string dictionary, string effect)
    {
        picked = (dictionary, effect);
        var parts = Gta6ParticleAddon.Parts(library.Read(dictionary), effect, new Gta6ParticleChanges());
        Stage.Show(parts, $"{dictionary}/{effect}");
        Status.Text = $"{effect}: {(parts.Effect.Loops ? "goes on until it is stopped" : "ends by itself")}.";
        TakeButton.IsEnabled = true;
    }

    void Effects_Chosen() => DialogResult = true;

    void Take_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    void Window_Closing(object? sender, CancelEventArgs e) => load.Stop();
}
