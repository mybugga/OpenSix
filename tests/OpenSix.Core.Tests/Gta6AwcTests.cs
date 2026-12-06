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
}
