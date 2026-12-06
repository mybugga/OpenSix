using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenSix.Core.Formats;

namespace OpenSix.App.Viewers;

public partial class TextViewerWindow
{
    enum SearchAction { Refresh, First, Next, Previous, All }

    readonly record struct SearchRequest(string Query, TextSearchMode Mode, bool MatchCase, bool WholeWords, TextSearchRange Scope);

    bool searchReady;
    (TextLinePosition Start, TextLinePosition End)? capturedScope;
    SearchRequest? lastSearch;
    IReadOnlyList<TextSearchRange> searchMatches = [];
    CancellationTokenSource? pendingSearch;
    bool closed;

    bool SearchSelection => FindScope.SelectedIndex == 1;
    TextSearchMode CurrentSearchMode => (TextSearchMode)Math.Max(0, FindMode.SelectedIndex);

    IReadOnlyList<TextSearchRange> HighlightedMatches =>
        SearchPanel.IsVisible && FindHighlight.IsChecked == true ? searchMatches : [];

    void InitializeSearch()
    {
        FindMode.SelectedIndex = Enum.IsDefined(settings.TextSearchMode) ? (int)settings.TextSearchMode : 0;
        FindScope.SelectedIndex = settings.TextSearchInSelection ? 1 : 0;
        FindAsYouType.IsChecked = settings.TextSearchAsYouType;
        FindMatchCase.IsChecked = settings.TextSearchMatchCase;
        FindWholeWords.IsChecked = settings.TextSearchWholeWords;
        FindWrap.IsChecked = settings.TextSearchWrap;
        FindHighlight.IsChecked = settings.TextSearchHighlightResults;
        UpdateSearchControls();
        searchReady = true;
    }

    void FindCommand_Executed(object sender, ExecutedRoutedEventArgs e) => OpenSearch();

    async void OpenSearch()
    {
        ShowRibbonPanel(search: true);
        if (SearchSelection && capturedScope == null)
            CaptureSelection();
        string selection = Body.SelectedText;
        bool submit = false;
        if (selection.Length > 0)
        {
            submit = FindAsYouType.IsChecked != true || FindText.Text == selection;
            FindText.Text = selection;
        }
        else
        {
            if (SearchSelection && capturedScope == null)
                SetFindStatus("SelectionNeeded");
            InvalidateDecorations();
        }
        FindText.Focus();
        FindText.SelectAll();
        if (submit)
            await RunSearchAsync(SearchAction.First);
    }

    void CloseSearch_Click(object sender, RoutedEventArgs e) => CloseSearch();

    void CloseSearch()
    {
        ClearMatchCarets();
        CancelPendingSearch();
        SetFindStatus();
        ShowRibbonPanel(search: false);
        InvalidateDecorations();
        Body.TextArea.Focus();
    }

