using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows.Controls;

namespace OpenSix.App.Tools;

/// <summary>Loads what a picker window shows while the window stays in use. Only what was asked for last is shown.</summary>
/// <param name="take">The button that takes what is picked: there is nothing to take while something loads.</param>
sealed class PickerLoad(TextBlock status, Button take)
{
    CancellationTokenSource? running;

    /// <summary>What is loaded; null when it fails, which the status says, or when something else was asked for by then.</summary>
    public async Task<T?> Run<T>(string what, Func<CancellationToken, T> load) where T : class
    {
        Stop();
        var asked = running = new CancellationTokenSource();
        take.IsEnabled = false;
        status.Text = what;
        string? failed = null;
        try
        {
            var loaded = await Task.Run(() => load(asked.Token));
            if (!asked.IsCancellationRequested)
                return loaded;
        }
        catch (OperationCanceledException)
        {
            // Something else was asked for.
        }
        // What a file that is damaged or in use, and a Blender that doesn't start or finish, end with.
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException
            or FormatException or JsonException or KeyNotFoundException or OverflowException or TimeoutException or Win32Exception)
        {
            failed = error.Message;
        }
        if (failed != null && !asked.IsCancellationRequested)
            status.Text = failed;
        return null;
    }

    public void Stop() => running?.Cancel();
}
