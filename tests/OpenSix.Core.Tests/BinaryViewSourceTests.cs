using OpenSix.Core.Formats;

namespace OpenSix.Core.Tests;

public class BinaryViewSourceTests
{
    [Fact]
    public void FindsCrossBlockMatchesInEitherDirectionAndHonorsTheStart()
    {
        const int beyondPreview = 4 * 1024 * 1024 + 17;
        const int acrossBlock = 64 * 1024 - 1;
        byte[] pattern = [0xF9, 0x43, 0x84, 0x01];
        var bytes = new byte[beyondPreview + pattern.Length];
        pattern.CopyTo(bytes, acrossBlock);
        pattern.CopyTo(bytes, beyondPreview);
        using var source = new BinaryViewSource(new MemoryStream(bytes));

        Assert.Equal(acrossBlock, source.Find(pattern, 0, backwards: false));
        Assert.Equal(beyondPreview, source.Find(pattern, acrossBlock + 1, backwards: false));
        Assert.Equal(beyondPreview, source.Find(pattern, source.Length, backwards: true));
        Assert.Equal(acrossBlock, source.Find(pattern, beyondPreview - 1, backwards: true));
        Assert.Equal(-1, source.Find(pattern, acrossBlock - 1, backwards: true));
        Assert.Equal(-1, source.Find(pattern, beyondPreview + 1, backwards: false));

        Span<byte> selected = stackalloc byte[pattern.Length];
        source.Read(beyondPreview, selected);
        Assert.True(selected.SequenceEqual(pattern));
        Assert.Throws<OperationCanceledException>(() =>
            source.Find(pattern, 0, backwards: false, new CancellationToken(canceled: true)));
    }

    [Fact]
    public void HexDumpPreservesAbsoluteOffsetsAboveFourGiB()
    {
        string dump = HexDump.FormatRange([0x41, 0x00, 0x7F], 0x1_0000_0010);
        Assert.StartsWith("100000010  41 00 7F", dump);
        Assert.EndsWith("A.." + Environment.NewLine, dump);
    }
}
