using OpenSix.Core.Archives.Rpf8;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Formats.Rdr2;

namespace OpenSix.Core.Archives;

public static partial class ArchiveSearch
{
    /// <summary>Searches RDR2 AWC track names and IDs using metadata from loose and archived audio containers.</summary>
    public static void RunRpf8AudioTracks(string gameFolder, SearchArea area, Func<string, bool> match,
        Func<string, Rpf8Archive> open, Rdr2AudioTrackNames? names, Action<SearchHit> onHit, Action<string>? onProgress,
        CancellationToken cancel, Action<string, Exception>? onError = null)
    {
        ScanDisk(gameFolder, area, file =>
        {
            if (Rpf8Archive.IsArchiveName(file.Name))
                VisitArchive(file.FullName, () => open(file.FullName));
            else if (IsAwc(file.Name))
            {
                TryRead(file.FullName, () =>
                {
                    using var input = file.OpenRead();
                    VisitAudio(new SearchHit(file.FullName, file.Name, false, input.Length), (offset, count) =>
                    {
                        var bytes = new byte[count];
                        input.Position = offset;
                        input.ReadExactly(bytes);
                        return bytes;
                    });
                });
            }
        }, _ => { }, cancel);

        void VisitArchive(string path, Func<Rpf8Archive> openArchive)
        {
            onProgress?.Invoke(path);
            TryRead(path, () =>
            {
                using var archive = openArchive();
                foreach (var entry in archive.Entries)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (entry.IsResource)
                        continue;
                    bool isArchive = entry.IsArchive;
                    bool isAudio = !isArchive && (IsAwc(entry.Path) ||
                        (entry.ExtensionId == 0xFF && entry.Path.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) &&
                        archive.MatchesRawPrefix(entry, "ADAT"u8)));
                    if (!isArchive && !isAudio)
                        continue;
                    string fullPath = Path.Combine(path, entry.Path.Replace('/', Path.DirectorySeparatorChar));
                    if (isArchive)
                        VisitArchive(fullPath, () => archive.OpenNested(entry));
                    else
                    {
                        var location = new SearchHit(fullPath, Path.GetFileName(entry.Path), false, entry.Size) { InArchive = true };
                        TryRead(fullPath, () =>
                        {
                            if (entry.IsEncrypted || entry.Compression != 0)
                            {
                                byte[] payload = archive.Extract(entry);
                                VisitAudio(location, (offset, count) => payload.AsMemory(offset, count));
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
            const int tracksPerResult = 10;
            var matches = new List<AudioSearchTrack>();
            foreach (uint id in Rdr2Awc.ReadSearchTrackIds(location.Size, read))
            {
                cancel.ThrowIfCancellationRequested();
                string hash = FormattableString.Invariant($"0x{id:X8}");
                string name = names?.Resolve(location.Name, id) ?? AwcWaveWriter.ResolveTrackName(location.Name, id) ?? hash;
                if (match(name) || (name != hash && match(hash)))
                    matches.Add(new AudioSearchTrack(id, name));
            }
            foreach (var group in matches.Chunk(tracksPerResult))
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

    static bool IsAwc(string name) => name.EndsWith(".awc", StringComparison.OrdinalIgnoreCase);
}
