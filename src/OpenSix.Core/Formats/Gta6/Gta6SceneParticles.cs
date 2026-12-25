namespace OpenSix.Core.Formats.Gta6;

/// <summary>A scene's effects and the flashes of its shots played roughly (<see cref="Gta6ParticlePreview"/>), each at its time and place and with what it is on.</summary>
public sealed class Gta6SceneParticles(Gta6Scene scene, Gta6SceneAssets assets)
{
    readonly (Gta6SceneEffect Effect, Gta6ParticlePreview Preview)[] played =
        [.. scene.Project.Effects.Concat(scene.Flashes()).Select(effect => (effect, new Gta6ParticlePreview(assets.Made(effect), Stage(scene, effect))))];

    /// <summary>How many particles there are at the frame drawn last.</summary>
    public int Count => played.Sum(item => item.Preview.Count);

    static Gta6ParticleStage Stage(Gta6Scene scene, Gta6SceneEffect effect)
    {
        var project = scene.Project;
        // A ped's bone takes a whole pose to find: each frame's place is worked out once.
        var places = new Dictionary<int, Gta6Placement>();
        Gta6Placement Place(int frame) => places.TryGetValue(frame, out var place) ? place : places[frame] = scene.Place(effect, Math.Min(frame, project.LastFrame)).InGame;
        return new Gta6ParticleStage(time =>
        {
            float frame = effect.From + time * project.FramesPerSecond;
            int before = (int)frame;
            return Gta6Placement.Lerp(Place(before), Place(before + 1), frame - before);
        }, effect.Scale, Gta6Scene.Ground, scene.StopFrame(effect) is { } stop ? (stop - effect.From) / project.FramesPerSecond : float.PositiveInfinity);
    }

    /// <summary>Draws them as they are at a frame over a picture of the scene.</summary>
    /// <param name="camera">What the picture is seen by, in the scene.</param>
    /// <param name="depths">See <see cref="Gta6ParticlePreview.Draw(uint[], int, int, Gta6PictureCamera, float[])"/>.</param>
    public void Draw(uint[] pixels, int width, int height, Gta6PictureCamera camera, float frame, float[]? depths = null)
    {
        foreach (var (effect, preview) in played.Where(item => item.Effect.From <= frame))
        {
            preview.PlayTo((frame - effect.From) / scene.Project.FramesPerSecond);
            preview.Draw(pixels, width, height, camera.InGame, depths);
        }
    }
}
