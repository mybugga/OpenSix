using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;

namespace OpenSix.App.Tools;

/// <summary>
/// Runs a GTA VI tool window's long jobs one at a time, as the model porter does: the status line and progress bar follow
/// the job, its log lines go to the window's log, Cancel stops it, and a failure is shown (the log opened) instead of
/// ending the window.
/// </summary>
sealed class ToolJob(Window owner, TextBlock status, ProgressBar progress, TextBox log, ToggleButton logToggle, Action<bool> setBusy)
{
    CancellationTokenSource? running;

    public bool IsRunning => running != null;

    /// <summary>Told when the job gets to where Cancel no longer stops it.</summary>
    public Action? NoLongerCancellable { get; init; }

    /// <summary>Adds a line to the log, from any thread.</summary>
    public void Write(string line) => owner.Dispatcher.BeginInvoke(() =>
    {
        log.AppendText(line + Environment.NewLine);
        log.ScrollToEnd();
    });

    public void WriteAll(IEnumerable<string> lines)
    {
        foreach (string line in lines)
            Write(line);
    }

    /// <summary>
    /// Runs <paramref name="work"/>; true when it finished, false when it was cancelled or failed (and said so). It also finished when
    /// Cancel came too late to stop it, as for something that is installed by then.
    /// </summary>
    public async Task<bool> Run(string message, Func<IProgress<Gta6ImportProgress>, CancellationToken, Task> work)
    {
        if (running != null)
            return false;
        using var cancellation = new CancellationTokenSource();
        running = cancellation;
        setBusy(true);
        status.Text = message;
        progress.Value = 0;
        progress.IsIndeterminate = true;
        Write($"== {message}");
        var reporter = new Progress<Gta6ImportProgress>(report =>
        {
            status.Text = report.Message;
            progress.IsIndeterminate = false;
            progress.Value = Math.Clamp(report.Fraction, 0, 1);
            if (!report.Cancellable)
                NoLongerCancellable?.Invoke();
        });
        try
        {
            await WithLoader(owner, () => work(reporter, cancellation.Token));
            status.Text = "Done.";
            return true;
        }
        catch (OperationCanceledException)
        {
            status.Text = "Cancelled.";
            return false;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or NotSupportedException
            or UnauthorizedAccessException or TimeoutException or Win32Exception or FormatException or KeyNotFoundException or ArgumentException)
        {
            status.Text = error.Message;
            Write("Error: " + error.Message);
            logToggle.IsChecked = true;
            AppMessageBox.Show(owner, error.Message, owner.Title, MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        finally
        {
            progress.IsIndeterminate = false;
            progress.Value = 0;
            running = null;
            setBusy(false);
        }
    }

    /// <summary>
    /// Does work that may find GTA VI's mod loader missing or too old: it is installed or updated, after asking, and the work
    /// starts over, which had not changed anything. When it isn't to be installed, the work counts as cancelled.
    /// </summary>
    public static async Task WithLoader(Window owner, Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Gta6LoaderException need)
        {
            if (Application.Current.MainWindow is not MainWindow main || !await main.ViewModel.OfferGta6Loader(owner, need))
                throw new OperationCanceledException();
            await work();
        }
    }

    /// <summary>
    /// Runs work that only reads or makes something for its caller to go on with. Once Cancel was pressed it is false, even when the
    /// work came to its end before it could be stopped: nothing is to be done with what it made.
    /// </summary>
    public Task<bool> Load(string message, Func<IProgress<Gta6ImportProgress>, CancellationToken, Task> work) => Run(message, async (reporter, cancellation) =>
    {
        await work(reporter, cancellation);
        cancellation.ThrowIfCancellationRequested();
    });

    /// <summary>Stops the job at the next place it can, which may take some seconds.</summary>
    public void Cancel()
    {
        if (running == null)
            return;
        running.Cancel();
        status.Text = "Cancelling...";
    }

    /// <summary>Shows or hides the log as its toggle says.</summary>
    public void ShowLog() => log.Visibility = logToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
}
