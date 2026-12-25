using System.Windows;

namespace OpenSix.App.Tools;

static class WindowSize
{
    /// <summary>Has a window open no larger than a small screen is: its last row, which has its buttons, would be below that.</summary>
    public static void FitOnScreen(this Window window) =>
        (window.Width, window.Height) = (Math.Min(window.Width, SystemParameters.WorkArea.Width), Math.Min(window.Height, SystemParameters.WorkArea.Height));
}
