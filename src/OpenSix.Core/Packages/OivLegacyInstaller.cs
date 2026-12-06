using System.Xml;
using OpenSix.Core.Archives.Legacy;

namespace OpenSix.Core.Packages;

/// <summary>Installs the selected content section of a PC OIV 1.0 or 1.1 package.</summary>
public sealed class OivLegacyInstaller(OivPackage package, string gameRoot, string gameId, OivContentSection section,
    byte[]? key, IReadOnlyDictionary<uint, string>? names, Action<string> log)
{
    public const string ErrorWrongGame = "INSTALLING_ERROR_CURRENT_GAME_NOT_SUPPORTED";

    readonly List<LegacyArchiveName> learnedNames = [];
    IReadOnlyDictionary<uint, string>? currentNames = names;

    public IReadOnlyList<LegacyArchiveName> LearnedNames => learnedNames;

    public OivInstallResult Install()
    {
        if (package.IsVersion2)
            return new(false, OivInstaller.ErrorNotSupported);
        if (!package.SupportsGame(gameId) || section.GameId != gameId || !package.ContentSections.Contains(section))
            return Failure(ErrorWrongGame, $"The selected content does not support {gameId}.");

        log($"Installing \"{package.Name}\" (format {package.FormatVersion}, {section.Name}) into {gameRoot}");
        try
        {
            if (Preflight(section.Element) is { } failure)
                return failure;
            foreach (var command in Commands(section.Element))
                Execute(command);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or
                                      UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Failure(OivInstaller.ErrorInstallation, ex.Message);
        }

        log("Installation finished.");
        return new(true, "");
    }

    OivInstallResult? Preflight(XmlElement parent)
    {
        foreach (var command in Commands(parent))
        {
            switch (command.Name)
            {
                case "add" or "replace":
                    if (OivPackage.Attr(command, "source") is not { } source)
                        return Failure(OivInstaller.ErrorUnknown, $"<{command.Name}> needs a source attribute.");
                    if (package.FindSource(source) is not { } entry || entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                        return Failure(OivInstaller.ErrorMissingFiles, $"Package file \"{source}\" was not found.");
                    break;
                case "archive:open":
                    if (Preflight(command) is { } failure)
                        return failure;
                    break;
            }
        }
        return null;
    }

    void Execute(XmlElement command)
    {
        switch (command.Name)
        {
            case "add" or "replace":
                string destination = DiskPath(OivPackage.Value(command));
                log($"Write \"{destination}\"");
                DeleteDiskFile(destination);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                using (var input = package.FindSource(Required(command, "source"))!.Open())
                using (var output = File.Open(destination, FileMode.CreateNew, FileAccess.Write))
                    input.CopyTo(output);
                break;
            case "delete":
                DeleteDiskFile(DiskPath(OivPackage.Value(command)));
                break;
            case "archive:open":
                OpenArchive(command);
                break;
            case "archive:rebuild":
                string archive = DiskPath(Required(command, "path"));
                if (File.Exists(archive))
                {
                    CheckWritable(archive);
                    log($"Rebuild \"{archive}\"");
                    LegacyArchiveEditPath.Rebuild(archive, key, currentNames);
                }
                break;
            case "text:open":
                string file = DiskPath(Required(command, "path"));
                byte[] data = EditText(command, ReadDiskText(command, file));
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllBytes(file, data);
                break;
            default:
                log($"<{command.Name}> ignored.");
                break;
        }
    }

    void OpenArchive(XmlElement command)
    {
        string archivePath = DiskPath(Required(command, "path"));
        if (!File.Exists(archivePath))
        {
            if (!CanCreate(command))
                throw new FileNotFoundException($"Archive \"{archivePath}\" was not found.", archivePath);
            string type = Required(command, "type");
            LegacyArchiveFormat format = (gameId, type) switch
            {
                ("IV" or "EFLC", "IMG3") => LegacyArchiveFormat.Img3,
                ("IV" or "EFLC", "RPF2") => LegacyArchiveFormat.Rpf2,
                ("IV" or "EFLC", "RPF3") => LegacyArchiveFormat.Rpf3,
                ("Payne", "RPF4") => LegacyArchiveFormat.Rpf4,
                _ => throw new InvalidDataException($"{type} is not a supported archive type for {gameId}."),
            };
            log($"Create \"{archivePath}\"");
            Directory.CreateDirectory(Path.GetDirectoryName(archivePath)!);
            LegacyArchiveEditPath.Create(archivePath, format, key);
        }
        else
            CheckWritable(archivePath);

        // Even an empty archive:open body must be able to open its target.
        LegacyArchiveFormat archiveFormat;
        using (var archive = LegacyArchive.Open(archivePath, key, currentNames))
            archiveFormat = archive.Format;
        log($"Open \"{archivePath}\"");
        foreach (var item in Commands(command))
            ExecuteArchive(item, archivePath, archiveFormat);
    }

    void ExecuteArchive(XmlElement command, string archivePath, LegacyArchiveFormat format)
    {
        if (command.Name is not ("add" or "replace" or "delete" or "text:open"))
        {
            log($"<{command.Name}> ignored.");
            return;
        }

        string path = RelativePath(command.Name == "text:open" ? Required(command, "path") : OivPackage.Value(command));
        var pathAliases = format == LegacyArchiveFormat.Rpf3 ? AliasesForPath(archivePath, path) : [];
        var operationNames = LegacyArchiveNames.WithLearnedNames(currentNames, pathAliases);
        if (command.Name == "delete")
        {
            UpdateArchive(archivePath, operationNames, edit =>
            {
                try { edit.Delete(path); }
                catch (FileNotFoundException) { }
            });
            return;
        }

        LegacyArchiveEntry? entry;
        byte[]? text = null;
        using (var archive = LegacyArchive.Open(archivePath, key, operationNames))
        {
            entry = archive.Entries.FirstOrDefault(candidate => candidate.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
            if (command.Name == "text:open")
            {
                if (entry is not { IsDirectory: false })
                    throw new FileNotFoundException($"Text file \"{path}\" was not found in {archivePath}.");
                text = archive.Extract(entry);
            }
        }

        byte[] data = text == null ? package.ReadEntry(package.FindSource(Required(command, "source"))!) : EditText(command, text);
        log($"Write \"{archivePath}\\{path}\"");
        UpdateArchive(archivePath, operationNames, edit =>
        {
            if (entry != null)
                edit.Replace(path, data);
            else
            {
                if (edit.Format != LegacyArchiveFormat.Img3)
                {
                    for (int slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
                        edit.CreateFolder(path[..slash]);
                }
                edit.AddFile(path, data);
            }
        }, pathAliases);
    }

    LegacyArchiveName[] AliasesForPath(string archivePath, string path)
    {
        string archiveName = Path.GetFileName(archivePath);
        return path.Split('/').Select(part => new LegacyArchiveName(archiveName, LegacyArchiveNames.GetEntryHash(part), part))
            .Where(alias => LegacyArchiveNames.Resolve(currentNames, archiveName, alias.Hash) == null &&
                !alias.Name.Equals($"0x{alias.Hash:X8}", StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    void UpdateArchive(string path, IReadOnlyDictionary<uint, string>? operationNames, Action<LegacyArchiveEditPath> action,
        IReadOnlyList<LegacyArchiveName>? pathAliases = null)
    {
        var aliases = LegacyArchiveEditPath.Update(path, key, operationNames, edit =>
        {
            action(edit);
            return edit.LearnedNames;
        });
        var committedNames = aliases.Concat(pathAliases ?? []).Distinct().ToArray();
        learnedNames.AddRange(committedNames);
        currentNames = LegacyArchiveNames.WithLearnedNames(currentNames, committedNames);
    }

    byte[] EditText(XmlElement command, byte[]? bytes)
    {
        var file = bytes == null ? OivTextFile.Empty() : OivTextFile.Read(bytes);
        foreach (var edit in Commands(command))
        {
            string value = OivPackage.Value(edit);
            if (edit.Name == "add")
            {
                file.Lines.Add(value);
                continue;
            }
            if (OivPackage.Attr(edit, "condition") is not { } condition)
            {
                log($"<{edit.Name}> ignored. The condition attribute is missing.");
                continue;
            }

            Func<string, string, bool> matches = condition.ToLowerInvariant() switch
            {
                "equal" => (line, search) => line.Equals(search, StringComparison.OrdinalIgnoreCase),
                "startwith" => (line, search) => line.StartsWith(search, StringComparison.OrdinalIgnoreCase),
                "mask" => package.FormatVersion == "1.1" ? OivInstaller.MatchesMask : (_, _) => false,
                _ => throw new InvalidDataException($"Unknown text search condition \"{condition}\"."),
            };
            if (edit.Name is not ("delete" or "replace" or "insert"))
            {
                log($"<{edit.Name}> ignored.");
                continue;
            }

            string search = edit.Name == "delete" ? value : Required(edit, "line");
            int index = file.Lines.FindIndex(line => matches(line, search));
            if (index < 0)
                throw new InvalidDataException($"Line \"{search}\" was not found.");
            switch (edit.Name)
            {
                case "delete":
                    file.Lines.RemoveAt(index);
                    break;
                case "replace":
                    file.Lines[index] = value;
                    break;
                case "insert":
                    string where = Required(edit, "where");
                    int offset = where.ToLowerInvariant() switch
                    {
                        "before" => 0,
                        "after" => 1,
                        _ => throw new InvalidDataException($"Unknown insert position \"{where}\"."),
                    };
                    file.Lines.Insert(index + offset, value);
                    break;
            }
        }
        return file.Write();
    }

    static byte[]? ReadDiskText(XmlElement command, string path)
    {
        if (File.Exists(path))
        {
            CheckWritable(path);
            return File.ReadAllBytes(path);
        }
        if (!CanCreate(command))
            throw new FileNotFoundException($"Text file \"{path}\" was not found.", path);
        return null;
    }

    static void CheckWritable(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReadOnly) != 0)
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        using var stream = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    void DeleteDiskFile(string path)
    {
        if (!File.Exists(path))
            return;
        CheckWritable(path);
        log($"Delete \"{path}\"");
        File.Delete(path);
    }

    string DiskPath(string relative)
    {
        string path = Path.GetFullPath(gameRoot);
        foreach (string part in RelativePath(relative).Split('/'))
        {
            path = Path.Combine(path, part);
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException($"Package path \"{relative}\" crosses a filesystem link in the game folder.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return path;
    }

    static string RelativePath(string value)
    {
        string path = OivInstaller.NormalizePath(value).Replace('\\', '/');
        if (!LegacyArchive.IsSafePath(path, componentOnly: false))
            throw new InvalidDataException($"Invalid package destination path \"{value}\".");
        return path;
    }

    static bool CanCreate(XmlElement element) => OivPackage.Attr(element, "createIfNotExist") is { } value &&
        OivPackage.TryDelphiBool(value, out bool create) && create;

    static string Required(XmlElement element, string attribute) => OivPackage.Attr(element, attribute) ??
        throw new InvalidDataException($"<{element.Name}> needs a {attribute} attribute.");

    static IEnumerable<XmlElement> Commands(XmlElement parent) => parent.ChildNodes.OfType<XmlElement>();

    OivInstallResult Failure(string code, string message)
    {
        log($"ERROR: {message}");
        return new(false, code);
    }
}
