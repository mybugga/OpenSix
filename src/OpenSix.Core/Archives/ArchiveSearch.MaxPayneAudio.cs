using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Archives;

public static partial class ArchiveSearch
{
    /// <summary>Searches PC Max Payne 3 AWC track metadata in loose files and nested RPF4 archives.</summary>
    public static void RunMaxPayneAudioTracks(string gameFolder, SearchArea area, Func<string, bool> match,
        Func<string, LegacyArchive> open, AwcTrackNames? names, Action<SearchHit> onHit,
        Action<string>? onProgress, CancellationToken cancel, Action<string, Exception>? onError = null)
    {
        ScanDisk(gameFolder, area, file =>
        {
            if (LegacyArchive.IsArchiveName(file.Name))
                VisitArchive(file.FullName, () => open(file.FullName));
            else if (IsAwc(file.Name))
                TryRead(file.FullName, () =>
                {
                    using var input = file.OpenRead();
                    VisitAudio(new SearchHit(file.FullName, file.Name, false, input.Length), (offset, count) =>
                    {
                        input.Position = offset;
                        var bytes = new byte[count];
                        input.ReadExactly(bytes);
                        return bytes;
                    });
                });
        }, _ => { }, cancel);

        void VisitArchive(string path, Func<LegacyArchive> openArchive)
        {
            onProgress?.Invoke(path);
            TryRead(path, () =>
            {
                using var archive = openArchive();
                foreach (var entry in archive.Entries)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (entry.IsDirectory || entry.IsResource || (!entry.IsArchive && !IsAwc(entry.Path)))
                        continue;

                    string fullPath = Path.Combine(path, entry.Path.Replace('/', Path.DirectorySeparatorChar));
                    if (entry.IsArchive)
                        VisitArchive(fullPath, () => archive.OpenNested(entry));
                    else
                    {
                        var location = new SearchHit(fullPath, Path.GetFileName(entry.Path), false, entry.Size) { InArchive = true };
                        TryRead(fullPath, () =>
                        {
                            if (entry.IsEncrypted || entry.IsCompressed)
                            {
                                byte[] bytes = archive.Extract(entry);
                                VisitAudio(location, (offset, count) => bytes.AsMemory(offset, count));
                            }
                            else
                                VisitAudio(location, (offset, count) => archive.ReadPlainBinaryRange(entry, offset, count));
                        });
                    }
                }
            });
        }

        void VisitAudio(SearchHit location, Func<int, int, ReadOnlyMemory<byte>> read)
        {
            var matches = new List<AudioSearchTrack>();
            foreach (uint id in AwcContainer.ReadTrackIds(location.Size, read))
            {
                cancel.ThrowIfCancellationRequested();
                string hash = FormattableString.Invariant($"0x{id:X8}");
                string name = names?.Resolve(location.Name, id) ?? AwcWaveWriter.ResolveTrackName(location.Name, id) ?? hash;
                if (match(name) || (name != hash && match(hash)))
                    matches.Add(new AudioSearchTrack(id, name));
            }
            foreach (var group in matches.Chunk(10))
                onHit(location with { AudioTracks = group });
        }

        void TryRead(string path, Action read)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                read();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
                InvalidOperationException or NotSupportedException or OverflowException)
            {
                onError?.Invoke(path, error);
            }
        }
    }
}
