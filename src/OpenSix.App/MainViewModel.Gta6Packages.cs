using System.Windows;
using System.Windows.Input;
using OpenSix.App.Infrastructure;
using OpenSix.App.Services;

namespace OpenSix.App;

/// <summary>
/// GTA VI mod packages (.o6mod): the installed list and the builder. The installer itself is the Package Installer's GTA VI
/// mode.
/// </summary>
public sealed partial class MainViewModel
{
    public ICommand InstalledPackagesCommand { get; private set; } = null!;
    public ICommand PackageBuilderCommand { get; private set; } = null!;

    void InitializeGta6Packages()
    {
        InstalledPackagesCommand = new RelayCommand(ShowInstalledPackages, () => Game is { Kind: GameKind.GtaVi } && Mods != null);
        PackageBuilderCommand = new RelayCommand(() => ShowPackageBuilder(), () => Game is { Kind: GameKind.GtaVi });
    }

    /// <summary>Tools > GTA VI package builder: the open one (or a new one), with <paramref name="pack"/> added when given.</summary>
    internal void ShowPackageBuilder(string? pack = null)
    {
        if (Game is not { Kind: GameKind.GtaVi } game)
            return;
        var builder = Application.Current.Windows.OfType<Tools.PackageBuilderWindow>().FirstOrDefault();
        if (builder == null)
        {
            builder = new Tools.PackageBuilderWindow(this, game, Mods) { Owner = Application.Current.MainWindow };
            builder.Show();
        }
        else
        {
            builder.Activate();
        }
        if (pack != null)
            builder.AddPack(pack);
    }

    /// <summary>Tools > Installed GTA VI packages (one window, brought up to date when it is open already).</summary>
    internal void ShowInstalledPackages()
    {
        if (Game is not { Kind: GameKind.GtaVi } game || Mods is not { } mods)
            return;
        var existing = Application.Current.Windows.OfType<Tools.InstalledPackagesWindow>().FirstOrDefault(w => w.IsFor(mods));
        if (existing != null)
        {
            existing.Activate();
            return;
        }
        new Tools.InstalledPackagesWindow(this, game, mods) { Owner = Application.Current.MainWindow }.Show();
    }
}
