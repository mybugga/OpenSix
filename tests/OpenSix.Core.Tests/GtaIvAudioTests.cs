using System.Buffers.Binary;
using OpenSix.Core.Archives;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public sealed class GtaIvAudioTests
{
    [Fact]
    public void ReadsFullTrackIdsAndExportsBankPcmAndIma()
    {
        uint pcmId = 0xF4230123, imaId = 0x98010203;
        var audio = GtaIvAudio.Load(BuildBank((pcmId, 1, [0x34, 0x12, 0xFF, 0xFF], 2), (imaId, 0x400, [0x17], 2)),
            new Dictionary<uint, string> { [pcmId] = "CUE_PCM" });

        Assert.False(audio.IsStream);
        Assert.Equal(new[] { pcmId, imaId }, audio.Tracks.Select(track => track.Id));
        Assert.Equal("CUE_PCM", audio.TrackName("bank.ivaud", 0));
        Assert.Equal(new short[] { 0x1234, -1 }, audio.Tracks[0].Decode());
        Assert.Equal(new short[] { 11, 17 }, audio.Tracks[1].Decode());
        using var wave = new MemoryStream();
        audio.WriteWave(wave, "bank.ivaud", AwcPlaybackMode.Mono, 0);
        Assert.Equal("RIFF"u8.ToArray(), wave.ToArray()[..4]);
        Assert.Equal(new byte[] { 0x34, 0x12, 0xFF, 0xFF }, wave.ToArray()[44..]);
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(0x400u)]
    public void DecodesStreamBlocksWithPerChannelOffsetsAndImaState(uint codec)
    {
        byte[] bytes = BuildStream(codec);
        var audio = GtaIvAudio.Load(bytes);
        Assert.True(audio.IsStream);
        Assert.Equal("cue_RIGHT", audio.TrackName("cue.ivaud", 0));
        Assert.Equal(codec == 1 ? new short[] { 100, 110 } : new short[] { 100, 101 }, audio.Tracks[0].Decode());
        Assert.Equal(codec == 1 ? new short[] { 200, 210 } : new short[] { 200, 201 }, audio.Tracks[1].Decode());
        using var wave = new MemoryStream();
        audio.WriteWave(wave, "cue.ivaud", AwcPlaybackMode.Stereo);
        var data = wave.ToArray();
        Assert.Equal(200, BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(68)));
        Assert.Equal(100, BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(70)));
        Assert.Throws<InvalidDataException>(() => GtaIvAudio.Load(bytes[..^1]));
    }

    [Fact]
    public void RestoresTheAdvertisedImaStateInLaterStreamBlocks()
    {
        var audio = GtaIvAudio.Load(BuildStream(0x400, 2));
        Assert.Equal(new short[] { 100, 101, 110, 111 }, audio.Tracks[0].Decode());
        Assert.Equal(new short[] { 200, 201, 210, 211 }, audio.Tracks[1].Decode());
    }

    [Fact]
    public void FindsNamedAndUnresolvedTracksInNestedRpf3AndLooseAudio()
    {
        var directory = Directory.CreateTempSubdirectory("opensix-test-ivaud-");
        try
        {
            string outer = Path.Combine(directory.FullName, "outer.rpf");
            LegacyArchiveEditPath.Create(outer, LegacyArchiveFormat.Rpf2);
            LegacyArchiveEditPath.Update(outer, null, null, edit => edit.CreateArchive("audio.rpf", LegacyArchiveFormat.Rpf3));
            string nested = Path.Combine(outer, "audio.rpf");
            var names = Enumerable.Range(0, 11).Select(i => $"CUE_{i:D2}")
                .ToDictionary(GtaHash.Joaat, name => name);
            byte[] bank = BuildBank(names.Keys.Select(id => (id, 1u, new byte[] { 1, 0 }, 1)).ToArray());
            LegacyArchiveEditPath.Update(nested, null, null, edit =>
            {
                edit.AddFile("0xF234AE01", bank);
                return edit.AddFile("0xF234AE02", [1, 2, 3]);
            });
            string loose = Path.Combine(directory.FullName, "loose.ivaud");
            File.WriteAllBytes(loose, BuildBank((0xFFEEDDDD, 1, [7, 0], 1)));

            var hits = new List<SearchHit>();
            var errors = new List<Exception>();
            ArchiveSearch.RunIvAudioTracks(directory.FullName, SearchArea.Everywhere, ArchiveSearch.CreateMatcher("CUE_*"),
                path => LegacyArchive.Open(path), names, hits.Add, null, default, (_, error) => errors.Add(error));
            Assert.Empty(errors);
            Assert.Equal(new[] { 10, 1 }, hits.Select(hit => hit.AudioTracks.Count));
            Assert.All(hits, hit => Assert.Equal(Path.Combine(nested, "0xF234AE01"), hit.FullPath));
            Assert.Equal(bank, LegacyPath.Extract(hits[0].FullPath, path => LegacyArchive.Open(path), out var containingFormat));
            Assert.Equal(LegacyArchiveFormat.Rpf3, containingFormat);

            hits.Clear();
            ArchiveSearch.RunIvAudioTracks(directory.FullName, SearchArea.Everywhere, ArchiveSearch.CreateMatcher("0xFFEEDDDD"),
                path => LegacyArchive.Open(path), names, hits.Add, null, default);
            var hit = Assert.Single(hits);
            Assert.Equal(loose, hit.FullPath);
            Assert.Equal(new AudioSearchTrack(0xFFEEDDDD, "0xFFEEDDDD"), Assert.Single(hit.AudioTracks));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    static byte[] BuildBank(params (uint Id, uint Codec, byte[] Payload, int Samples)[] tracks)
    {
        const int table = 28;
        const int infoSize = 32;
        int details = table + 16 * tracks.Length;
        int payload = details + infoSize * tracks.Length;
        byte[] bytes = new byte[payload + tracks.Sum(track => track.Payload.Length)];
        Write(bytes, 0, table);
        Write(bytes, 0x10, (uint)tracks.Length);
        Write(bytes, 0x18, (uint)payload);
        int dataOffset = 0;
        for (int i = 0; i < tracks.Length; i++)
        {
            var track = tracks[i];
            int row = table + i * 16;
            int info = details + i * infoSize;
            Write(bytes, row, (uint)(i * infoSize));
            Write(bytes, row + 8, track.Id);
            Write(bytes, row + 12, infoSize);
            WriteTrack(bytes, info, track.Id, track.Codec, track.Payload.Length, track.Samples);
            Write(bytes, info, (uint)dataOffset);
            track.Payload.CopyTo(bytes, payload + dataOffset);
            dataOffset += track.Payload.Length;
        }
        return bytes;
    }

    static byte[] BuildStream(uint codec, int blocks = 1)
    {
        const int table = 48, details = 80, blockIndex = 256, payload = 0x800, blockSize = 0x1800;
        int infoSize = 0x38 + 3 * blocks;
        var bytes = new byte[payload + blockSize * blocks];
        Write(bytes, 0, blockIndex);
        Write(bytes, 8, (uint)blocks);
        Write(bytes, 0x0C, blockSize);
        Write(bytes, 0x14, table);
        Write(bytes, 0x1C, blockIndex);
        Write(bytes, 0x24, 2);
        Write(bytes, 0x2C, payload);
        for (int block = 0; block < blocks; block++)
        {
            int start = payload + block * blockSize;
            Write(bytes, blockIndex + block * 8 + 4, 22050);
            Write(bytes, start, 0x18);
            Write(bytes, start + 8, 0x38);
            Write(bytes, start + 0x10, 0x38);
        }
        for (int i = 0; i < 2; i++)
        {
            int row = table + i * 16;
            int info = details + i * infoSize;
            uint id = GtaHash.Joaat(i == 0 ? "cue_RIGHT" : "cue_LEFT");
            Write(bytes, row, (uint)(i * infoSize));
            Write(bytes, row + 8, id);
            Write(bytes, row + 12, (uint)infoSize);
            WriteTrack(bytes, info, id, codec, (codec == 1 ? 4 : 1) * blocks, 2 * blocks);
            Write(bytes, info + 0x34, (uint)blocks);
            for (int block = 0; block < blocks; block++)
            {
                int blockOffset = payload + block * blockSize;
                byte level = (byte)(100 + i * 100 + block * 10);
                bytes[info + 0x38 + 3 * block] = level;
                int blockRow = blockOffset + 0x18 + i * 16;
                Write(bytes, blockRow, (uint)i);
                Write(bytes, blockRow + 4, 1);
                Write(bytes, blockRow + 12, 2);
                Write(bytes, blockOffset + 0x38 + 8 * i, (uint)(block * 4096));
                Write(bytes, blockOffset + 0x38 + 8 * i + 4, (uint)(block * 4096 + 2));
                int audio = blockOffset + 0x800 * (i + 1);
                if (codec == 1)
                {
                    bytes[audio] = level;
                    bytes[audio + 2] = (byte)(level + 10);
                }
                else
                    bytes[audio] = 0x10;
            }
        }
        return bytes;
    }

    static void WriteTrack(byte[] bytes, int info, uint id, uint codec, int size, int samples)
    {
        Write(bytes, info + 8, id);
        Write(bytes, info + 0x0C, (uint)size);
        Write(bytes, info + 0x10, (uint)samples);
        Write(bytes, info + 0x14, uint.MaxValue);
        Write(bytes, info + 0x18, 22050);
        Write(bytes, info + 0x1C, codec);
    }

    static void Write(byte[] bytes, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
}
