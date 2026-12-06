using System.Buffers.Binary;
using System.Text;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Archives;

internal sealed class AudioSearchScan(CancellationToken cancel, byte[]? awcKey, Action<string, Exception>? onLocationError)
{
    sealed record Container(SearchHit Location, uint[] TrackIds);

    const int TracksPerResult = 10;
    readonly List<Container> containers = [];
    readonly Dictionary<uint, string?> names = [];

    internal void AddNames(IEnumerable<string> candidates)
    {
        foreach (string name in candidates)
        {
            cancel.ThrowIfCancellationRequested();
            AddName(name);
        }
    }

    internal static bool IsNameSource(string name) => Path.GetExtension(name).ToLowerInvariant() is ".rel" or ".nametable";

    internal void Visit(FileInfo file)
    {
        if (!IsAudioContainer(file.Name) && !IsNameSource(file.Name))
            return;
        try
        {
            using var input = file.OpenRead();
            var info = new SearchHit(file.FullName, file.Name, false, input.Length);
            Visit(info, (offset, count) =>
            {
                input.Position = offset;
                var bytes = new byte[count];
                input.ReadExactly(bytes);
                return bytes;
            });
        }
        catch (Exception e) when (IsUnreadable(e))
        {
            onLocationError?.Invoke(file.FullName, e);
        }
    }

    internal void Visit(Rpf7Archive archive, Rpf7BinaryFile file, string path)
    {
        if (!IsAudioContainer(file.Name) && !IsNameSource(file.Name))
            return;
        try
        {
            var info = new SearchHit(path, file.Name, false, file.UncompressedSize)
                { InArchive = true, InConsoleRpf7 = archive.Platform != Rpf7Platform.Pc };
            if (file.IsCompressed || file.IsEncrypted)
            {
                var bytes = archive.ReadBinary(file);
                Visit(info, (offset, count) => bytes.AsMemory(offset, count));
            }
            else
                Visit(info, (offset, count) => archive.ReadPlainBinaryRange(file, offset, count));
        }
        catch (Exception e) when (IsUnreadable(e))
        {
            onLocationError?.Invoke(path, e);
        }
    }

    void Visit(SearchHit file, Func<int, int, ReadOnlyMemory<byte>> read)
    {
        switch (Path.GetExtension(file.Name).ToLowerInvariant())
        {
            case ".awc":
                uint[] ids = AwcContainer.ReadTrackIds(file.Size, read, awcKey);
                if (ids.Length > 0)
                    containers.Add(new Container(file, ids));
                break;
            case ".rel":
                ReadRelNames(file.Size, read);
                break;
            case ".nametable":
                ReadNameTable(read(0, checked((int)file.Size)).Span);
                break;
        }
    }

    void ReadRelNames(long length, Func<int, int, ReadOnlyMemory<byte>> read)
    {
        if (length < 16)
            return;
        var header = read(0, 8).Span;
        uint type = BinaryPrimitives.ReadUInt32LittleEndian(header);
        if (type is not (4 or 10 or 15 or 16 or 22 or 54 or 149 or 150 or 151))
            return;
        long tableStart = 8L + BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        if (tableStart > length - 8)
            return;
        int start = checked((int)tableStart);
        uint tableLength = BinaryPrimitives.ReadUInt32LittleEndian(read(start, 4).Span);
        if (tableLength < 4 || tableLength > length - start - 4)
            return;

        var table = read(checked(start + 4), checked((int)tableLength)).Span;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(table);
        if (count > (table.Length - 4) / 4)
            return;
        var text = table[(4 + (int)count * 4)..];
        for (int i = 0; i < count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(table[(4 + i * 4)..]);
            if (offset >= text.Length)
                continue;
            var name = text[(int)offset..];
            int end = name.IndexOf((byte)0);
            if (end > 0)
                AddName(Encoding.Latin1.GetString(name[..end]));
        }
    }

    void ReadNameTable(ReadOnlySpan<byte> entries)
    {
        while (!entries.IsEmpty)
        {
            cancel.ThrowIfCancellationRequested();
            int end = entries.IndexOf((byte)0);
            if (end < 0)
                break;
            if (end > 0)
                AddName(Encoding.Latin1.GetString(entries[..end]));
            entries = entries[(end + 1)..];
        }
    }

    void AddName(string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name.AsSpan().ContainsAny('\0', '\r', '\n'))
            return;
        AddCandidate(name);
        int separator = name.AsSpan().LastIndexOfAny('/', '\\');
        if (separator >= 0 && separator < name.Length - 1)
            AddCandidate(name[(separator + 1)..]);
    }

    void AddCandidate(string name)
    {
        uint hash = GtaHash.AwcStreamId(name);
        if (!names.TryAdd(hash, name) && !string.Equals(names[hash], name, StringComparison.OrdinalIgnoreCase))
            names[hash] = null;
    }

    internal void Publish(Func<string, bool> match, Action<SearchHit> onHit)
    {
        foreach (var container in containers)
        {
            cancel.ThrowIfCancellationRequested();
            var matches = new List<AudioSearchTrack>(TracksPerResult);
            foreach (uint id in container.TrackIds)
            {
                cancel.ThrowIfCancellationRequested();
                string? resolved = AwcWaveWriter.ResolveTrackName(container.Location.Name, id) ?? names.GetValueOrDefault(id);
                string name = resolved ?? FormattableString.Invariant($"0x{id:X8}");
                if (!match(name))
                    continue;
                matches.Add(new AudioSearchTrack(id, name));
                if (matches.Count == TracksPerResult)
                {
                    onHit(container.Location with { AudioTracks = matches.ToArray() });
                    matches.Clear();
                }
            }
            if (matches.Count > 0)
                onHit(container.Location with { AudioTracks = matches.ToArray() });
        }
    }

    static bool IsAudioContainer(string name) => name.EndsWith(".awc", StringComparison.OrdinalIgnoreCase);

    static bool IsUnreadable(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException or
        InvalidOperationException or NotSupportedException or OverflowException;
}
