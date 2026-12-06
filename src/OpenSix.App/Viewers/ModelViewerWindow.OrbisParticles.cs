using OpenSix.App.Services;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App.Viewers;

public partial class ModelViewerWindow
{
    internal ModelViewerWindow(string fileName, OrbisParticleEffectsFile effects, AppSettings settings)
        : this(fileName, effects.Drawables, new TextureLookup([]), settings,
            particleEffects: null, sharedTextures: effects.Textures?.Dictionary)
    {
        InitializeConsoleDrawableViewer($"{fileName} - PlayStation 4 Particle Effects", effects.DrawableIssues);
    }

    internal ModelViewerWindow(string fileName, OrbisDrawableFile file, TextureLookup textures, AppSettings settings)
        : this(fileName, file.Drawables, textures, settings)
    {
        InitializeConsoleDrawableViewer($"{fileName} - PlayStation 4 Model Viewer", file.Issues);
        ConfigureOrbisCollisionView(file);
    }

    void InitializeConsoleDrawableViewer(string title, IReadOnlyList<string> issues)
    {
        Title = title;
        Drawables.SelectionChanged += (_, _) => SelectPopulatedDrawableLod();
        SelectPopulatedDrawableLod();
        if (issues.Count > 0)
            Status.ToolTip = string.Join(Environment.NewLine, issues);
    }

    void SelectPopulatedDrawableLod()
    {
        if (Current is { } drawable && drawable.Lods.Take(Lod.SelectedIndex + 1).All(lod => lod.Count == 0))
        {
            int availableLod = Array.FindIndex(drawable.Lods, lod => lod.Count > 0);
            if (availableLod >= 0)
                Lod.SelectedIndex = availableLod;
        }
    }
}
