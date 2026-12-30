namespace OpenSix.Core.Tests;

public class SharedWorkTests
{
    [Fact]
    public void AnErrorComesOutAsItWasThrown()
    {
        var thrown = new FileNotFoundException("gone");

        Assert.Same(thrown, Assert.Throws<FileNotFoundException>(() => SharedWork.Run(() => Parallel.For(0, 8, i => throw thrown))));
        Assert.Same(thrown, Assert.Throws<FileNotFoundException>(() => SharedWork.Run(() => throw thrown)));
        Assert.Throws<OperationCanceledException>(() => SharedWork.Run(() => Parallel.For(0, 8, new ParallelOptions { CancellationToken = new(true) }, i => { })));
    }
}
