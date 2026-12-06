using System.Buffers.Binary;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public sealed class ConsoleAwcTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadsBigEndianBankMetadataAndUsesEachTracksNativeSampleEncoding(bool indexed)
    {
        byte[] file = Bank(indexed);
        Assert.True(AwcContainer.HasBigEndianHeader(file));
        var bank = AwcContainer.Load(file);

        Assert.False(bank.IsStream);
        Assert.Equal(new uint[] { 0x01234567, 0x1456789A, 0x056789AB, 0x16789ABC }, bank.Tracks.Select(track => track.Id));
        Assert.Equal(new uint[] { 0x01234567, 0x1456789A, 0x056789AB, 0x16789ABC },
            AwcContainer.ReadTrackIds(file.Length, (offset, count) => file.AsMemory(offset, count)));
        Assert.Collection(bank.Tracks,
            track => Check(track, AwcCodec.Pcm16BigEndian, 22050, [0x1234, -256, 32767]),
            track => Check(track, AwcCodec.Pcm16, 44100, [0x4321, -4096, -32768]),
            track => Check(track, AwcCodec.ImaAdpcm, 48000, [11, 41]),
            track =>
            {
                Assert.Equal(AwcCodec.Xma, track.Codec);
                Assert.Equal(32000, track.SampleRate);
                Assert.Equal(1152, track.SampleCount);
                Assert.False(track.CanDecode);
            });

        using var wav = new MemoryStream();
        bank.WriteWave(wav, "bank.awc", AwcPlaybackMode.Mono, trackIndex: 0);
        Assert.Equal(new byte[] { 0x34, 0x12, 0x00, 0xFF, 0xFF, 0x7F }, wav.ToArray()[^6..]);

        static void Check(AwcTrack track, AwcCodec codec, int rate, short[] samples)
        {
            Assert.Equal(codec, track.Codec);
            Assert.Equal(rate, track.SampleRate);
            Assert.Equal(samples.Length, track.SampleCount);
            Assert.True(track.CanDecode);
            Assert.Equal(samples, track.Decode());
        }
    }

    [Fact]
    public void RejectsOutOfBoundsBigEndianIndexAndLeavesEncryptedAndStreamVariantsExplicit()
    {
        byte[] invalid = Bank(true);
        BinaryPrimitives.WriteUInt16BigEndian(invalid.AsSpan(16), 8);
        Assert.Contains("outside the table", Assert.Throws<InvalidDataException>(() => AwcContainer.Load(invalid)).Message);

        byte[] stream = Bank(false);
        BinaryPrimitives.WriteUInt32BigEndian(stream.AsSpan(4), 0x00040001);
        Assert.Contains("streams", Assert.Throws<NotSupportedException>(() => AwcContainer.Load(stream)).Message);

        byte[] encrypted = Bank(false);
        BinaryPrimitives.WriteUInt32BigEndian(encrypted.AsSpan(4), 0x00080001);
        Assert.Contains("Encrypted big-endian", Assert.Throws<NotSupportedException>(() => AwcContainer.Load(encrypted)).Message);
    }

    [Fact]
    public void ConsoleBankPassesTheOriginalXmaPayloadAndMetadataToItsDecoderOnDemand()
    {
        byte[] file = Bank(true);
        int calls = 0;
        var bank = AwcContainer.LoadConsole(file, default, (payload, rate, samples) =>
        {
            calls++;
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, payload.ToArray());
            Assert.Equal(32000, rate);
            Assert.Equal(1152, samples);
            return [1234];
        });
        var xma = Assert.Single(bank.Tracks, track => track.Codec == AwcCodec.Xma);
        Assert.Equal(0, calls);
        Assert.True(xma.CanDecode);
        Assert.Equal(new short[] { 1234 }, xma.Decode());
        Assert.Equal(1, calls);
        Assert.False(Assert.Single(AwcContainer.LoadConsole(file, default).Tracks, track => track.Codec == AwcCodec.Xma).CanDecode);
    }

    [Fact]
    public void BuildsTheMonoXma2RiffHeaderFromPacketLengthAndSampleRate()
    {
        byte[] header = AwcXma.CreateMonoRiffHeader(4096, 48000);
        byte[] expected = Convert.FromHexString(
            "524946464810000057415645666D7420340000006601010080BB0000007701000200100022000100" +
            "0000000000000000000000000000000000000000000000000000000000000000" +
            "6461746100100000");
        Assert.Equal(expected, header);
        Assert.Throws<InvalidDataException>(() => AwcXma.CreateMonoRiffHeader(2047, 48000));
        Assert.Throws<InvalidDataException>(() => AwcXma.CreateMonoRiffHeader(2048, 0));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadsConsoleXmaStreamChannelsAndSkipsOnlyTheirRepeatedPackets(bool bigEndian)
    {
        var invoked = new List<int>();
        var file = XmaStream(bigEndian);
        var audio = AwcContainer.LoadConsole(file, default, (packetData, rate, samples) =>
        {
            invoked.Add(samples);
            Assert.Equal(48000, rate);
            Assert.Equal(2 * AwcXma.PacketSize, packetData.Length);
            byte first = (byte)(samples == 2 ? 0x10 : 0x20);
            Assert.DoesNotContain(packetData.Span[..AwcXma.PacketSize].ToArray(), value => value != first);
            Assert.DoesNotContain(packetData.Span[AwcXma.PacketSize..].ToArray(), value => value != first + 1);
            return samples == 2 ? [10, 11] : [20, 21, 22];
        });

        Assert.True(audio.IsStream);
        Assert.True(audio.CanPlayCombined);
        Assert.Empty(invoked);
        Assert.Equal("music.R", audio.TrackName("music.awc", 0));
        Assert.Equal("music.L", audio.TrackName("music.awc", 1));

        using var output = new MemoryStream();
        audio.WriteWave(output, "music.awc", AwcPlaybackMode.Stereo);
        Assert.Equal(new byte[] { 10, 0, 20, 0, 11, 0, 21, 0, 0, 0, 22, 0 }, output.ToArray()[^12..]);
        Assert.Equal(new[] { 2, 3 }, invoked);

        audio = AwcContainer.LoadConsole(file, default);
        Assert.True(audio.IsStream);
        Assert.False(audio.CanPlayCombined);
        Assert.All(audio.Tracks, track => Assert.False(track.CanDecode));
    }

    [Fact]
    public void RejectsImpossibleXmaBlockPacketsAndUnverifiedEncryptedStreams()
    {
        byte[] broken = XmaStream(bigEndian: true);
        const int audioStart = 44 + 44;
        BinaryPrimitives.WriteInt32BigEndian(broken.AsSpan(audioStart + 4), int.MaxValue);
        Assert.Contains("past the end", Assert.Throws<InvalidDataException>(() => AwcContainer.LoadConsole(broken, default)).Message);

        byte[] overlap = XmaStream(bigEndian: true);
        BinaryPrimitives.WriteInt32BigEndian(overlap.AsSpan(audioStart + 4), 0);
        BinaryPrimitives.WriteInt32BigEndian(overlap.AsSpan(audioStart + 8), 1);
        Assert.Contains("overlap without a packet", Assert.Throws<InvalidDataException>(() => AwcContainer.LoadConsole(overlap, default)).Message);

        byte[] encrypted = XmaStream(bigEndian: false);
        BinaryPrimitives.WriteUInt32LittleEndian(encrypted.AsSpan(4), 0x000C0001);
        Assert.Contains("Encrypted XMA streams", Assert.Throws<NotSupportedException>(() => AwcContainer.LoadConsole(encrypted, default)).Message);
    }

    [Fact]
    public void ReadsV0ConsoleImaStreamWithBigEndianMetadataAndLittleEndianFrameState()
    {
        const int frame = AwcAdpcm.FrameSize;
        const int info = 44;
        const int audio = 88;
        const int last = audio + 5 * frame;
        byte[] file = XmaStream(bigEndian: true);
        file[info + 12 + 12] = (byte)AwcCodec.ImaAdpcm;
        file[info + 28 + 12] = (byte)AwcCodec.ImaAdpcm;
        Word(info + 16, 7);
        Word(info + 32, 4090);
        Word(audio + 12, 4);
        Word(audio + 28, 4088);
        Word(last + 12, 3);
        Word(last + 28, 2);
        Frame(audio + frame, -12345, [0x11, 0x99]);
        Frame(audio + 2 * frame, 1234, []);
        // The repeated first packet for the right channel is invalid if accidentally decoded.
        Frame(last + 2 * frame, 3000, [0x17]);
        Frame(last + 3 * frame, -2345, []);

        var stream = AwcContainer.LoadConsole(file, default);

        Assert.True(stream.IsStream);
        Assert.True(stream.CanPlayCombined);
        Assert.Collection(stream.Tracks, track =>
        {
            Assert.Equal(AwcCodec.ImaAdpcm, track.Codec);
            Assert.Equal(48000, track.SampleRate);
            Assert.Equal(7, track.SampleCount);
            Assert.Equal(new short[] { -12344, -12343, -12344, -12345, 3011, 3017 }, track.Decode());
        }, track =>
        {
            Assert.Equal(4090, track.SampleCount);
            short[] pcm = track.Decode();
            Assert.Equal(4090, pcm.Length);
            Assert.DoesNotContain(pcm[..4088], sample => sample != 1234);
            Assert.Equal(new short[] { -2345, -2345 }, pcm[4088..]);
        });

        Word(last + 12, 4090);
        Assert.Contains("sample count exceeds", Assert.Throws<InvalidDataException>(() => AwcContainer.LoadConsole(file, default)).Message);

        void Word(int offset, int value) => BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(offset), value);

        void Frame(int offset, short predictor, ReadOnlySpan<byte> nibbles)
        {
            var data = file.AsSpan(offset, frame);
            data.Clear();
            data[1] = 0xA5;
            BinaryPrimitives.WriteInt16LittleEndian(data[2..], predictor);
            nibbles.CopyTo(data[4..]);
        }
    }

    static byte[] XmaStream(bool bigEndian)
    {
        const int headerSize = 44;
        const int streamInfoSize = 44;
        const int audioStart = headerSize + streamInfoSize;
        const int packet = AwcXma.PacketSize;
        const int blockSize = 5 * packet;
        var file = new byte[audioStart + blockSize + 4 * packet];
        (bigEndian ? "TADA"u8 : "ADAT"u8).CopyTo(file);
        Word(4, 0x00040001);
        Word(8, 3);
        Word(12, headerSize);
        Word(16, 2u << 29);
        uint right = GtaHash.AwcStreamId("music.R"), left = GtaHash.AwcStreamId("music.L");
        Word(20, right);
        Word(24, left);
        Long(28, 0x48UL << 56 | (ulong)streamInfoSize << 28 | headerSize);
        Long(36, 0x55UL << 56 | (ulong)(file.Length - audioStart) << 28 | audioStart);
        Word(headerSize, 2);
        Word(headerSize + 4, blockSize);
        Word(headerSize + 8, 2);
        Channel(headerSize + 12, right, 3);
        Channel(headerSize + 28, left, 2);

        Word(audioStart + 4, 1);
        Word(audioStart + 20, 1);
        file.AsSpan(audioStart + packet, packet).Fill(0x20);
        file.AsSpan(audioStart + 2 * packet, packet).Fill(0x10);

        int last = audioStart + blockSize;
        Word(last + 4, 2);
        Word(last + 8, 512);
        Word(last + 20, 1);
        file.AsSpan(last + packet, packet).Fill(0xFF);
        file.AsSpan(last + 2 * packet, packet).Fill(0x21);
        file.AsSpan(last + 3 * packet, packet).Fill(0x11);
        return file;

        void Channel(int at, uint id, uint samples)
        {
            Word(at, id);
            Word(at + 4, samples);
            if (bigEndian)
                BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(at + 10), 48000);
            else
                BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at + 10), 48000);
            file[at + 12] = 5;
        }

        void Word(int at, uint value)
        {
            if (bigEndian)
                BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(at), value);
            else
                BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at), value);
        }

        void Long(int at, ulong value)
        {
            if (bigEndian)
                BinaryPrimitives.WriteUInt64BigEndian(file.AsSpan(at), value);
            else
                BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(at), value);
        }
    }

    static byte[] Bank(bool indexed)
    {
        (uint Id, byte Codec, ushort Frequency, int Samples, byte[] Data)[] tracks =
        [
            (0x01234567, 1, 22050, 3, [0x12, 0x34, 0xFF, 0x00, 0x7F, 0xFF]),
            (0x1456789A, 0, 44100, 3, [0x21, 0x43, 0x00, 0xF0, 0x00, 0x80]),
            (0x056789AB, 4, 48000, 2, [0x77]),
            (0x16789ABC, 5, 32000, 1152, [0x01, 0x02, 0x03, 0x04]),
        ];
        int hashes = 16 + (indexed ? 2 * tracks.Length : 0);
        int descriptors = hashes + 4 * tracks.Length;
        int header = descriptors + 16 * tracks.Length;
        var file = new byte[header + tracks.Sum(track => 20 + track.Data.Length)];
        "TADA"u8.CopyTo(file);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(4), indexed ? 0x00030001u : 1);
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(8), tracks.Length);
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(12), header);
        int position = header;
        for (int i = 0; i < tracks.Length; i++)
        {
            var track = tracks[i];
            int slot = indexed ? tracks.Length - i - 1 : i;
            if (indexed)
                BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(16 + 2 * i), (ushort)(slot * 2));
            BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(hashes + 4 * i), 2u << 29 | track.Id);
            BinaryPrimitives.WriteUInt64BigEndian(file.AsSpan(descriptors + 16 * slot), 0xFAUL << 56 | 20UL << 28 | (uint)position);
            BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(position), track.Samples);
            BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(position + 8), track.Frequency);
            file[position + 19] = track.Codec;
            position += 20;
            BinaryPrimitives.WriteUInt64BigEndian(file.AsSpan(descriptors + 16 * slot + 8),
                0x55UL << 56 | (ulong)track.Data.Length << 28 | (uint)position);
            track.Data.CopyTo(file, position);
            position += track.Data.Length;
        }
        return file;
    }
}
