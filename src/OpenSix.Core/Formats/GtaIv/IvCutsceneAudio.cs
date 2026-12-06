using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.GtaIv;

public sealed record IvCutsceneAudioSource(string ArchivePath, string EntryPrefix);
public sealed record IvCutsceneSoundtrack(string FileName, AwcContainer Audio);

/// <summary>Resolves the soundtrack and cue time shared by the sections of a GTA IV cutscene.</summary>
public static class IvCutsceneAudio
{
    public static IvCutsceneSoundtrack Load(string gameFolder, IvCutsceneEpisode episode, string name,
        Func<string, LegacyArchive> open, IReadOnlyDictionary<uint, string>? names = null)
    {
        string[] parts = name.Split('/');
        if (parts.Any(part => part is "" or "." or ".." || part.Contains(':') || part.Any(char.IsControl)))
            throw new InvalidDataException("The cutscene has an invalid soundtrack name.");

        foreach (var source in episode.AudioSources)
        {
            string path = Path.Combine(gameFolder, source.ArchivePath);
            if (!File.Exists(path))
                continue;
            using var archive = open(path);
            string[] expected = [.. source.EntryPrefix.Split('/'), ..parts];
            string[] hashes = expected.Select(part => $"0x{GtaHash.JoaatUtf16(part):X8}").ToArray();
            foreach (var entry in archive.Entries)
            {
                if (entry.IsArchive || entry.IsDirectory || entry.IsResource)
                    continue;
                string[] stored = entry.Path.Split('/');
                if (stored.Length != expected.Length)
                    continue;
                bool matches = true;
                for (int i = 0; i < stored.Length && matches; i++)
                    matches = stored[i].Equals(expected[i], StringComparison.OrdinalIgnoreCase) ||
                        archive.Format == LegacyArchiveFormat.Rpf3 && stored[i].Equals(hashes[i], StringComparison.OrdinalIgnoreCase);
                if (matches)
                    return new IvCutsceneSoundtrack(parts[^1], GtaIvAudio.Load(archive.Extract(entry), names));
            }
        }
        throw new FileNotFoundException($"{name} is missing from the cutscene audio archives.");
    }

    public static TimeSpan GetCueTime(IEnumerable<IvCutsceneSection> earlierSections, Func<string, WadFile?> load)
    {
        double milliseconds = 0;
        foreach (var section in earlierSections)
            if (section.CameraClip != null && load(section.WadName) is { } wad && section.FindClip(wad, section.CameraClip) is { } camera)
                milliseconds += Math.Truncate(camera.Duration * 1000d);
        return TimeSpan.FromMilliseconds(milliseconds);
    }
}
