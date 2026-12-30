namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// One of the game's files as the game sees it with the mods' changes (<see cref="Gta6LooseFile"/>). Writing goes over what is
/// there; <paramref name="changed"/> (null for a stream only read) gets the parts when a stream written to is closed.
/// </summary>
sealed class Gta6LooseStream(FileStream own, string folder, List<Gta6LooseFile.Part> parts, Action<List<Gta6LooseFile.Part>>? changed) : Stream
{
    readonly Dictionary<string, FileStream> files = new(StringComparer.OrdinalIgnoreCase);
    List<Gta6LooseFile.Part> parts = parts;
    bool written;

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => changed != null;
    public override long Length { get; } = parts.Sum(part => part.Length);
    public override long Position { get; set; }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        int total = 0;
        long place = 0;
        foreach (var part in parts)
        {
            if (total == buffer.Length)
                break;
            if (Position < place + part.Length)
            {
                var target = buffer.Slice(total, (int)Math.Min(buffer.Length - total, place + part.Length - Position));
                var file = FileOf(part);
                file.Position = part.Offset + Position - place;
                file.ReadExactly(target);
                total += target.Length;
                Position += target.Length;
            }
            place += part.Length;
        }
        return total;
    }

    FileStream FileOf(Gta6LooseFile.Part part)
    {
        if (part.File == null)
            return own;
        if (!files.TryGetValue(part.File, out var file))
            files[part.File] = file = File.Open(Path.Combine(folder, part.File), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return file;
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (changed == null || Position + buffer.Length > Length)
            throw new NotSupportedException("A direct file can only be written over in place.");
        if (buffer.Length == 0)
            return;
        long end = Position + buffer.Length;
        var part = OwnData(buffer) ?? Gta6LooseFile.WritePiece(folder, buffer.ToArray());
        parts = Gta6LooseFile.Joined([.. Gta6LooseFile.Slice(parts, 0, Position), part, .. Gta6LooseFile.Slice(parts, end, Length)]);
        Position = end;
        written = true;
    }

    // The game's own data put back is read from its file again: as far down as the rest of it around there.
    Gta6LooseFile.Part? OwnData(ReadOnlySpan<byte> data)
    {
        long place = 0;
        var tried = new HashSet<long>();
        foreach (var part in parts)
        {
            long offset = part.Offset + Position - place;
            place += part.Length;
            if (part.File != null || !tried.Add(offset) || offset < 0 || offset + data.Length > own.Length)
                continue;
            var there = new byte[data.Length];
            own.Position = offset;
            own.ReadExactly(there);
            if (data.SequenceEqual(there))
                return new Gta6LooseFile.Part(data.Length, null, offset);
        }
        return null;
    }

    public override long Seek(long offset, SeekOrigin origin) =>
        Position = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => Position + offset, _ => Length + offset };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            own.Dispose();
            foreach (var file in files.Values)
                file.Dispose();
            if (written)
                changed!(parts);
            written = false;
        }
        base.Dispose(disposing);
    }

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();
}
