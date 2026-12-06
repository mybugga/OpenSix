using System.Runtime.InteropServices;

namespace OpenSix.Core.Archives.Rpf8;

/// <summary>The local TFIT2 tables and archive keys used by Windows RPF8. No game material is embedded.</summary>
public sealed class Rpf8Keys
{
    internal const int KeySize = 288;
    const int Rounds = 17;
    const int RoundWords = 4096 + 16 * 17;
    const int FinalOffset = 4096 + Rounds * RoundWords;
    internal const int ContextSize = (FinalOffset + 128) * 8 + 4096 + 16;
    const ulong RepeatByte = 0x0101010101010101UL;
    readonly ulong[] tables;
    readonly byte[] iv;
    readonly Dictionary<ushort, ulong[]> keys;
    readonly byte[] finalSubstitution;

    internal Rpf8Keys(ReadOnlySpan<byte> context, ReadOnlySpan<byte> iv, IReadOnlyDictionary<ushort, byte[]> keys)
    {
        if (context.Length != ContextSize || iv.Length != 16 || keys.Values.Any(key => key.Length != KeySize))
            throw new InvalidDataException("Invalid RPF8 cipher data sizes.");
        tables = MemoryMarshal.Cast<byte, ulong>(context[..((FinalOffset + 128) * 8)]).ToArray();
        finalSubstitution = context[((FinalOffset + 128) * 8)..].ToArray();
        for (int r = 0; r < Rounds; r++)
            for (int b = 0; b < 16; b++)
                if ((uint)tables[4096 + r * RoundWords + 4096 + b * 17 + 16] >= 4096)
                    throw new InvalidDataException("Invalid RPF8 cipher lookup index.");
        this.iv = iv.ToArray();
        this.keys = keys.ToDictionary(pair => pair.Key, pair => MemoryMarshal.Cast<byte, ulong>(pair.Value).ToArray());
    }

    public static string DefaultFile => System.IO.Path.Combine(AppDataFolder.Path, "Keys", "rdr2-keys.bin");

    /// <summary>Loads the tagged PC key store also written by OpenRAGE's RDR2 key importer.</summary>
    public static Rpf8Keys Load(string path)
    {
        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(stream);
        if (!reader.ReadBytes(8).AsSpan().SequenceEqual("ORRDR2K1"u8) || stream.Length < 8 + ContextSize + 16 + 4)
            throw new InvalidDataException("This is not a tagged RDR2 key file.");
        byte[] context = reader.ReadBytes(ContextSize);
        byte[] iv = reader.ReadBytes(16);
        uint count = reader.ReadUInt32();
        if (count == 0 || count > 255 || stream.Length - stream.Position != count * (KeySize + 1))
            throw new InvalidDataException("Invalid RDR2 key count.");
        var keys = new Dictionary<ushort, byte[]>();
        for (int i = 0; i < count; i++)
        {
            byte tag = reader.ReadByte();
            if (tag == Rpf8Archive.NoKey || !keys.TryAdd(tag, reader.ReadBytes(KeySize)))
                throw new InvalidDataException("Invalid or duplicate RDR2 archive key tag.");
        }
        return new Rpf8Keys(context, iv, keys);
    }

