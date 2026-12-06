using System.Windows;
using System.Windows.Media;

namespace OpenSix.App.Infrastructure;

public static class VisualTree
{
    /// <summary>All descendants of a given type, including those inside templates once they are applied.</summary>
    public static IEnumerable<T> FindVisualChildren<T>(this DependencyObject root) where T : DependencyObject
    {
        if (root is FrameworkElement { IsLoaded: false } element)
            element.ApplyTemplate();
        // Logical children cover content that hasn't been rendered yet (e.g. a window still being constructed).
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T match)
                yield return match;
            foreach (var nested in child.FindVisualChildren<T>())
                yield return nested;
        }
    }
}
