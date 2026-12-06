using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

/// <summary>GTA VI cutscenes: takes (<c>.zcd</c>) and their animation dictionary sections (<c>.zad</c>).</summary>
public class Gta6CutsceneTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    static string StoryArchive => Path.Combine(Gta6Folder, "pack", "story000", "story000.rpf");

    sealed class Gta6CutsceneFactAttribute : FactAttribute
    {
        public Gta6CutsceneFactAttribute()
        {
            if (!File.Exists(StoryArchive) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    static Rpf9Keys? keys;
    static Rpf9Keys Keys => keys ??= Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;

    const string Take = "cin@air_final_ext_p0_t00";

    // anim/cinematic/anim/air_final.rpf: 80 takes and their 854 sections. Entries are found by the hash of their path
    // without its extension, whether or not their names are known.
    static (Rpf9Archive Story, Rpf9Archive Cutscene) OpenAirFinal()
    {
        var story = Rpf9Archive.Open(StoryArchive, Keys);
        ulong hash = Rpf9Names.Hash("anim/cinematic/anim/air_final");
        return (story, story.OpenNested(story.Entries.First(entry => entry.IsArchive && entry.NameHash == hash)));
    }

    static Rpf9Entry Find(Rpf9Archive archive, string name, uint kind) =>
        archive.Entries.First(entry => entry.NameHash == Rpf9Names.Hash(name) && entry.IsResource && entry.Flags == kind);

    static Gta6ClipDictionary LoadTake(Rpf9Archive archive, string name)
    {
        var entry = Find(archive, name, Gta6ClipDictionary.ResourceKind);
        return Gta6ClipDictionary.Load(archive.Extract(entry), entry.ResourceFlags!.Value);
    }

    // A section is an animation dictionary on its own: the root of the .zad is the dictionary, named <take>-<index>.
    [Gta6CutsceneFact]
    public void ReadsASectionOnItsOwn()
    {
        var (story, cutscene) = OpenAirFinal();
        using var _ = story;
        using var __ = cutscene;
        var entry = Find(cutscene, Take + "-1", Gta6AnimationDictionary.ResourceKind);
        var section = Gta6AnimationDictionary.Load(cutscene.Extract(entry), entry.ResourceFlags!.Value);
        Assert.Equal(Take + "-1", section.Name);
        Assert.Equal(GtaHash.Joaat(section.Name), section.Hash);
        var animation = Assert.Single(section.Animations);
        Assert.Equal("cinematic_q8@player@0@60_0", animation.Name);
        Assert.Equal(0x292B3E85ul, animation.Key);
        Assert.Equal(GtaHash.Joaat(animation.Name), (uint)animation.Key);
        Assert.Equal((456, 12), (animation.FrameCount, animation.Tracks.Count));
        Assert.Equal(60, animation.FramesPerSecond, 1e-3);
        Assert.Equal(Gta6ActorKind.Camera, Gta6Cutscene.Actor(animation.Name).Kind);

        // Opened on its own, each animation is a clip that plays it whole.
        var clip = Assert.Single(Gta6ClipDictionary.FromAnimations(section).Clips);
        Assert.Equal((animation.Name, animation.Duration, 456), (clip.Name, clip.Duration, clip.FrameCount));
        var motion = clip.DecodeMotion();
        Assert.Equal(12, motion.Tracks.Count);
        Assert.True(Vector4.Distance(animation.DecodeMotion().ReadFrame(5, 455), motion.Sample(5, clip.Duration)) < 1e-5f);
    }

    // A take names its sections after its own animation dictionary (<take>-0) and plays their animations: its actors and
    // camera cuts are clips, each playing one range of one animation per camera cut, the cuts one after another.
    [Gta6CutsceneFact]
    public void PlaysATakeWithItsSections()
    {
        var (story, cutscene) = OpenAirFinal();
        using var _ = story;
        using var __ = cutscene;
        var take = LoadTake(cutscene, Take);
        Assert.True(Gta6Cutscene.IsTake(take));
        Assert.Equal([Take + "-0", Take + "-1", Take + "-2", Take + "-3"], take.Sections.Select(section => section.Name));
        Assert.NotNull(take.Sections[0].Dictionary);
        Assert.Equal([1, 2, 3], take.MissingSections.Select(section => section.Index));
        Assert.Equal(["jet", "lucia", "raul", "rs_camera_2", "rs_camera_3"], take.Clips.Select(clip => clip.Name).Order());
        // Only the jet's animation is the take's own.
        Assert.Equal(["jet"], take.Clips.Where(clip => clip.Parts.All(part => part.Animation != null)).Select(clip => clip.Name));

        take = Gta6Cutscene.AttachSections(take, cutscene);
        Assert.Empty(take.MissingSections);
        Assert.All(take.Clips, clip => Assert.All(clip.Parts, part => Assert.NotNull(part.Animation)));

        var lucia = take.Clips.Single(clip => clip.Name == "lucia");
        Assert.Equal(new Gta6CutsceneActor(Gta6ActorKind.Woman, null, false), Gta6Cutscene.Actor(lucia));
        Assert.Equal(Gta6ActorKind.Man, Gta6Cutscene.Actor(take.Clips.Single(clip => clip.Name == "raul")).Kind);
        Assert.Equal(new Gta6CutsceneActor(Gta6ActorKind.Vehicle, "jet", false), Gta6Cutscene.Actor(take.Clips.Single(clip => clip.Name == "jet")));
        Assert.Equal(Gta6ActorKind.Camera, Gta6Cutscene.Actor(take.Clips.Single(clip => clip.Name == "rs_camera_2")).Kind);
        Assert.Equal("cinematic_q8@female@0@60_0", Assert.Single(lucia.Animations).Name);

        // Two camera cuts: 3.167 s of the animation from 4.417 s, then 4.4 s from its start.
        Assert.Equal(2, lucia.LayerCount);
        Assert.Equal(7.5667f, lucia.Duration, 1e-4f);
        Assert.Equal([(0, 0f, 4.41667f, 7.58333f), (1, 3.16667f, 0f, 4.4f)],
            lucia.Parts.Select(part => (part.Layer, MathF.Round(part.ClipStart, 5), MathF.Round(part.StartTime, 5), MathF.Round(part.EndTime, 5))));
        var cuts = take.Clips.Where(clip => clip.Name.StartsWith("rs_camera", StringComparison.Ordinal)).ToArray();
        Assert.Equal(lucia.Duration, cuts.Sum(cut => cut.Duration), 1e-4f);

        // Each cut plays its own range of the animation.
        var motion = lucia.DecodeMotion();
        var animation = lucia.Animations.Single().DecodeMotion();
        int track = motion.Tracks.ToList().FindIndex(entry => entry.Track.Type == Gta6ClipMatch.BoneRotation);
        int index = motion.Tracks[track].Index;
        Assert.True(Vector4.Distance(animation.Sample(index, 4.41667f + 1), motion.Sample(track, 1)) < 1e-4f);
        Assert.True(Vector4.Distance(animation.Sample(index, 1), motion.Sample(track, 3.16667f + 1)) < 1e-4f);
        Assert.True(Vector4.Distance(animation.Sample(index, 4.4f), motion.Sample(track, lucia.Duration)) < 1e-4f);
    }

    // Every take of a cutscene finds its sections, every clip resolves its animations, and the layers' durations add up to
    // the clip's.
    [Gta6CutsceneFact]
    public void ResolvesEveryTakeOfACutscene()
    {
        var (story, cutscene) = OpenAirFinal();
        using var _ = story;
        using var __ = cutscene;
        int takes = 0, clips = 0, parts = 0, sections = 0, decoded = 0;
        var kinds = new HashSet<Gta6ActorKind>();
        foreach (var entry in cutscene.Entries.Where(entry => entry.IsResource && entry.Flags == Gta6ClipDictionary.ResourceKind))
        {
            var take = Gta6ClipDictionary.Load(cutscene.Extract(entry), entry.ResourceFlags!.Value);
            Assert.True(Gta6Cutscene.IsTake(take), take.Name);
            take = Gta6Cutscene.AttachSections(take, cutscene);
            Assert.Empty(take.MissingSections);
            takes++;
            sections += take.Sections.Count - 1;
            foreach (var clip in take.Clips)
            {
                clips++;
                kinds.Add(Gta6Cutscene.Actor(clip).Kind);
                float start = 0;
                for (int layer = 0; layer < clip.LayerCount; layer++)
                {
                    var layerParts = clip.Parts.Where(part => part.Layer == layer).ToArray();
                    Assert.NotEmpty(layerParts);
                    foreach (var part in layerParts)
                    {
                        parts++;
                        Assert.NotNull(part.Animation);
                        Assert.Equal(start, part.ClipStart, 1e-4f);
                        Assert.InRange(part.EndTime, part.StartTime, part.Animation!.Duration + 1e-3f);
                    }
                    start += layerParts[0].Duration;
                }
                Assert.Equal(clip.Duration, start, 1e-3f);
            }
            // Decode a clip of every few takes through all its cuts.
            if (takes % 8 == 1)
            {
                var clip = take.Clips.MaxBy(clip => clip.LayerCount)!;
                var motion = clip.DecodeMotion();
                for (float time = 0; time <= clip.Duration; time += 0.25f)
                    for (int track = 0; track < motion.Tracks.Count; track++)
                        Assert.True(float.IsFinite(motion.Sample(track, time).Length()));
                decoded++;
            }
        }
        Assert.True(takes >= 60 && sections >= 800, $"{takes} takes, {sections} sections");
        Assert.True(clips > takes * 5 && parts > clips, $"{clips} clips, {parts} parts");
        Assert.Subset(kinds, new HashSet<Gta6ActorKind> { Gta6ActorKind.Camera, Gta6ActorKind.Man, Gta6ActorKind.Woman, Gta6ActorKind.Vehicle, Gta6ActorKind.Prop });
        Assert.True(decoded > 5);
    }

    static string PathList => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenSix", "Names", "gta6-paths.txt");

    sealed class Gta6PathListFactAttribute : FactAttribute
    {
        public Gta6PathListFactAttribute()
        {
            if (!File.Exists(StoryArchive) || !File.Exists(Path.Combine(Gta6Folder, "levels.rpf")) || !File.Exists(PathList))
                Skip = "The GTA VI Xbox Series files or OpenSix's GTA VI path list are not available.";
        }
    }

    // A take's vehicles are found by the name its animations give them, and their clips drive the vehicle's bones.
    [Gta6PathListFact]
    public void FindsTheVehiclesOfATake()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var index = Gta6ModelIndex.Build(Gta6Folder, Keys, Gta6ModelIndex.VehicleAndPropArchives(Rpf9Names.TryLoad(PathList).Paths));
        Assert.True(index.Count > 1000, $"{index.Count} models indexed in {watch.Elapsed}");
        var (story, cutscene) = OpenAirFinal();
        using var _ = story;
        using var __ = cutscene;
        var take = Gta6Cutscene.AttachSections(LoadTake(cutscene, "cin@air_final_ext_p1_t02"), cutscene);
        var vehicles = take.Clips.Select(clip => (Clip: clip, Actor: Gta6Cutscene.Actor(clip))).Where(row => row.Actor.Kind == Gta6ActorKind.Vehicle).ToArray();
        Assert.Equal(["calder", "hemming", "jet", "lurepredator", "rhode", "skivvy"], vehicles.Select(row => row.Actor.Model).Order());
        foreach (var (clip, actor) in vehicles.Where(row => row.Actor.Model is "jet" or "calder"))
        {
            var (name, file) = index.Load(Gta6Folder, Keys, actor.Model!) ?? throw new Xunit.Sdk.XunitException($"{actor.Model} was not found.");
            Assert.StartsWith(actor.Model!, name);
            var skeleton = file.Drawables.First(drawable => drawable.Skeleton is { Bones.Count: > 0 }).Model.Skeleton!;
            Assert.True(Gta6ClipMatch.Fit(clip, skeleton).MatchedBones > 0, $"{clip.Name} drives none of {name}'s bones");
        }
    }

    [Fact]
    public void NamesTheActorAnAnimationIsFor()
    {
        Assert.Equal(new Gta6CutsceneActor(Gta6ActorKind.Camera, null, false), Gta6Cutscene.Actor("pack:/cinematic_q8@player@0@60_0.anim"));
        Assert.Equal(new Gta6CutsceneActor(Gta6ActorKind.Man, null, false), Gta6Cutscene.Actor("cinematic_q8@biped@0@60_3"));
        Assert.Equal(new Gta6CutsceneActor(Gta6ActorKind.Man, null, false), Gta6Cutscene.Actor("cinematic_q8@male_bb@0@60_0"));
        Assert.Equal(new Gta6CutsceneActor(Gta6ActorKind.Woman, null, true), Gta6Cutscene.Actor("face_q8@female@0@60_1"));
        Assert.Equal(new Gta6CutsceneActor(Gta6ActorKind.Vehicle, "jet", false), Gta6Cutscene.Actor("cinematic_q8@jet-jet_mis_airport_heist_preset1@0@60_0"));
        Assert.Equal(new Gta6CutsceneActor(Gta6ActorKind.Prop, "prop_am_ticket_plane_01a", false), Gta6Cutscene.Actor("cinematic_q8@prop_am_ticket_plane_01a@0@60_0"));
        Assert.Equal(new Gta6CutsceneActor(Gta6ActorKind.Creature, "crb_gull_herringamerican_m_00", true),
            Gta6Cutscene.Actor("face_q8@crb_gull_herringamerican_m_00@0@60_0"));
    }
}