    public void Save(string path)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(folder);
        string temp = Path.Combine(folder, $".rdr2-keys-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var writer = new BinaryWriter(new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)))
            {
                writer.Write("ORRDR2K1"u8);
                writer.Write(MemoryMarshal.AsBytes(tables.AsSpan()));
                writer.Write(finalSubstitution);
                writer.Write(iv);
                writer.Write(keys.Count);
                foreach (var (tag, key) in keys.OrderBy(pair => pair.Key))
                {
                    writer.Write(checked((byte)tag));
                    writer.Write(MemoryMarshal.AsBytes(key.AsSpan()));
                }
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    public Rpf8Keys Merge(Rpf8Keys additional)
    {
        if (!tables.AsSpan().SequenceEqual(additional.tables) ||
            !iv.AsSpan().SequenceEqual(additional.iv) ||
            !finalSubstitution.AsSpan().SequenceEqual(additional.finalSubstitution))
            throw new InvalidDataException("The RDR2 key files use different cipher tables or initialization vectors.");

        var merged = new Dictionary<ushort, ulong[]>(keys);
        foreach (var (tag, key) in additional.keys)
        {
            if (merged.TryGetValue(tag, out var previous) && !previous.AsSpan().SequenceEqual(key))
                throw new InvalidDataException($"The RDR2 key files disagree on archive key 0x{tag:X}.");
            merged[tag] = key;
        }
        return new Rpf8Keys(tables, finalSubstitution, iv, merged);
    }

    Rpf8Keys(ulong[] tables, byte[] finalSubstitution, byte[] iv, Dictionary<ushort, ulong[]> keys)
    {
        this.tables = tables;
        this.finalSubstitution = finalSubstitution;
        this.iv = iv;
        this.keys = keys;
    }

    ulong[] SelectKey(ushort tag) => keys.TryGetValue(tag, out var key) ? key :
        throw new InvalidOperationException($"The RDR2 key file does not contain archive key 0x{tag:X}.");

    internal void DecryptTable(Span<byte> data, ushort tag)
    {
        Span<byte> chain = stackalloc byte[16];
        iv.CopyTo(chain);
        DecryptRegion(data, SelectKey(tag), chain);
    }

    internal void DecryptFile(byte[] data, byte tag, byte config, int chunkSize = 0, int prefixLength = 0)
    {
        var key = SelectKey(tag);
        Span<byte> chain = stackalloc byte[16];
        iv.CopyTo(chain);
        foreach (var (start, length) in EncryptedRanges(data.LongLength, config, chunkSize, prefixLength))
            DecryptRegion(data.AsSpan((int)start, (int)length), key, chain);
    }

    static IEnumerable<(long Start, long Length)> EncryptedRanges(long length, byte config, long chunkSize, int prefixLength)
    {
        int head = (config & 3) == 0 ? 0 : 1024 << (2 * (config & 3));
        long headEnd = Math.Min(head, length);
        if (headEnd >= 16)
            yield return (0, headEnd & ~15L);
        long tailStart = length - 1024;
        if (headEnd >= tailStart)
            yield break;

        int blockCode = (config >> 2) & 7;
        if (blockCode != 0)
        {
            long stride = ((config >> 5) + 1) * 65536L;
            int block = 1024 << blockCode;
            if (stride == chunkSize && tailStart < stride && stride < length)
                tailStart = Math.Max(tailStart, stride - prefixLength);
            else
                for (long at = headEnd != 0 ? stride : 0; at + block <= tailStart; at += stride)
                {
                    long begin = Math.Max(headEnd, at);
                    long end = at + block;
                    if (end <= begin)
                        continue;
                    long encrypted = (end - begin) & ~15L;
                    if (encrypted != 0)
                        yield return (begin, encrypted);
                    headEnd = end;
                }
        }
        long tail = (length - tailStart) & ~15L;
        if (tail != 0)
            yield return (tailStart, tail);
    }

    internal static Stream OpenPayload(Stream source, long length, Rpf8Keys? keys, int tag, byte config,
        long chunkSize = 0, int prefixLength = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        if (tag < 0)
            return new PayloadStream(source, length, null, [], [], []);
        if (keys == null)
            throw new InvalidOperationException("This payload needs Red Dead Redemption 2 archive keys.");
        return new PayloadStream(source, length, keys, keys.SelectKey((ushort)tag), keys.iv.ToArray(),
            EncryptedRanges(length, config, chunkSize, prefixLength));
    }

    // Reads each encrypted region in block-sized chunks while carrying its CBC state across clear gaps.
    sealed class PayloadStream(Stream source, long length, Rpf8Keys? keys, ulong[] key, byte[] chain,
        IEnumerable<(long Start, long Length)> encryptedRanges) : Stream
    {
        readonly IEnumerator<(long Start, long Length)> regions = encryptedRanges.GetEnumerator();
        readonly byte[] buffer = new byte[64 * 1024];
        (long Start, long End) current;
        long loaded;
        int used;
        int available;
        bool disposed;

        public override bool CanRead => !disposed;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position
        {
            get => loaded - (available - used);
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> destination)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (destination.IsEmpty)
                return 0;
            if (used == available)
            {
                if (loaded == length)
                    return 0;
                if (loaded == current.End)
                    current = regions.MoveNext() ? (regions.Current.Start, regions.Current.Start + regions.Current.Length)
                        : (length, length);
                bool encrypted = loaded >= current.Start;
                long boundary = encrypted ? current.End : current.Start;
                available = (int)Math.Min(buffer.Length, boundary - loaded);
                source.ReadExactly(buffer.AsSpan(0, available));
                if (encrypted)
                    keys!.DecryptRegion(buffer.AsSpan(0, available), key, chain);
                loaded += available;
                used = 0;
            }
            int count = Math.Min(available - used, destination.Length);
            buffer.AsSpan(used, count).CopyTo(destination);
            used += count;
            return count;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing && !disposed)
            {
                disposed = true;
                regions.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    void DecryptRegion(Span<byte> data, ReadOnlySpan<ulong> key, Span<byte> chain)
    {
        Span<byte> ciphertext = stackalloc byte[16];
        Span<ulong> lanes = stackalloc ulong[16];
        for (int pos = 0; pos <= data.Length - 16; pos += 16)
        {
            Span<byte> state = data.Slice(pos, 16);
            state.CopyTo(ciphertext);
            ulong low = 0, high = 0;
            for (int n = 0; n < 8; n++)
            {
                low ^= tables[(n << 8) + state[n]];
                high ^= tables[((n + 8) << 8) + state[n + 8]];
            }

            for (int round = 0; round < Rounds; round++)
            {
                Broadcast(lanes, low, high);
                int row = 4096 + round * RoundWords;
                low = key[(round + 1) * 2];
                high = key[(round + 1) * 2 + 1];
                int highLanes = round is >= 2 and <= 15 ? 0x39C6 : 0xFF00;
                for (int i = 0; i < 16; i++)
                {
                    int lane = ((highLanes >> i) & 1) * 8;
                    int masks = row + 4096 + i * 17;
                    ulong upper = MaskedParityInput(lanes[lane..], masks);
                    ulong lower = MaskedParityInput(lanes[lane..], masks + 8);
                    // The lookup index uses eight parity bits from the lower masks and four from the upper masks.
                    upper ^= upper << 1;
                    upper ^= upper >> 2;
                    upper ^= upper >> 4;
                    upper &= RepeatByte << 1;
                    upper |= upper << 7;
                    upper |= upper >> 14;
                    int index = (int)((upper & 0xF00) ^ GatherParity(lower) ^ (uint)tables[masks + 16]);
                    if (i < 8)
                        low ^= tables[row + index];
                    else
                        high ^= tables[row + index];
                }
            }

            Broadcast(lanes, low, high);
            for (int i = 0; i < 16; i++)
            {
                byte index = (byte)(GatherParity(MaskedParityInput(lanes[(i & 8)..], FinalOffset + i * 8)) ^ finalSubstitution[4096 + i]);
                state[i] = (byte)(finalSubstitution[(i << 8) + index] ^ chain[i]);
            }
            ciphertext.CopyTo(chain);
        }
    }

    ulong MaskedParityInput(ReadOnlySpan<ulong> values, int offset)
    {
        ulong value = 0;
        for (int i = 0; i < 8; i++)
            value ^= values[i] & tables[offset + i];
        return value;
    }

    static void Broadcast(Span<ulong> values, ulong low, ulong high)
    {
        for (int i = 7; i >= 0; i--)
        {
            values[i] = (byte)low * RepeatByte;
            values[i + 8] = (byte)high * RepeatByte;
            low >>= 8;
            high >>= 8;
        }
    }

    static byte GatherParity(ulong value)
    {
        value ^= value >> 4;
        value ^= value >> 2;
        value ^= value >> 1;
        return (byte)(((value & RepeatByte) * 0x0102040810204080UL) >> 56);
    }
}
