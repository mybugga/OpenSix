using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.XPath;

namespace OpenSix.Core.Packages;

public sealed record OivInstallResult(bool Success, string ErrorCode);

/// <summary>
/// Installs a 2.x OIV package: pre-flight checks, then the commands of
/// <c>&lt;content&gt;</c> in document order against the game folder and the archives they open, stopping at the
/// first failure. Nothing is rolled back. In mods mode top-level archive commands go to the "mods" folder.
/// </summary>
public sealed class OivInstaller
{
    public const string ErrorUnknown = "ERROR_CODE_UNKNOWN";
    public const string ErrorIncorrectPath = "INSTALLING_ERROR_INCORRECT_FILE_PATH";
    public const string ErrorMissingFiles = "INSTALLING_ERROR_MISSING_FILES_IN_PACKAGE";
    public const string ErrorInstallation = "ERROR_INSTALLATION";

    /// <summary>OpenSix only: the package needs something OpenSix can't do yet (checked before anything changes).</summary>
    public const string ErrorNotSupported = "OPENSIX_ERROR_NOT_SUPPORTED";

    const string ModsPrefix = "mods\\";

    readonly OivPackage package;
    readonly OivGameFolder game;
    readonly bool useMods;
    readonly Action<string> log;
    readonly string tempFolder;
    readonly HashSet<string> actions;
    readonly bool is22;

    public OivInstaller(OivPackage package, string gameRoot, bool useModsFolder, OivArchiveOptions options, Action<string> log, string tempFolder)
    {
        this.package = package;
        game = new OivGameFolder(gameRoot, options);
        useMods = useModsFolder;
        this.log = log;
        this.tempFolder = tempFolder;
        is22 = package.FormatVersion == "2.2";
        actions = package.FormatVersion switch
        {
            "2.0" => ["add", "delete", "archive", "text"],
            "2.1" => ["add", "delete", "archive", "text", "defragmentation", "xml"],
            _ => package.Targets.Contains("Five", StringComparer.Ordinal)
                ? ["add", "delete", "archive", "text", "defragmentation", "xml", "pso"]
                : ["add", "delete", "archive", "text", "defragmentation", "xml"],
        };
    }

    /// <summary>Package commands OpenSix can't carry out yet; a package using them is refused before it starts.</summary>
    public static readonly string[] UnsupportedCommands = [];

    Formats.Meta.MetaNames? metaNames;

    /// <summary>Names for PSO conversion (loaded on first use); tests and tools may supply their own.</summary>
    public Formats.Meta.MetaNames MetaNames
    {
        get => metaNames ??= Formats.Meta.MetaNames.LoadDefault();
        set => metaNames = value;
    }

    public OivInstallResult Install()
    {
        if (!package.IsVersion2 || package.Content == null)
        {
            log("Format 1.x packages (GTA IV, EFLC, Max Payne 3) can't be installed by OpenSix yet.");
            return new(false, ErrorNotSupported);
        }
        log($"Installing \"{package.Name}\" (format {package.FormatVersion}) into {game.Root}{(useMods ? " using the \"mods\" folder" : "")}");
        if (useMods)
            Directory.CreateDirectory(Path.Combine(game.Root, "mods"));

        if (Validate(package.Content, topLevel: true) is { } error)
            return new(false, error);
        if (FindUnsupported(package.Content) is { } command)
        {
            log($"The package uses <{command}>, which OpenSix can't do yet. Nothing was changed.");
            return new(false, ErrorNotSupported);
        }

