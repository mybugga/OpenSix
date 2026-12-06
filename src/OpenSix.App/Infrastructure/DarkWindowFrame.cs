using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace OpenSix.App.Infrastructure;

/// <summary>
/// In the dark appearance, paints every window's title bar and border in the palette's colors. Windows otherwise draws
/// its own dark grey, or the user's accent color, which clashes with the blue-grey windows.
/// </summary>
static class DarkWindowFrame
{
    const int DwmwaBorderColor = 34;
    const int DwmwaCaptionColor = 35;
    const int DwmwaTextColor = 36;

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static void Register() =>
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) =>
        {
            if (App.IsDark && sender is Window window)
                Apply(window);
        }));

    static void Apply(Window window)
    {
        // Fluent gives windows its own neutral dark grey; windows that don't choose a background take the palette's.
        if (DependencyPropertyHelper.GetValueSource(window, Control.BackgroundProperty).BaseValueSource < BaseValueSource.Local)
            window.SetResourceReference(Control.BackgroundProperty, "AppSurfaceBrush");
        IntPtr handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
            return;
        Set(handle, DwmwaCaptionColor, "AppSurfaceBrush");
        Set(handle, DwmwaTextColor, "AppTextBrush");
        Set(handle, DwmwaBorderColor, "AppBorderBrush");
    }

    static void Set(IntPtr handle, int attribute, string brushKey)
    {
        if (Application.Current.TryFindResource(brushKey) is not SolidColorBrush { Color: var color })
            return;
        int colorRef = color.R | color.G << 8 | color.B << 16;
        // Windows 10 doesn't know these attributes and ignores them.
        _ = DwmSetWindowAttribute(handle, attribute, ref colorRef, sizeof(int));
    }
}
