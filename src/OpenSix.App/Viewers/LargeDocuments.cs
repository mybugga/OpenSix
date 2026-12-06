using System.Diagnostics;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Highlighting;

namespace OpenSix.App.Viewers;

/// <summary>
/// Keeps the text and script viewers responsive with documents of many megabytes (GTA VI metadata listings, decompiled
/// scripts): their documents are built away from the UI thread, and their highlighting is worked out ahead while idle.
/// </summary>
internal static class LargeDocuments
{
    /// <summary>Text at least this long is laid out on another thread.</summary>
    public const int BackgroundLength = 1 << 20;

    // Highlighting a line depends on every line above it, so the first jump far into a large document would otherwise
    // highlight everything before it at once (two seconds for a 28 MB XML listing).
    const int WarmUpStep = 500;
    static readonly TimeSpan WarmUpSlice = TimeSpan.FromMilliseconds(8);

    /// <summary>
    /// Builds a document on the calling (worker) thread and lets <paramref name="prepare"/> read it there, then releases it
    /// so the UI thread can take it with <see cref="TextDocument.SetOwnerThread"/>.
    /// </summary>
    public static TextDocument Build(string text, Action<TextDocument>? prepare = null)
    {
        var document = new TextDocument(text);
        prepare?.Invoke(document);
        document.SetOwnerThread(null);
        return document;
    }

    /// <summary>Takes a document <see cref="Build"/> made for the calling (UI) thread.</summary>
    public static TextDocument Adopt(TextDocument document)
    {
        document.SetOwnerThread(Thread.CurrentThread);
        return document;
    }

    /// <summary>
    /// Works the highlighter's line states out to the end of a large document in short slices while the UI is idle, so
    /// scrolling or jumping anywhere draws at once. Stops when the document or highlighter is replaced.
    /// </summary>
    public static void WarmUpHighlighting(IHighlighter highlighter, Dispatcher dispatcher)
    {
        var document = highlighter.Document;
        if (document.TextLength < BackgroundLength)
            return;
        int line = 0;
        void Step()
        {
            if (highlighter.Document != document || line >= document.LineCount)
                return;
            try
            {
                var slice = Stopwatch.StartNew();
                while (line < document.LineCount && slice.Elapsed < WarmUpSlice)
                {
                    line = Math.Min(document.LineCount, line + WarmUpStep);
                    highlighter.UpdateHighlightingState(line);
                }
            }
            catch (ObjectDisposedException)
            {
                return; // The highlighter was detached from its view.
            }
            dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, Step);
        }
        dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, Step);
    }
}
