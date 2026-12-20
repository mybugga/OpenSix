using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OpenSix.App.Services;
using OpenSix.App.Tools;

namespace OpenSix.App;

/// <summary>
/// Message boxes. The light appearance shows Windows' own, as OpenIV does; the dark appearance shows the same message in
/// a window drawn with the dark palette, since Windows always draws its message boxes light.
/// </summary>
public static class AppMessageBox
{
    public static MessageBoxResult Show(string text) => Show(null, text, "", MessageBoxButton.OK, MessageBoxImage.None);

    public static MessageBoxResult Show(string text, string caption) => Show(null, text, caption, MessageBoxButton.OK, MessageBoxImage.None);

    public static MessageBoxResult Show(string text, string caption, MessageBoxButton button) =>
        Show(null, text, caption, button, MessageBoxImage.None);

    public static MessageBoxResult Show(string text, string caption, MessageBoxButton button, MessageBoxImage image) =>
        Show(null, text, caption, button, image);

    public static MessageBoxResult Show(string text, string caption, MessageBoxButton button, MessageBoxImage image,
        MessageBoxResult defaultResult) => Show(null, text, caption, button, image, defaultResult);

    public static MessageBoxResult Show(Window? owner, string text) => Show(owner, text, "", MessageBoxButton.OK, MessageBoxImage.None);

    public static MessageBoxResult Show(Window? owner, string text, string caption) =>
        Show(owner, text, caption, MessageBoxButton.OK, MessageBoxImage.None);

    public static MessageBoxResult Show(Window? owner, string text, string caption, MessageBoxButton button) =>
        Show(owner, text, caption, button, MessageBoxImage.None);

    /// <summary>
    /// A message with a check box under it (such as "Don't ask again"), in the app's own window in either appearance (Windows'
    /// message box has no check box). <paramref name="isChecked"/> says whether it was ticked. <paramref name="buttonCaptions"/>
    /// names buttons by what they do, in place of Yes / No / OK.
    /// </summary>
    public static MessageBoxResult Show(string text, string caption, MessageBoxButton button, MessageBoxImage image, string checkBoxText,
        out bool isChecked, IReadOnlyDictionary<MessageBoxResult, string>? buttonCaptions = null)
    {
        var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive) ?? Application.Current?.MainWindow;
        var window = new DarkMessageWindow(owner, text, caption, button, image, MessageBoxResult.None, checkBoxText, buttonCaptions);
        var result = window.Ask();
        isChecked = window.IsChecked;
        return result;
    }

    public static MessageBoxResult Show(Window? owner, string text, string caption, MessageBoxButton button, MessageBoxImage image,
        MessageBoxResult defaultResult = MessageBoxResult.None)
    {
        if (!App.IsDark)
        {
            return owner != null
                ? MessageBox.Show(owner, text, caption, button, image, defaultResult)
                : MessageBox.Show(text, caption, button, image, defaultResult);
        }
        owner ??= Application.Current?.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive) ?? Application.Current?.MainWindow;
        return new DarkMessageWindow(owner, text, caption, button, image, defaultResult).Ask();
    }

    sealed class DarkMessageWindow : Window
    {
        MessageBoxResult result;
        readonly CheckBox? check;

        public bool IsChecked => check?.IsChecked == true;

        public DarkMessageWindow(Window? owner, string text, string caption, MessageBoxButton button, MessageBoxImage image,
            MessageBoxResult defaultResult, string? checkBoxText = null, IReadOnlyDictionary<MessageBoxResult, string>? buttonCaptions = null)
        {
            if (owner is { IsVisible: true })
                Owner = owner;
            Title = caption;
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = Owner == null;
            WindowStartupLocation = Owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 12;
            SetResourceReference(BackgroundProperty, "AppSurfaceBrush");
            SetResourceReference(ForegroundProperty, "AppTextBrush");

            // The answer for closing the window without a button, as Windows picks it.
            result = button switch
            {
                MessageBoxButton.OK => MessageBoxResult.OK,
                MessageBoxButton.YesNo => MessageBoxResult.No,
                _ => MessageBoxResult.Cancel,
            };

            var body = new DockPanel { Margin = new Thickness(22, 20, 24, 20), MaxWidth = 520, MinWidth = 260 };
            if (Glyph(image) is var (glyph, brushKey))
            {
                var icon = new TextBlock
                {
                    Text = glyph, FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), FontSize = 30,
                    Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Top,
                };
                icon.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
                DockPanel.SetDock(icon, Dock.Left);
                body.Children.Add(icon);
            }
            var message = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            if (checkBoxText != null)
            {
                check = new CheckBox { Content = checkBoxText, Margin = new Thickness(0, 14, 0, 0) };
                check.SetResourceReference(ForegroundProperty, "AppTextBrush");
                var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                stack.Children.Add(message);
                stack.Children.Add(check);
                body.Children.Add(stack);
            }
            else
                body.Children.Add(message);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            var choices = button switch
            {
                MessageBoxButton.OKCancel => new[] { MessageBoxResult.OK, MessageBoxResult.Cancel },
                MessageBoxButton.YesNo => new[] { MessageBoxResult.Yes, MessageBoxResult.No },
                MessageBoxButton.YesNoCancel => new[] { MessageBoxResult.Yes, MessageBoxResult.No, MessageBoxResult.Cancel },
                _ => new[] { MessageBoxResult.OK },
            };
            var preferred = choices.Contains(defaultResult) ? defaultResult : choices[0];
            foreach (var choice in choices)
            {
                var choiceButton = new Button
                {
                    Content = buttonCaptions?.GetValueOrDefault(choice) ?? Caption(choice), MinWidth = 82, Padding = new Thickness(10, 0, 10, 0), Height = 26, Margin = new Thickness(6, 0, 0, 0),
                    IsDefault = choice == preferred,
                    IsCancel = choice == result && choices.Length > 1 || choices.Length == 1,
                };
                choiceButton.Click += (_, _) =>
                {
                    result = choice;
                    Close();
                };
                buttons.Children.Add(choiceButton);
                if (choice == preferred)
                    Loaded += (_, _) => choiceButton.Focus();
            }

            var root = new DockPanel();
            var footer = DialogFooter.Create(buttons);
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);
            root.Children.Add(body);
            Content = root;

            // Ctrl+C copies the message, as it does in Windows' message boxes.
            KeyDown += (_, e) =>
            {
                if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    try
                    {
                        Clipboard.SetText($"{caption}\r\n\r\n{text}");
                    }
                    catch (System.Runtime.InteropServices.ExternalException)
                    {
                    }
                }
            };
        }

        public MessageBoxResult Ask()
        {
            ShowDialog();
            return result;
        }

        static (string Glyph, string BrushKey)? Glyph(MessageBoxImage image) => image switch
        {
            MessageBoxImage.Error => ("", "AppErrorTextBrush"),
            MessageBoxImage.Warning => ("", "AppWarningTextBrush"),
            MessageBoxImage.Question => ("", "AppInfoTextBrush"),
            MessageBoxImage.Information => ("", "AppInfoTextBrush"),
            _ => null,
        };

        static string Caption(MessageBoxResult choice) => choice switch
        {
            MessageBoxResult.Yes => InterfaceLocalization.Text("Ui.Common.Yes"),
            MessageBoxResult.No => InterfaceLocalization.Text("Ui.Common.No"),
            MessageBoxResult.Cancel => InterfaceLocalization.Text("Ui.Common.Cancel"),
            _ => InterfaceLocalization.Text("Ui.Common.OK"),
        };
    }
}
