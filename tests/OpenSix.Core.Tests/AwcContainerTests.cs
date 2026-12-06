using System.Buffers.Binary;
using System.Text;
using OpenSix.Core.Archives;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Archives.Rpf8;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Formats.Rdr2;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public class AwcContainerTests
{
    sealed record Entry(uint Id, params (byte Kind, byte[] Data)[] Chunks);

    // Four mono MPEG Layer III frames per clip. Generated from 48 kHz sine tones at 1 kHz and 3 kHz.
    // FFmpeg with libmp3lame, 32 kbit/s, no Xing or ID3 headers.
    static readonly byte[] MpegTone1000 = Convert.FromBase64String(
        "//sUxAAAA9AlVnSQgDCYiKmDNHAAKcbAAnOc5z3+1yMLgmKydubvg+fxAGOD/U78/ynh99mHfv9lniGvRli7Rli6ZEAhsmz6bPhCDnwejw2/GwK8JA03yp1S/XfgFroC" +
        "//sUxAMDxOArKB3kgCBdlWBBcBbIBNMCAC8SAtBAHZhNBpmE8miYv4bRhMgYKql5UIXeFIia+EQCsGBiXhHp3Bhlj/9//LP4WO///+GVw3bp2iKhMHQAYwTAdjBqA+MG" +
        "//sUxAkABhgtHBXngCCfiGjXNqAAsMMxSxgzDlpnMLccgxAAADBJArMBcCMDAbxh4N9H3ABJIAA/f7VIsSDyxLweWJe+KRZWF+VhfigchB4AsCv+Nx4POAz/pKJlaYmJ" +
        "//sUxAIDxJQzShzDAAgAADSAAAAEiJINQBQASc2IIAoAIAIERFMQYBEiRJKgoFBQUFBgoK/lTEFNRTMuMTAwVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVV");

    static readonly byte[] MpegTone3000 = Convert.FromBase64String(
        "//sUxAAAA9gDebQRgDieC+rDBUAAtt1ttoFwAAAw8PD05AAADPjh4f+Bn+GAH/rw8P//kMbwIvhQHzIveQImRzfwSDgWgi4QiDBh6EQYMPSKmReLyPwVEQV/BVX/////" +
        "//sUxAIDxIBbLBwOgAgpCaAAAN2A5vCmfaH1hQQCZhsK5itkp2AZJl4N4OD1hhZp5q8O2QrL//4R43wZayf6lf///9QxSRNId+hgAAwIAKDACADMCMKUxmySzFr71OpQ" +
        "//sUxBAAB7BjFBQPAACmDekDC0AAkkwfByDFwC+MHgGQwEgLzA7AdMA8AtI5XjwQLL8/AAAPFAD8AxfyYIp+eJsVuEWIM8QixBniCFiB0CIcf/5PmBcd+fej/ehyNtpE" +
        "//sUxAIDxLBVXZwRgAgAADSAAAAEAQAEIQhCEIRCEIQhCEqqqqqqzMzMwZtgICFMFBIL/4hQ1UxBTUUzLjEwMFVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVV");

    [Fact]
    public void DecodesAnEnhancedMpegBankToItsAdvertisedSampleCount()
    {
        const int sampleCount = 4321;
        var awc = AwcContainer.Load(Container(0, new Entry(0x101,
            (0xFA, BankInfo(AwcCodec.MpegLayer3, sampleCount)), (0x55, MpegTone1000))));

        var track = Assert.Single(awc.Tracks);
        Assert.True(track.CanDecode);
        Assert.Equal(AwcCodec.MpegLayer3, track.Codec);
        Assert.Equal(48000, track.SampleRate);
        short[] samples = track.Decode();
        Assert.Equal(sampleCount, samples.Length);
        Assert.InRange(Math.Sqrt(samples.Average(sample => (double)sample * sample)), 500, 4000);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ReassemblesEachEnhancedMpegStreamChannelAcrossBlocks(int repeatedFrames)
    {
        const int sampleCount = 4321;
        const int blockSize = 4096;
        const int partLength = 192;
        const int frameLength = partLength / 2;
        const int paddedLeftLength = partLength + 16;
        const int dataStart = 2048;
        var header = new byte[12 + 2 * 16];
        WriteInt(header, 0, 2);
        WriteInt(header, 4, blockSize);
        WriteInt(header, 8, 2);
        var audio = new byte[blockSize + dataStart + paddedLeftLength + repeatedFrames * frameLength + partLength];
        for (int channel = 0; channel < 2; channel++)
        {
            int info = 12 + 16 * channel;
            WriteInt(header, info, 0x101 + channel);
            WriteInt(header, info + 4, sampleCount);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(info + 10), 48000);
            header[info + 12] = (byte)AwcCodec.MpegLayer3;
            for (int block = 0; block < 2; block++)
            {
                int offset = block * blockSize;
                int row = offset + channel * 24;
                WriteInt(audio, row + 4, 1);
                int leftOverlap = block == 0 ? 0 : repeatedFrames;
                int overlap = channel == 0 ? leftOverlap : 0;
                WriteInt(audio, row + 8, overlap * 1152);
                WriteInt(audio, row + 12, (2 + overlap) * 1152);
                WriteInt(audio, row + 20, partLength + overlap * frameLength + (channel == 0 ? 4 : 0));
                var source = channel == 0 ? MpegTone1000 : MpegTone3000;
                int length = partLength + overlap * frameLength;
                int start = offset + dataStart + channel * (paddedLeftLength + leftOverlap * frameLength);
                source.AsSpan(block * partLength - overlap * frameLength, length).CopyTo(audio.AsSpan(start));
            }
        }
        var awc = AwcContainer.Load(Container(0x40000, new Entry(0, (0x48, header), (0x55, audio))));
        Assert.True(awc.IsStream);
        Assert.Equal(new uint[] { 0x101, 0x102 }, awc.Tracks.Select(track => track.Id));
        var left = awc.Tracks[0].Decode();
        var right = awc.Tracks[1].Decode();
        Assert.Equal(AwcMpeg.Decode(MpegTone1000, 48000, sampleCount), left);
        Assert.Equal(AwcMpeg.Decode(MpegTone3000, 48000, sampleCount), right);
        Assert.False(left.SequenceEqual(right));

        WriteInt(audio, blockSize + 8, 1);
        Assert.Throws<InvalidDataException>(() => AwcContainer.Load(Container(0x40000, new Entry(0, (0x48, header), (0x55, audio)))));
        WriteInt(audio, blockSize + 8, repeatedFrames * 1152);
        WriteInt(audio, blockSize + 20, int.MaxValue);
        Assert.Throws<InvalidDataException>(() => AwcContainer.Load(Container(0x40000, new Entry(0, (0x48, header), (0x55, audio)))));
    }

    [Fact]
    public void ResolvesContainerAndChannelNamesWithoutGuessingUnmatchedHashes()
    {
        var info = BankInfo(AwcCodec.Pcm16, 1);
        byte[] data = [0, 0];
        var bank = AwcContainer.Load(Container(0,
            new Entry(GtaHash.AwcStreamId("stream"), (0xFA, info), (0x55, data)),
            new Entry(GtaHash.AwcStreamId("stream.R"), (0xFA, info), (0x55, data)),
            new Entry(1, (0xFA, info), (0x55, data))));

        Assert.Equal("Stream", bank.TrackName("Stream.awc", 0));
        Assert.Equal("Stream.R", bank.TrackName("Stream.awc", 1));
        Assert.Null(bank.TrackName("Stream.awc", 2));
    }

    [Fact]
    public void FindsNamedAndUnresolvedMaxPayneTracksInNestedRpf4AndLooseFiles()
    {
        var directory = Directory.CreateTempSubdirectory("opensix-mp3-audio-search-");
        try
        {
            byte[] key = Enumerable.Range(1, 32).Select(value => (byte)value).ToArray();
            string outer = Path.Combine(directory.FullName, "outer.rpf");
            LegacyArchiveEditPath.Create(outer, LegacyArchiveFormat.Rpf4, key);
            LegacyArchiveEditPath.Update(outer, key, null, edit => edit.CreateArchive("voices.rpf", LegacyArchiveFormat.Rpf4));
            string nested = Path.Combine(outer, "voices.rpf");
            var trackNames = Enumerable.Range(0, 11).Select(i => $"PAIN_{i:D2}").ToArray();
            byte[] info = BankInfo(AwcCodec.Pcm16, 1);
            byte[] bank = Container(0x10000, trackNames.Select(name =>
                new Entry(GtaHash.AwcStreamId(name), (0xFA, info), (0x55, [10, 0]))).ToArray());
            LegacyArchiveEditPath.Update(nested, key, null, edit =>
            {
                edit.AddFile("packed.bin", bank);
                edit.Rename("packed.bin", "packed.awc");
                return edit.AddFile("damaged.awc", [1, 2, 3]);
            });
            using (var root = LegacyArchive.Open(outer, key))
            using (var archive = root.OpenNested(Assert.Single(root.Entries, entry => entry.IsArchive)))
                Assert.True(Assert.Single(archive.Entries, entry => entry.Path == "packed.awc").IsCompressed);

            string namePath = Path.Combine(directory.FullName, "audio-names.txt");
            File.WriteAllLines(namePath, trackNames.Select(name => $"PACKED\\{name}"));
            var names = AwcTrackNames.Load(namePath);
            Assert.Equal(11, names.Count);
            Assert.Null(names.Resolve("unrelated.awc", GtaHash.AwcStreamId(trackNames[0])));

            const uint unknown = 0x01234567;
            string loose = Path.Combine(directory.FullName, "loose.awc");
            File.WriteAllBytes(loose, Container(0, new Entry(unknown, (0xFA, info), (0x55, [7, 0]))));
            var hits = new List<SearchHit>();
            var errors = new List<string>();
            LegacyArchive Open(string path) => LegacyArchive.Open(path, key);
            ArchiveSearch.RunMaxPayneAudioTracks(directory.FullName, SearchArea.Everywhere, ArchiveSearch.CreateMatcher("PAIN_*"),
                Open, names, hits.Add, null, default, (path, _) => errors.Add(path));
            Assert.Equal(Path.Combine(nested, "damaged.awc"), Assert.Single(errors));
            Assert.Equal(new[] { 10, 1 }, hits.Select(hit => hit.AudioTracks.Count));
            Assert.All(hits, hit => Assert.True(hit.InArchive));
            string nestedFile = Path.Combine(nested, "packed.awc");
            Assert.All(hits, hit => Assert.Equal(nestedFile, hit.FullPath));
            var bytes = LegacyPath.Extract(nestedFile, Open, out var format);
            Assert.Equal(LegacyArchiveFormat.Rpf4, format);
            Assert.Equal(bank, bytes);
            var audio = names.UseIn(AwcContainer.Load(bytes));
            var firstTrack = hits[0].AudioTracks[0];
            Assert.Equal(firstTrack.Name, audio.TrackName("packed.awc", 0));
            Assert.Equal<short>([10], audio.Tracks[0].Decode());

            hits.Clear();
            ArchiveSearch.RunMaxPayneAudioTracks(directory.FullName, SearchArea.Everywhere, ArchiveSearch.CreateMatcher("0x01234567"),
                Open, names, hits.Add, null, default);
            var hit = Assert.Single(hits);
            Assert.Equal(loose, hit.FullPath);
            Assert.Equal(new AudioSearchTrack(unknown, "0x01234567"), Assert.Single(hit.AudioTracks));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BanksDecodePcmAndAdpcmWithOrWithoutDescriptorIndices(bool indexed)
    {
        var container = AwcContainer.Load(Container(indexed ? 0x10000u : 0,
            new Entry(1, (0xFA, BankInfo(AwcCodec.Pcm16, 3)), (0x55, [0, 0x80, 17, 0, 0xFF, 0x7F])),
            new Entry(2, (0x55, [0, 0, 0xE8, 3, 0x70, 0x8F]), (0xFA, BankInfo(AwcCodec.ImaAdpcm, 4)))));

        Assert.False(container.IsStream);
        Assert.Equal<short>([short.MinValue, 17, short.MaxValue], container.Tracks[0].Decode());
        Assert.Equal<short>([1000, 1011, 981, 977], container.Tracks[1].Decode());
        using var wave = new MemoryStream();
        container.WriteWave(wave, "bank.awc", AwcPlaybackMode.Multichannel, trackIndex: 1);
        Assert.Equal<short>([1000, 1011, 981, 977], Samples(wave.ToArray(), 44));
    }

    [Fact]
    public void Rdr2IndexedPcmBankUsesItsOwnFormatChunkAndFlags()
    {
        var format = new byte[32];
        WriteInt(format, 0, 2);
        BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(8), 32000);
        byte[] data = [0, 0x80, 17, 0, 0xFF, 0x7F];
        var bank = Container(0xFF010000u, new Entry(0x127, (0x76, format), (0x55, data)));
        var awc = Rdr2Awc.Load(bank);

        Assert.False(awc.IsStream);
        var track = Assert.Single(awc.Tracks);
        Assert.Equal(0x127u, track.Id);
        Assert.Equal(32000, track.SampleRate);
        Assert.Equal<short>([short.MinValue, 17], track.Decode());
        Assert.Equal<uint>([track.Id], Rdr2Awc.ReadSearchTrackIds(bank.Length, (offset, count) =>
        {
            Assert.InRange(offset + count, 0, bank.Length - data.Length);
            return bank.AsMemory(offset, count);
        }));
    }

    [Fact]
    public void Rdr2BankKeepsMidiSequencesAlongsideSampledTracksAndIndexesOnlyValidSequences()
    {
        const string midiName = "piano_intro";
        uint midiId = GtaHash.AwcStreamId(midiName);
        const uint pcmId = 0x101;
        byte[] midi = Convert.FromHexString("4D546864000000060000000100604D54726B0000000400FF2F00");
        byte[] malformed = midi[..^1];
        var format = new byte[32];
        WriteInt(format, 0, 1);
        BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(8), 48000);
        byte[] bytes = Container(0xFF010000,
            new Entry(midiId, (0x2B, new byte[36]), (0x68, midi)),
            new Entry(0x202, (0x68, malformed)),
            new Entry(pcmId, (0x76, format), (0x55, [65, 0])));

        var bank = Rdr2Awc.Load(bytes);
        Assert.Equal(pcmId, Assert.Single(bank.Tracks).Id);
        var sequence = Assert.Single(bank.MidiTracks);
        Assert.Equal(midiId, sequence.Id);
        Assert.Equal(1, sequence.TrackCount);
        Assert.Equal(midi, sequence.Data.ToArray());
        Assert.Equal(midiName, bank.MidiTrackName(midiName + ".awc", 0));
        Assert.Equal(new[] { midiId, pcmId }, Rdr2Awc.ReadSearchTrackIds(bytes.Length,
            (offset, count) => bytes.AsMemory(offset, count)));
    }

    [Fact]
    public void Rdr2PcmStreamDecodesCompactRowsAndTrimsEachChannelSeparately()
    {
        const string name = "stream";
        var format = new byte[44];
        var block = new byte[3 * 2048];
        WriteInt(format, 0, 1);
        WriteInt(format, 4, block.Length);
        WriteInt(format, 8, 2);
        for (int channel = 0; channel < 2; channel++)
        {
            int info = 12 + 16 * channel;
            WriteInt(format, info, (int)GtaHash.AwcStreamId(name + (channel == 0 ? ".L" : ".R")));
            WriteInt(format, info + 4, 2);
            BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(info + 10), 48000);
            WriteInt(block, 16 * channel + 4, 1);
            WriteInt(block, 16 * channel + 12, 2);
            BinaryPrimitives.WriteInt16LittleEndian(block.AsSpan(2048 * (channel + 1)), (short)(100 + channel));
            BinaryPrimitives.WriteInt16LittleEndian(block.AsSpan(2048 * (channel + 1) + 2), (short)(200 + channel));
        }
        var awc = Rdr2Awc.Load(Container(0xFF050000u, new Entry(0, (0x48, format), (0x55, block))));

        Assert.True(awc.IsStream);
        using var wave = new MemoryStream();
        awc.WriteWave(wave, name + ".awc", AwcPlaybackMode.Multichannel);
        Assert.Equal<short>([100, 101, 200, 201], Samples(wave.ToArray(), 68));
    }

    [Theory]
    [InlineData(AwcPlaybackMode.Mono, 1, new short[] { 35 })]
    [InlineData(AwcPlaybackMode.Stereo, 2, new short[] { 35, 35 })]
    [InlineData(AwcPlaybackMode.Multichannel, 6, new short[] { 10, 20, 30, 40, 50, 60 })]
    public void Rdr2SixChannelStreamPreservesSourceOrderWithoutSpeakerAssignments(AwcPlaybackMode mode,
        int outputChannels, short[] samples)
    {
        const int count = 6;
        var format = new byte[12 + 16 * count];
        var block = new byte[2048 + 16 * count];
        WriteInt(format, 0, 1);
        WriteInt(format, 4, block.Length);
        WriteInt(format, 8, count);
        for (int channel = 0; channel < count; channel++)
        {
            int info = 12 + 16 * channel;
            WriteInt(format, info, 0x101 + channel);
            WriteInt(format, info + 4, 1);
            BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(info + 10), 48000);
            WriteInt(block, 24 * channel + 4, 1);
            WriteInt(block, 24 * channel + 12, 1);
            WriteInt(block, 24 * channel + 20, sizeof(short));
            BinaryPrimitives.WriteInt16LittleEndian(block.AsSpan(2048 + 16 * channel), (short)(10 * (channel + 1)));
        }
        var audio = Rdr2Awc.Load(Container(0xFF050000u, new Entry(0, (0x48, format), (0x55, block))));
        Assert.True(audio.CanPlayCombined);

        using var wave = new MemoryStream();
        audio.WriteWave(wave, "cutscene.awc", mode);
        var bytes = wave.ToArray();
        Assert.Equal(outputChannels, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(22)));
        if (mode == AwcPlaybackMode.Multichannel)
            Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(40)));
        Assert.Equal(samples, Samples(bytes, outputChannels == 1 ? 44 : 68));
    }

    [Theory]
    [InlineData(AwcPlaybackMode.Mono, 1, 0, new short[] { 300, 300 })]
    [InlineData(AwcPlaybackMode.Stereo, 2, 3, new short[] { 300, 400, 300, 400 })]
    [InlineData(AwcPlaybackMode.Multichannel, 3, 7, new short[] { 100, 300, 500, 100, 300, 500 })]
    public void StreamModesApplyNamedChannelOrderAndSkipTheRepeatedFrame(AwcPlaybackMode mode, int channels, int mask, short[] samples)
    {
        const string name = "stream";
        byte[] header = new byte[60];
        byte[] block = new byte[5 * 2048];
        WriteInt(header, 0, 1);
        WriteInt(header, 4, block.Length);
        WriteInt(header, 8, 3);

        var incoming = new[] { (".C", (short)500), (".L", (short)100), (".R", (short)300) };
        int frameOffset = 2048;
        for (int c = 0; c < incoming.Length; c++)
        {
            int info = 12 + 16 * c;
            WriteInt(header, info, (int)GtaHash.AwcStreamId(name + incoming[c].Item1));
            WriteInt(header, info + 4, 1); // The AWC frame carries one extra padding sample.
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(info + 10), 48000);
            header[info + 12] = (byte)AwcCodec.ImaAdpcm;

            bool repeatedFrame = c == 0;
            WriteInt(block, 24 * c + 4, repeatedFrame ? 2 : 1);
            WriteInt(block, 24 * c + 8, repeatedFrame ? 1 : 0);
            WriteInt(block, 24 * c + 12, 2);
            if (repeatedFrame)
            {
                BinaryPrimitives.WriteInt16LittleEndian(block.AsSpan(frameOffset + 2), 999);
                frameOffset += 2048;
            }
            BinaryPrimitives.WriteInt16LittleEndian(block.AsSpan(frameOffset + 2), incoming[c].Item2);
            frameOffset += 2048;
        }

        var container = AwcContainer.Load(Container(0x50000,
            new Entry(0, (0x48, header), (0x55, block)),
            new Entry(GtaHash.AwcStreamId(name + ".L"), (0x48, header))));
        Assert.True(container.IsStream);
        using var wave = new MemoryStream();
        container.WriteWave(wave, name + ".awc", mode);
        var bytes = wave.ToArray();
        Assert.Equal(48000, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(24)));
        Assert.Equal(channels, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(22)));
        if (channels > 1)
        {
            Assert.Equal(0xFFFE, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(20)));
            Assert.Equal(mask, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(40)));
        }
        Assert.Equal(samples, Samples(bytes, channels == 1 ? 44 : 68));
    }

    [Fact]
    public void RejectsAnOutOfBoundsChunk()
    {
        var data = Container(0, new Entry(1, (0xFA, BankInfo(AwcCodec.Pcm16, 1)), (0x55, [0, 0])));
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(20), (0x55ul << 56) | (1ul << 28) | (uint)data.Length);
        Assert.Throws<InvalidDataException>(() => AwcContainer.Load(data));
    }

    [Theory]
    [InlineData(0x80000u)]
    [InlineData(0xA0000u)]
    [InlineData(0xB0000u)]
    public void EncryptedBankChunksUseTheImportedKeyAndLeaveTheEntryTableReadable(uint flags)
    {
        byte[] key = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
        byte[] packed = Convert.FromHexString("50CC9359A60A3229");
        var data = Container(flags, new Entry(0x127, (0xFA, BankInfo(AwcCodec.Pcm16, 4)), (0x55, packed)));

        Assert.Throws<NotSupportedException>(() => AwcContainer.Load(data));
        var reads = new List<(int Offset, int Count)>();
        Assert.Equal<uint>([0x127], AwcContainer.ReadTrackIds(data.Length, (offset, count) =>
        {
            reads.Add((offset, count));
            return data.AsMemory(offset, count);
        }));
        Assert.Equal(new[] { (0, 16), ((flags & 0x10000) != 0 ? 18 : 16, 4) }, reads);
        Assert.Equal<short>([-200, 0, 300, -32768], AwcContainer.Load(data, key).Tracks[0].Decode());
        Assert.Equal(packed, data[^packed.Length..]);
    }

    [Fact]
    public void OrderedBankDescriptorsCanUsePlaintextSamplesWithoutAnIndex()
    {
        var data = Container(0x20000, new Entry(0x127, (0xFA, BankInfo(AwcCodec.Pcm16, 2)), (0x55, [1, 0, 0xFF, 0xFF])));

        Assert.Equal<short>([1, -1], AwcContainer.Load(data).Tracks[0].Decode());
    }

    [Fact]
    public void WholeFileEncryptionDecodesTheHeaderAndPayloadTogether()
    {
        byte[] key = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
        byte[] file = Convert.FromHexString(
            "30401BDA82E8E63F94D492F4DE4DF30C979DA677C5EA9455631A3DD503B40F1810" +
            "C4455094141C71CF7010C8BB28E66D3D51E26DDC4C3495ABF09593967EA373");

        Assert.Throws<InvalidDataException>(() => AwcContainer.Load(file));
        Assert.Throws<InvalidDataException>(() => AwcContainer.Load(file, new byte[16]));
        Assert.Equal<uint>([0x127], AwcContainer.ReadTrackIds(file.Length, (offset, count) => file.AsMemory(offset, count), key));
        Assert.Equal<short>([-200, 0, 300, -32768], AwcContainer.Load(file, key).Tracks[0].Decode());
    }

    [Fact]
    public void AudioSearchMatchesIndexedBanksInNestedArchivesAndBatchesTenTracks()
    {
        string root = Directory.CreateTempSubdirectory("opensix-audio-search-").FullName;
        try
        {
            string path = Path.Combine(root, "sound.rpf");
            string[] names = Enumerable.Range(1, 11).Select(i => $"voice_{i:D2}").ToArray();
            var entries = names.Select(name => new Entry(GtaHash.AwcStreamId(name))).Append(new Entry(0)).ToArray();
            using (var archive = Rpf7Editor.Create(path))
            {
                var child = archive.CreateNestedArchive("audio\\bank.rpf");
                using var nested = archive.OpenNested(child);
                nested.AddFile("dialogue.awc", Container(0x90000, entries));
                nested.AddFile("names.nametable", Encoding.Latin1.GetBytes(string.Join("\0", names) + "\0"));
                nested.AddFile("broken.awc", [1, 2, 3]);
            }
            var hits = new List<SearchHit>();
            ArchiveSearch.RunAudioTracks(root, SearchArea.Everywhere, ArchiveSearch.CreateMatcher("voice_*"),
                null, hits.Add, null, CancellationToken.None, []);
            Assert.Equal(new[] { 10, 1 }, hits.Select(hit => hit.AudioTracks.Count));
            Assert.All(hits, hit =>
            {
                Assert.True(hit.InArchive);
                Assert.Equal(Path.Combine(path, "audio", "bank.rpf", "dialogue.awc"), hit.FullPath);
            });
            Assert.Equal(names, hits.SelectMany(hit => hit.AudioTracks).Select(track => track.Name));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ModsAudioSearchUsesBaseRelNamesAndKeepsUnresolvedIdsSearchable()
    {
        string root = Directory.CreateTempSubdirectory("opensix-audio-mods-").FullName;
        try
        {
            const string known = "bird_chirp_probe";
            uint knownId = GtaHash.AwcStreamId(known);
            const uint unknown = 0x00123456;
            var data = Container(0, new Entry(knownId), new Entry(unknown));
            string audio = Directory.CreateDirectory(Path.Combine(root, "x64", "audio")).FullName;
            using (var reference = Rpf7Editor.Create(Path.Combine(audio, "audio_rel.rpf")))
            {
                byte[] text = Encoding.Latin1.GetBytes("AMBIENCE\\" + known + "\0");
                byte[] rel = new byte[24 + text.Length];
                WriteInt(rel, 0, 54);
                WriteInt(rel, 4, 4);
                WriteInt(rel, 12, 8 + text.Length);
                WriteInt(rel, 16, 1);
                text.CopyTo(rel, 24);
                reference.AddFile("sounds.dat54.rel", rel);
            }
            File.WriteAllBytes(Path.Combine(root, "base.awc"), data);
            string mods = Directory.CreateDirectory(Path.Combine(root, "mods")).FullName;
            File.WriteAllBytes(Path.Combine(mods, "other.awc"), data);

            var hits = new List<SearchHit>();
            ArchiveSearch.RunAudioTracks(root, SearchArea.ModsFolderOnly, _ => true,
                null, hits.Add, null, CancellationToken.None, []);
            var result = Assert.Single(hits);
            Assert.Equal(Path.Combine(mods, "other.awc"), result.FullPath);
            Assert.Equal(new[] { new AudioSearchTrack(knownId, known), new AudioSearchTrack(unknown, "0x00123456") },
                result.AudioTracks);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Rdr2AudioSearchGroupsPlayableTracksAndMatchesKnownTrackHashes()
    {
        var root = Directory.CreateTempSubdirectory("opensix-rdr2-audio-");
        try
        {
            string[] names = Enumerable.Range(1, 11).Select(index => $"voice_{index:D2}").ToArray();
            var format = new byte[32];
            WriteInt(format, 0, 1);
            BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(8), 48000);
            var entries = names.Select(name => new Entry(GtaHash.AwcStreamId(name), (0x76, format), (0x55, [0, 0])))
                .Append(new Entry(GtaHash.AwcStreamId("voice_midi"), (0x55, [1]))).ToArray();
            byte[] audio = Container(0xFF010000u, entries);
            byte[] nested = Rpf8SearchTests.BuildArchive(("data/bank.bin", audio));
            string archive = Path.Combine(root.FullName, "outer.rpf");
            File.WriteAllBytes(archive, Rpf8SearchTests.BuildArchive(("audio/inner.rpf", nested)));
            byte[] encrypted = Rpf8SearchTests.BuildArchive(("private.awc", audio));
            BinaryPrimitives.WriteUInt16LittleEndian(encrypted.AsSpan(12), 0xD4);
            string locked = Path.Combine(root.FullName, "locked.rpf");
            File.WriteAllBytes(locked, encrypted);
            string nameList = Path.Combine(root.FullName, "names.txt");
            File.WriteAllLines(nameList, new[] { "bank\\voice_01", "voice_midi" }.Concat(names.Skip(1)));
            var lookup = Rdr2AudioTrackNames.Load(nameList);
            var bank = Rdr2Awc.Load(audio, lookup);
            Assert.Equal(names, Enumerable.Range(0, bank.Tracks.Count).Select(index => bank.TrackName("bank.bin", index)));
            Assert.Null(bank.TrackName("different.bin", 0));

            var hits = new List<SearchHit>();
            var skipped = new List<string>();
            Rpf8Archive Open(string path) => Rpf8Archive.Open(path);
            ArchiveSearch.RunRpf8AudioTracks(root.FullName, SearchArea.Everywhere, ArchiveSearch.CreateMatcher("voice_*"),
                Open, lookup, hits.Add, null, CancellationToken.None, (path, _) => skipped.Add(path));
            Assert.Equal([locked], skipped);
            Assert.Equal<int>([10, 1], hits.Select(hit => hit.AudioTracks.Count));
            Assert.All(hits, hit => Assert.Equal(Path.Combine(archive, "audio", "inner.rpf", "data", "bank.bin"), hit.FullPath));
            Assert.Equal(names, hits.SelectMany(hit => hit.AudioTracks).Select(track => track.Name));

            hits.Clear();
            uint hash = GtaHash.AwcStreamId(names[0]);
            ArchiveSearch.RunRpf8AudioTracks(root.FullName, SearchArea.Everywhere, ArchiveSearch.CreateMatcher($"0x{hash:X8}"),
                Open, lookup, hits.Add, null, CancellationToken.None);
            var hit = Assert.Single(hits);
            Assert.Equal(new AudioSearchTrack(hash, names[0]), Assert.Single(hit.AudioTracks));
            Assert.Equal(audio, Rpf8Path.Extract(hit.FullPath, Open));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    static byte[] BankInfo(AwcCodec codec, int sampleCount)
    {
        byte[] info = new byte[20];
        WriteInt(info, 0, sampleCount);
        BinaryPrimitives.WriteUInt16LittleEndian(info.AsSpan(8), 48000);
        info[19] = (byte)codec;
        return info;
    }

    static byte[] Container(uint flags, params Entry[] entries)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        bool indexed = (flags & 0x10000) != 0;
        int offset = 16 + (indexed ? 6 : 4) * entries.Length + 8 * entries.Sum(e => e.Chunks.Length);
        writer.Write(0x54414441u);
        writer.Write(flags | 0xFF000001);
        writer.Write(entries.Length);
        writer.Write(offset);
        if (indexed)
        {
            int index = 0;
            foreach (var entry in entries)
            {
                writer.Write((ushort)index);
                index += entry.Chunks.Length;
            }
        }
        foreach (var entry in entries)
            writer.Write(entry.Id | ((uint)entry.Chunks.Length << 29));
        foreach (var (_, chunks) in entries)
            foreach (var (kind, data) in chunks)
            {
                writer.Write(((ulong)kind << 56) | ((ulong)data.Length << 28) | (uint)offset);
                offset += data.Length;
            }
        foreach (var (_, chunks) in entries)
            foreach (var (_, data) in chunks)
                writer.Write(data);
        return stream.ToArray();
    }

    static void WriteInt(byte[] data, int offset, int value) =>
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset), value);

    static short[] Samples(byte[] wave, int offset) => Enumerable.Range(0, (wave.Length - offset) / 2)
        .Select(i => BinaryPrimitives.ReadInt16LittleEndian(wave.AsSpan(offset + i * 2)))
        .ToArray();
}