        bool ok;
        try
        {
            ok = ProcessContainer(package.Content, game, topLevel: true);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException
                                      or XmlException or XPathException or ArgumentException)
        {
            log("ERROR: " + e.Message);
            ok = false;
        }
        log(ok ? "Installation finished." : "Installation failed.");
        return ok ? new(true, "") : new(false, ErrorInstallation);
    }

    static IEnumerable<XmlElement> Commands(XmlElement parent) =>
        parent.ChildNodes.OfType<XmlElement>().Where(e => e.Prefix.Length == 0);

    /// <summary>Paths: '/' becomes '\' and one leading '\' is removed. Nothing else changes.</summary>
    public static string NormalizePath(string path)
    {
        var p = path.Replace('/', '\\');
        return p.StartsWith('\\') ? p[1..] : p;
    }

    static bool StartsWithMods(string path) => path.StartsWith(ModsPrefix, StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ phase 1

    string? Validate(XmlElement container, bool topLevel)
    {
        foreach (var command in Commands(container))
        {
            switch (command.Name)
            {
                case "add":
                    var source = OivPackage.Attr(command, "source");
                    if (source == null)
                    {
                        log("ERROR: <add> without a source attribute.");
                        return ErrorUnknown;
                    }
                    if (topLevel && StartsWithMods(OivPackage.Value(command)))
                    {
                        log($"ERROR: <add> writes into the \"mods\" folder directly: {OivPackage.Value(command)}");
                        return ErrorIncorrectPath;
                    }
                    if (package.FindSource(source) == null)
                    {
                        log($"ERROR: the package has no file content/{source}");
                        return ErrorMissingFiles;
                    }
                    break;
                case "archive":
                    var path = OivPackage.Attr(command, "path");
                    if (path == null)
                    {
                        log("ERROR: <archive> without a path attribute.");
                        return ErrorUnknown;
                    }
                    if (topLevel && StartsWithMods(path))
                    {
                        log($"ERROR: <archive> opens the \"mods\" folder directly: {path}");
                        return ErrorIncorrectPath;
                    }
                    if (Validate(command, topLevel: false) is { } nested)
                        return nested;
                    break;
            }
        }
        return null;
    }

    string? FindUnsupported(XmlElement container)
    {
        foreach (var command in Commands(container))
        {
            if (actions.Contains(command.Name) && UnsupportedCommands.Contains(command.Name))
                return command.Name;
            if (command.Name == "archive" && FindUnsupported(command) is { } nested)
                return nested;
        }
        return null;
    }

    // ------------------------------------------------------------------ phase 2

    bool ProcessContainer(XmlElement element, IOivContainer container, bool topLevel)
    {
        foreach (XmlNode node in element.ChildNodes)
        {
            if (node is not XmlElement command)
            {
                if (node is XmlComment)
                    log("Comment ignored.");
                continue;
            }
            if (command.Prefix.Length > 0 || !actions.Contains(command.Name))
            {
                log($"<{command.Name}> ignored.");
                continue;
            }
            bool ok = command.Name switch
            {
                "add" => Add(command, container, topLevel),
                "delete" => Delete(command, container, topLevel),
                "archive" => Archive(command, container, topLevel),
                "text" => Text(command, container),
                "defragmentation" => Defragmentation(command, container, topLevel),
                "xml" => Xml(command, container),
                "pso" => Pso(command, container),
                _ => Fail($"<{command.Name}> is not supported."),
            };
            if (!ok)
                return false;
        }
        return true;
    }

    bool Fail(string message)
    {
        log("ERROR: " + message);
        return false;
    }

    string RedirectRpf(string path, bool topLevel) =>
        useMods && topLevel && Path.GetExtension(path).Equals(".rpf", StringComparison.OrdinalIgnoreCase) ? ModsPrefix + path : path;

    /// <summary>Top-level archive commands in mods mode: copy the game's archive into mods first, then use the copy.</summary>
    string RedirectArchive(string path, bool topLevel)
    {
        if (!useMods || !topLevel)
            return path;
        var twin = ModsPrefix + path;
        if (game.Exists(path) && !game.Exists(twin))
        {
            try
            {
                log($"Copying ARCHIVE \"{path}\" into \"mods\" folder");
                game.CopyFile(path, twin);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log("WARNING: " + e.Message);
            }
        }
        else if (game.Exists(twin))
        {
            log($"ARCHIVE \"{path}\" is already in the \"mods\" folder");
        }
        return twin;
    }

    bool Add(XmlElement command, IOivContainer container, bool topLevel)
    {
        var source = OivPackage.Attr(command, "source");
        var entry = source == null ? null : package.FindSource(source);
        if (entry == null)
            return Fail($"package file content/{source} not found.");
        var destination = RedirectRpf(NormalizePath(OivPackage.Value(command)), topLevel);
        log($"Add \"{source}\" to \"{container.Location}\\{destination}\"");
        if (container.Exists(destination) && container.IsFolder(destination))
            return Fail($"can't replace the folder \"{destination}\" with a file.");
        container.WriteFile(destination, package.ReadEntry(entry));
        return true;
    }

    bool Delete(XmlElement command, IOivContainer container, bool topLevel)
    {
        var path = RedirectRpf(NormalizePath(OivPackage.Value(command)), topLevel);
        if (!container.Exists(path))
        {
            log($"Delete \"{container.Location}\\{path}\": not found, nothing to do");
            return true;
        }
        log($"Delete \"{container.Location}\\{path}\"");
        container.Delete(path);
        return true;
    }

    bool Archive(XmlElement command, IOivContainer container, bool topLevel)
    {
        var rawPath = OivPackage.Attr(command, "path");
        var create = OivPackage.Attr(command, "createIfNotExist");
        var type = OivPackage.Attr(command, "type");
        if (rawPath == null || create == null || type == null)
            return Fail("<archive> needs the path, createIfNotExist and type attributes.");
        if (type == "RPF7")
            type = "RPF7_PC";
        var path = RedirectArchive(NormalizePath(rawPath), topLevel);
        if (!container.Exists(path) && ParseBool(create))
        {
            if (type == "RPF7_PC")
            {
                try
                {
                    log($"Create archive \"{container.Location}\\{path}\"");
                    container.CreateArchive(path);
                }
                catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
                {
                    log("WARNING: unable to create the archive: " + e.Message);
                }
            }
            else
            {
                log($"WARNING: archives of type {type} can't be created.");
            }
        }
        IOivContainer archive;
        try
        {
            archive = container.OpenArchive(path);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            return Fail($"unable to open archive \"{container.Location}\\{path}\": {e.Message}");
        }
        using (archive)
        {
            log($"Open archive \"{archive.Location}\"");
            return ProcessContainer(command, archive, topLevel: false);
        }
    }

    /// <summary>createIfNotExist: true/false in any case, or a number (non-zero is true); anything else is false.</summary>
    static bool ParseBool(string text) =>
        OivPackage.TryDelphiBool(text, out bool value) ? value : OivPackage.TryDelphiInt(text, out long number) && number != 0;

    bool Defragmentation(XmlElement command, IOivContainer container, bool topLevel)
    {
        var raw = OivPackage.Attr(command, "archive");
        if (raw == null)
            return Fail("<defragmentation> needs the archive attribute.");
        var path = RedirectArchive(NormalizePath(raw), topLevel);
        if (!container.Exists(path))
            return Fail($"archive \"{container.Location}\\{path}\" not found.");
        log($"Defragment \"{container.Location}\\{path}\"");
        try
        {
            container.Defragment(path, tempFolder);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            log("WARNING: defragmentation failed: " + e.Message); // the rebuild result is not checked
        }
        return true;
    }

    // ------------------------------------------------------------------ text files

    bool Text(XmlElement command, IOivContainer container)
    {
        var raw = OivPackage.Attr(command, "path");
        var create = OivPackage.Attr(command, "createIfNotExist");
        if (raw == null || create == null)
            return Fail("<text> needs the path and createIfNotExist attributes.");
        var path = NormalizePath(raw);
        OivTextFile file;
        if (container.Exists(path) && !container.IsFolder(path))
            file = OivTextFile.Read(container.ReadFile(path));
        else if (!container.Exists(path) && ParseBool(create))
            file = OivTextFile.Empty();
        else
            return Fail($"text file \"{container.Location}\\{path}\" not found.");
        log($"Edit text \"{container.Location}\\{path}\"");

        foreach (var edit in Commands(command))
        {
            switch (edit.Name)
            {
                case "add":
                    file.Lines.Add(OivPackage.Value(edit));
                    break;
                case "delete":
                {
                    if (!TryMatcher(edit, out var match))
                        return false;
                    int index = file.Lines.FindIndex(l => match(l, OivPackage.Value(edit)));
                    if (index >= 0)
                        file.Lines.RemoveAt(index);
                    else
                        log($"Line \"{OivPackage.Value(edit)}\" not found, nothing to delete");
                    break;
                }
                case "insert":
                {
                    var line = OivPackage.Attr(edit, "line");
                    var where = OivPackage.Attr(edit, "where");
                    if (!TryMatcher(edit, out var match) || line == null || where == null)
                        return Fail("<insert> needs the condition, line and where attributes.");
                    bool before = where.Equals("Before", StringComparison.OrdinalIgnoreCase);
                    if (!before && !where.Equals("After", StringComparison.OrdinalIgnoreCase))
                        return Fail($"unknown insert position \"{where}\".");
                    int index = file.Lines.FindIndex(l => match(l, line));
                    if (index < 0)
                        return Fail($"line \"{line}\" not found.");
                    file.Lines.Insert(before ? index : index + 1, OivPackage.Value(edit));
                    break;
                }
                case "replace":
                {
                    var line = OivPackage.Attr(edit, "line");
                    if (!TryMatcher(edit, out var match) || line == null)
                        return Fail("<replace> needs the condition and line attributes.");
                    int index = file.Lines.FindIndex(l => match(l, line));
                    if (index < 0)
                        return Fail($"line \"{line}\" not found.");
                    file.Lines[index] = OivPackage.Value(edit);
                    break;
                }
                default:
                    log($"<{edit.Name}> ignored.");
                    break;
            }
        }
        container.WriteFile(path, file.Write());
        return true;
    }

    bool TryMatcher(XmlElement edit, out Func<string, string, bool> match)
    {
        match = (_, _) => false;
        var condition = OivPackage.Attr(edit, "condition");
        switch (condition?.ToLowerInvariant())
        {
            case "equal":
                match = (line, search) => string.Equals(line, search, StringComparison.OrdinalIgnoreCase);
                return true;
            case "startwith":
                match = (line, search) => line.StartsWith(search, StringComparison.OrdinalIgnoreCase);
                return true;
            case "mask":
                match = MatchesMask;
                return true;
            default:
                return Fail($"unknown text search condition \"{condition}\".");
        }
    }

    /// <summary>Wildcard mask over the whole line, ignoring case: *, ?, [abc], [a-z] and [!...].</summary>
    public static bool MatchesMask(string line, string mask)
    {
        var pattern = new StringBuilder("^");
        for (int i = 0; i < mask.Length; i++)
        {
            char c = mask[i];
            if (c == '*')
            {
                pattern.Append(".*");
            }
            else if (c == '?')
            {
                pattern.Append('.');
            }
            else if (c == '[' && mask.IndexOf(']', i + 1) is int end and > 0)
            {
                var set = mask[(i + 1)..end];
                bool negate = set.StartsWith('!');
                if (negate)
                    set = set[1..];
                pattern.Append(negate ? "[^" : "[").Append(Regex.Escape(set).Replace("\\-", "-")).Append(']');
                i = end;
            }
            else
            {
                pattern.Append(Regex.Escape(c.ToString()));
            }
        }
        pattern.Append('$');
        return Regex.IsMatch(line, pattern.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);
    }

    // ------------------------------------------------------------------ XML files

    bool Xml(XmlElement command, IOivContainer container)
    {
        var raw = OivPackage.Attr(command, "path");
        if (raw == null)
            return Fail("<xml> needs the path attribute.");
        var path = NormalizePath(raw);
        if (!container.Exists(path) || container.IsFolder(path))
            return Fail($"XML file \"{container.Location}\\{path}\" not found.");
        XmlDocument document;
        try
        {
            document = OivXmlFile.Load(container.ReadFile(path));
        }
        catch (XmlException e)
        {
            return Fail($"\"{path}\" is not a valid XML file: {e.Message}");
        }
        log($"Edit XML \"{container.Location}\\{path}\"");
        if (!ApplyXmlEdits(command, document))
            return false;
        container.WriteFile(path, OivXmlFile.Save(document));
        return true;
    }

    /// <summary>
    /// &lt;pso&gt;: the file is converted to XML (binary PSO or meta resource; textual XML is used as is), the XML
    /// commands are applied, and the result is written back in the file's own container (§7.4.7).
    /// </summary>
    bool Pso(XmlElement command, IOivContainer container)
    {
        var raw = OivPackage.Attr(command, "path");
        if (raw == null)
            return Fail("<pso> needs the path attribute.");
        var path = NormalizePath(raw);
        if (!container.Exists(path) || container.IsFolder(path))
            return Fail($"file \"{container.Location}\\{path}\" not found.");
        var bytes = container.ReadFile(path);
        log($"Edit PSO \"{container.Location}\\{path}\"");
        if (LooksLikeXml(bytes))
        {
            XmlDocument text;
            try
            {
                text = OivXmlFile.Load(bytes);
            }
            catch (XmlException e)
            {
                return Fail($"\"{path}\" is not valid XML: {e.Message}");
            }
            if (!ApplyXmlEdits(command, text))
                return false;
            container.WriteFile(path, OivXmlFile.Save(text));
            return true;
        }
        if (Formats.Meta.RbfFile.IsRbf(bytes))
            return Fail($"\"{path}\" is an RBF file, which OpenSix can't write yet.");
        Formats.Meta.MetaFile meta;
        XmlDocument document;
        try
        {
            meta = Formats.Meta.MetaFile.Load(bytes);
            var root = new Formats.Meta.MetaReader(meta).ReadRoot();
            document = new XmlDocument { PreserveWhitespace = false };
            document.LoadXml(new Formats.Meta.MetaXmlWriter(meta, MetaNames).Write(root));
        }
        catch (Exception e) when (e is InvalidDataException or XmlException or IndexOutOfRangeException or ArgumentException)
        {
            return Fail($"\"{path}\" can't be converted to XML: {e.Message}");
        }
        if (!ApplyXmlEdits(command, document))
            return false;
        var reader = new Formats.Meta.MetaXmlReader(meta.Schema);
        byte[] result;
        try
        {
            result = new Formats.Meta.MetaWriter(meta).Write(reader.Read(document), reader.Strings);
        }
        catch (Exception e) when (e is InvalidDataException or XmlException or ArgumentException)
        {
            return Fail($"the edited \"{path}\" can't be converted back: {e.Message}");
        }
        container.WriteFile(path, result);
        return true;
    }

    static bool LooksLikeXml(byte[] bytes)
    {
        var text = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 4096)).TrimStart('\uFEFF').TrimStart();
        return text.StartsWith('<');
    }

    bool ApplyXmlEdits(XmlElement command, XmlDocument document)
    {
        foreach (var edit in Commands(command))
        {
            switch (edit.Name)
            {
                case "add":
                {
                    var xpath = OivPackage.Attr(edit, "xpath");
                    var append = OivPackage.Attr(edit, "append");
                    if (xpath == null || (is22 && append == null))
                        return Fail("<add> needs the xpath attribute" + (is22 ? " and the append attribute." : "."));
                    append ??= "Last";
                    string position;
                    if (is22)
                        position = append.ToLowerInvariant();
                    else if (append is "First" or "Last")
                        position = append.ToLowerInvariant();
                    else
                        return Fail($"unknown append position \"{append}\".");
                    if (position is not ("first" or "last" or "before" or "after"))
                        return Fail($"unknown append position \"{append}\".");
                    var target = document.SelectSingleNode(xpath);
                    if (target == null)
                        return Fail($"no node matches \"{xpath}\".");
                    if (Payload(edit, document) is not { } node)
                        return Fail("Unable to create XML node.");
                    switch (position)
                    {
                        case "last":
                            target.AppendChild(node);
                            break;
                        case "first":
                            if (target.FirstChild is { } first)
                                target.InsertBefore(node, first);
                            else
                                target.AppendChild(node);
                            break;
                        case "before":
                            (target.ParentNode ?? throw new InvalidOperationException($"\"{xpath}\" has no parent.")).InsertBefore(node, target);
                            break;
                        default:
                            (target.ParentNode ?? throw new InvalidOperationException($"\"{xpath}\" has no parent.")).InsertAfter(node, target);
                            break;
                    }
                    break;
                }
                case "replace":
                {
                    var xpath = OivPackage.Attr(edit, "xpath");
                    if (xpath == null)
                        return Fail("<replace> needs the xpath attribute.");
                    var target = document.SelectSingleNode(xpath);
                    if (target == null)
                        return Fail($"no node matches \"{xpath}\".");
                    if (Payload(edit, document) is not { } node)
                        return Fail("Unable to create XML node.");
                    (target.ParentNode ?? throw new InvalidOperationException($"\"{xpath}\" has no parent.")).ReplaceChild(node, target);
                    break;
                }
                case "remove":
                {
                    var xpath = OivPackage.Attr(edit, "xpath");
                    if (xpath == null)
                        return Fail("<remove> needs the xpath attribute.");
                    var matches = document.SelectNodes(xpath)?.Cast<XmlNode>().ToList() ?? [];
                    foreach (var node in matches)
                        node.ParentNode?.RemoveChild(node);
                    if (matches.Count == 0)
                        log($"Nothing matches \"{xpath}\", nothing to remove");
                    break;
                }
                default:
                    log($"<{edit.Name}> ignored.");
                    break;
            }
        }
        return true;
    }

    /// <summary>
    /// The command's content as a standalone document: its single top-level element, without whitespace-only
    /// text (comments around it are dropped). Null if there isn't exactly one element.
    /// </summary>
    static XmlNode? Payload(XmlElement edit, XmlDocument target)
    {
        var elements = edit.ChildNodes.OfType<XmlElement>().ToList();
        bool strayText = edit.ChildNodes.OfType<XmlText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)) || edit.ChildNodes.OfType<XmlCDataSection>().Any();
        if (elements.Count != 1 || strayText)
            return null;
        var standalone = new XmlDocument { PreserveWhitespace = false };
        try
        {
            standalone.LoadXml(elements[0].OuterXml);
        }
        catch (XmlException)
        {
            return null;
        }
        return target.ImportNode(standalone.DocumentElement!, deep: true);
    }
}

