using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6.Port;

// Mods folders with full copies of the game's archives, as OpenSix made them before 0.10, converted to do without them.
static partial class Gta6Cli
{
    static int ModsConvert(Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (game, mods) = Folders(options);
        if (options.ContainsKey("back"))
        {
            Gta6LegacyCopies.GoBack(game, mods);
            Console.WriteLine("The mods folder is as it was before it was converted.");
            return 0;
        }
        if (options.ContainsKey("delete-old"))
            return DeleteOldCopies(mods, options);
        if (!options.ContainsKey("dry-run"))
        {
            using var cancel = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
            var log = Gta6LegacyCopies.Convert(game, mods, keys, new ConsoleProgress(), cancel.Token);
            Console.Error.WriteLine();
            return PrintLog(log);
        }
        var copies = Gta6LegacyCopies.Find(game, mods);
        foreach (var copy in copies)
            Console.WriteLine(Gta6LegacyCopies.ProblemOf(game, mods, copy) == Gta6LegacyProblem.None
                ? $"{copy.Name,-56} {Gta6ModsRoom.Size(copy.Length),8}  {string.Join(", ", Gta6LegacyCopies.ModsIn(game, mods, keys, copy))}" : Gta6LegacyCopies.WhyItStays(game, mods, keys, copy));
        Console.WriteLine($"{copies.Count} Legacy copies, {Gta6ModsRoom.Size(copies.Sum(copy => copy.Length))}. Not converted: this was a dry run.");
        return 0;
    }

    static int DeleteOldCopies(string mods, Dictionary<string, string> options)
    {
        var old = Gta6LegacyCopies.Waiting(mods);
        if (old.Count == 0)
            throw new InvalidOperationException("There are no old copies.");
        PrintOldCopies(old);
        if (!options.ContainsKey("yes"))
        {
            Console.Write("Delete them for good? There is no going back to them then. [y/N] ");
            if (Console.ReadLine()?.Trim().ToLowerInvariant() is not ("y" or "yes"))
            {
                Console.WriteLine("Not deleted (--yes deletes them without asking).");
                return 1;
            }
        }
        Gta6LegacyCopies.DeleteOld(mods);
        Console.WriteLine("Deleted.");
        return 0;
    }

    static void PrintOldCopies(IReadOnlyList<(string Name, long Length)> old)
    {
        foreach (var (name, length) in old)
            Console.WriteLine($"Old copy: {name} ({Gta6ModsRoom.Size(length)})");
    }

    // What mods-check says of a mods folder with full copies, and of one that was converted.
    static void PrintLegacyCopies(string game, string mods)
    {
        var copies = Gta6LegacyCopies.Find(game, mods);
        foreach (var copy in copies)
            Console.WriteLine($"Legacy copy: {copy.Name} ({Gta6ModsRoom.Size(copy.Length)})");
        if (copies.Count > 0)
            Console.WriteLine("The mod loader needs no copies any more: opensix gta6 mods-convert keeps only what is changed in them.");
        var old = Gta6LegacyCopies.Waiting(mods);
        PrintOldCopies(old);
        if (old.Count > 0)
            Console.WriteLine("They wait since the mods folder was converted: opensix gta6 mods-convert --delete-old deletes them, --back goes back to them.");
    }
}
