using System.IO.Compression;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;

namespace OpenSix.Core.Tests;

/// <summary>Vehicle bodies made ready side by side: their order, the memory they may take, and the same bytes as before.</summary>
public class Gta6InOrderTests
{
    [Theory]
    [InlineData(100, 4)]
    [InlineData(25, 8)]
    [InlineData(1, 3)]
    [InlineData(1000, 1)]
    [InlineData(-5, 2)]
    public void ResultsComeInOrderAndWithinTheLimit(long limit, int atOnce)
    {
        var random = new Random(3);
        var costs = Enumerable.Range(0, 40).Select(i => i % 9 == 4 ? 60L : random.Next(1, 20)).ToList();
        var gate = new Lock();
        var held = new HashSet<int>();
        string? broken = null;
        void Check()
        {
            if (held.Count > atOnce || held.Count > 1 && held.Sum(i => costs[i]) > limit)
                broken ??= $"held {string.Join(", ", held)}";
        }
        int expected = 0;
        foreach (int result in Gta6InOrder.Run(costs, limit, atOnce, i =>
        {
            lock (gate)
            {
                held.Add(i);
                Check();
            }
            Thread.Sleep((i * 7 % 5) * 2);
            return i;
        }))
        {
            Assert.Equal(expected++, result);
            // (Done with only when the next is asked for, but before any new one begins.)
            lock (gate)
                held.Remove(result);
        }
        Assert.Equal(costs.Count, expected);
        Assert.Null(broken);
    }

    // Neither of the two ends before the other has begun. (With threads enough: the other tests may keep the pool's busy.)
    [Fact]
    public void TheNextIsMadeBesideTheFirst()
    {
        ThreadPool.GetMinThreads(out int workers, out int ports);
        Assert.True(ThreadPool.SetMinThreads(Math.Max(workers, ThreadPool.ThreadCount + 4), ports));
        try
        {
            using var both = new Barrier(2);
            Assert.Equal([true, true], Gta6InOrder.Run([1, 1], 100, 2, _ => both.SignalAndWait(TimeSpan.FromSeconds(60))));
        }
        finally
        {
            ThreadPool.SetMinThreads(workers, ports);
        }
    }

    [Fact]
    public void AnErrorComesAtItsPlaceAndNothingRunsOn()
    {
        int running = 0;
        var seen = new List<int>();
        Assert.Throws<InvalidDataException>(() =>
        {
            foreach (int result in Gta6InOrder.Run([.. Enumerable.Repeat(1L, 12)], 100, 4, i =>
            {
                Interlocked.Increment(ref running);
                Thread.Sleep(i > 5 ? 60 : 5);
                Interlocked.Decrement(ref running);
                return i is 5 or 6 ? throw new InvalidDataException() : i;
            }))
                seen.Add(result);
        });
        Assert.Equal([0, 1, 2, 3, 4], seen);
        Assert.Equal(0, Volatile.Read(ref running));

        foreach (int result in Gta6InOrder.Run([1, 1, 1], 100, 3, i =>
        {
            Interlocked.Increment(ref running);
            Thread.Sleep(20 * i);
            return Interlocked.Decrement(ref running) >= 0 ? i : -1;
        }))
            break;
        Assert.Equal(0, Volatile.Read(ref running));
        Assert.Empty(Gta6InOrder.Run<int>([], 1, 4, i => i));
    }

    const long MostStored = 0xFFFF * 16L;

    static byte[] Deflate(byte[] data, long at, long length)
    {
        var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.SmallestSize, leaveOpen: true))
            zlib.Write(data, (int)at, (int)length);
        return packed.ToArray();
    }

    // How a part of a body was divided until 2026-12-23: every piece of every try compressed. Not to be changed.
    static List<(long Inflated, byte[] Stored)> PackedBefore(byte[] data, long at, long length)
    {
        var whole = Deflate(data, at, length);
        if (whole.Length <= MostStored || length <= 0x10000)
            return [(length, whole)];
        for (long pieces = Math.Max(2, (whole.Length + MostStored - 1) / MostStored); ; pieces++)
        {
            long piece = Math.Max(0x10000, (length / pieces + 0xFFFF) & ~0xFFFFL);
            var result = new (long Size, byte[] Stored)[(length + piece - 1) / piece];
            for (int i = 0; i < result.Length; i++)
            {
                long size = Math.Min(piece, length - i * piece);
                result[i] = (size, Deflate(data, at + i * piece, size));
            }
            if (result.All(r => r.Stored.Length <= MostStored || r.Size <= 0x10000))
                return [.. result];
        }
    }

    /// <param name="dense">How many of each eight pieces of 256 KB are noise, which doesn't get smaller: all together, so the pieces of a try come out uneven.</param>
    [Theory]
    [InlineData(0x300000, 0x250010, 0)]
    [InlineData(0x300000, 0x250010, 3)]
    [InlineData(0x100000, 0x400000, 5)]
    [InlineData(0x10, 0x1FFFF0, 8)]
    public void ABodyIsDividedAsBefore(int system, int graphics, int dense)
    {
        var random = new Random(system + dense);
        var data = new byte[system + graphics];
        for (int i = 0; i < data.Length; i++)
            data[i] = (i >> 18) % 8 < dense ? (byte)random.Next(256) : (byte)(i / 64 * 7 + random.Next(2));
        ulong flags = (ulong)system | (ulong)graphics << 32;

        var output = new MemoryStream();
        var expected = new List<(long, long)>();
        long at = 0;
        foreach (long section in new long[] { system, graphics })
            foreach (long chunk in Rpf9Archive.ResourceChunks(section))
            {
                foreach (var (inflated, stored) in PackedBefore(data, at, chunk))
                {
                    expected.Add((inflated, stored.Length));
                    output.Write(stored);
                    output.Write(new byte[(16 - output.Length % 16) % 16]);
                }
                at += chunk;
            }
        var (chain, streams) = Gta6AddonParts.Chain(data, flags);
        Assert.Equal(expected, streams);
        Assert.True(output.ToArray().AsSpan().SequenceEqual(chain));
    }
}
