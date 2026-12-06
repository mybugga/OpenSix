using System.Windows;

namespace OpenSix.App.Tools;

public partial class OpenFormatsImportReportWindow : Window
{
    internal OpenFormatsImportReportWindow(Window owner, string summary, IReadOnlyList<string> issues, string? title = null)
    {
        InitializeComponent();
        Owner = owner;
        if (title != null)
            Title = title;
        Summary.Text = summary + " Review the issues below.";
        Details.Text = string.Join("\n\n", issues);
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();
}
