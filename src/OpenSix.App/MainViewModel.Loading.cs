using System.Windows.Threading;
using OpenSix.App.Browsing;
using OpenSix.App.Services;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    /// <summary>A step shown over the browser while it loads, with its progress (0 to 1) when that is known.</summary>
    internal sealed class LoadingStepScope(MainViewModel owner, string text) : IDisposable
    {
        double? progress;

        public string Text { get; } = text;

        public double? Progress
        {
            get => progress;
            set
            {
                progress = value;
                owner.OnLoadingChanged();
            }
        }

        public void Dispose() => owner.EndLoading(this);
    }

    readonly List<LoadingStepScope> loadingSteps = [];
    // The step on the panel, which stays while the panel fades out after the last step.
    LoadingStepScope? shownLoadingStep;

    /// <summary>What the browser is loading, shown over it until it is ready; null once nothing is.</summary>
    public string? LoadingStep => loadingSteps.Count > 0 ? loadingSteps[^1].Text : null;

    /// <summary>The text on the loading panel: the current step, or the last one while the panel fades out.</summary>
    public string LoadingText => shownLoadingStep?.Text ?? "";

    /// <summary>The progress of the step on the panel from 0 to 1, when it is known.</summary>
    public double LoadingProgress => shownLoadingStep?.Progress ?? 0;

    /// <summary>True while the step's progress is not known, for an indeterminate bar.</summary>
    public bool IsLoadingProgressUnknown => shownLoadingStep?.Progress == null;

    /// <summary>Shows a loading step (a localized text key) until the scope is disposed. Steps nest; the latest shows.</summary>
    internal LoadingStepScope ShowLoading(string textKey)
    {
        var step = new LoadingStepScope(this, InterfaceLocalization.Text(textKey));
        loadingSteps.Add(step);
        OnLoadingChanged();
        return step;
    }

    void EndLoading(LoadingStepScope step)
    {
        if (loadingSteps.Remove(step))
            OnLoadingChanged();
    }

    void OnLoadingChanged()
    {
        if (loadingSteps.Count > 0)
            shownLoadingStep = loadingSteps[^1];
        OnPropertyChanged(nameof(LoadingStep));
        OnPropertyChanged(nameof(LoadingText));
        OnPropertyChanged(nameof(LoadingProgress));
        OnPropertyChanged(nameof(IsLoadingProgressUnknown));
    }

    /// <summary>
    /// Finishes opening the game chosen at startup with the window on screen: waits for the saved file names, which load
    /// in the background, then opens the path given on the command line or restores the last session. The browser shows
    /// each step over it meanwhile instead of the window staying blank.
    /// </summary>
    internal async Task FinishStartupAsync(string? target)
    {
        if (KeyStore.PendingRpf9Names is { } names)
            await names;
        if (target == null && !HasSessionToRestore())
            return;
        using (ShowLoading("Ui.Loading.Archives"))
        {
            // The step is drawn before the archives are read on this thread.
            await Dispatcher.Yield(DispatcherPriority.Background);
            using (Infrastructure.PerfLog.Measure("Open startup target or restore session"))
            {
                if (target != null)
                    OpenStartupTarget(target);
                else
                    RestoreBrowserSession();
            }
        }
    }

    bool HasSessionToRestore() => settings.RestoreLastSession && settings.LastSession != null;

    /// <summary>Restores the last session after a game switch once the saved file names are loaded, which it may need.</summary>
    async void RestoreBrowserSessionWhenLoaded()
    {
        var game = Game;
        if (KeyStore.PendingRpf9Names is { } names)
        {
            await names;
            if (!ReferenceEquals(Game, game))
                return;
        }
        if (!HasSessionToRestore())
            return;
        using (ShowLoading("Ui.Loading.Archives"))
        {
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (ReferenceEquals(Game, game))
                RestoreBrowserSession();
        }
    }
}