/// <summary>A text file as a list of lines, read and written the way OpenIV does (§9).</summary>
public sealed class OivTextFile
{
    public List<string> Lines { get; } = [];
    Encoding encoding = OivPackage.AnsiEncoding;
    byte[] preamble = [];

    public static OivTextFile Empty() => new();

    /// <summary>A byte-order mark decides the encoding (UTF-8, UTF-16); without one, the Windows code page.</summary>
    public static OivTextFile Read(byte[] bytes)
    {
        var file = new OivTextFile();
        int skip = 0;
        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
            (file.encoding, file.preamble, skip) = (new UTF8Encoding(false), [0xEF, 0xBB, 0xBF], 3);
        else if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
            (file.encoding, file.preamble, skip) = (new UnicodeEncoding(false, false), [0xFF, 0xFE], 2);
        else if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
            (file.encoding, file.preamble, skip) = (new UnicodeEncoding(true, false), [0xFE, 0xFF], 2);
        var text = file.encoding.GetString(bytes, skip, bytes.Length - skip);
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '\r' && text[i] != '\n')
                continue;
            file.Lines.Add(text[start..i]);
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                i++;
            start = i + 1;
        }
        if (start < text.Length)
            file.Lines.Add(text[start..]);
        return file;
    }

    /// <summary>Every line followed by CR LF, in the encoding (and with the byte-order mark) the file was read with.</summary>
    public byte[] Write()
    {
        var text = new StringBuilder();
        foreach (var line in Lines)
            text.Append(line).Append("\r\n");
        return [.. preamble, .. encoding.GetBytes(text.ToString())];
    }
}

