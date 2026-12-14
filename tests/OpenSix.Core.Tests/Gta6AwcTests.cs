using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Tests;

public class Gta6AwcTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6AudioFactAttribute : FactAttribute
    {
        public Gta6AudioFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "audio.rpf")) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    [Gta6AudioFact]
    public void DecodesGta6OpusBanksAndStreams()
    {
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        using var audio = Rpf9Archive.Open(Path.Combine(Gta6Folder, "audio.rpf"), keys);
        int banks = 0, streams = 0, decoded = 0, audible = 0;
        // A spread of packs: the first AWC files of every eighth pack, banks and streams alike.
        foreach (var packEntry in audio.Entries.Where(entry => entry.IsArchive).Where((_, index) => index % 8 == 0))
        {
            using var pack = audio.OpenNested(packEntry);
            foreach (var entry in pack.Entries.Where(entry => entry.DetectedExtension == "awc" && entry.Size < 8 << 20).Take(2))
            {
                var awc = Gta6Awc.Load(pack.Extract(entry));
                if (awc.IsStream) streams++; else banks++;
                foreach (var track in awc.Tracks.Where(track => track.CanDecode).Take(3))
                {
                    var samples = track.Decode();
                    // Decoded to exactly the declared length, at the format's own rate. Some banks hold silent
                    // placeholders (packets of Opus silence frames, F8 FF FE), so audibility is counted, not required.
                    Assert.Equal(track.SampleCount, samples.Length);
                    Assert.InRange(track.SampleRate, 8000, 48000);
                    if (samples.Any(value => Math.Abs((int)value) > 64))
                        audible++;
                    decoded++;
                }
                Assert.All(awc.Tracks, track => Assert.True(track.Codec is AwcCodec.Opus or AwcCodec.Xma or AwcCodec.Pcm16 or AwcCodec.Unsupported));
            }
        }
        Assert.True(banks > 0 && streams > 0, $"{banks} banks, {streams} streams");
        Assert.True(decoded > 20, $"only {decoded} tracks decoded");
        Assert.True(audible > decoded * 3 / 4, $"only {audible} of {decoded} tracks are audible");
    }

    [Gta6AudioFact]
    public void ReplacesASoundOfABank()
    {
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        using var audio = Rpf9Archive.Open(Path.Combine(Gta6Folder, "audio.rpf"), keys);
        foreach (var packEntry in audio.Entries.Where(entry => entry.IsArchive).Take(8))
        {
            using var pack = audio.OpenNested(packEntry);
            foreach (var entry in pack.Entries.Where(entry => entry.DetectedExtension == "awc" && entry.Size < 4 << 20))
            {
                var file = pack.Extract(entry);
                var before = Gta6Awc.Load(file);
                if (before.IsStream || before.Tracks.Count < 2 || before.Tracks[0].Codec != AwcCodec.Opus || before.Tracks.Count(t => t.Id == before.Tracks[0].Id) != 1)
                    continue;
                // Three seconds of a tone, longer than most bank sounds: too long for the sound's place, so it is refused, or
                // cut to what fits; the bank keeps its size (the game doesn't load a bank that grew).
                var replaced = file;
                var lengths = new int[2];
                for (int t = 0; t < 2; t++)
                {
                    var (rate, channels) = Gta6AwcWriter.FormatOf(replaced, before.Tracks[t].Id);
                    var sound = new Gta6Sound(Tone(rate, 440 * (t + 1)), rate, 1).Convert(rate, channels);
                    var tooLong = Assert.Throws<Gta6SoundTooLongException>(() => Gta6AwcWriter.ReplaceSound(replaced, before.Tracks[t].Id, sound));
                    Assert.InRange(tooLong.FitSeconds, 0.01, 2.99);
                    replaced = Gta6AwcWriter.ReplaceSound(replaced, before.Tracks[t].Id, sound, trim: true);
                    lengths[t] = (int)Math.Round(tooLong.FitSeconds * rate);
                }
                Assert.Equal(file.Length, replaced.Length);
                var after = Gta6Awc.Load(replaced);
                Assert.Equal(before.Tracks.Select(t => t.Id), after.Tracks.Select(t => t.Id));
                for (int t = 0; t < 2; t++)
                {
                    var tone = Tone(after.Tracks[t].SampleRate, 440 * (t + 1));
                    var decoded = after.Tracks[t].Decode();
                    Assert.InRange(decoded.Length, lengths[t] - 1, lengths[t] + 1);
                    // The start of the tone, at the low bitrate the place allows: compared after the first 1000 samples
                    // (Opus fades in) and only as a whole.
                    double error = 0, power = 0;
                    for (int i = 1000; i < decoded.Length; i++)
                    {
                        error += Math.Pow(decoded[i] - tone[i], 2);
                        power += Math.Pow(tone[i], 2);
                    }
                    Assert.True(error < power * 0.25, $"signal to noise too low: {10 * Math.Log10(power / error):F1} dB");
                }
                // The other sounds are untouched.
                for (int t = 2; t < before.Tracks.Count; t++)
                    if (before.Tracks[t].CanDecode)
                        Assert.Equal(before.Tracks[t].Decode(), after.Tracks[t].Decode());
                return;
            }
        }
        Assert.Fail("No mono Opus bank found.");
    }

    static short[] Tone(int rate, double frequency)
    {
        var tone = new short[rate * 3];
        for (int i = 0; i < tone.Length; i++)
            tone[i] = (short)(12000 * Math.Sin(2 * Math.PI * frequency * i / rate));
        return tone;
    }

    [Fact]
    public void ReadsWaveFiles()
    {
        var samples = new short[] { 0, 1000, -1000, 32767, -32768, 5 };
        var file = new MemoryStream();
        var writer = new BinaryWriter(file);
        writer.Write("RIFF"u8);
        writer.Write(36 + samples.Length * 2);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)2);
        writer.Write(22050);
        writer.Write(22050 * 4);
        writer.Write((short)4);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(samples.Length * 2);
        foreach (var sample in samples)
            writer.Write(sample);
        var sound = Gta6Sound.ReadWave(file.ToArray());
        Assert.Equal((22050, 2, 3), (sound.Rate, sound.Channels, sound.Frames));
        Assert.Equal(samples, sound.Samples);
        var mono = sound.Convert(44100, 1);
        Assert.Equal((44100, 1, 6), (mono.Rate, mono.Channels, mono.Frames));
        Assert.Equal(500, mono.Samples[0]);
    }
}
