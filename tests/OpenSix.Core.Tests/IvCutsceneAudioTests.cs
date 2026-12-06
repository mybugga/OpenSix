using System.Buffers.Binary;
using System.Text;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public sealed class IvCutsceneAudioTests
{
    [Fact]
    public void LoadsEpisodeSoundtrackAndUsesTheFirstSectionsAssetAndCameraOffsets()
    {
        var folder = Directory.CreateTempSubdirectory("opensix-cutscene-audio-");
        try
        {
            string root = folder.FullName;
            string cuts = CreateAudioGame(root);
            using var archive = LegacyArchive.Open(cuts);
            var sections = IvCutscene.Load(archive.Extract(archive.Entries.Single(item => item.Path == "sample.cut")));
            string name = Assert.IsType<string>(sections[0].AudioName);
            Assert.Equal("intro_voice", name);
            Assert.Null(sections[1].AudioName);
            var cue = IvCutsceneAudio.GetCueTime(sections.Take(1), filename =>
                WadFile.Load(archive.Extract(archive.Entries.Single(item => item.Path == filename))));
            Assert.Equal(399, cue.TotalMilliseconds);

            var episode = IvCutscene.Episodes[1];
            var fallback = IvCutsceneAudio.Load(root, episode, name, path => LegacyArchive.Open(path));
            Assert.Equal(100, fallback.Audio.Tracks[0].Decode()[0]);
            WriteAudio(root, episode.AudioSources[0], name, firstSample: 300);
            var primary = IvCutsceneAudio.Load(root, episode, name, path => LegacyArchive.Open(path));
            Assert.Equal(300, primary.Audio.Tracks[0].Decode()[0]);
            using var wave = new MemoryStream();
            primary.Audio.WriteWave(wave, primary.FileName, AwcPlaybackMode.Stereo);
            Assert.Equal(300, BinaryPrimitives.ReadInt16LittleEndian(wave.ToArray().AsSpan(44)));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    internal static string CreateAudioGame(string root)
    {
        string cuts = IvCutsceneTests.CreateGame(root);
        byte[] cut;
        using (var archive = LegacyArchive.Open(cuts))
            cut = archive.Extract(archive.Entries.Single(item => item.Path == "sample.cut"));
        string source = Encoding.ASCII.GetString(cut).Replace("\r\n", "\n").Replace(
            "[ANIM]\nmissing\n[/ANIM]", "[ANIM]\nintro\n[/ANIM]\n[CAMERA]\nintro_cam\n[/CAMERA]\n[AUDIO]\nintro_voice\n[/AUDIO]");
        LegacyArchiveEditPath.Update(cuts, null, null, edit =>
        {
            edit.Replace("sample.cut", Encoding.ASCII.GetBytes(source));
            return edit.AddFile("intro.wad", WadResourceWriter.Write(
                [new("intro_cam", GtaHash.JoaatUtf16("intro_cam"), 1, 1, 0.3998f, 0, 0, 0, [1], [])]));
        });
        WriteAudio(root, IvCutscene.Episodes[0].AudioSources[0], "intro_voice", firstSample: 100);
        return cuts;
    }

    static void WriteAudio(string root, IvCutsceneAudioSource source, string name, short firstSample)
    {
        string path = Path.GetFullPath(source.ArchivePath, root);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        LegacyArchiveEditPath.Create(path, LegacyArchiveFormat.Rpf3);
        string prefix = $"0x{GtaHash.JoaatUtf16(source.EntryPrefix):X8}";
        string member = $"{prefix}/0x{GtaHash.JoaatUtf16(name):X8}";
        const int data = 0x4C, sampleRate = 22050, sampleCount = sampleRate * 5;
        byte[] pcm = new byte[data + sampleCount * 2];
        Word(0, 0x1C);
        Word(0x10, 1);
        Word(0x18, data);
        Word(0x24, GtaHash.JoaatUtf16(name));
        Word(0x28, 0x20);
        Word(0x34, GtaHash.JoaatUtf16(name));
        Word(0x38, sampleCount * 2);
        Word(0x3C, sampleCount);
        Word(0x40, uint.MaxValue);
        Word(0x44, sampleRate);
        Word(0x48, 1);
        BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(data), firstSample);
        for (int i = 1; i < sampleCount; i++)
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(data + i * 2), (short)(1200 * Math.Sin(2 * Math.PI * 220 * i / sampleRate)));

        LegacyArchiveEditPath.Update(path, null, null, edit =>
        {
            edit.CreateFolder(prefix);
            return edit.AddFile(member, pcm);
        });

        void Word(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(pcm.AsSpan(offset), value);
    }
}