/// <summary>XML documents loaded and saved like OpenIV does through MSXML (§10).</summary>
public static class OivXmlFile
{
    /// <summary>Whitespace-only text is dropped; the encoding comes from the byte-order mark or declaration.</summary>
    public static XmlDocument Load(byte[] bytes)
    {
        var document = new XmlDocument { PreserveWhitespace = false, XmlResolver = null };
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
        using var reader = XmlReader.Create(new MemoryStream(bytes), settings);
        document.Load(reader);
        return document;
    }

    /// <summary>Re-indented with tabs and CR LF, ending with CR LF; the declaration is kept if there was one, without a byte-order mark.</summary>
    public static byte[] Save(XmlDocument document)
    {
        var declaration = document.FirstChild as XmlDeclaration;
        Encoding encoding = new UTF8Encoding(false);
        if (declaration != null && !string.IsNullOrEmpty(declaration.Encoding)
            && !declaration.Encoding.Equals("UTF-8", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                _ = OivPackage.AnsiEncoding; // makes the Windows code pages available
                encoding = Encoding.GetEncoding(declaration.Encoding);
                if (encoding is UTF8Encoding)
                    encoding = new UTF8Encoding(false);
                else if (encoding is UnicodeEncoding unicode)
                    encoding = new UnicodeEncoding(unicode.CodePage == 1201, false);
            }
            catch (ArgumentException)
            {
            }
        }
        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = "\t",
            NewLineChars = "\r\n",
            NewLineHandling = NewLineHandling.Replace,
            Encoding = encoding,
            OmitXmlDeclaration = true,
        };
        using var output = new MemoryStream();
        // The declaration is written as it was (the writer would normalise its encoding name).
        if (declaration != null)
            output.Write(encoding.GetBytes($"<?xml {declaration.InnerText}?>\r\n"));
        using (var writer = XmlWriter.Create(output, settings))
        {
            foreach (XmlNode node in document.ChildNodes)
                if (node is not XmlDeclaration)
                    node.WriteTo(writer);
        }
        output.Write(encoding.GetBytes("\r\n"));
        return output.ToArray();
    }
}
