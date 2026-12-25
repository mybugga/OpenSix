using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App.Tools;

/// <summary>Asks how the game plays an animation (<see cref="Gta6PlaySettings"/>).</summary>
public partial class PlaySettingsWindow : Window
{
    sealed record PartRow(Gta6PlayPart Part, string Label);

    static readonly PartRow[] BodyParts =
    [
        new(Gta6PlayPart.Body, "The whole body"), new(Gta6PlayPart.Upper, "The upper body: you can walk or drive meanwhile"), new(Gta6PlayPart.Arms, "Both arms, while you walk or drive"),
        new(Gta6PlayPart.RightArm, "The right arm, while you walk or drive"), new(Gta6PlayPart.LeftArm, "The left arm, while you walk or drive"), new(Gta6PlayPart.Head, "The head, while you walk or drive"),
    ];

    readonly bool ready;
    Gta6PlaySettings settings;

    PlaySettingsWindow(Gta6PlaySettings current)
    {
        InitializeComponent();
        settings = current;
        PartBox.ItemsSource = BodyParts;
        PartBox.SelectedItem = BodyParts.First(row => row.Part == current.Part);
        SpeedBox.Text = Shown(current.Speed);
        BlendInBox.Text = Shown(current.BlendIn);
        BlendOutBox.Text = Shown(current.BlendOut);
        LoopsBox.IsChecked = current.Loops;
        KeepsBox.IsChecked = current.KeepsPose;
        StopsBox.IsChecked = current.StopsWhenMoving;
        var extra = current.Extra ?? new Gta6PlayFlags(0, 0, 0, 0);
        (PlayFlags.Text, TaskFlags.Text, LimbFlags.Text, PhysicsFlags.Text) = (Hex(extra.Play), Hex(extra.Task), Hex(extra.Limbs), Hex(extra.Physics));
        ready = true;
        Follow();
    }

    /// <summary>The settings the user wants; null when they leave them as they are.</summary>
    internal static Gta6PlaySettings? Ask(Window owner, Gta6PlaySettings current)
    {
        var window = new PlaySettingsWindow(current) { Owner = owner };
        return window.ShowDialog() == true && window.settings != current ? window.settings : null;
    }

    static string Shown(float value) => value.ToString("0.###", CultureInfo.CurrentCulture);
    static string Hex(ulong bits) => bits == 0 ? "0" : $"0x{bits:X}";

    static float Number(TextBox box, string what) =>
        float.TryParse(box.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out float number) ? number : throw new ArgumentException($"{what} is a number.");

    static ulong Bits(TextBox box)
    {
        string text = box.Text.Trim();
        bool hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        return text.Length == 0 ? 0 : ulong.TryParse(hex ? text[2..] : text, hex ? NumberStyles.HexNumber : NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong bits) ? bits
            : throw new ArgumentException($"\"{text}\" is no flag: give a number such as 512 or 0x200.");
    }

    void Setting_Changed(object sender, RoutedEventArgs e)
    {
        if (ready)
            Follow();
    }

    // Takes over what the fields say, or says what is wrong with it.
    void Follow()
    {
        try
        {
            var (play, task, limbs, physics) = (Bits(PlayFlags), Bits(TaskFlags), Bits(LimbFlags), Bits(PhysicsFlags));
            settings = new Gta6PlaySettings
            {
                Part = ((PartRow)PartBox.SelectedItem).Part, Loops = LoopsBox.IsChecked == true, KeepsPose = KeepsBox.IsChecked == true, StopsWhenMoving = StopsBox.IsChecked == true,
                Speed = Number(SpeedBox, "The speed"), BlendIn = Number(BlendInBox, "The time to go over into it"), BlendOut = Number(BlendOutBox, "The time to go back"),
                Extra = (play | task | limbs | physics) == 0 ? null
                    : new Gta6PlayFlags(play, task, limbs, physics <= uint.MaxValue ? (uint)physics : throw new ArgumentException("The physics flags are 32 bits.")),
            }.Checked();
            var all = settings.Flags;
            (PlayTotal.Text, TaskTotal.Text, LimbTotal.Text, PhysicsTotal.Text) = (InAll(all.Play), InAll(all.Task), InAll(all.Limbs), InAll(all.Physics));
            Summary.Text = settings.Describe() + ".";
            AcceptButton.IsEnabled = true;
        }
        catch (ArgumentException error)
        {
            Summary.Text = error.Message;
            AcceptButton.IsEnabled = false;
        }

        static string InAll(ulong bits) => $"in all {Hex(bits)}";
    }

    void Accept_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
