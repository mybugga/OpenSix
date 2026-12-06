using System.Windows;
using System.Windows.Controls;
using OpenSix.Core.Packages;

namespace OpenSix.App.Tools;

static class SelectPackageContentDialog
{
    public static OivContentSection? Ask(Window owner, IReadOnlyList<OivContentSection> sections)
    {
        var window = new Window
        {
            Title = "Select content to install",
            Owner = owner,
            Width = 520,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };
        window.SetResourceReference(Window.BackgroundProperty, "AppWindowBrush");

        OivContentSection? selected = null;
        var options = new StackPanel();
        foreach (var section in sections)
        {
            var content = new StackPanel();
            content.Children.Add(new TextBlock { Text = section.Name, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            if (section.Description.Length != 0)
                content.Children.Add(new TextBlock { Text = section.Description, TextWrapping = TextWrapping.Wrap });
            var button = new Button
            {
                Content = content,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 6),
            };
            button.Click += (_, _) =>
            {
                selected = section;
                window.DialogResult = true;
            };
            options.Children.Add(button);
        }

        var cancel = new Button
        {
            Content = "Cancel",
            MinWidth = 90,
            Padding = new Thickness(10, 4, 10, 4),
            HorizontalAlignment = HorizontalAlignment.Right,
            IsCancel = true,
            Margin = new Thickness(0, 8, 0, 0),
        };
        window.Content = new StackPanel
        {
            Margin = new Thickness(16),
            Children =
            {
                new ScrollViewer { Content = options, Focusable = false, MaxHeight = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                cancel,
            },
        };
        return window.ShowDialog() == true ? selected : null;
    }
}
