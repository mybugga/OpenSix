using System.ComponentModel;
using System.Windows;
using OpenSix.App.Infrastructure;
using OpenSix.App.Services;

namespace OpenSix.App.Viewers;

/// <summary>
/// The two viewers of a changed file: the original on the left, the changed one on the right. Whichever viewer opens a kind of
/// file shows it with <see cref="ShowViewer"/>, at once or after reading it in the background, and doesn't have to know.
/// </summary>
internal sealed class ViewerPair
{
    // Flows into what an opener awaits.
    static readonly AsyncLocal<(ViewerPair Pair, bool IsOriginal)?> opening = new();

    Window? original, changed;

    /// <summary>Whether what is being opened is the original beside a changed file, which doesn't start to play by itself.</summary>
    public static bool OpensOriginal => opening.Value is { IsOriginal: true };

    /// <summary>Opens a changed file and its original, each with the viewer for it.</summary>
    public static void Open(Action openChanged, Action openOriginal)
    {
        var pair = new ViewerPair();
        var before = opening.Value;
        try
        {
            opening.Value = (pair, true);
            openOriginal();
            opening.Value = (pair, false);
            openChanged();
        }
        finally
        {
            opening.Value = before;
        }
    }

    public static void Show(Window window)
    {
        var now = opening.Value;
        window.Show();
        if (now is { } side)
            side.Pair.Add(window, side.IsOriginal);
    }

    void Add(Window window, bool isOriginal)
    {
        KeepLabelled(window, InterfaceLocalization.Text(isOriginal ? "Ui.Viewer.Original" : "Ui.Browser.Changed"));
        if (isOriginal)
            original = window;
        else
            changed = window;
        window.Closed += (_, _) =>
        {
            if (isOriginal)
                original = null;
            else
            {
                changed = null;
                original?.Close();
            }
        };
        if (original == null || changed == null)
            return;
        WindowPlacement.PlaceSideBySide(original, changed);
        changed.Activate();
    }

    // Viewers change their titles as they go.
    static void KeepLabelled(Window window, string label)
    {
        string prefix = $"{label}: ";
        void Mark(object? sender, EventArgs e)
        {
            if (!window.Title.StartsWith(prefix, StringComparison.Ordinal))
                window.Title = prefix + window.Title;
        }
        var title = DependencyPropertyDescriptor.FromProperty(Window.TitleProperty, typeof(Window));
        title.AddValueChanged(window, Mark);
        window.Closed += (_, _) => title.RemoveValueChanged(window, Mark);
        Mark(null, EventArgs.Empty);
    }
}

internal static class ViewerPairExtensions
{
    /// <summary>Shows a file's viewer, beside its other one when the file was changed (<see cref="ViewerPair"/>).</summary>
    public static void ShowViewer(this Window window) => ViewerPair.Show(window);
}
