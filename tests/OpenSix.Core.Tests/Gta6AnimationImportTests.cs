using System.Numerics;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public class Gta6AnimationImportTests
{
    static readonly uint Rotation = 0x98E1750C, Translation = 0xF791A95F;

    [Fact]
    public void WrittenDictionaryReadsBackThroughTheClipReader()
    {
        var clips = new[] { TestClip("wave", 47, 30), TestClip("bow", 120, 30), TestClip("spin_slow", 9, 15) };
        var (data, flags) = Gta6ClipDictionaryWriter.Write("o6_test_import", clips);
        Assert.Equal(0, data.Length % 16);
        Assert.Equal((ulong)data.Length, flags & 0xFFFFFFF0);

        var dictionary = Gta6ClipDictionary.Load(data, flags);
        Assert.Equal("o6_test_import", dictionary.Name);
        Assert.Equal(GtaHash.Joaat("o6_test_import"), dictionary.Hash);
        Assert.Equal(clips.Select(c => c.Name).Order(), dictionary.Clips.Select(c => c.Name).Order());
        foreach (var source in clips)
        {
            var clip = dictionary.Clips.Single(c => c.Name == source.Name);
            Assert.Equal((ulong)GtaHash.Joaat("o6_test_import") << 32 | GtaHash.Joaat(source.Name), clip.Key);
            Assert.Equal(Gta6ClipDictionary.LayeredClip, clip.Type);
            Assert.Equal((source.FrameCount - 1) / source.FramesPerSecond, clip.Duration, 4);
            var animation = Assert.Single(clip.Animations);
            Assert.Equal(source.FrameCount, animation.FrameCount);
            Assert.Equal(source.FramesPerSecond, animation.FramesPerSecond, 3);
            // Tracks come back sorted by (type, id), each frame within the encoder's tolerance.
            Assert.Equal(animation.Tracks.OrderBy(t => t.Type).ThenBy(t => t.BoneId), animation.Tracks);
            var motion = animation.DecodeMotion();
            for (int t = 0; t < source.Tracks.Count; t++)
            {
                int read = animation.Tracks.ToList().IndexOf(source.Tracks[t]);
                Assert.True(read >= 0);
                for (int f = 0; f < source.FrameCount; f++)
                {
                    Vector4 expected = source.Values[t][f], actual = motion.ReadFrame(read, f);
                    if (source.Tracks[t].Format == Gta6AnimationTrack.QuaternionFormat && Vector4.Dot(expected, actual) < 0)
                        actual = -actual;
                    Assert.True(Vector4.Distance(expected, actual) < 4e-3f, $"{source.Name} track {t} frame {f}: {expected} vs {actual}");
                }
            }
        }
    }

    [Fact]
    public void EncoderWritesMoverRefsTheGameDecodesThrough()
    {
        var clip = TestClip("mover", 20, 30);
        var tracks = clip.Tracks;
        int mt = tracks.ToList().FindIndex(t => t.Type == Gta6ClipDictionaryWriter.MoverTranslation);
        int mr = tracks.ToList().FindIndex(t => t.Type == Gta6ClipDictionaryWriter.MoverRotation);
        byte[] block = Gta6AnimationEncoder.Encode(tracks, clip.Values, 20, 0x1234, 5e-4f, 1e-3f, (mt, mr));
        Assert.Equal(11, block[0x1E]);
        int counts = block[0x1F];
        Assert.True(counts >> 4 > 0 && (counts & 15) > 0);
        // The refs sit after the channel table and cover the whole tail: 6 bytes per stored mover component.
        int tableEnd = BitConverter.ToInt32(block, 0x10);
        Assert.Equal(block.Length, tableEnd + 6 * ((counts >> 4) + (counts & 15)));
    }

    [Fact]
    public void AddonDictionaryEntriesAreNamedByTheBareDictionaryName()
    {
        // The name column of the o6_starwars "add" line the game loads from the mods folder.
        Assert.Equal(0x76161206DFD834F4UL, OpenSix.Core.Archives.Rpf9.Rpf9Names.Hash("o6_starwars"));
    }

    [Theory]
    [InlineData("mixamorig:LeftArm", "upperarm_l")]
    [InlineData("mixamorig:RightForeArm", "lowerarm_r")]
    [InlineData("mixamorig:LeftUpLeg", "thigh_l")]
    [InlineData("mixamorig:RightToeBase", "ball_r")]
    [InlineData("mixamorig:LeftShoulder", "clavicle_l")]
    [InlineData("Character1_RightHand", "hand_r")]
    [InlineData("Character1_LeftLeg", "calf_l")]
    [InlineData("upperarm_l", "upperarm_l")]
    [InlineData("calf_r", "calf_r")]
    [InlineData("Bip01 L UpperArm", "upperarm_l")]
    [InlineData("Bip01 R Thigh", "thigh_r")]
    [InlineData("Bip01 L Toe0", "ball_l")]
    [InlineData("SKEL_L_Forearm", "lowerarm_l")]
    [InlineData("SKEL_R_Foot", "foot_r")]
    [InlineData("Hips", "pelvis")]
    [InlineData("Bip01 Pelvis", "pelvis")]
    [InlineData("pelvis", "pelvis")]
    [InlineData("Head", "head")]
    public void MapsCommonRigBoneNames(string bone, string canonical)
    {
        var map = Gta6AnimationBoneMap.Map([bone], [-1]);
        Assert.Equal(canonical, Assert.Single(map).Value);
    }

    [Fact]
    public void MapsFingerJointsAndSpreadsTorsoChains()
    {
        string[] names = ["Hips", "Spine", "Spine1", "Spine2", "Neck", "Head", "LeftHand", "LeftHandIndex1", "LeftHandIndex2", "LeftHandIndex3", "LeftHandIndex4",
            "LeftHandThumb1", "LHipJoint", "LowerBack"];
        int[] parents = [-1, 13, 1, 2, 3, 4, 3, 6, 7, 8, 9, 6, 0, 0];   // CMU order: Hips, LowerBack, Spine, Spine1, Spine2
        var map = Gta6AnimationBoneMap.Map(names, parents);
        string Of(string n) => map.GetValueOrDefault(Array.IndexOf(names, n)) ?? "-";
        Assert.Equal("spine_01", Of("LowerBack"));
        Assert.Equal("spine_02", Of("Spine"));
        Assert.Equal("neck_01", Of("Neck"));
        Assert.Equal("index_01_l", Of("LeftHandIndex1"));
        Assert.Equal("index_03_l", Of("LeftHandIndex3"));
        Assert.Equal("-", Of("LeftHandIndex4"));
        Assert.Equal("thumb_01_l", Of("LeftHandThumb1"));
        Assert.Equal("-", Of("LHipJoint"));
        // Three spine bones (HumanIK, Mixamo) take the first, middle and last of the five slots.
        var mixamo = Gta6AnimationBoneMap.Map(["Hips", "Spine", "Spine1", "Spine2"], [-1, 0, 1, 2]);
        Assert.Equal(new[] { "pelvis", "spine_01", "spine_03", "spine_05" }, mixamo.OrderBy(p => p.Key).Select(p => p.Value));
    }

    [Fact]
    public void MapsGtavSpineByChainAndShiftsItsFingers()
    {
        // GTA V: four spine bones, one neck bone, fingers without metacarpals (Finger10 is the first knuckle).
        string[] names = ["SKEL_ROOT", "SKEL_Pelvis", "SKEL_Spine_Root", "SKEL_Spine0", "SKEL_Spine1", "SKEL_Spine2", "SKEL_Spine3", "SKEL_Neck_1", "SKEL_Head",
            "SKEL_L_Hand", "SKEL_L_Finger10", "SKEL_L_Finger11", "SKEL_L_Finger12", "SKEL_L_Finger00"];
        int[] parents = [-1, 0, 1, 2, 3, 4, 5, 6, 7, 6, 9, 10, 11, 9];
        var map = Gta6AnimationBoneMap.Map(names, parents);
        string Of(string n) => map.GetValueOrDefault(Array.IndexOf(names, n)) ?? "-";
        Assert.Equal(new[] { "spine_01", "spine_02", "spine_04", "spine_05" }, new[] { "SKEL_Spine0", "SKEL_Spine1", "SKEL_Spine2", "SKEL_Spine3" }.Select(Of));
        Assert.Equal("-", Of("SKEL_Spine_Root"));
        Assert.Equal("neck_01", Of("SKEL_Neck_1"));
        Assert.Equal("index_01_l", Of("SKEL_L_Finger10"));
        Assert.Equal("index_03_l", Of("SKEL_L_Finger12"));
        Assert.Equal("thumb_01_l", Of("SKEL_L_Finger00"));
        // GTA VI's own hands keep the metacarpal: Finger10 is it, Finger13 the last joint.
        var gta6 = Gta6AnimationBoneMap.Map(["SKEL_L_Finger10", "SKEL_L_Finger11", "SKEL_L_Finger13"], [-1, 0, 1]);
        Assert.Equal(new[] { "index_metacarpal_l", "index_01_l", "index_03_l" }, gta6.OrderBy(p => p.Key).Select(p => p.Value));
    }

    static string GtavFolder => Environment.GetEnvironmentVariable("OPENSIX_GTAV") ?? @"E:\Epic Games\Grand Theft Auto V Legacy";

    sealed class GtavFactAttribute : FactAttribute
    {
        public GtavFactAttribute()
        {
            if (!File.Exists(Path.Combine(GtavFolder, "x64c.rpf")) || !File.Exists(Path.Combine(OpenSix.Core.Crypto.GtaVKeys.DefaultDirectory, OpenSix.Core.Crypto.GtaVKeys.AesKeyFile)))
                Skip = "GTA V (PC) and its keys are not available.";
        }
    }

    [GtavFact]
    public void ReadsGtavClipsOntoTheStockPedSkeleton()
    {
        var skeleton = Gta6AnimationReaders.LoadGtavSkeleton(GtavFolder);
        Assert.Contains(skeleton.Bones, b => b.Name == "SKEL_L_UpperArm");
        var keys = OpenSix.Core.Crypto.GtaVKeys.LoadFromDirectory(OpenSix.Core.Crypto.GtaVKeys.DefaultDirectory);
        string ycd = Path.Combine(Path.GetTempPath(), $"opensix-test-{Guid.NewGuid():N}.ycd");
        using (var path = OpenSix.Core.Archives.Rpf7.Rpf7Path.Open(Path.Combine(GtavFolder, "x64c.rpf", "anim", "ingame", "clip_mp_.rpf", "mp_player_intsalute.ycd"), keys))
            File.WriteAllBytes(ycd, path.Archive.Extract((OpenSix.Core.Archives.Rpf7.Rpf7File)path.Entry));
        try
        {
            // The clip's body (30 fps) and finger (10 fps) parts play together: one source.
            var source = Assert.Single(Gta6AnimationReaders.ReadYcd(ycd, skeleton));
            Assert.Equal("mp_player_int_salute", source.Name);
            Assert.InRange(source.FrameCount, 90, 96);
            Assert.True(Gta6AnimationBoneMap.Map(source.Bones, source.Parents).Count >= 40);
            // Its root stands half a turn from the rest pose, as in GTA VI's clips.
            int root = Array.IndexOf(source.Bones, "SKEL_ROOT");
            Assert.True(source.FacesForward);
            Assert.InRange(MathF.Abs(Quaternion.Dot(source.Frames[0][root].Rotation, source.Rest[root].Rotation)), 0, 0.2f);
        }
        finally
        {
            File.Delete(ycd);
        }
    }

    [Fact]
    public void ReadsBvhHierarchyChannelsAndFrames()
    {
        string path = Path.Combine(Path.GetTempPath(), $"opensix-test-{Guid.NewGuid():N}.bvh");
        File.WriteAllText(path, """
            HIERARCHY
            ROOT Hips
            {
              OFFSET 0 90 0
              CHANNELS 6 Xposition Yposition Zposition Zrotation Xrotation Yrotation
              JOINT LeftUpLeg
              {
                OFFSET 10 0 0
                CHANNELS 3 Zrotation Xrotation Yrotation
                End Site
                {
                  OFFSET 0 -40 0
                }
              }
            }
            MOTION
            Frames: 2
            Frame Time: 0.0333333
            0 90 0 0 0 0 0 0 0
            5 91 2 0 90 0 0 0 45
            """);
        try
        {
            var bvh = Gta6AnimationReaders.ReadBvh(path);
            Assert.Equal(new[] { "Hips", "LeftUpLeg", "LeftUpLeg_end" }, bvh.Bones);
            Assert.Equal(new[] { -1, 0, 1 }, bvh.Parents);
            Assert.Equal(30, bvh.FramesPerSecond, 1);
            Assert.Equal(2, bvh.FrameCount);
            Assert.Equal(new Vector3(5, 91, 2), bvh.Frames[1][0].Translation);
            var hips = bvh.Frames[1][0].Rotation;
            Assert.True(MathF.Abs(MathF.Abs(Quaternion.Dot(hips, Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2))) - 1) < 1e-5f);
            var leg = bvh.Frames[1][1].Rotation;
            Assert.True(MathF.Abs(MathF.Abs(Quaternion.Dot(leg, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 4))) - 1) < 1e-5f);
            Assert.Equal(new Vector3(10, 0, 0), bvh.Frames[1][1].Translation);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReadsGltfNodeAnimationAtItsKeyRate()
    {
        // Two nodes; the child's rotation is keyed at 0, 0.5 and 1 s (90 degrees about Z by the end).
        float s = MathF.Sqrt(0.5f);
        var times = new float[] { 0, 0.5f, 1 };
        var rotations = new float[] { 0, 0, 0, 1, 0, 0, MathF.Sin(MathF.PI / 8), MathF.Cos(MathF.PI / 8), 0, 0, s, s };
        byte[] bin = [.. times.SelectMany(BitConverter.GetBytes), .. rotations.SelectMany(BitConverter.GetBytes)];
        string json = $$$"""
            {"asset":{"version":"2.0"},"nodes":[{"name":"Hips","children":[1]},{"name":"Spine","translation":[0,1,0]}],
             "buffers":[{"byteLength":{{{bin.Length}}},"uri":"data:application/octet-stream;base64,{{{Convert.ToBase64String(bin)}}}"}],
             "bufferViews":[{"buffer":0,"byteOffset":0,"byteLength":12},{"buffer":0,"byteOffset":12,"byteLength":48}],
             "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"SCALAR"},{"bufferView":1,"componentType":5126,"count":3,"type":"VEC4"}],
             "animations":[{"name":"turn","samplers":[{"input":0,"output":1}],"channels":[{"sampler":0,"target":{"node":1,"path":"rotation"}}]}]}
            """;
        string path = Path.Combine(Path.GetTempPath(), $"opensix-test-{Guid.NewGuid():N}.gltf");
        File.WriteAllText(path, json);
        try
        {
            var source = Assert.Single(Gta6AnimationReaders.ReadGltf(path));
            Assert.Equal(new[] { "Hips", "Spine" }, source.Bones);
            Assert.Equal(2, source.FramesPerSecond);
            Assert.Equal(3, source.FrameCount);
            Assert.Equal(new Vector3(0, 1, 0), source.Frames[2][1].Translation);
            Assert.True(MathF.Abs(MathF.Abs(Quaternion.Dot(source.Frames[2][1].Rotation, new Quaternion(0, 0, s, s))) - 1) < 1e-5f);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RetargetOntoItsOwnSkeletonReproducesThePose()
    {
        // A small GTA-named skeleton animated by itself: every driven bone must come back with the source's local rotation.
        string[] bones = ["SKEL_ROOT", "SKEL_Pelvis", "SKEL_Spine0", "SKEL_Spine1", "SKEL_Spine3", "SKEL_Spine5", "SKEL_Neck0", "SKEL_Head",
            "SKEL_L_Thigh", "SKEL_L_Calf", "SKEL_L_Foot", "SKEL_R_Thigh", "SKEL_R_Calf", "SKEL_R_Foot", "SKEL_L_UpperArm", "SKEL_L_Forearm", "SKEL_L_Hand"];
        int[] parents = [-1, 0, 0, 2, 3, 4, 5, 6, 1, 8, 9, 1, 11, 12, 5, 14, 15];
        Vector3[] offsets = [Vector3.Zero, Vector3.Zero, new(0, 0, 0.05f), new(0, 0, 0.1f), new(0, 0, 0.12f), new(0, 0, 0.12f), new(0, 0, 0.1f), new(0, 0, 0.1f),
            new(0.1f, 0, -0.05f), new(0, 0, -0.45f), new(0, 0, -0.42f), new(-0.1f, 0, -0.05f), new(0, 0, -0.45f), new(0, 0, -0.42f), new(0.18f, 0, 0), new(0.28f, 0, 0), new(0.25f, 0, 0)];
        var restRotation = bones.Select(_ => Quaternion.Identity).ToArray();
        var target = new Gta6TargetSkeleton(bones, parents, restRotation, offsets);
        var rest = offsets.Select(o => new Gta6SourcePose(Quaternion.Identity, o, Vector3.One)).ToArray();
        var frames = new Gta6SourcePose[10][];
        for (int f = 0; f < frames.Length; f++)
        {
            frames[f] = (Gta6SourcePose[])rest.Clone();
            frames[f][15] = rest[15] with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.12f * f) };
            frames[f][9] = rest[9] with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.08f * f) };
        }
        var source = new Gta6AnimationSource("self", bones, parents, rest, frames, 30, YUp: false);
        var (clip, mapped, _) = Gta6AnimationRetarget.Run(source, target, "self", new Gta6RetargetOptions(KeepRestFrames: true));
        Assert.True(mapped >= 14);
        Assert.Equal(10, clip.FrameCount);
        Vector4 Track(string bone, int f) => clip.Values[clip.Tracks.ToList().FindIndex(t => t.BoneId == GtaHash.Joaat(bone) && t.Type == Rotation)][f];
        for (int f = 0; f < 10; f++)
        {
            var forearm = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.12f * f);
            var calf = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.08f * f);
            Assert.True(MathF.Abs(MathF.Abs(Vector4.Dot(Track("SKEL_L_Forearm", f), new Vector4(forearm.X, forearm.Y, forearm.Z, forearm.W))) - 1) < 1e-4f);
            Assert.True(MathF.Abs(MathF.Abs(Vector4.Dot(Track("SKEL_L_Calf", f), new Vector4(calf.X, calf.Y, calf.Z, calf.W))) - 1) < 1e-4f);
        }
        // It faces +Y, half a turn from its rest pose; a source that has the turn already (GTA V's) keeps it.
        Assert.Equal(1, MathF.Abs(Track("SKEL_ROOT", 0).Z), 1e-4f);
        clip = Gta6AnimationRetarget.Run(source with { FacesForward = true }, target, "self", new Gta6RetargetOptions(KeepRestFrames: true)).Clip;
        Assert.Equal(1, MathF.Abs(Track("SKEL_ROOT", 0).W), 1e-4f);
        // The clip carries the stock mover channels.
        Assert.Contains(clip.Tracks, t => t.BoneId == 0 && t.Type == Gta6ClipDictionaryWriter.MoverTranslation);
        Assert.Contains(clip.Tracks, t => t.BoneId == 0 && t.Type == Gta6ClipDictionaryWriter.MoverRotation);
    }

    /// <summary>A clip of every track kind: a moving root (rotation and translation), a still bone, the mover and a float.</summary>
    static Gta6ClipSource TestClip(string name, int frames, float fps)
    {
        var tracks = new List<Gta6AnimationTrack>
        {
            new(GtaHash.Joaat("SKEL_ROOT"), Rotation, Gta6AnimationTrack.QuaternionFormat),
            new(GtaHash.Joaat("SKEL_ROOT"), Translation, Gta6AnimationTrack.Vector3Format),
            new(GtaHash.Joaat("SKEL_L_Hand"), Rotation, Gta6AnimationTrack.QuaternionFormat),
            new(GtaHash.Joaat("SKEL_Head"), Rotation, Gta6AnimationTrack.QuaternionFormat),
            new(0, Gta6ClipDictionaryWriter.MoverTranslation, Gta6AnimationTrack.Vector3Format),
            new(0, Gta6ClipDictionaryWriter.MoverRotation, Gta6AnimationTrack.QuaternionFormat),
            new(0, 0x60D0644C, Gta6AnimationTrack.FloatFormat),
        };
        var values = tracks.Select(_ => new Vector4[frames]).ToList();
        for (int f = 0; f < frames; f++)
        {
            float t = f / (float)frames;
            var spin = Quaternion.CreateFromYawPitchRoll(t * 2.5f, 0.3f * MathF.Sin(t * 6), -1.2f + t);
            values[0][f] = new Vector4(spin.X, spin.Y, spin.Z, spin.W);
            values[1][f] = new Vector4(0.2f * t, -0.05f, 1.1f * MathF.Sin(t * 3), 0);
            var hand = Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(1, 2, 3)), 3.0f * t - 1.5f);
            values[2][f] = new Vector4(hand.X, hand.Y, hand.Z, hand.W);
            values[3][f] = new Vector4(0, 0, MathF.Sqrt(0.5f), MathF.Sqrt(0.5f));
            values[4][f] = new Vector4(0, 0, 1, 0);
            values[5][f] = new Vector4(0, 0, 0, 1);
            values[6][f] = new Vector4(0.25f * t, 0, 0, 0);
        }
        return new Gta6ClipSource(name, fps, tracks, values);
    }
}
