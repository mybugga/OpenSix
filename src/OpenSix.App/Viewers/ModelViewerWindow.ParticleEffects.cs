using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OpenSix.App.Viewers;

public partial class ModelViewerWindow
{
    void ConfigureParticleEffects()
    {
        Drawables.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy,
            (_, _) =>
            {
                if (SelectedEntry is not { } entry)
                    return;
                try
                {
                    Clipboard.SetText(entry.Drawable.Name);
                }
                catch (ExternalException)
                {
                    Status.Content = "The clipboard is unavailable.";
                }
            },
            (_, e) => e.CanExecute = SelectedEntry != null));
        Drawables.ContextMenu = new ContextMenu
        {
            Items =
            {
                new MenuItem { Header = "Copy model name", Command = ApplicationCommands.Copy, CommandTarget = Drawables },
            },
        };
        Drawables.PreviewMouseRightButtonDown += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject element &&
                ItemsControl.ContainerFromElement(Drawables, element) is ListBoxItem row)
                row.IsSelected = true;
        };
    }
}
