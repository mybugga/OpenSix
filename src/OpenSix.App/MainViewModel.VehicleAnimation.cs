using System.IO;
using OpenSix.App.Browsing;
using OpenSix.App.Viewers;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    void ConfigureVehicleAnimation(BrowserNode node, ModelViewerWindow viewer)
    {
        string model = Path.GetFileNameWithoutExtension(node.Name);
        if (model.EndsWith("_hi", StringComparison.OrdinalIgnoreCase))
            model = model[..^3];
        string dictionary = $"va_{model}.ycd";
        var sibling = node.Parent?.Children.FirstOrDefault(candidate => candidate.Name.Equals(dictionary, StringComparison.OrdinalIgnoreCase));
        if (sibling == null)
            return;
        try
        {
            if (ReadBytes(sibling) is { } bytes)
                viewer.ConfigureVehicleAnimation(dictionary, YcdFile.Load(bytes));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or OverflowException)
        {
            StatusMessage = $"Can't load {dictionary}. {error.Message}";
        }
    }
}
