using System.Diagnostics;
using System.Security.Cryptography;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;
using Xunit.Abstractions;

namespace OpenSix.Core.Tests;

/// <summary>
/// Throughput of what the viewers and exports spend their time on, with the output pinned to the hashes it had before
/// the decoders were made parallel: decoding and thumbnails of every block-compressed format, GTA VI untiling, and WAV
/// writing. Timings are written to the test output, not asserted. They run on their own, after the other tests, so they
/// neither time nor disturb them (some tests measure memory); run only these with <c>--filter Category=Perf</c>.
/// </summary>
[Trait("Category", "Perf")]
[Collection(nameof(ViewerPerformanceTests))]
public class ViewerPerformanceTests(ITestOutputHelper output)
{
    [CollectionDefinition(nameof(ViewerPerformanceTests), DisableParallelization = true)]
    public sealed class Serial;

    /// <summary>Hashes what is written to it, so large outputs need no buffer.</summary>
    sealed class HashingStream : Stream
    {
        readonly IncrementalHash sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        public long Written { get; private set; }
        public string Hash() => Convert.ToHexString(sha.GetHashAndReset())[..16];
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => Written;
        public override long Position { get => Written; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            sha.AppendData(buffer);
            Written += buffer.Length;
        }
    }

    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6TexturesFactAttribute : FactAttribute
    {
        public Gta6TexturesFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "textures.rpf")) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    static string Hash(IEnumerable<byte[]> parts)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var part in parts)
            sha.AppendData(part);
        return Convert.ToHexString(sha.GetHashAndReset())[..16];
    }

    static double Best(int runs, Action action)
    {
        double best = double.MaxValue;
        for (int i = 0; i < runs; i++)
        {
            var watch = Stopwatch.StartNew();
            action();
            best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
        }
        return best;
    }

    // Random 2048 x 2048 data of each format (one generator, in this order), decoded in full and as a 236 x 203 thumbnail.
    [Fact]
    public void DecodesEveryFormatAsBefore()
    {
        (TextureFormat Format, string Full, string Thumbnail)[] expected =
        [
            (TextureFormat.DXT1, "853F995F8D833A7F", "C551050AF1050D11"),
            (TextureFormat.DXT3, "E33A4E0A46C4CE72", "924706C50547AD16"),
            (TextureFormat.DXT5, "49E455AA9FCF9BD0", "08DC7B8500616A9D"),
            (TextureFormat.ATI1, "323F8E114E861775", "5A5E02797C558493"),
            (TextureFormat.ATI2, "02EC7BEB4634D69A", "964FF5F12EFF9CD1"),
            (TextureFormat.BC7, "4AEAB75E1AA39272", "DD4425E7E0CF7042"),
            (TextureFormat.BC6H, "64FB2A9A5917E527", "5E04A3B9E262E322"),
            (TextureFormat.A8R8G8B8, "EB0D3D09C5E726A5", "40285EFCD99635D9"),
            (TextureFormat.R5G6B5, "C96151DC6E70A1BA", "E3ACF1767FEFFCD5"),
        ];
        var random = new Random(1234);
        foreach (var (format, full, thumbnail) in expected)
        {
            const int size = 2048;
            var data = new byte[Texture.GetLevelSize(format, size, size, 0)];
            random.NextBytes(data);
            var texture = new Texture
            {
                Name = "random", Width = size, Height = size, Levels = 1, Stride = Texture.ComputeStride(format, size), Format = format,
                Data = data, DxgiFormat = format == TextureFormat.BC6H ? (byte)95 : null,
            };
            byte[] pixels = [];
            TexturePixels small = default;
            double decode = Best(3, () => pixels = BcDecoder.DecodeToBgra(texture));
            double sample = Best(3, () => small = BcDecoder.DecodeThumbnail(texture, 236, 203));
            output.WriteLine($"{format,-9} {decode,7:F1} ms ({size * size / decode / 1000:F0} Mpx/s), thumbnail {sample,5:F2} ms");
            Assert.Equal(full, Hash([pixels]));
            Assert.Equal(thumbnail, Hash([small.Bgra]));
        }
    }

    // GTA VI dictionaries the texture viewer opens: the HUD blips (1,198 small BC7 textures), the loading screens (68 single-mip
    // 1024 x 512 BC7) and the BC6H startup pictures. Untiled data, full decodes and thumbnails hash as before.
    [Gta6TexturesFact]
    public void OpensGta6DictionariesAsBefore()
    {
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        using var textures = Rpf9Archive.Open(Path.Combine(Gta6Folder, "textures.rpf"), keys);
        (string Archive, int Rank, int Count, string Linear, string Full, string Thumbnails)[] expected =
        [
            ("textures/ui/ui_hud", 0, 1198, "59D0A2FDE00F9646", "B88CC52E5863EDCC", "B88CC52E5863EDCC"),
            ("textures/ui/ui_startup_textures", 0, 68, "705072B07A105D4F", "1EC02557084D598E", "006A1B1ED88BB02C"),
            ("textures/ui/ui_startup_textures", 2, 4, "FCC31B2E44AC8669", "7C85849537908BEB", "68B8B0684B060A22"),
        ];
        foreach (var (path, rank, count, linear, full, thumbnails) in expected)
        {
            using var nested = textures.OpenNested(textures.Entries.First(entry => entry.IsArchive && entry.NameHash == Rpf9Names.Hash(path)));
            var entry = nested.Entries.Where(entry => entry.IsResource && entry.Flags == Gta6TextureDictionary.ResourceKind)
                .OrderByDescending(entry => entry.Size).ElementAt(rank);
            byte[] data = nested.Extract(entry);
            Gta6TextureDictionary dictionary = null!;
            double load = Best(3, () => dictionary = Gta6TextureDictionary.Load(data, entry.ResourceFlags!.Value));
            var list = dictionary.Dictionary.Textures;
            Assert.Equal(count, list.Count);
            var decoded = new List<byte[]>();
            double decode = Best(1, () => decoded = list.Select(texture => BcDecoder.DecodeToBgra(texture, 0, 0)).ToList());
            var sampled = new List<byte[]>();
            double sample = Best(1, () => sampled = list.Select(texture => BcDecoder.DecodeThumbnail(texture, 236, 203).Bgra).ToList());
            output.WriteLine($"{path} #{rank}: {count} textures, untile {load:F1} ms, decode {decode:F1} ms, thumbnails {sample:F1} ms");
            Assert.Equal(linear, Hash(list.Select(texture => texture.Data)));
            Assert.Equal(full, Hash(decoded));
            Assert.Equal(thumbnails, Hash(sampled));
        }
    }

    // A two-channel WAV of eight million samples per channel (the second a little shorter), written as each playback mode
    // lays it out.
    [Fact]
    public void WritesWaveFilesAsBefore()
    {
        var random = new Random(7);
        var left = new short[8_000_000];
        var right = new short[7_900_000];
        for (int i = 0; i < left.Length; i++)
            left[i] = (short)random.Next(short.MinValue, short.MaxValue);
        for (int i = 0; i < right.Length; i++)
            right[i] = (short)random.Next(short.MinValue, short.MaxValue);
        (string Name, short[][] Channels, AwcPlaybackMode Mode, string Hash)[] cases =
        [
            ("one channel", [left], AwcPlaybackMode.Mono, "CF97CFBD2CD1E71B"),
            ("multichannel", [left, right], AwcPlaybackMode.Multichannel, "986DCB7D25B56D3D"),
            ("stereo", [left, right], AwcPlaybackMode.Stereo, "986DCB7D25B56D3D"),
            ("mono mix", [left, right], AwcPlaybackMode.Mono, "12072CAE979558C8"),
        ];
        foreach (var (name, channels, mode, hash) in cases)
        {
            using var wave = new HashingStream();
            double write = Best(1, () => AwcWaveWriter.Write(wave, 48000, channels, mode));
            output.WriteLine($"{name}: {write:F0} ms for {wave.Written / 1e6:F0} MB");
            Assert.Equal(hash, wave.Hash());
        }
    }
}
