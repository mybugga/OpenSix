using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;

namespace OpenSix.Core.Archives;

public static partial class ArchiveSearch
{
    /// <summary>Finds GTA IV and EFLC audio tracks by name or their full 32-bit ID.</summary>
    public static void RunIvAudioTracks(string gameFolder, SearchArea area, Func<string, bool> match,
        Func<string, LegacyArchive> open, IReadOnlyDictionary<uint, string>? names, Action<SearchHit> onHit,
        Action<string>? onProgress, CancellationToken cancel, Action<string, Exception>? onError = null)
    {
        ScanDisk(gameFolder, area, file =>
        {
            if (LegacyArchive.IsArchiveName(file.Name))
                VisitArchive(file.FullName, () => open(file.FullName));
            else if (GtaIvAudio.IsAudioName(file.Name))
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
                    if (entry.IsDirectory || entry.IsResource)
                        continue;
                    bool namedAudio = GtaIvAudio.IsAudioName(entry.Path);
                    bool probeAudio = archive.Format == LegacyArchiveFormat.Rpf3 && GtaIvAudio.IsArchiveAudioCandidate(entry.Path);
                    if (!entry.IsArchive && !namedAudio && !probeAudio)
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
                                VisitAudio(location, (offset, count) => bytes.AsMemory((int)offset, count));
                            }
                            else
                                VisitAudio(location, (offset, count) => archive.ReadPlainBinaryRange(entry, offset, count));
                        }, probe: !namedAudio);
                    }
                }
            });
        }

        void VisitAudio(SearchHit location, Func<long, int, ReadOnlyMemory<byte>> read)
        {
            var matches = new List<AudioSearchTrack>();
            foreach (uint id in GtaIvAudio.ReadTrackIds(location.Size, (offset, count) =>
            {
                cancel.ThrowIfCancellationRequested();
                return read(offset, count);
            }))
            {
                cancel.ThrowIfCancellationRequested();
                string hash = $"0x{id:X8}";
                string name = GtaIvAudio.ResolveName(location.Name, id, names) ?? hash;
                if (match(name) || (name != hash && match(hash)))
                    matches.Add(new AudioSearchTrack(id, name));
            }
            foreach (var group in matches.Chunk(10))
                onHit(location with { AudioTracks = group });
        }

        void TryRead(string path, Action read, bool probe = false)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                read();
            }
            catch (InvalidDataException) when (probe)
            {
                // RPF3 also stores files with no extension that are not audio containers.
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
                InvalidOperationException or NotSupportedException or OverflowException)
            {
                onError?.Invoke(path, error);
            }
        }
    }
}
