using System.Buffers.Binary;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public sealed class AwcOpenFormatsTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RoundTripsNativeMaxPayneBankWithUnframedAdpcmAndWan(bool inOrder)
    {
        var folder = Directory.CreateTempSubdirectory("opensix-mp3-oac-bank-");
        try
        {
            string source = Path.Combine(folder.FullName, "bank.oac");
            short[] pcm = [42, -8, 32767];
            byte[] animation = [0x52, 0x53, 0x43, 0x35, 0x44, 0x88];
            WriteMonoWave(Path.Combine(folder.FullName, "pcm.wav"), 44100, pcm);
            WriteMonoWave(Path.Combine(folder.FullName, "adpcm.wav"), 32000, [-200, 0, 300, -32768]);
            File.WriteAllBytes(Path.Combine(folder.FullName, "track.wan"), animation);
            string pcmEntry = MaxPayneEntry("0x11", "pcm.wav", "PCM", "track.wan", "true").Replace("Events null", "Events\n{\nEvent\n{\n" +
                "EventTypeHash 0x89ABCDEF\nParameterHash 0x10111213\nTimestamp 13\nFlags 0x80000001\n}\n}");
            string adpcmEntry = MaxPayneEntry("0x12", "adpcm.wav", "ADPCM", "null", "null");
            File.WriteAllText(source, Descriptor(inOrder, pcmEntry + adpcmEntry).Replace("Version 1 11", "Version 1 2"));
            Assert.Throws<InvalidDataException>(() => AwcOpenFormats.Import(source));
            byte[] bank = AwcOpenFormats.ImportMaxPayne3(source);

            Assert.Equal(animation, ReadChunk(bank, 0, 0x41));
            Assert.Equal(new byte[] { 0x31 }, ReadChunk(bank, 0, 0x3E));
            Assert.Equal(20, ReadChunk(bank, 0, 0xFA).Length);
            Assert.Equal(16, ReadChunk(bank, 0, 0xBD).Length);
            Assert.Equal(new byte[] { 0x2F, 0xF7 }, ReadChunk(bank, 1, 0x55));
            var tracks = AwcContainer.LoadMaxPayne3(bank).Tracks;
            Assert.Equal(pcm, tracks[0].Decode());
            Assert.Equal(AwcCodec.ImaAdpcm, tracks[1].Codec);
            Assert.Equal(new short[] { -11, -1, 24, -32 }, tracks[1].Decode());

            string target = Path.Combine(folder.FullName, "recovered.oac");
            AwcOpenFormats.ExportMaxPayne3(target, bank);
            string descriptor = File.ReadAllText(target);
            Assert.StartsWith("Version 1 2", descriptor);
            Assert.Contains("Anim recovered\\0x00000011.wan", descriptor);
            Assert.Contains("UnknownData_3E true", descriptor);
            Assert.Contains("EventTypeHash 0x89ABCDEF", descriptor);
            Assert.Equal(animation, File.ReadAllBytes(Path.Combine(folder.FullName, "recovered", "0x00000011.wan")));
            Assert.Equal(bank, AwcOpenFormats.ImportMaxPayne3(target));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImportsAndReexportsNativePcmBankWithSampleAndMetadataIdentity(bool inOrder)
    {
        var folder = Directory.CreateTempSubdirectory("opensix-oac-bank-");
        try
        {
            string source = Path.Combine(folder.FullName, "bank.oac");
            short[] namedSamples = [-3000, 150, 2100, 30000, -32768];
            short[] numericSamples = [311, -600, 412];
            WriteMonoWave(Path.Combine(folder.FullName, "named.wav"), 48000, namedSamples);
            WriteMonoWave(Path.Combine(folder.FullName, "numeric.wav"), 32000, numericSamples);
            File.WriteAllText(source, Descriptor(inOrder, Entry("signal", "named.wav") + Entry("0x1F003456", "numeric.wav")));

            byte[] bank = AwcOpenFormats.Import(source);
            var table = AwcContainer.ReadTable(bank, bank.Length);
            Assert.True(table.Indexed);
            Assert.Equal(inOrder, (table.Flags & 0x20000) != 0);
            Assert.Equal(0u, table.Flags & 0x80000);
            var read = AwcContainer.Load(bank);
            Assert.False(read.IsStream);
            Assert.Equal(2, read.Tracks.Count);
            uint namedId = GtaHash.AwcStreamId("signal");
            var named = Assert.Single(read.Tracks, track => track.Id == namedId);
            Assert.Equal(48000, named.SampleRate);
            Assert.Equal(namedSamples, named.Decode());
            var numeric = Assert.Single(read.Tracks, track => track.Id == 0x1F003456);
            Assert.Equal(32000, numeric.SampleRate);
            Assert.Equal(numericSamples, numeric.Decode());

            string export = Path.Combine(folder.FullName, "recovered.oac");
            AwcOpenFormats.Export(export, bank, resolveTrackName: id => id == namedId ? "signal" : "bad-alias");
            string text = File.ReadAllText(export);
            Assert.Contains(inOrder ? "DescriptorsInOrder true" : "DescriptorsInOrder false", text);
            Assert.Contains("WaveTrack signal", text);
            Assert.Contains("WaveTrack 0x1F003456", text);
            Assert.Contains("LoopPoint -1", text);
            Assert.Contains("Headroom -140", text);
            Assert.Contains("PlayBegin 7", text);
            Assert.Contains("PlayEnd 400", text);
            Assert.Contains("Wave recovered\\signal.wav", text);
            Assert.Equal(File.ReadAllBytes(Path.Combine(folder.FullName, "named.wav")),
                File.ReadAllBytes(Path.Combine(folder.FullName, "recovered", "signal.wav")));
            Assert.Equal(bank, AwcOpenFormats.Import(export));
            Assert.Throws<IOException>(() => AwcOpenFormats.Export(export, bank));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void ImportsAdpcmWithNativeFrameStateAndReexportsItsDecodedWave()
    {
        var folder = Directory.CreateTempSubdirectory("opensix-oac-adpcm-");
        try
        {
            const uint id = 0x01234567;
            string source = Path.Combine(folder.FullName, "bank.oac");
            var samples = new short[4091];
            short[] prefix = [-200, 0, 300, -32768];
            prefix.CopyTo(samples, 0);
            for (int i = prefix.Length; i < samples.Length; i++)
                samples[i] = (short)(8400 * Math.Sin(i * 0.074));
            WriteMonoWave(Path.Combine(folder.FullName, "samples.wav"), 32000, samples);
            string entry = Entry("0x01234567", "samples.wav").Replace("Compression PCM", "Compression ADPCM");
            File.WriteAllText(source, Descriptor(true, entry));

            byte[] bank = AwcOpenFormats.Import(source);
            var table = AwcContainer.ReadTable(bank, bank.Length);
            ulong chunk = BinaryPrimitives.ReadUInt64LittleEndian(bank.AsSpan(table.DescriptorStart));
            int offset = (int)(chunk & 0x0FFFFFFF);
            int length = (int)(chunk >> 28) & 0x0FFFFFFF;
            Assert.Equal(0ul, (ulong)offset % 16);
            Assert.Equal(2053, length);
            Assert.Equal(new byte[] { 0, 0, 0, 0, 0x2F, 0xF7 }, bank.AsSpan(offset, 6).ToArray());
            var track = Assert.Single(AwcContainer.Load(bank).Tracks);
            Assert.Equal(id, track.Id);
            Assert.Equal(AwcCodec.ImaAdpcm, track.Codec);
            Assert.Equal(32000, track.SampleRate);
            Assert.Equal(4090, track.SampleCount);
            var decoded = track.Decode();
            Assert.Equal(track.SampleCount, decoded.Length);
            Assert.Equal(decoded[4087], BinaryPrimitives.ReadInt16LittleEndian(bank.AsSpan(offset + 2050)));

            string target = Path.Combine(folder.FullName, "decoded.oac");
            AwcOpenFormats.Export(target, bank);
            Assert.Contains("Compression ADPCM", File.ReadAllText(target));
            var wave = File.ReadAllBytes(Path.Combine(folder.FullName, "decoded", "0x01234567.wav"));
            Assert.Equal(2 * decoded.Length, BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(40)));
            for (int i = 0; i < decoded.Length; i++)
                Assert.Equal(decoded[i], BinaryPrimitives.ReadInt16LittleEndian(wave.AsSpan(44 + 2 * i)));
            var rebuilt = Assert.Single(AwcContainer.Load(AwcOpenFormats.Import(target)).Tracks);
            Assert.Equal(AwcCodec.ImaAdpcm, rebuilt.Codec);
            Assert.Equal(track.SampleCount, rebuilt.SampleCount);
            Assert.Equal(track.SampleCount, rebuilt.Decode().Length);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImportsAndExportsAnAdpcmStreamWithNativeBlockAndSeekData(bool maxPayne3)
    {
        var folder = Directory.CreateTempSubdirectory("opensix-oac-stream-");
        try
        {
            const int blockSize = 0x80000;
            const int blockSamples = (254 / 2) * 4088;
            var longer = new short[blockSamples + 5];
            for (int i = 0; i < longer.Length; i++)
                longer[i] = (short)(1000 * Math.Cos(i * 0.1));
            WriteMonoWave(Path.Combine(folder.FullName, "right.wav"), 48000, longer);
            WriteMonoWave(Path.Combine(folder.FullName, "left.wav"), 44100, [4, -6, 9, 11]);
            string descriptor = Path.Combine(folder.FullName, "test.oac");
            string version = maxPayne3 ? "Version 1 2" : "Version 1 11";
            File.WriteAllText(descriptor, version + "\n{\nIsStream true\nStream\n{\n" +
                "Channel 0x00000200\n{\nHeadroom -160\nWave right.wav\nEvents null\n}\n" +
                "Channel 0x00000100\n{\nHeadroom -47\nWave left.wav\nEvents\n{\nEvent\n{\n" +
                "EventTypeHash 0x80000001\nParameterHash 0x12345678\nTimestamp 3\nFlags 0x00000001\n}\n}\n}\n}\n}\n");

            byte[] file = maxPayne3 ? AwcOpenFormats.ImportMaxPayne3(descriptor) : AwcOpenFormats.Import(descriptor);
            var table = AwcContainer.ReadTable(file, file.Length);
            Assert.Equal(maxPayne3 ? 0xFF040001u : 0xFF050001u, table.Flags);
            var entries = AwcContainer.ReadEntries(file, table);
            var shared = entries[0];
            var audio = shared.AudioData!.Value.Span;
            Assert.Equal(2 * blockSize, audio.Length);
            int rowSize = maxPayne3 ? 16 : 24;
            Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(audio));
            Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(audio[rowSize..]));
            Assert.Equal(127, BinaryPrimitives.ReadInt32LittleEndian(audio[(rowSize + 4)..]));
            Assert.Equal(5, BinaryPrimitives.ReadInt32LittleEndian(audio[(blockSize + rowSize + 12)..]));
            Assert.Equal(blockSamples, BinaryPrimitives.ReadInt32LittleEndian(audio[(blockSize + 2 * rowSize)..]));
            ulong packedSeek = BinaryPrimitives.ReadUInt64LittleEndian(file.AsSpan(table.DescriptorStart + 16));
            Assert.Equal(0xA3ul, packedSeek >> 56);
            Assert.Equal(blockSamples, BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan((int)(packedSeek & 0x0FFFFFFF) + 4)));

            var stream = maxPayne3 ? AwcContainer.LoadMaxPayne3(file) : AwcContainer.Load(file);
            Assert.True(stream.IsStream);
            Assert.Equal(new uint[] { 0x100, 0x200 }, stream.Tracks.Select(track => track.Id));
            Assert.Equal(4, stream.Tracks[0].Decode().Length);
            Assert.Equal(blockSamples + 4, stream.Tracks[1].Decode().Length);
            Assert.Equal(blockSamples + 5, stream.Tracks[1].SampleCount);
            string target = Path.Combine(folder.FullName, "recovered.oac");
            if (maxPayne3)
                AwcOpenFormats.ExportMaxPayne3(target, file);
            else
                AwcOpenFormats.Export(target, file);
            string text = File.ReadAllText(target);
            Assert.StartsWith(version, text);
            Assert.Contains("IsStream true", text);
            Assert.Contains("Headroom -47", text);
            Assert.Contains("Headroom -160", text);
            Assert.Contains("EventTypeHash 0x80000001", text);
            Assert.DoesNotContain("Compression", text);
            var rebuilt = maxPayne3 ? AwcContainer.LoadMaxPayne3(AwcOpenFormats.ImportMaxPayne3(target)) : AwcContainer.Load(AwcOpenFormats.Import(target));
            Assert.Equal(44100, rebuilt.Tracks[0].SampleRate);
            Assert.Equal(48000, rebuilt.Tracks[1].SampleRate);
            Assert.Equal(blockSamples + 4, rebuilt.Tracks[1].Decode().Length);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void ExportsAnEncryptedPcmBankToPortablePlaintext()
    {
        var folder = Directory.CreateTempSubdirectory("opensix-oac-encrypted-");
        try
        {
            string source = Path.Combine(folder.FullName, "bank.oac");
            short[] samples = [-200, 0, 300, -32768];
            WriteMonoWave(Path.Combine(folder.FullName, "samples.wav"), 44100, samples);
            File.WriteAllText(source, Descriptor(false, Entry("signal", "samples.wav")));
            byte[] bank = AwcOpenFormats.Import(source);
            var table = AwcContainer.ReadTable(bank, bank.Length);
            const uint encryptedPayloads = 0x80000;
            BinaryPrimitives.WriteUInt32LittleEndian(bank.AsSpan(4), table.Flags | encryptedPayloads);
            ulong chunk = BinaryPrimitives.ReadUInt64LittleEndian(bank.AsSpan(table.DescriptorStart));
            int offset = (int)(chunk & 0x0FFFFFFF);
            Convert.FromHexString("50CC9359A60A3229").CopyTo(bank.AsSpan(offset));

            string target = Path.Combine(folder.FullName, "decoded.oac");
            Assert.Throws<NotSupportedException>(() => AwcOpenFormats.Export(target, bank));
            byte[] key = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
            AwcOpenFormats.Export(target, bank, key);
            Assert.Contains("DescriptorsInOrder false", File.ReadAllText(target));
            byte[] imported = AwcOpenFormats.Import(target);
            Assert.Equal(0u, AwcContainer.ReadTable(imported, imported.Length).Flags & encryptedPayloads);
            Assert.Equal(samples, Assert.Single(AwcContainer.Load(imported).Tracks).Decode());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void RebuildsNoncanonicalPeakCachesWithoutChangingPcmOrPlaybackFields()
    {
        var folder = Directory.CreateTempSubdirectory("opensix-oac-peak-");
        try
        {
            string source = Path.Combine(folder.FullName, "bank.oac");
            var samples = new short[9001];
            samples[0] = 50;
            samples[4088] = -201;
            samples[^1] = 300;
            WriteMonoWave(Path.Combine(folder.FullName, "samples.wav"), 44100, samples);
            File.WriteAllText(source, Descriptor(false, Entry("signal", "samples.wav")));
            byte[] bank = AwcOpenFormats.Import(source);
            var table = AwcContainer.ReadTable(bank, bank.Length);
            Assert.Equal(3, table.DescriptorCount);
            ulong peak = BinaryPrimitives.ReadUInt64LittleEndian(bank.AsSpan(table.DescriptorStart + 2 * 8));
            Assert.Equal(0x36UL, peak >> 56);
            int offset = (int)(peak & 0x0FFFFFFF);
            Assert.Equal(402, BinaryPrimitives.ReadUInt16LittleEndian(bank.AsSpan(offset)));

            byte[] canonical = bank.ToArray();
            ulong info = BinaryPrimitives.ReadUInt64LittleEndian(bank.AsSpan(table.DescriptorStart + 8));
            Assert.Equal(0xFAUL, info >> 56);
            int infoOffset = (int)(info & 0x0FFFFFFF);
            Assert.Equal(100, BinaryPrimitives.ReadUInt16LittleEndian(bank.AsSpan(infoOffset + 20)));
            bank[offset] ^= 1;
            bank[infoOffset + 20] ^= 1;
            string target = Path.Combine(folder.FullName, "recovered.oac");
            AwcOpenFormats.Export(target, bank);
            byte[] rebuilt = AwcOpenFormats.Import(target);
            Assert.Equal(canonical, rebuilt);
            Assert.Equal(samples, Assert.Single(AwcContainer.Load(rebuilt).Tracks).Decode());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void PreservesNativeAnimationClipSidecarsAndEventDescriptors()
    {
        var folder = Directory.CreateTempSubdirectory("opensix-oac-events-");
        try
        {
            string source = Path.Combine(folder.FullName, "bank.oac");
            WriteMonoWave(Path.Combine(folder.FullName, "samples.wav"), 44100, [1, -2, 3]);
            byte[] clip = [0x52, 0x53, 0x43, 0x37, 46, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 42];
            File.WriteAllBytes(Path.Combine(folder.FullName, "loop.yclip"), clip);
            string events = "Events\n{\nEvent\n{\nEventTypeHash 0x89ABCDEF\nParameterHash 0x12345678\nTimestamp 11\nFlags 0x80000000\n}\n}\n";
            File.WriteAllText(source, Descriptor(true, Entry("signal", "samples.wav")
                .Replace("AnimClip null", "AnimClip loop.yclip").Replace("Events null\n", events)));

            byte[] bank = AwcOpenFormats.Import(source);
            string output = Path.Combine(folder.FullName, "signal.oac");
            AwcOpenFormats.Export(output, bank);
            string descriptor = File.ReadAllText(output);
            Assert.Contains("AnimClip signal\\signal.yclip", descriptor);
            Assert.Contains("EventTypeHash 0x89ABCDEF", descriptor);
            Assert.Contains("ParameterHash 0x12345678", descriptor);
            Assert.Contains("Timestamp 11", descriptor);
            Assert.Contains("Flags 0x80000000", descriptor);
            Assert.Equal(clip, File.ReadAllBytes(Path.Combine(folder.FullName, "signal", "signal.yclip")));
            Assert.Equal(bank, AwcOpenFormats.Import(output));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void PreservesMidiSidecarBytesAndTrackIdsInAMixedGtaVBank()
    {
        var folder = Directory.CreateTempSubdirectory("opensix-oac-midi-");
        try
        {
            string source = Path.Combine(folder.FullName, "bank.oac");
            WriteMonoWave(Path.Combine(folder.FullName, "samples.wav"), 44100, [17, -20, 8]);
            byte[] sequence = Convert.FromHexString("4D546864000000060000000100604D54726B0000000C00903C4060803C4000FF2F00");
            File.WriteAllBytes(Path.Combine(folder.FullName, "score.midi"), sequence);
            string combined = Entry("0x100", "samples.wav") + "MidiTrack 0x200\n{\nMidi score.midi\n}\n";
            File.WriteAllText(source, Descriptor(false, combined));

            byte[] bank = AwcOpenFormats.Import(source);
            Assert.Equal(sequence, ReadChunk(bank, 1, 0x68));
            var wave = Assert.Single(AwcContainer.Load(bank).Tracks);
            Assert.Equal(0x100u, wave.Id);
            Assert.Equal(new short[] { 17, -20, 8 }, wave.Decode());

            string target = Path.Combine(folder.FullName, "recovered.oac");
            AwcOpenFormats.Export(target, bank);
            var text = File.ReadAllText(target);
            Assert.Contains("MidiTrack 0x00000200", text);
            Assert.Contains("Midi recovered\\0x00000200.midi", text);
            Assert.Equal(sequence, File.ReadAllBytes(Path.Combine(folder.FullName, "recovered", "0x00000200.midi")));
            Assert.Equal(bank, AwcOpenFormats.Import(target));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void PreservesBothNativeVehicleMetadataDescriptors()
    {
        var folder = Directory.CreateTempSubdirectory("opensix-oac-vehicle-");
        try
        {
            string source = Path.Combine(folder.FullName, "bank.oac");
            WriteMonoWave(Path.Combine(folder.FullName, "samples.wav"), 48000, [8, -6]);
            const string descriptor5A = "UNKNOWN_E787895A 1.5\n{\nItem\n{\n_f0 4261\n_f4 14.980786\n_f6 26027\n_f8 65535\n}\n}";
            const string descriptorD9 = "UNKNOWN_252C20D9\n{\nItem\n{\nType 2\nHash 0x4C633D07\nItems\n{\n25\n-5\n}\n}\n" +
                "Item\n{\nType 3\nHash 0x12345678\nItems\n}\n}";
            string entry = Entry("signal", "samples.wav").Replace("UNKNOWN_E787895A null", descriptor5A).Replace("UNKNOWN_252C20D9 null", descriptorD9);
            File.WriteAllText(source, Descriptor(true, entry));
            byte[] bank = AwcOpenFormats.Import(source);
            var data5A = ReadChunk(bank, 0, 0x5A);
            var dataD9 = ReadChunk(bank, 0, 0xD9);
            Assert.Equal(16, data5A.Length);
            Assert.Equal(4261, BinaryPrimitives.ReadInt32LittleEndian(data5A));
            Assert.Equal(14.980786f, BinaryPrimitives.ReadSingleLittleEndian(data5A.AsSpan(4)));
            Assert.Equal(ushort.MaxValue, BinaryPrimitives.ReadUInt16LittleEndian(data5A.AsSpan(10)));
            Assert.Equal(1.5f, BinaryPrimitives.ReadSingleLittleEndian(data5A.AsSpan(12)));
            Assert.Equal(Convert.FromHexString("020000000200000002000000073D634C19000000FBFFFFFF030000000000000078563412"), dataD9);

            string target = Path.Combine(folder.FullName, "recovered.oac");
            AwcOpenFormats.Export(target, bank);
            string descriptor = File.ReadAllText(target);
            Assert.Contains("UNKNOWN_E787895A 1.5", descriptor);
            Assert.Contains("Hash 0x4C633D07", descriptor);
            Assert.Equal(bank, AwcOpenFormats.Import(target));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void PreservesGtaVAmbienceDescriptorItemsInNativeOacBlocks()
    {
        var folder = Directory.CreateTempSubdirectory("opensix-oac-metadata-");
        try
        {
            string source = Path.Combine(folder.FullName, "bank.oac");
            WriteMonoWave(Path.Combine(folder.FullName, "samples.wav"), 48000, [5, -50, 9, 300]);
            const string item = "Item\n{\n_f0 2437163371\n_f4 73545\n_f8 -0\n_fC 1.25\n_f10 1\n_f14 0.047594868\n_f18 -7.5\n_f1C 0.33333334\n_f20 4294967295\n}\n";
            string entry = Entry("signal", "samples.wav").Replace("UNKNOWN_23097A2B null\n", "UNKNOWN_23097A2B\n{\n" + item + "}\n");
            File.WriteAllText(source, Descriptor(false, entry));

            byte[] bank = AwcOpenFormats.Import(source);
            byte[] metadata = ReadChunk(bank, 0, 0x2B);
            Assert.Equal(36, metadata.Length);
            Assert.Equal(2437163371u, BinaryPrimitives.ReadUInt32LittleEndian(metadata));
            Assert.Equal(0x80000000u, BinaryPrimitives.ReadUInt32LittleEndian(metadata.AsSpan(8)));
            Assert.Equal(1.25f, BinaryPrimitives.ReadSingleLittleEndian(metadata.AsSpan(12)));
            Assert.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(metadata.AsSpan(32)));

            string target = Path.Combine(folder.FullName, "recovered.oac");
            AwcOpenFormats.Export(target, bank);
            Assert.Contains("_f14 0.047594868", File.ReadAllText(target));
            Assert.Equal(metadata, ReadChunk(AwcOpenFormats.Import(target), 0, 0x2B));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void RefusesUnsupportedTrackDescriptorsAndSidecarsBeforeChangingOutput()
    {
        var folder = Directory.CreateTempSubdirectory("opensix-oac-descriptor-");
        try
        {
            string source = Path.Combine(folder.FullName, "bank.oac");
            WriteMonoWave(Path.Combine(folder.FullName, "samples.wav"), 44100, [1, -2, 3]);
            File.WriteAllText(source, Descriptor(false, Entry("signal", "samples.wav")));
            byte[] bank = AwcOpenFormats.Import(source);
            var table = AwcContainer.ReadTable(bank, bank.Length);
            bank[table.DescriptorStart + 7] = 0xFE;
            string target = Path.Combine(folder.FullName, "unknown.oac");
            Assert.Contains("0xFE", Assert.Throws<NotSupportedException>(() => AwcOpenFormats.Export(target, bank)).Message);
            Assert.False(File.Exists(target));
            File.WriteAllText(source, Descriptor(false, Entry("signal", "samples.wav").Replace("UNKNOWN_23097A2B null", "UNKNOWN_23097A2B metadata")));
            Assert.Contains("UNKNOWN_23097A2B", Assert.Throws<InvalidDataException>(() => AwcOpenFormats.Import(source)).Message);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    static string Descriptor(bool inOrder, string tracks) => $"Version 1 11\n{{\nIsStream false\nDescriptorsInOrder {inOrder}\nEntries\n{{\n{tracks}}}\n}}\n";

    static string Entry(string name, string wave) => $"WaveTrack {name}\n{{\nCompression PCM\nHeadroom -140\nLoopPoint -1\nLoopBegin 23\nLoopEnd 40\n" +
        $"PlayBegin 7\nPlayEnd 400\nWave {wave}\nAnimClip null\nEvents null\nUNKNOWN_23097A2B null\nUNKNOWN_E787895A null\nUNKNOWN_252C20D9 null\n}}\n";

    static string MaxPayneEntry(string name, string wave, string compression, string animation, string marker) =>
        $"WaveTrack {name}\n{{\nCompression {compression}\nHeadroom -140\nLoopPoint -1\nLoopBegin 23\nLoopEnd 40\n" +
        $"PlayBegin 7\nPlayEnd 400\nWave {wave}\nAnim {animation}\nEvents null\nUnknownData_3E {marker}\n}}\n";

    static byte[] ReadChunk(byte[] file, int entryIndex, byte kind)
    {
        var table = AwcContainer.ReadTable(file, file.Length);
        int first = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(16 + 2 * entryIndex));
        int count = file[table.EntryStart + 4 * entryIndex + 3] >> 5;
        for (int index = first; index < first + count; index++)
        {
            ulong descriptor = BinaryPrimitives.ReadUInt64LittleEndian(file.AsSpan(table.DescriptorStart + 8 * index));
            if ((byte)(descriptor >> 56) == kind)
                return file.AsSpan((int)(descriptor & 0x0FFFFFFF), (int)(descriptor >> 28) & 0x0FFFFFFF).ToArray();
        }
        throw new InvalidOperationException($"Test entry has no descriptor 0x{kind:X2}.");
    }

    static void WriteMonoWave(string path, int rate, short[] samples)
    {
        using var output = File.Create(path);
        AwcWaveWriter.Write(output, rate, [samples], AwcPlaybackMode.Mono);
    }
}
