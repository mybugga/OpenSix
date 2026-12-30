namespace OpenSix.Core;

/// <summary>
/// Files that are written beside their place and then moved over it, so nothing ever reads half of one, and an interruption
/// leaves the old one as it was.
/// </summary>
static class WholeFile
{
    const int MostTries = 9;

    public static void Write(string path, string text) => Write(path, temporary => File.WriteAllText(temporary, text));

    public static void Write(string path, byte[] data) => Write(path, temporary => File.WriteAllBytes(temporary, data));

    public static void Write(string path, Action<string> write)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temporary = path + ".tmp";
        try
        {
            write(temporary);
            MoveOver(temporary, path);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    /// <summary>
    /// Moves a finished file to its place, over the one there, once all of it is on the disk: a power cut could leave it with its
    /// name and nothing in it otherwise.
    /// </summary>
    public static void MoveOver(string temporary, string path)
    {
        Persist(() =>
        {
            using var file = File.OpenHandle(temporary, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            RandomAccess.FlushToDisk(file);
        });
        Persist(() => File.Move(temporary, path, overwrite: true));
    }

    /// <summary>Moves a file, or a folder with all that is in it, to a place where there is none; the folders to it are made.</summary>
    public static void Move(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(to))!);
        if (File.Exists(to) || Directory.Exists(to))
            throw new IOException($"{to} is there already, so {from} can't take its place.");
        Persist(() =>
        {
            if (Directory.Exists(from))
                Directory.Move(from, to);
            else
                File.Move(from, to);
        });
    }

    // Windows refuses while another program (a virus scanner) reads a file, which happens with files that are written again
    // and again, and passes in a moment.
    static void Persist(Action move)
    {
        for (int tries = 0; ; tries++)
            try
            {
                move();
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException && tries < MostTries)
            {
                Thread.Sleep(20 * (tries + 1));
            }
    }
}
