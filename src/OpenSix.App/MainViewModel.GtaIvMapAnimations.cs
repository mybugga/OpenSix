using System.IO;
using System.Windows;
using System.Windows.Input;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    public ICommand MapAnimationCommand { get; }

    void ShowMapAnimations()
    {
        if (Game is not { Kind: GameKind.GtaIv or GameKind.Eflc } game || LegacyArchives is not { } archives)
            return;
        var window = new IvMapAnimationWindow(game.Folder, OpenIvMapAnimation) { Owner = Application.Current.MainWindow };
        window.Show();

        string OpenIvMapAnimation(Window owner, IvMapAnimationObject item, IReadOnlyList<IvMapAnimationObject> objects)
        {
            var (animation, actor) = ResolveMapAnimation(item);
            var viewer = CreateIvActorViewer(owner, game, animation, actor);
            viewer.ConfigureMapAnimationObjects(item, objects, ResolveMapAnimation);
            viewer.Show();
            return actor.Summary;
        }

        (WadAnimation Animation, WadActorPreview Actor) ResolveMapAnimation(IvMapAnimationObject item)
        {
            using var archive = archives.Open(item.ArchivePath);
            var preview = IvMapAnimation.LoadPreview(archive, item);
            var binding = preview.ObjectAnimation is { } animation && HasAnimatedGeometry(preview.Model)
                ? preview.Dictionary.BindActor(animation, preview.Model.Skeleton!) : null;
            WadModelMotion? modelMotion = null;
            string? motionIssue = null;
            try
            {
                if (preview.ObjectAnimation is { } clip)
                    modelMotion = WadModelMotion.Bind(preview.Dictionary, clip);
            }
            catch (InvalidDataException error) when (binding is { MatchedTrackCount: > 0 } || preview.MaterialAnimations.Count > 0)
            {
                motionIssue = error.Message;
            }
            if (binding is not { MatchedTrackCount: > 0 } && modelMotion == null && preview.MaterialAnimations.Count == 0)
                throw new InvalidDataException($"{item.Name} has no supported animation.");

            var textures = new TextureLookup(preview.TextureEntries.Select(entry =>
                (entry.Path, (Func<byte[]>)(() => LegacyPath.Extract(Path.Combine(item.ArchivePath, entry.Path), archives.Open)))),
                data => WtdTextureDictionary.Load(data).Dictionary);
            var actor = new WadActorPreview(item.Name, preview.Model, binding, textures, Details: motionIssue,
                ModelMotion: modelMotion, MaterialAnimations: preview.MaterialAnimations);
            return (preview.Animation, actor);
        }
    }
}
