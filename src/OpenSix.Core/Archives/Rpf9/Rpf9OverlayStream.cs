namespace OpenSix.Core.Archives.Rpf9;

/// <summary>
/// One of the game's archives as the game sees it: its own data, the mods' data at its places and the archives shown a second
/// time (<see cref="Rpf9Overlay.View"/>), then its trailer.
/// </summary>
sealed class Rpf9OverlayStream : Stream
{
    // File: null for the archive itself.
    readonly record struct Part(long Place, long Length, string? File, long Offset)
    {
        public long End => Place + Length;
    }

    readonly Stream archive;
    readonly string folder;
    readonly long baseDataEnd, dataEnd;
    readonly Part[] parts;
    readonly Dictionary<long, long> places;
    readonly Dictionary<string, FileStream> files = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether the game's archive is no longer the one that the mods' data was made for.</summary>
    public bool IsOutdated { get; init; }

    public Rpf9OverlayStream(Stream archive, string folder, Rpf9Overlay.Index index)
    {
        (this.archive, this.folder, baseDataEnd) = (archive, folder, index.BaseDataEnd);
        parts = [.. index.Pieces.Select(piece => new Part(piece.Place, piece.Length, piece.File, piece.Offset))
            .Concat(index.Views.Select(view => new Part(view.Place, view.Length, null, view.Start))).OrderBy(part => part.Place)];
        places = index.Views.ToDictionary(view => view.Start, view => view.Place);
        dataEnd = parts.Length == 0 ? baseDataEnd : parts[^1].End;
        Length = dataEnd + archive.Length - baseDataEnd;
    }

    /// <summary>Where the game reads the archive that starts at <paramref name="start"/> of its own one.</summary>
    public long PlaceOf(long start) => places.GetValueOrDefault(start, start);

    /// <summary>Where bytes of the stream are in the game's own file; null for those that aren't in it, or not in one piece.</summary>
    public long? InArchive(long at, int length)
    {
        if (at + length <= baseDataEnd)
            return at;
        return at < dataEnd && FirstEndingAfter(at) is { File: null } part && at >= part.Place && at + length <= part.End ? part.Offset + at - part.Place : null;
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length { get; }
    public override long Position { get; set; }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        int total = 0;
        while (total < buffer.Length && Position < Length)
        {
            int read = ReadPart(buffer[total..]);
            if (read == 0)
                break;
            total += read;
            Position += read;
        }
        return total;
    }

    // As much as lies in one place: the archive's own data, a part, the gap before the next one, or the trailer.
    int ReadPart(Span<byte> buffer)
    {
        if (Position < baseDataEnd)
            return ReadFrom(archive, Position, Limit(buffer, baseDataEnd));
        if (Position >= dataEnd)
            return ReadFrom(archive, baseDataEnd + Position - dataEnd, buffer);
        var part = FirstEndingAfter(Position);
        if (Position >= part.Place)
            return ReadFrom(FileOf(part), part.Offset + Position - part.Place, Limit(buffer, part.End));
        var gap = Limit(buffer, part.Place);
        gap.Clear();
        return gap.Length;
    }

    Part FirstEndingAfter(long position)
    {
        int low = 0, high = parts.Length - 1;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (parts[middle].End > position)
                high = middle;
            else
                low = middle + 1;
        }
        return parts[low];
    }

    Span<byte> Limit(Span<byte> buffer, long end) => buffer[..(int)Math.Min(buffer.Length, end - Position)];

    static int ReadFrom(Stream file, long at, Span<byte> buffer)
    {
        file.Position = at;
        return file.Read(buffer);
    }

    Stream FileOf(Part part)
    {
        if (part.File == null)
            return archive;
        if (!files.TryGetValue(part.File, out var file))
            files[part.File] = file = File.Open(Path.Combine(folder, part.File), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return file;
    }

    public override long Seek(long offset, SeekOrigin origin) =>
        Position = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => Position + offset, _ => Length + offset };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            archive.Dispose();
            foreach (var file in files.Values)
                file.Dispose();
        }
        base.Dispose(disposing);
    }

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
