using System.IO;
using System.Windows;
using Microsoft.Win32;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Packages;

namespace OpenSix.App.Tools;

/// <summary>The window's scene as one file for others (<see cref="Gta6ScenePackage"/>).</summary>
public partial class AnimationBuilderWindow
{
    async void Share_Click(object sender, RoutedEventArgs e)
    {
        if (!await Finish())
            return;
        var made = project;
        if (await Build() is not { } built)
            return;
        var dialog = new SaveFileDialog
        {
            Title = "Save the scene as a mod package", FileName = Gta6AnimationImporter.ClipName(made.Name) + Gta6ModPackage.Extension, Filter = ParticleBuilderWindow.PackageFilter,
        };
        if (dialog.ShowDialog(this) == true)
            await WritePackage(dialog.FileName, made, built);
    }

    async Task WritePackage(string file, Gta6AnimationProject made, BuiltClipDictionary built)
    {
        if (await job.Run($"Writing {Path.GetFileName(file)}", (_, cancellation) =>
            Task.Run(() => Gta6ScenePackage.Write(file, made, (built.Data, built.Flags, built.Clips), built.Scene!, built.Effects, models.PortedIn(made)), cancellation)))
            Status.Text = $"Saved {Path.GetFileName(file)}. Anyone can install it by opening it with OpenSix, and play it with animscene {built.Name}.";
    }
}
