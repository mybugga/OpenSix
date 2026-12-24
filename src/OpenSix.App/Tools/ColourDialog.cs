using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace OpenSix.App.Tools;

/// <summary>Windows' own colour dialog. The colours made in it stay for as long as the app runs.</summary>
static class ColourDialog
{
    const int StartWithColour = 1, FullOpen = 2, OwnColours = 16;
    static readonly int[] Own = [.. Enumerable.Repeat(0xFFFFFF, OwnColours)];

    [StructLayout(LayoutKind.Sequential)]
    struct ChooseColorData
    {
        public int Size;
        public IntPtr Owner, Instance;
        public int Result;
        public IntPtr Custom;
        public int Flags;
        public IntPtr Data, Hook, Template;
    }

    [DllImport("comdlg32.dll", EntryPoint = "ChooseColorW")]
    static extern bool ChooseColor(ref ChooseColorData data);

    /// <summary>The colour the user picked, or null when they cancelled.</summary>
    public static Color? Show(Window owner, Color start)
    {
        var custom = GCHandle.Alloc(Own, GCHandleType.Pinned);
        try
        {
            // Windows has red in the lowest byte.
            var data = new ChooseColorData
            {
                Size = Marshal.SizeOf<ChooseColorData>(), Owner = new WindowInteropHelper(owner).Handle,
                Result = start.R | start.G << 8 | start.B << 16, Custom = custom.AddrOfPinnedObject(), Flags = StartWithColour | FullOpen,
            };
            return ChooseColor(ref data) ? Color.FromRgb((byte)data.Result, (byte)(data.Result >> 8), (byte)(data.Result >> 16)) : null;
        }
        finally
        {
            custom.Free();
        }
    }
}
