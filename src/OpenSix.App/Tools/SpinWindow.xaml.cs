using System.Globalization;
using System.Windows;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App.Tools;

/// <summary>Asks how a bone or an object's part is to turn round and round (<see cref="Gta6EditKind.Spin"/>).</summary>
public partial class SpinWindow : Window
{
    sealed record AxisRow(string Axis, string Label);

    static readonly AxisRow[] Axes =
    [
        new("x", "its own X axis (the red ring)"), new("y", "its own Y axis (the green ring)"), new("z", "its own Z axis (the blue ring)"),
        new("up", "the way up"), new("forward", "the way ahead"), new("left", "the way to the left"),
    ];

    Gta6AnimationEdit? asked;

    SpinWindow(string what, int from, int to)
    {
        InitializeComponent();
        What.Text = what;
        AxisBox.ItemsSource = Axes;
        AxisBox.SelectedIndex = 0;
        FromBox.Text = from.ToString(CultureInfo.CurrentCulture);
        ToBox.Text = to.ToString(CultureInfo.CurrentCulture);
        Loaded += (_, _) =>
        {
            TurnsBox.Focus();
            TurnsBox.SelectAll();
        };
    }

    /// <summary>The edit asked for; null when the user leaves it.</summary>
    /// <param name="what">What turns, for the user.</param>
    internal static Gta6AnimationEdit? Ask(Window owner, string what, string who, string bone, int from, int to)
    {
        var window = new SpinWindow(what, from, to) { Owner = owner };
        return window.ShowDialog() == true ? window.asked! with { Who = who, Bone = bone } : null;
    }

    void Accept_Click(object sender, RoutedEventArgs e)
    {
        if (!float.TryParse(TurnsBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out float turns) || !float.IsFinite(turns) || turns == 0 ||
            !int.TryParse(FromBox.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int from) || !int.TryParse(ToBox.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int to) || to <= from)
        {
            Problem.Text = "Turns is a number other than 0, and the second frame comes after the first.";
            Problem.Visibility = Visibility.Visible;
            return;
        }
        asked = new Gta6AnimationEdit { Op = Gta6EditKind.Spin, Axis = ((AxisRow)AxisBox.SelectedItem).Axis, Turns = turns, From = from, To = to };
        DialogResult = true;
    }
}
