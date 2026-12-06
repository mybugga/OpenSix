using OpenSix.App.Services;
using OpenSix.Core.Formats.MaxPayne3;

namespace OpenSix.App.Viewers;

public partial class ModelViewerWindow
{
    internal ModelViewerWindow(string fileName, MaxPayneParticleEffectsFile file, AppSettings settings)
        : this(fileName, file.Drawables, new TextureLookup([]), settings, particleEffects: null,
            sharedTextures: file.Textures, particleContainer: true)
    {
        if (file.Issues.Count > 0)
            Status.ToolTip = string.Join(Environment.NewLine, file.Issues);
    }
}
