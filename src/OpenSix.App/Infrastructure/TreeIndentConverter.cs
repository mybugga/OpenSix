using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace OpenSix.App.Infrastructure;

/// <summary>
/// Left padding for a tree row from its nesting depth, so the selection highlight can span the whole row as in
/// OpenIV's Explorer-styled tree while the content stays indented.
/// </summary>
public sealed class TreeIndentConverter : IValueConverter
{
    public double Step { get; set; } = 16;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        int depth = 0;
        for (var parent = value as DependencyObject; parent != null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is TreeView)
                break;
            if (parent is TreeViewItem)
                depth++;
        }
        return new Thickness(Math.Max(0, depth - 1) * Step, 0, 0, 0);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
