namespace OpenSix.Core.Tests;

public sealed class WholeFileTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("opensix-whole-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    // Virus scanners do that.
    [Fact]
    public void AFileThatIsReadForAMomentIsStillReplaced()
    {
        string path = Path.Combine(root, "new folder", "state.json");
        WholeFile.Write(path, "old");
        var reader = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        // A thread of its own: a timer has to wait while other tests keep the thread pool busy.
        var letGo = new Thread(() =>
        {
            Thread.Sleep(100);
            reader.Dispose();
        });
        letGo.Start();

        WholeFile.Write(path, "new");

        letGo.Join();
        Assert.Equal("new", File.ReadAllText(path));
        Assert.Equal([path], Directory.GetFiles(Path.GetDirectoryName(path)!));
    }

    [Fact]
    public void OneThatStaysInUseIsAsItWasAndNothingIsLeftBesideIt()
    {
        string path = Path.Combine(root, "state.json");
        WholeFile.Write(path, "old");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<Exception>(() => WholeFile.Write(path, "new"));

        Assert.Equal("old", File.ReadAllText(path));
        Assert.Equal([path], Directory.GetFiles(root));
    }
}
