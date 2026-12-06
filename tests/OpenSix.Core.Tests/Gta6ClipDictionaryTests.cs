using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public class Gta6ClipDictionaryTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6AnimationsFactAttribute : FactAttribute
    {
        public Gta6AnimationsFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "anim.rpf")) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    static Rpf9Archive OpenAnimations() =>
        Rpf9Archive.Open(Path.Combine(Gta6Folder, "anim.rpf"), Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!);

    static bool IsClipDictionary(Rpf9Entry entry) => entry.IsResource && entry.Flags == Gta6ClipDictionary.ResourceKind;

    [Gta6AnimationsFact]
    public void DecodesClipDictionariesFromAcrossAnimRpf()
    {
        using var anim = OpenAnimations();
        int archives = 0, dictionaries = 0, clips = 0, parts = 0, animations = 0, frames = 0, quaternions = 0;
        var kinds = new HashSet<uint>();
        // Every fourth nested archive that holds clip dictionaries (ingame, mega dictionaries, recordings), and three
        // dictionaries spread over each.
        foreach (var archiveEntry in anim.Entries.Where(entry => entry.IsArchive).Where((_, index) => index % 4 == 0))
        {
            using var archive = anim.OpenNested(archiveEntry);
            var entries = archive.Entries.Where(IsClipDictionary).ToArray();
            if (entries.Length == 0)
                continue;
            archives++;
            foreach (var entry in new[] { entries[0], entries[entries.Length / 2], entries[^1] }.Distinct())
            {
                var dictionary = Gta6ClipDictionary.Load(archive.Extract(entry), entry.ResourceFlags!.Value);
                dictionaries++;
                Assert.Equal(GtaHash.Joaat(dictionary.Name), dictionary.Hash);
                Assert.NotEmpty(dictionary.Clips);
                foreach (var clip in dictionary.Clips)
                {
                    clips++;
                    // The key's low word is the joaat of the clip name's last part.
                    Assert.Equal(GtaHash.Joaat(clip.Name[(clip.Name.LastIndexOf('/') + 1)..]), (uint)clip.Key);
                    Assert.NotEmpty(clip.Parts);
                    foreach (var part in clip.Parts)
                    {
                        parts++;
                        Assert.NotNull(part.Animation);
                        Assert.Equal(clip.Duration, (part.EndTime - part.StartTime) / part.Rate, 1e-3);
                        Assert.Equal(part.StartTime, part.AnimationTime(0), 1e-3);
                        Assert.Equal(part.EndTime, part.AnimationTime(clip.Duration), 1e-3);
                    }
                    var motion = clip.DecodeMotion();
                    Assert.Equal(clip.Parts.SelectMany(part => part.Animation!.Tracks).Select(track => (track.BoneId, track.Type)).Distinct().Count(),
                        motion.Tracks.Count);
                    for (int track = 0; track < motion.Tracks.Count; track++)
                        foreach (float time in new[] { 0, clip.Duration / 3, clip.Duration })
                            AssertValue(motion.Tracks[track].Track, motion.Sample(track, time));
                }
                foreach (var animation in dictionary.Animations)
                {
                    animations++;
                    frames += animation.FrameCount;
                    var motion = animation.DecodeMotion();
                    for (int track = 0; track < animation.Tracks.Count; track++)
                    {
                        kinds.Add(animation.Tracks[track].Type);
                        for (int frame = 0; frame < animation.FrameCount; frame++)
                        {
                            AssertValue(animation.Tracks[track], motion.ReadFrame(track, frame));
                            if (animation.Tracks[track].Format == Gta6AnimationTrack.QuaternionFormat)
                                quaternions++;
                        }
                    }
                }
            }
        }
        Assert.True(archives >= 25, $"only {archives} archives");
        Assert.True(dictionaries >= 70 && clips > dictionaries && parts > clips, $"{dictionaries} dictionaries, {clips} clips, {parts} parts");
        Assert.True(animations > 100 && frames > 50000 && quaternions > 1000000, $"{animations} animations, {frames} frames, {quaternions} quaternions");
        Assert.Contains(0x98E1750Cu, kinds); // boneRotation
        Assert.Contains(0xF791A95Fu, kinds); // boneTranslation
    }

    static void AssertValue(Gta6AnimationTrack track, Vector4 value)
    {
        Assert.True(float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z) && float.IsFinite(value.W));
        // Quaternions are unit length once decoded (stored, derived or normalized as the game does).
        if (track.Format == Gta6AnimationTrack.QuaternionFormat)
            Assert.InRange(value.Length(), 1 - 1e-4f, 1 + 1e-4f);
        for (int i = track.ComponentCount; i < 4; i++)
            Assert.Equal(0, value[i]);
    }

    [Gta6AnimationsFact]
    public void MatchesTheReferenceDecoder()
    {
        using var anim = OpenAnimations();
        // anim/ingame/recordings/clip_recordings_script: a two-sequence animation using every channel kind the game does
        // (0, 1, 2, 4, 5, 7, 8 and the lane-coded 10).
        using var archive = anim.OpenNested(anim.Entries[133]);
        var dictionary = archive.Entries.Where(IsClipDictionary)
            .Select(entry => Gta6ClipDictionary.Load(archive.Extract(entry), entry.ResourceFlags!.Value))
            .First(dictionary => dictionary.Name == "recordings@script@story@robtr@swat_van_crash@main");
        Assert.Equal(0x243FAE98u, dictionary.Hash);
        Assert.Equal(["riot_0", "tailgater_0"], dictionary.Clips.Select(clip => clip.Name).Order());
        var clip = dictionary.Clips.Single(clip => clip.Name == "tailgater_0");
        Assert.Equal(0x243FAE985CE6A597ul, clip.Key);
        Assert.Equal(12.633333f, clip.Duration, 1e-5f);
        var part = Assert.Single(clip.Parts);
        Assert.Equal((0f, 12.633333f, 1f), (part.StartTime, part.EndTime, part.Rate));

        var animation = part.Animation!;
        Assert.Equal("biped_q5@wagonprison01x@0@30_1", animation.Name);
        Assert.Equal((380, 191, 2, 17), (animation.FrameCount, animation.SequenceStride, animation.SequenceCount, animation.Tracks.Count));
        Assert.Equal(30, animation.FramesPerSecond, 1e-3);
        Assert.Equal(new Gta6AnimationTrack(0x07F7A965, 0x98E1750C, 0), animation.Tracks[6]);
        Assert.Equal(new Gta6AnimationTrack(0, 0x7E58C0A0, 2), animation.Tracks[5]);

        // Values from zcd6.py (Python, in double precision): frame 191 is the sequences' shared frame, read from the first.
        (int Track, int Frame, float X, float Y, float Z, float W)[] expected =
        [
            (0, 0, -0.00275256531f, 0.00254695676f, -0.878800035f, 0.477175477f),
            (0, 191, -0.00275256531f, 0.00254695676f, -0.878800035f, 0.477175477f),
            (0, 192, -0.00281581922f, 0.00255769144f, -0.878802379f, 0.477170733f),
            (0, 300, -0.0855256717f, 0.0186055262f, -0.994931866f, 0.0494952132f),
            (0, 379, -0.0117656012f, -0.00741841363f, -0.951162228f, 0.308377939f),
            (5, 0, -857.915466f, -1151.17041f, 2.88261366f, 0f),
            (5, 192, -857.915466f, -1151.17041f, 2.88264507f, 0f),
            (5, 300, -845.401766f, -1119.20037f, 2.19998369f, 0f),
            (5, 379, -846.366468f, -1115.32234f, 2.15467431f, 0f),
            (6, 0, 0f, 0.999976215f, -0.00689280171f, 0.000244140624f),
            (6, 191, 0f, 0.999975321f, -0.00689279554f, 0.00135922233f),
            (6, 192, 0f, 0.99997508f, -0.00691674511f, 0.00141386055f),
            (6, 300, 0f, 0.890869262f, 0.454259792f, -2.01727046e-05f),
            (6, 379, 0f, 0.904772183f, -0.425895876f, -2.01723895e-05f),
            (10, 0, 0f, 0.999990164f, -0.004428579f, 0.000244140625f),
            (10, 192, 0f, 0.999989986f, -0.00435846759f, 0.00101570763f),
            (10, 300, 0f, 0.636660281f, -0.771144177f, 0.000587226781f),
            (10, 379, 0f, 0.949011313f, -0.31524201f, -5.54627834e-05f),
            (11, 0, -0.00263811951f, 0f, 0f, 0.99999652f),
            (11, 192, -0.00268214073f, 0f, 0f, 0.999996403f),
            (11, 300, 0.384454319f, 0f, 0f, -0.923144017f),
            (11, 379, 0.999668204f, 0f, 0f, -0.025758133f),
            (16, 0, -0.00505757565f, 0f, 0f, 0.99998721f),
            (16, 192, -0.00513636332f, 0f, 0f, 0.999986809f),
            (16, 300, 0.920807445f, 0f, 0f, -0.390017499f),
            (16, 379, 0.930858679f, 0f, 0f, -0.36537942f),
        ];
        var motion = animation.DecodeMotion();
        foreach (var (track, frame, x, y, z, w) in expected)
        {
            var value = motion.ReadFrame(track, frame);
            var reference = new Vector4(x, y, z, w);
            // Single precision against double: within a few units in the last place of the larger values.
            for (int i = 0; i < 4; i++)
                Assert.True(Math.Abs(value[i] - reference[i]) <= 2e-6f * Math.Max(1, Math.Abs(reference[i])),
                    $"track {track} frame {frame}: {value} != {reference}");
        }
        // The clip plays the animation from its start at its own rate: sampling on a frame gives the frame.
        Assert.True(Vector4.Distance(motion.ReadFrame(6, 300), clip.DecodeMotion().Sample(6, 10f)) < 1e-4f);
    }
}
