using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenSix.App.Infrastructure;

namespace OpenSix.App.Services;

/// <summary>
/// A disk file's own Windows icon, as Explorer shows it, at the system's small (16 px at 100%) and large (32 px) sizes.
/// Both stay null until the shell has extracted them in the background, and for good if it cannot, so the list keeps
/// its own vector icon meanwhile.
/// </summary>
public sealed class ShellIcon : ObservableObject
{
    ImageSource? small;
    ImageSource? large;
    bool isLoaded;

    internal ShellIcon(DateTime lastWriteUtc) => LastWriteUtc = lastWriteUtc;

    internal DateTime LastWriteUtc { get; }

    public ImageSource? Small
    {
        get => small;
        private set => Set(ref small, value);
    }

    public ImageSource? Large
    {
        get => large;
        private set => Set(ref large, value);
    }

    /// <summary>True once the shell has given both sizes; the file list's icon style switches over then.</summary>
    public bool IsLoaded
    {
        get => isLoaded;
        private set => Set(ref isLoaded, value);
    }

    internal void Complete(ImageSource smallIcon, ImageSource largeIcon)
    {
        Small = smallIcon;
        Large = largeIcon;
        IsLoaded = true;
    }
}

/// <summary>
/// Real Windows icons for the loose files that carry their own (executables, icons, shortcuts and installers), so GTA5.exe
/// and PlayGTAV.exe look as they do in Explorer. Every other type keeps OpenSix's OpenIV-style icons. Icons are read once
/// per file on a background STA thread, as the shell requires, and kept until the file changes.
/// </summary>
public static class ShellIcons
{
    static readonly ConcurrentDictionary<string, ShellIcon> Cache = new(StringComparer.OrdinalIgnoreCase);
    static readonly BlockingCollection<(string Path, ShellIcon Icon, Dispatcher Dispatcher)> Queue = [];
    static readonly Lazy<Thread> Worker = new(StartWorker);

    /// <summary>True for file types whose icon is their own rather than the type's.</summary>
    public static bool HasOwnIcon(string fileName) => Path.GetExtension(fileName).ToLowerInvariant()
        is ".exe" or ".ico" or ".lnk" or ".url" or ".msi";

    /// <summary>
    /// The file's shell icon, loading in the background; null for types that keep OpenSix's icon. Called from the UI
    /// thread, which the finished icon is handed back to.
    /// </summary>
    public static ShellIcon? For(string path, DateTime lastWriteUtc)
    {
        if (!HasOwnIcon(path))
            return null;
        if (Cache.TryGetValue(path, out var cached) && cached.LastWriteUtc == lastWriteUtc)
            return cached;
        var icon = new ShellIcon(lastWriteUtc);
        Cache[path] = icon;
        _ = Worker.Value;
        Queue.Add((path, icon, Dispatcher.CurrentDispatcher));
        return icon;
    }

    /// <summary>For paths without a known timestamp, such as search results.</summary>
    public static ShellIcon? For(string path)
    {
        if (!HasOwnIcon(path))
            return null;
        DateTime lastWrite;
        try
        {
            lastWrite = File.GetLastWriteTimeUtc(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
        return For(path, lastWrite);
    }

    static Thread StartWorker()
    {
        var thread = new Thread(Run) { IsBackground = true, Name = "Shell icons", Priority = ThreadPriority.BelowNormal };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return thread;
    }

    static void Run()
    {
        foreach (var (path, icon, dispatcher) in Queue.GetConsumingEnumerable())
        {
            // The shortcut arrow is asked for only on shortcuts: the flag draws it on any file it is given.
            uint flags = SHGFI_ICON | (Path.GetExtension(path).ToLowerInvariant() is ".lnk" or ".url" ? SHGFI_LINKOVERLAY : 0);
            var small = Extract(path, flags | SHGFI_SMALLICON);
            var large = Extract(path, flags | SHGFI_LARGEICON);
            if ((small ?? large) is { } any)
                dispatcher.BeginInvoke(() => icon.Complete(small ?? any, large ?? any), DispatcherPriority.Background);
        }
    }

    static BitmapSource? Extract(string path, uint flags)
    {
        var info = new SHFILEINFO();
        IntPtr result = SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), flags);
        if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero)
            return null;
        try
        {
            // Copied out of the icon handle, which is destroyed below, and frozen for the UI thread.
            var bitmap = new WriteableBitmap(Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()));
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception e) when (e is COMException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
        finally
        {
            DestroyIcon(info.hIcon);
        }
    }

    const uint SHGFI_ICON = 0x100;
    const uint SHGFI_LARGEICON = 0x0;
    const uint SHGFI_SMALLICON = 0x1;
    const uint SHGFI_LINKOVERLAY = 0x8000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SHGetFileInfo(string path, uint attributes, ref SHFILEINFO info, uint infoSize, uint flags);

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr icon);
}
