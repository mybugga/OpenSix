using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenSix.App.Services;

namespace OpenSix.App.Viewers;

/// <summary>
/// The clip list's right-click menu: copies the selected clips' names, the dictionary's name, or both written as a
/// script passes them (<c>"dictionary", "clip"</c>). Ctrl+C copies the clip names.
/// </summary>
static class ClipNameMenu
{
    public static void Attach(ListView clips, string fileName, Func<object, string> clipName)
    {
        string dictionary = Path.GetFileNameWithoutExtension(fileName);
        IEnumerable<string> Selected() => clips.SelectedItems.Cast<object>().Select(clipName);

        var copyClip = Item("Ui.Clips.CopyClipName", () => string.Join(Environment.NewLine, Selected()), "Ctrl+C");
        var copyBoth = Item("Ui.Clips.CopyDictionaryAndClip",
            () => string.Join(Environment.NewLine, Selected().Select(clip => $"\"{dictionary}\", \"{clip}\"")));
        var copyDictionary = Item("Ui.Clips.CopyDictionaryName", () => dictionary);
        var menu = new ContextMenu { Items = { copyClip, copyDictionary, copyBoth } };
        menu.Opened += (_, _) => copyClip.IsEnabled = copyBoth.IsEnabled = clips.SelectedItems.Count > 0;
        clips.ContextMenu = menu;
        clips.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && clips.SelectedItems.Count > 0)
            {
                Infrastructure.SafeClipboard.SetText(string.Join(Environment.NewLine, Selected()));
                e.Handled = true;
            }
        };

        static MenuItem Item(string key, Func<string> text, string? gesture = null)
        {
            var item = new MenuItem { InputGestureText = gesture ?? "" };
            item.SetResourceReference(HeaderedItemsControl.HeaderProperty, key);
            item.Click += (_, _) => Infrastructure.SafeClipboard.SetText(text());
            return item;
        }
    }
}
