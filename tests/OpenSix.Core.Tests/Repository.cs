namespace OpenSix.Core.Tests;

/// <summary>The source folder the tests were built in. The compiler's own paths don't lead there in a CI build, which writes /_/ for it.</summary>
static class Repository
{
    public static string Folder { get; } = Find();

    static string Find()
    {
        for (DirectoryInfo? folder = new(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "OpenSix.slnx")))
                return folder.FullName;
        throw new DirectoryNotFoundException($"No OpenSix.slnx above {AppContext.BaseDirectory}.");
    }
}