    protected override async void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (HandleEditorShortcut(e) || HandleMatchCaretKey(e))
            return;
        if (e.Key == Key.F11 && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            if (!e.IsRepeat)
                fullScreen.Set(this, !fullScreen.IsEnabled);
        }
        else if (e.Key == Key.Escape && SearchPanel.Visibility == Visibility.Visible)
        {
            e.Handled = true;
            CloseSearch();
        }
        else if (e.Key == Key.Escape && fullScreen.IsEnabled)
        {
            e.Handled = true;
            fullScreen.Set(this, false);
        }
        else if (e.Key == Key.G && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            GoToLine();
        }
        else if (e.Key == Key.F3 && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift)
        {
            e.Handled = true;
            if (FindText.Text.Length == 0)
                OpenSearch();
            else
                await RunSearchAsync(Keyboard.Modifiers == ModifierKeys.Shift ? SearchAction.Previous : SearchAction.Next);
        }
    }

    async void FindText_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        await RunSearchAsync(Keyboard.Modifiers == ModifierKeys.Shift ? SearchAction.Previous : SearchAction.Next);
    }

    async void FindPrevious_Click(object sender, RoutedEventArgs e) => await RunSearchAsync(SearchAction.Previous);
    async void FindNext_Click(object sender, RoutedEventArgs e) => await RunSearchAsync(SearchAction.Next);
    async void FindAll_Click(object sender, RoutedEventArgs e) => await RunSearchAsync(SearchAction.All);

    async void FindText_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!searchReady)
            return;
        ClearMatchCarets();
        ClearSearchMatches();
        SetFindStatus();
        if (FindAsYouType.IsChecked == true)
            await RunSearchAsync(SearchAction.First);
    }

    async void SearchOptions_Click(object sender, RoutedEventArgs e)
    {
        if (!searchReady)
            return;
        if (settings.TextSearchInSelection != SearchSelection)
        {
            capturedScope = null;
            if (SearchSelection)
                CaptureSelection();
        }
        settings.TextSearchMode = CurrentSearchMode;
        settings.TextSearchInSelection = SearchSelection;
        settings.TextSearchAsYouType = FindAsYouType.IsChecked == true;
        settings.TextSearchMatchCase = FindMatchCase.IsChecked == true;
        settings.TextSearchWholeWords = FindWholeWords.IsChecked == true;
        settings.TextSearchWrap = FindWrap.IsChecked == true;
        settings.TextSearchHighlightResults = FindHighlight.IsChecked == true;
        settings.Save();
        UpdateSearchControls();

        if (ReferenceEquals(sender, FindHighlight) || ReferenceEquals(sender, FindWrap))
        {
            InvalidateDecorations();
            return;
        }
        ClearMatchCarets();
        bool hadSearch = lastSearch != null;
        ClearSearchMatches();
        if (settings.TextSearchAsYouType || hadSearch)
            await RunSearchAsync(settings.TextSearchAsYouType ? SearchAction.First : SearchAction.Refresh);
        else if (SearchSelection && capturedScope == null)
            SetFindStatus("SelectionNeeded");
    }

    void UpdateSearchControls()
    {
        FindWholeWords.IsEnabled = CurrentSearchMode == TextSearchMode.Literal;
        CaptureFindScope.Visibility = SearchSelection ? Visibility.Visible : Visibility.Collapsed;
    }

    void CaptureSelection()
    {
        capturedScope = Body.SelectionLength > 0 ? (
            TextLineNavigation.PositionAt(Body.Text, Body.SelectionStart),
            TextLineNavigation.PositionAt(Body.Text, Body.SelectionStart + Body.SelectionLength)) : null;
    }

    async void SetFindSelection_Click(object sender, RoutedEventArgs e)
    {
        CaptureSelection();
        await RunSearchAsync(SearchAction.First);
    }

    void ResetDocumentSearch()
    {
        ClearMatchCarets();
        capturedScope = null;
        ClearSearchMatches();
        if (searchReady)
            SetFindStatus();
    }

    async void RefreshSearchAfterEdit()
    {
        if (!searchReady)
            return;
        bool refresh = SearchPanel.IsVisible && (lastSearch != null || FindAsYouType.IsChecked == true);
        ClearSearchMatches();
        if (refresh)
            await RunSearchAsync(SearchAction.Refresh);
    }

    void ClearSearchMatches()
    {
        CancelPendingSearch();
        lastSearch = null;
        searchMatches = [];
        InvalidateDecorations();
    }

    void CancelPendingSearch()
    {
        pendingSearch?.Cancel();
        pendingSearch = null;
    }

    async Task RunSearchAsync(SearchAction action)
    {
        CancelPendingSearch();
        string query = FindText.Text;
        string content = Body.Text;
        if (SearchSelection && capturedScope == null)
        {
            ClearSearchMatches();
            SetFindStatus("SelectionNeeded");
            return;
        }
        if (query.Length == 0)
        {
            ClearSearchMatches();
            SetFindStatus();
            return;
        }

        var scope = new TextSearchRange(0, content.Length);
        if (SearchSelection && capturedScope is { } selection)
        {
            int start = TextLineNavigation.OffsetAt(content, selection.Start);
            int end = TextLineNavigation.OffsetAt(content, selection.End);
            scope = new TextSearchRange(start, end - start);
        }
        var request = new SearchRequest(query, CurrentSearchMode, FindMatchCase.IsChecked == true,
            FindWholeWords.IsEnabled && FindWholeWords.IsChecked == true, scope);
        if (lastSearch != request)
        {
            if (action == SearchAction.Next)
                action = SearchAction.First;
            ClearSearchMatches();
            using var operation = new CancellationTokenSource();
            pendingSearch = operation;
            try
            {
                bool fast = request.Mode == TextSearchMode.Literal && content.Length <= 64 * 1024;
                if (!fast)
                    SetFindStatus("Searching");
                var matches = fast ? Search() : await Task.Run(Search, operation.Token);
                if (operation.IsCancellationRequested)
                    return;
                searchMatches = matches;
                lastSearch = request;
                InvalidateDecorations();
            }
            catch (OperationCanceledException) when (operation.IsCancellationRequested)
            {
                return;
            }
            catch (ArgumentException error)
            {
                if (!operation.IsCancellationRequested)
                    SetFindStatus("InvalidPattern", error.Message);
                return;
            }
            catch (RegexMatchTimeoutException)
            {
                if (!operation.IsCancellationRequested)
                    SetFindStatus("SearchTimedOut");
                return;
            }
            finally
            {
                if (ReferenceEquals(pendingSearch, operation))
                    pendingSearch = null;
            }

            IReadOnlyList<TextSearchRange> Search() =>
                EditorTextSearch.FindAll(content, request.Query, request.Mode, request.MatchCase, request.WholeWords, request.Scope, operation.Token);
        }

        if (action == SearchAction.Refresh)
        {
            SetFindStatus(searchMatches.Count == 0 ? "NoMatch" : null);
            return;
        }
        if (action == SearchAction.All && searchMatches.Count > 0)
        {
            PlaceMatchCarets(searchMatches.Select(match => match.End));
            SetFindStatus();
            return;
        }
        NavigateSearch(action);
    }

    void NavigateSearch(SearchAction action)
    {
        ClearMatchCarets();
        int count = searchMatches.Count;
        if (count == 0)
        {
            SetFindStatus("NoMatch");
            return;
        }
        int position = action switch
        {
            SearchAction.First => 0,
            SearchAction.Previous => EditorTextSearch.FirstMatchEndingAfter(searchMatches, Body.SelectionStart) - 1,
            _ => EditorTextSearch.FirstMatchStartingAtOrAfter(searchMatches, Body.SelectionStart + Body.SelectionLength),
        };
        bool wrapped = position < 0 || position >= count;
        if (wrapped)
        {
            if (FindWrap.IsChecked != true)
            {
                SetFindStatus("NoFurtherMatch");
                return;
            }
            position = action == SearchAction.Previous ? count - 1 : 0;
        }
        var match = searchMatches[position];
        Body.Select(match.Start, match.Length);
        ScrollToOffset(match.Start);
        SetFindStatus(wrapped ? "SearchWrapped" : null);
    }

    void SetFindStatus(string? key = null, string? details = null)
    {
        if (key == null)
            FindStatus.Text = "";
        else
            FindStatus.SetResourceReference(TextBlock.TextProperty, "Ui.TextViewer." + key);
        FindStatus.ToolTip = details;
    }

    void GotoLine_Click(object sender, RoutedEventArgs e) => GoToLine();

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        CancelPendingSearch();
        base.OnClosed(e);
    }

    void GoToLine()
    {
        string? target = ShowGoToLinePrompt();
        if (target == null)
            return;
        if (!TextLineNavigation.TryGetLineOffset(Body.Text, Body.CaretOffset, target, out int offset))
        {
            AppMessageBox.Show(this, ViewerText("GoToInvalid"), ViewerText("GoTo"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        Body.Select(offset, 0);
        Body.TextArea.Focus();
        ScrollToOffset(offset);
    }

    void ScrollToOffset(int offset)
    {
        var location = Body.Document.GetLocation(offset);
        Body.ScrollTo(location.Line, location.Column);
    }

    internal void SelectDocumentLine(int lineNumber)
    {
        if (lineNumber < 1 || lineNumber > Body.Document.LineCount)
            return;
        var line = Body.Document.GetLineByNumber(lineNumber);
        Body.Select(line.Offset, line.Length);
        Body.TextArea.Focus();
        ScrollToOffset(line.Offset);
    }

    string? ShowGoToLinePrompt()
    {
        var instruction = new TextBlock { TextWrapping = TextWrapping.Wrap };
        instruction.SetResourceReference(TextBlock.TextProperty, "Ui.TextViewer.GoToPrompt");
        var input = new TextBox { Margin = new Thickness(0, 6, 0, 12) };
        System.Windows.Automation.AutomationProperties.SetName(input, ViewerText("GoTo"));
        var go = new Button { IsDefault = true, MinWidth = 80, Margin = new Thickness(0, 0, 8, 0) };
        go.SetResourceReference(ContentControl.ContentProperty, "Ui.TextViewer.Go");
        var cancel = new Button { IsCancel = true, MinWidth = 80 };
        cancel.SetResourceReference(ContentControl.ContentProperty, "Ui.Common.Cancel");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Children = { go, cancel } };
        var window = new Window
        {
            Owner = this,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Width = 320, Margin = new Thickness(16), Children = { instruction, input, buttons } },
        };
        window.SetResourceReference(TitleProperty, "Ui.TextViewer.GoTo");
        window.SetResourceReference(LanguageProperty, "Ui.Culture");
        window.SetResourceReference(BackgroundProperty, "AppWindowBrush");
        go.Click += (_, _) => window.DialogResult = true;
        window.Loaded += (_, _) => input.Focus();
        return window.ShowDialog() == true ? input.Text : null;
    }
}
