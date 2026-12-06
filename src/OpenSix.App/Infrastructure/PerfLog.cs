using System.Diagnostics;
using System.IO;
using System.Windows.Threading;

namespace OpenSix.App.Infrastructure;

/// <summary>
/// Opt-in timings for finding slow work, off by default. Setting OPENSIX_PERF_LOG to a file path (or to 1, for
/// %TEMP%\opensix-perf.log) logs each measured step with the time since the process started, and every moment the UI
/// thread did not respond for longer than <see cref="StallThreshold"/>.
/// </summary>
static class PerfLog
{
    static readonly TimeSpan StallThreshold = TimeSpan.FromMilliseconds(100);
    static readonly object Gate = new();
    static readonly string? File = Environment.GetEnvironmentVariable("OPENSIX_PERF_LOG") switch
    {
        null or "" or "0" => null,
        "1" => Path.Combine(Path.GetTempPath(), "opensix-perf.log"),
        var path => path,
    };
    static readonly DateTime ProcessStart = StartTime();

    public static bool IsEnabled => File != null;

    /// <summary>Logs how long the work until the returned scope is disposed took.</summary>
    public static Scope Measure(string step) => new(step, IsEnabled ? Stopwatch.GetTimestamp() : 0);

    /// <summary>Logs a moment, such as the main window's first frame.</summary>
    public static void Mark(string moment)
    {
        if (IsEnabled)
            Write(moment);
    }

    /// <summary>
    /// With logging on, OPENSIX_PERF_NAVIGATE lists paths (separated by |) to open one after another once started, each
    /// logged with the time until the window is idle again, so browsing can be timed without using the mouse.
    /// </summary>
    public static async Task RunNavigationScript(Action<string> open)
    {
        if (!IsEnabled || Environment.GetEnvironmentVariable("OPENSIX_PERF_NAVIGATE") is not { Length: > 0 } script)
            return;
        foreach (string path in script.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            long started = Stopwatch.GetTimestamp();
            open(path);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Write($"Navigate {path}: {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms until idle");
        }
    }

    /// <summary>Starts watching the UI thread: a background thread asks it to respond and logs each long wait.</summary>
    public static void WatchDispatcher(Dispatcher dispatcher)
    {
        if (!IsEnabled)
            return;
        new Thread(() =>
        {
            while (!dispatcher.HasShutdownStarted)
            {
                long asked = Stopwatch.GetTimestamp();
                var operation = dispatcher.BeginInvoke(DispatcherPriority.Input, () => { });
                operation.Wait();
                var waited = Stopwatch.GetElapsedTime(asked);
                if (waited > StallThreshold)
                    Write($"UI thread stalled {waited.TotalMilliseconds:0} ms");
                Thread.Sleep(20);
            }
        }) { IsBackground = true, Name = "OpenSix UI stall watch" }.Start();
    }

    static void Write(string text)
    {
        string line = $"{(DateTime.Now - ProcessStart).TotalMilliseconds,9:0} ms  [{Environment.CurrentManagedThreadId,2}] {text}";
        lock (Gate)
        {
            try
            {
                System.IO.File.AppendAllText(File!, line + Environment.NewLine);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    static DateTime StartTime()
    {
        try
        {
            return Process.GetCurrentProcess().StartTime;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return DateTime.Now;
        }
    }

    public readonly struct Scope(string step, long started) : IDisposable
    {
        public void Dispose()
        {
            if (started != 0)
                Write($"{step}: {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0.0} ms");
        }
    }
}
