using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace OpenSix.App.Infrastructure;

/// <summary>Places windows on the monitor they are on, in its own pixels: monitors can have different scales.</summary>
internal static class WindowPlacement
{
    /// <summary>Puts two shown windows next to each other in the middle of a monitor, no wider than half of it each.</summary>
    public static void PlaceSideBySide(Window left, Window right)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (left.WindowState != WindowState.Normal || right.WindowState != WindowState.Normal
            || !GetMonitorInfo(MonitorFromWindow(Handle(right), 2), ref info)) // MONITOR_DEFAULTTONEAREST
            return;
        var area = info.WorkArea;
        var scale = VisualTreeHelper.GetDpi(right);
        int width = Math.Min((int)(Math.Max(left.ActualWidth, right.ActualWidth) * scale.DpiScaleX), (area.Right - area.Left) / 2);
        int height = Math.Min((int)(Math.Max(left.ActualHeight, right.ActualHeight) * scale.DpiScaleY), area.Bottom - area.Top);
        int middle = (area.Left + area.Right) / 2, top = (area.Top + area.Bottom - height) / 2;
        SetWindowPos(Handle(left), IntPtr.Zero, middle - width, top, width, height, 0x14); // SWP_NOZORDER | SWP_NOACTIVATE
        SetWindowPos(Handle(right), IntPtr.Zero, middle, top, width, height, 0x14);
    }

    static IntPtr Handle(Window window) => new WindowInteropHelper(window).Handle;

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
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
