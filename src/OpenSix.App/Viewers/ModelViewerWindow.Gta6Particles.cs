using OpenSix.App.Services;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App.Viewers;

public partial class ModelViewerWindow
{
    /// <summary>
    /// Shows a GTA VI particle effect dictionary (<c>.zpt</c>) as GTA V's are shown: the models its particles draw, with the
    /// textures its rules sample as the file's textures. GTA VI keeps both outside the dictionary; they are read by
    /// <c>MainViewModel.TryOpenGta6ParticleEffects</c>.
    /// </summary>
    internal ModelViewerWindow(string fileName, IReadOnlyList<Drawable> models, TextureDictionary? textures, IReadOnlyList<string> issues,
        AppSettings settings)
        : this(fileName, models, new TextureLookup([]), settings, particleEffects: null, sharedTextures: textures, particleContainer: true)
    {
        Drawables.SelectionChanged += (_, _) => SelectPopulatedDrawableLod();
        SelectPopulatedDrawableLod();
        if (issues.Count > 0)
            Status.ToolTip = string.Join(Environment.NewLine, issues);
    }
}
