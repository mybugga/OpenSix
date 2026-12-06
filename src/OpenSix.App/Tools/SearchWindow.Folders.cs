using System.IO;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Archives.Rpf8;

namespace OpenSix.App.Tools;

public partial class SearchWindow
{
    readonly record struct FolderEntry(string RelativePath, Action<Stream>? Copy);

    int ExtractFolders(IReadOnlyList<ResultItem> folders, string output, IEnumerable<string> fileNames, Rpf8ReadBatch? rpf8Batch,
        Rpf7ReadBatch? rpf7Batch, LegacyReadBatch? legacyBatch, List<string> issues, Action<string>? reportItem)
    {
        var reservedNames = fileNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        int saved = 0;
        foreach (var item in folders)
        {
            reportItem?.Invoke(item.Hit.FullPath);
            try
            {
                MainViewModel.ValidateExtractionName(item.Name);
                string name = item.Name;
                if (!reservedNames.Add(name))
                {
                    int suffix = 2;
                    do
                    {
                        name = FormattableString.Invariant($"{item.Name}_{suffix++}");
                    }
                    while (reservedNames.Contains(name) || Path.Exists(Path.Combine(output, name)));
                    reservedNames.Add(name);
                }

                saved += ExtractArchiveFolder(item.Hit.FullPath, output, name, rpf8Batch, rpf7Batch, legacyBatch, issues);
            }
            catch (Exception error) when (MainViewModel.IsOpenFormatsFileError(error))
            {
                issues.Add($"{item.Hit.FullPath}\n{error.Message}");
            }
        }
        return saved;
    }

    static int ExtractArchiveFolder(string path, string output, string name, Rpf8ReadBatch? rpf8Batch, Rpf7ReadBatch? rpf7Batch,
        LegacyReadBatch? legacyBatch, List<string> issues)
    {
        if (rpf8Batch != null)
        {
            return rpf8Batch.ReadFolder(path, (archive, relative) =>
            {
                string prefix = relative + '/';
                var entries = archive.Entries.Where(entry => entry.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    .Select(entry => new FolderEntry(entry.Path[prefix.Length..], destination =>
                    {
                        using var input = archive.OpenFile(entry);
                        input.CopyTo(destination);
                    }));
                return ExtractArchiveEntries(path, MainViewModel.CreateExtractionDirectory(output, name), entries, issues);
            });
        }

        if (legacyBatch != null)
        {
            return legacyBatch.ReadFolder(path, (archive, relative) =>
            {
                string prefix = relative + '/';
                var entries = archive.Entries.Where(entry => entry.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    .Select(entry => new FolderEntry(entry.Path[prefix.Length..],
                        entry.IsDirectory ? null : destination => destination.Write(archive.Extract(entry))));
                return ExtractArchiveEntries(path, MainViewModel.CreateExtractionDirectory(output, name), entries, issues);
            });
        }

        return rpf7Batch!.ReadFolder(path, (archive, directory) =>
            ExtractArchiveEntries(path, MainViewModel.CreateExtractionDirectory(output, name), Rpf7FolderEntries(archive, directory), issues));
    }

    static IEnumerable<FolderEntry> Rpf7FolderEntries(Rpf7Archive archive, Rpf7Directory directory)
    {
        int prefixLength = directory.Path.Length + 1;
        var pending = new Stack<Rpf7Directory>();
        pending.Push(directory);
        while (pending.TryPop(out var parent))
        {
            foreach (var child in parent.Children)
            {
                string relative = child.Path[prefixLength..].Replace('\\', '/');
                if (child is Rpf7Directory folder)
                {
                    yield return new(relative, null);
                    pending.Push(folder);
                }
                else if (child is Rpf7File file)
                    yield return new(relative, destination =>
                    {
                        using var input = archive.OpenFile(file);
                        input.CopyTo(destination);
                    });
            }
        }
    }

    static int ExtractArchiveEntries(string source, string destination, IEnumerable<FolderEntry> entries, List<string> issues)
    {
        var relativePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int saved = 0;
        foreach (var entry in entries)
        {
            try
            {
                if (!relativePaths.Add(entry.RelativePath))
                    throw new IOException("Multiple entries use this output path.");
                var parts = entry.RelativePath.Split('/');
                foreach (string part in parts)
                    MainViewModel.ValidateExtractionName(part);
                string parent = destination;
                for (int i = 0; i < parts.Length - 1; i++)
                    parent = MainViewModel.CreateExtractionDirectory(parent, parts[i]);
                if (entry.Copy == null)
                    MainViewModel.CreateExtractionDirectory(parent, parts[^1]);
                else
                {
                    MainViewModel.WriteContentFile(Path.Combine(parent, parts[^1]), entry.Copy);
                    saved++;
                }
            }
            catch (Exception error) when (MainViewModel.IsOpenFormatsFileError(error))
            {
                issues.Add($"{source}\\{entry.RelativePath.Replace('/', '\\')}\n{error.Message}");
            }
        }
        return saved;
    }
}
