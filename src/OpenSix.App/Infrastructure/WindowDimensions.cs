using System.Windows;

namespace OpenSix.App.Infrastructure;

internal static class WindowDimensions
{
    public static void Apply(Window window, double width, double height)
    {
        if (double.IsFinite(width) && width > 0)
            window.Width = Math.Clamp(width, window.MinWidth, Math.Max(window.MinWidth, SystemParameters.VirtualScreenWidth));
        if (double.IsFinite(height) && height > 0)
            window.Height = Math.Clamp(height, window.MinHeight, Math.Max(window.MinHeight, SystemParameters.VirtualScreenHeight));
    }
}
