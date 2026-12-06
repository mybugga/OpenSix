using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public class GtaHashTests
{
    [Fact]
    public void KnownModelHash() => Assert.Equal(0xB779A091u, GtaHash.Joaat("adder"));

    [Fact]
    public void FoldsCase() => Assert.Equal(GtaHash.Joaat("adder"), GtaHash.Joaat("ADDER"));

    [Fact]
    public void TreatsBackslashAsSlash() => Assert.Equal(GtaHash.Joaat("x64/data"), GtaHash.Joaat("x64\\data"));

    [Fact]
    public void EmptyStringIsZero() => Assert.Equal(0u, GtaHash.Joaat(""));
}
