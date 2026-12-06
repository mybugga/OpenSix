using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Media;

namespace OpenSix.Core.Tests;

public class Bink2VideoTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6MoviesFactAttribute : FactAttribute
    {
        public Gta6MoviesFactAttribute()
        {
            if (Bink2Video.FindLibrary(Gta6Folder) == null || !File.Exists(Path.Combine(Gta6Folder, "movies.rpf")) ||
                !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    [Gta6MoviesFact]
    public void DecodesGta6MoviesWithTheGamesOwnBinkLibrary()
    {
        // GTA VI's movies are Bink 2 revision "KB2n", which the PC libraries of other Rockstar games reject; the game's
        // own Xbox build of the library decodes them on Windows with OpenSix's xmem stand-in.
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        using var movies = Rpf9Archive.Open(Path.Combine(Gta6Folder, "movies.rpf"), keys);
        var entry = movies.Entries.First(item => item.DetectedExtension == "bk2");
        string file = Path.Combine(Directory.CreateTempSubdirectory("opensix-bink-").FullName, "movie.bk2");
        try
        {
            File.WriteAllBytes(file, movies.Extract(entry));
            string library = Bink2Video.FindLibrary(Gta6Folder)!;
            using var video = Bink2Video.Open(library, file, sound: false);
            Assert.Equal(1920, video.Width);
            Assert.Equal(1080, video.Height);
            Assert.True(video.FrameCount > 90);
            Assert.InRange(video.FrameRate, 23, 61);
            int pitch = video.Width * 4;
            // Reference frames from a strictly in-order decode.
            var reference = new Dictionary<int, byte[]>();
            using (var ordered = Bink2Video.Open(library, file, sound: false))
                for (int frame = 0; frame <= 75; frame++)
                {
                    var buffer = new byte[pitch * video.Height];
                    ordered.DecodeFrame(frame, buffer, pitch);
                    if (frame is 0 or 3 or 7 or 40 or 75 or 20)
                        reference[frame] = buffer;
                }
            // Skipping forward, as playback does when it falls behind, and seeking back give the same pixels: each frame
            // is decoded from the one before it, so skipped frames must still be decoded.
            var pixels = new byte[pitch * video.Height];
            foreach (int frame in new[] { 0, 3, 7, 40, 75, 20 })
            {
                video.DecodeFrame(frame, pixels, pitch);
                Assert.True(pixels.AsSpan().SequenceEqual(reference[frame]), $"frame {frame} differs from the in-order decode");
            }
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(file)!, recursive: true);
        }
    }
}
