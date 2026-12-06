using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace OpenSix.App.Infrastructure;

internal sealed class FullScreenWindow
{
    sealed record Placement(Rect Bounds, WindowState State, WindowStyle Style, ResizeMode ResizeMode);

    Placement? windowed;
    internal bool IsEnabled => windowed != null;
    internal Rect WindowedBounds(Window window) => windowed?.Bounds ?? window.RestoreBounds;

    internal void Set(Window window, bool enabled)
    {
        if (enabled == IsEnabled)
            return;
        if (!enabled)
        {
            Restore(window);
            return;
        }

        var handle = new WindowInteropHelper(window).Handle;
        var monitor = MonitorFromWindow(handle, 2); // MONITOR_DEFAULTTONEAREST
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (handle == IntPtr.Zero || !GetMonitorInfo(monitor, ref info))
            return;

        var bounds = window.WindowState == WindowState.Normal
            ? new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight)
            : window.RestoreBounds;
        windowed = new Placement(bounds, window.WindowState, window.WindowStyle, window.ResizeMode);
        window.WindowState = WindowState.Normal;
        window.WindowStyle = WindowStyle.None;
        window.ResizeMode = ResizeMode.NoResize;
        var area = info.Monitor;
        // The monitor rectangle uses physical pixels on mixed-DPI displays.
        if (!SetWindowPos(handle, IntPtr.Zero, area.Left, area.Top, area.Right - area.Left, area.Bottom - area.Top, 0x14))
            Restore(window);
    }

    void Restore(Window window)
    {
        var previous = windowed!;
        windowed = null;
        window.WindowState = WindowState.Normal;
        window.WindowStyle = previous.Style;
        window.ResizeMode = previous.ResizeMode;
        window.Left = previous.Bounds.Left;
        window.Top = previous.Bounds.Top;
        window.Width = previous.Bounds.Width;
        window.Height = previous.Bounds.Height;
        window.WindowState = previous.State;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MonitorRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo
    {
        public int Size;
        public MonitorRect Monitor, WorkArea;
        public int Flags;
    }

    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
