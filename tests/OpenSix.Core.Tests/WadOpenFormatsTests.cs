using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Hashing;
using static OpenSix.Core.Formats.GtaIv.WadOpenFormats;

namespace OpenSix.Core.Tests;

public class WadOpenFormatsTests
{
    [Fact]
    public void ExportsOnlyTheSelectedClipAndReimportsItsMetadataAndSamples()
    {
        var folder = Directory.CreateTempSubdirectory("opensix-oad-selected-");
        try
        {
            var wad = WadFile.Load(CreateSelectionFixture());
            var selected = Assert.Single(wad.Animations, animation => animation.Name == "turn");
            string descriptor = Path.Combine(folder.FullName, "selected.oad");
            var unrelated = WadFile.Load(CreateSelectionFixture()).Animations[0];
            Assert.Throws<ArgumentException>(() => ExportClip(descriptor, wad, unrelated));
            Assert.Empty(Directory.EnumerateFileSystemEntries(folder.FullName));
            uint eventHash = GtaHash.JoaatUtf16("fixture_sound");
            ExportClip(descriptor, wad, selected, (_, hash) => hash == eventHash ? "fixture_sound" : null);

            string sidecar = Path.Combine(folder.FullName, "selected", "turn.onim");
            Assert.Equal("Version 1 2\r\n{\r\n\tcrAnimation selected\\turn.onim\r\n}\r\n", File.ReadAllText(descriptor));
            Assert.Equal(sidecar, Assert.Single(Directory.GetFiles(Path.GetDirectoryName(sidecar)!)));
            Assert.Contains("fixture_sound", File.ReadAllText(sidecar));

            var rebuilt = WadFile.Load(Import(descriptor));
            var clip = Assert.Single(rebuilt.Animations);
            Assert.Equal(selected.Name, clip.Name);
            Assert.Equal(selected.Hash, clip.Hash);
            Assert.Equal(selected.FrameCount, clip.FrameCount);
            Assert.Equal(selected.Duration, clip.Duration);
            Assert.Equal(selected.Flags, clip.Flags);
            Assert.Equal(selected.ExtraFlags, clip.ExtraFlags);
            var floatTrack = Assert.Single(clip.Tracks, track => track.Usage == 0);
            var floats = Assert.IsType<WadTrackSampler>(rebuilt.CreateSampler(clip, floatTrack));
            Assert.Equal(new System.Numerics.Vector4(3, 4, 5, 0), floats.ReadFrame(1));
            var soundTrack = Assert.Single(clip.Tracks, track => track.HasEventHashes);
            var hashes = Assert.IsType<WadUIntTrackSampler>(rebuilt.CreateUIntSampler(clip, soundTrack));
            Assert.Equal(eventHash, hashes.ReadFrame(0));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    internal static byte[] CreateSelectionFixture() => WadResourceWriter.Write(
    [
        new("idle", GtaHash.JoaatUtf16("idle"), 1, 1, 0.3f, 0, 0, 0, [1], []),
        new("turn", GtaHash.JoaatUtf16("turn"), 2, 2, 0.6f, 0x103, 0x80, 0, [2],
        [
            new(0, 0, 10, [new(0, [new(0, false, 3, new float[] { 0, 0, 0, 3, 4, 5 }
                .Select(BitConverter.SingleToUInt32Bits).ToArray())])]),
            new(131, 3, 0, [new(0, [new(3, true, 1, [GtaHash.JoaatUtf16("fixture_sound")])])]),
        ]),
    ]);

    [Theory]
    [InlineData(LegacyArchiveFormat.Img3, "img")]
    [InlineData(LegacyArchiveFormat.Rpf2, "rpf")]
    public void ExportsAnimationSidecarsFromLegacyArchiveResources(LegacyArchiveFormat format, string extension)
    {
        var directory = Directory.CreateTempSubdirectory("opensix-oad-test-");
        try
        {
            string archivePath = Path.Combine(directory.FullName, "anim." + extension);
            LegacyArchiveEditPath.Create(archivePath, format);
            LegacyArchiveEditPath.Update(archivePath, null, null,
                archive => archive.AddFile("sample.wad", WadPlaybackTests.CreatePlaybackFixture()));
            using var archive = LegacyArchive.Open(archivePath);
            var file = Assert.Single(archive.Entries, entry => !entry.IsDirectory);
            string descriptor = Path.Combine(directory.FullName, "sample.oad");
            WadOpenFormats.Export(descriptor, archive.Extract(file));

            Assert.Equal("Version 1 2\r\n{\r\n\tcrAnimation sample\\sample.onim\r\n}\r\n", File.ReadAllText(descriptor));
            string onim = File.ReadAllText(Path.Combine(directory.FullName, "sample", "sample.onim"));
            Assert.StartsWith("Version 8 2\r\n{\r\n", onim);
            Assert.Contains("\tFrames 7\r\n\tSequenceFrameLimit 3\r\n", onim);
            Assert.Contains("\tSequences 4 4\r\n\tMaterialID -1\r\n", onim);
            Assert.Contains("CameraFOV Float 0", onim);
            Assert.Contains("\t\t\t\t4100.00000000\r\n\t\t\t\t2056.00000000", onim);
            Assert.Contains("BonePosition Float3 10", onim);
            Assert.Contains("FramesData SingleChannel Static", onim);
            Assert.Contains("70.00000000 80.00000000 90.00000000", onim);
            Assert.Contains("BoneRotation Float4 0", onim);
            Assert.Contains("0.00000000 0.00000000 1.00000000 0.00000000", onim);
            Assert.Contains("FramesData MultiChannel", onim);
            Assert.Contains("channel Static\r\n\t\t\t\t{\r\n\t\t\t\t\t-2.00000000", onim);
            Assert.Throws<IOException>(() => WadOpenFormats.Export(descriptor, archive.Extract(file)));

            byte[] rebuilt = WadOpenFormats.Import(descriptor);
            var original = WadFile.Load(archive.Extract(file));
            var imported = WadFile.Load(rebuilt);
            var first = Assert.Single(original.Animations);
            var second = Assert.Single(imported.Animations);
            Assert.Equal(first.Name, second.Name);
            Assert.Equal(first.Duration, second.Duration);
            Assert.Equal(first.Flags, second.Flags);
            Assert.Equal(first.ExtraFlags, second.ExtraFlags);
            Assert.Equal(first.OpenFormatsField10, second.OpenFormatsField10);
            Assert.Equal(first.FrameCount, second.FrameCount);
            Assert.Equal(first.SequenceFrameLimit, second.SequenceFrameLimit);
            Assert.Equal(first.Sequences.Select(sequence => sequence.FrameCount), second.Sequences.Select(sequence => sequence.FrameCount));
            Assert.Equal(first.Tracks.Count, second.Tracks.Count);
            for (int track = 0; track < first.Tracks.Count; track++)
            {
                var expected = Assert.IsType<WadTrackSampler>(original.CreateSampler(first, first.Tracks[track]));
                var actual = Assert.IsType<WadTrackSampler>(imported.CreateSampler(second, second.Tracks[track]));
                Assert.Equal(expected.ComponentCount, actual.ComponentCount);
                for (int frame = 0; frame < expected.FrameCount; frame++)
                    Assert.Equal(expected.ReadFrame(frame), actual.ReadFrame(frame));
            }
            var skeleton = Assert.IsType<OpenSix.Core.Formats.Gtav.Skeleton>(WftFragment.Load(WftTestFixture.Create(), "model.wft").Skeleton);
            Assert.Equal(2, imported.BindActor(second, skeleton).MatchedTrackCount);
            string rebuiltDescriptor = Path.Combine(directory.FullName, "rebuilt.oad");
            WadOpenFormats.Export(rebuiltDescriptor, rebuilt);
            Assert.Equal(onim, File.ReadAllText(Path.Combine(directory.FullName, "rebuilt", "sample.onim")));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void ExpandsUnsignedRunLengthChannelsForOnimAndReimportsTheSamples()
    {
        var folder = Directory.CreateTempSubdirectory("opensix-oad-runs-");
        try
        {
            string descriptor = Path.Combine(folder.FullName, "runs.oad");
            WadOpenFormats.Export(descriptor, WadPlaybackTests.CreatePlaybackFixture(runLength: true));
            string onim = File.ReadAllText(Path.Combine(folder.FullName, "runs", "sample.onim"));
            Assert.Contains("ActionFlags UInt 0", onim);
            Assert.Contains("\t\t\t\t2882400018\r\n\t\t\t\t2882400018\r\n\t\t\t\t2882400018\r\n\t\t\t\t1\r\n", onim);
            var imported = WadOpenFormats.Import(descriptor);
            string rebuilt = Path.Combine(folder.FullName, "rebuilt.oad");
            WadOpenFormats.Export(rebuilt, imported);
            Assert.Equal(onim, File.ReadAllText(Path.Combine(folder.FullName, "rebuilt", "sample.onim")));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void PreservesNamedAndRawEventHashesAcrossAnOnimAndRpf2RoundTrip()
    {
        var folder = Directory.CreateTempSubdirectory("opensix-oad-events-");
        try
        {
            string descriptor = Path.Combine(folder.FullName, "source.oad");
            File.WriteAllText(descriptor, "Version 1 2\n{\n  crAnimation events.onim\n}\n");
            File.WriteAllText(Path.Combine(folder.FullName, "events.onim"), """
                Version 8 2
                {
                    Frames 4
                    SequenceFrameLimit 3
                    Duration 0.15
                    Sequences 4
                    Animation
                    {
                        AudioEvent UInt 0
                        {
                            FramesData SingleChannel Static
                            {
                                play_sample
                            }
                        }
                        FacialAnimation UInt 0
                        {
                            FramesData UnknownType_3
                            {
                                channel
                                {
                                    0x00000000
                                    default_face
                                    0xF0123456
                                    0x00000000
                                }
                            }
                        }
                        ActionFlags UInt 0
                        {
                            FramesData SingleChannel Static
                            {
                                4294967295
                            }
                        }
                    }
                }
                """);
            byte[] resource = WadOpenFormats.Import(descriptor);
            string path = Path.Combine(folder.FullName, "events.rpf");
            LegacyArchiveEditPath.Create(path, LegacyArchiveFormat.Rpf2);
            LegacyArchiveEditPath.Update(path, null, null, edit => edit.AddFile("events.wad", resource));
            using var archive = LegacyArchive.Open(path);
            byte[] extracted = archive.Extract(Assert.Single(archive.Entries, item => !item.IsDirectory));

            uint sound = GtaHash.Joaat("play_sample"), face = GtaHash.Joaat("default_face");
            var expected = new uint[][]
            {
                [sound, sound, sound, sound], [0, face, 0xF0123456, 0],
                [uint.MaxValue, uint.MaxValue, uint.MaxValue, uint.MaxValue],
            };
            CheckSamples(extracted);
            string exported = Path.Combine(folder.FullName, "export.oad");
            WadOpenFormats.Export(exported, extracted, (track, hash) => (track.Usage, hash) switch
            {
                (131, _) when hash == sound => "play_sample",
                (134, _) when hash == face => "default_face",
                (134, 0xF0123456) => "incorrect_resolution",
                _ => null,
            });
            string onim = File.ReadAllText(Path.Combine(folder.FullName, "export", "events.onim"));
            Assert.Contains("AudioEvent UInt 0", onim);
            Assert.Contains("FacialAnimation UInt 0", onim);
            Assert.Contains("FramesData UnknownType_3", onim);
            Assert.Contains("play_sample", onim);
            Assert.Contains("default_face", onim);
            Assert.Contains("0xF0123456", onim);
            Assert.Contains("4294967295", onim);
            Assert.DoesNotContain("incorrect_resolution", onim);
            CheckSamples(WadOpenFormats.Import(exported));

            void CheckSamples(byte[] data)
            {
                var wad = WadFile.Load(data);
                var animation = Assert.Single(wad.Animations);
                Assert.Equal(new[] { true, true, false }, animation.Tracks.Select(track => track.HasEventHashes));
                for (int i = 0; i < expected.Length; i++)
                {
                    var sampler = Assert.IsType<WadUIntTrackSampler>(wad.CreateUIntSampler(animation, animation.Tracks[i]));
                    Assert.Equal(expected[i], Enumerable.Range(0, sampler.FrameCount).Select(sampler.ReadFrame));
                }
            }
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void SamplesAndExportsRunLengthAudioEventHashesWithoutANameList()
    {
        var folder = Directory.CreateTempSubdirectory("opensix-oad-event-runs-");
        try
        {
            byte[] resource = WadPlaybackTests.CreatePlaybackFixture(runLength: true, unsignedUsage: 131);
            var wad = WadFile.Load(resource);
            var clip = Assert.Single(wad.Animations);
            var track = Assert.Single(clip.Tracks, track => track.HasEventHashes);
            var sampler = Assert.IsType<WadUIntTrackSampler>(wad.CreateUIntSampler(clip, track));
            Assert.Equal(new uint[] { 0xABCDEF12, 0xABCDEF12, 0xABCDEF12, 1, 1, 1, 1 },
                Enumerable.Range(0, sampler.FrameCount).Select(sampler.ReadFrame));
            string descriptor = Path.Combine(folder.FullName, "runs.oad");
            WadOpenFormats.Export(descriptor, resource);
            string onim = File.ReadAllText(Path.Combine(folder.FullName, "runs", "sample.onim"));
            Assert.Contains("AudioEvent UInt", onim);
            Assert.Contains("0xABCDEF12", onim);
            var rebuilt = WadFile.Load(WadOpenFormats.Import(descriptor));
            var rebuiltClip = Assert.Single(rebuilt.Animations);
            var rebuiltSampler = Assert.IsType<WadUIntTrackSampler>(rebuilt.CreateUIntSampler(rebuiltClip,
                Assert.Single(rebuiltClip.Tracks, track => track.HasEventHashes)));
            Assert.Equal(Enumerable.Range(0, sampler.FrameCount).Select(sampler.ReadFrame),
                Enumerable.Range(0, rebuiltSampler.FrameCount).Select(rebuiltSampler.ReadFrame));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void ImportsUvMaterialFromTheNativeClipNameAndRejectsADifferentMaterialId()
    {
        var folder = Directory.CreateTempSubdirectory("opensix-oad-uv-");
        try
        {
            string descriptor = Path.Combine(folder.FullName, "source.oad");
            WadOpenFormats.Export(descriptor, WadPlaybackTests.CreatePlaybackFixture());
            string source = File.ReadAllText(Path.Combine(folder.FullName, "source", "sample.onim"));
            File.WriteAllText(descriptor, "Version 1 2\n{\n  crAnimation sample_uv_16.onim\n}\n");
            string onim = Path.Combine(folder.FullName, "sample_uv_16.onim");
            File.WriteAllText(onim, source.Replace("MaterialID -1", "MaterialID 33"));
            Assert.Contains("must use MaterialID 16", Assert.Throws<InvalidDataException>(() => WadOpenFormats.Import(descriptor)).Message);
            File.WriteAllText(onim, source.Replace("MaterialID -1", "MaterialID 16"));
            var animation = Assert.Single(WadFile.Load(WadOpenFormats.Import(descriptor)).Animations);
            Assert.Equal("sample_uv_16", animation.Name);
            Assert.Equal(GtaHash.Joaat("sample") + 17, animation.Hash);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void PreservesTheOutputFolderWhenAChannelCannotBeConverted()
    {
        var directory = Directory.CreateTempSubdirectory("opensix-oad-unsupported-");
        try
        {
            string descriptor = Path.Combine(directory.FullName, "sample.oad");
            Assert.Throws<NotSupportedException>(() => WadOpenFormats.Export(descriptor, WadFileTests.CreateFixture()));
            Assert.Contains("no stored name", Assert.Throws<InvalidDataException>(() =>
                WadOpenFormats.Export(descriptor, WadPlaybackTests.CreatePlaybackFixture(unnamed: true))).Message);
            Assert.Empty(Directory.EnumerateFileSystemEntries(directory.FullName));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
