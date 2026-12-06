using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenSix.App.Infrastructure;

namespace OpenSix.App.Viewers;

public partial class TextViewerWindow
{
    public static RoutedUICommand DuplicateLineCommand { get; } = new("Duplicate line", nameof(DuplicateLineCommand), typeof(TextViewerWindow));
    public static RoutedUICommand RemoveLineCommand { get; } = new("Remove line", nameof(RemoveLineCommand), typeof(TextViewerWindow));
    public static RoutedUICommand UppercaseCommand { get; } = new("Uppercase", nameof(UppercaseCommand), typeof(TextViewerWindow));
    public static RoutedUICommand LowercaseCommand { get; } = new("Lowercase", nameof(LowercaseCommand), typeof(TextViewerWindow));
    readonly FullScreenWindow fullScreen = new();

    void FullScreen_Click(object sender, RoutedEventArgs e) => fullScreen.Set(this, !fullScreen.IsEnabled);

    void EditorMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is ContextMenu menu)
            foreach (var item in menu.Items.OfType<MenuItem>())
                item.CommandTarget = Body.TextArea;
    }

    bool HandleEditorShortcut(KeyEventArgs e)
    {
        if (e.Handled || !Body.IsKeyboardFocusWithin)
            return false;
        var modifiers = Keyboard.Modifiers;
        RoutedCommand? command = (e.Key, modifiers) switch
        {
            (Key.D, ModifierKeys.Control) => DuplicateLineCommand,
            (Key.U, ModifierKeys.Control) => LowercaseCommand,
            (Key.U, ModifierKeys.Control | ModifierKeys.Shift) => UppercaseCommand,
            (Key.Z, ModifierKeys.Control | ModifierKeys.Shift) => ApplicationCommands.Redo,
            _ => null,
        };
        if (command == null)
            return false;

        if (command.CanExecute(null, Body.TextArea))
            command.Execute(null, Body.TextArea);
        e.Handled = true;
        return true;
    }

    void EditorCommand_CanExecute(object sender, CanExecuteRoutedEventArgs e)
    {
        bool needsSelection = e.Command == UppercaseCommand || e.Command == LowercaseCommand;
        e.CanExecute = showingText && !Body.IsReadOnly && CanSave && (!needsSelection || Body.SelectionLength > 0);
        e.Handled = true;
    }

    void EditorCommand_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        if (showingText && !Body.IsReadOnly && CanSave)
        {
            ClearMatchCarets();
            if (e.Command == DuplicateLineCommand || e.Command == RemoveLineCommand)
                EditCurrentLine(duplicate: e.Command == DuplicateLineCommand);
            else
                ChangeSelectionCase(uppercase: e.Command == UppercaseCommand);
        }
        e.Handled = true;
    }

    void EditCurrentLine(bool duplicate)
    {
        var document = Body.Document;
        int caret = Body.CaretOffset;
        var line = document.GetLineByOffset(caret);
        if (!duplicate)
        {
            int start = line.Offset;
            document.Remove(start, line.TotalLength);
            Body.Select(start, 0);
            return;
        }

        var delimiterLine = line.DelimiterLength > 0 ? line : line.PreviousLine;
        string newLine = delimiterLine == null ? format.NewLine :
            document.GetText(delimiterLine.EndOffset, delimiterLine.DelimiterLength);
        string contents = document.GetText(line.Offset, line.Length);
        document.Insert(line.EndOffset, newLine + contents);
        Body.CaretOffset = caret;
    }

    void ChangeSelectionCase(bool uppercase)
    {
        if (Body.SelectionLength == 0)
            return;
        string original = Body.SelectedText;
        string replacement = uppercase ? original.ToUpper(CultureInfo.CurrentCulture) :
            original.ToLower(CultureInfo.CurrentCulture);
        if (replacement == original)
            return;

        int start = Body.SelectionStart;
        Body.Document.Replace(start, Body.SelectionLength, replacement);
        Body.Select(start, replacement.Length);
    }
}
