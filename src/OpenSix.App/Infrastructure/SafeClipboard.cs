using System.Runtime.InteropServices;
using System.Windows;

namespace OpenSix.App.Infrastructure;

/// <summary>
/// Copies text to the clipboard. Another program holding the clipboard open (a clipboard manager, remote desktop) makes
/// the copy fail, which is not worth an application error: the copy just doesn't happen.
/// </summary>
static class SafeClipboard
{
    public static bool SetText(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (ExternalException)
        {
            return false;
        }
    }

    public static void Clear()
    {
        try
        {
            Clipboard.Clear();
        }
        catch (ExternalException)
        {
        }
    }
}
