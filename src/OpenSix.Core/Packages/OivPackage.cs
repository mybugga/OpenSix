using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace OpenSix.Core.Packages;

/// <summary>A package load failure, identified by the same title/message keys OpenIV uses.</summary>
public sealed class OivLoadException(string titleKey, string messageKey, string? detail = null)
    : Exception(detail == null ? $"{titleKey}: {messageKey}" : $"{titleKey}: {messageKey} ({detail})")
{
    public string TitleKey { get; } = titleKey;
    public string MessageKey { get; } = messageKey;
}

public sealed record OivLink(string Url, string? Title);

public sealed record OivTextSection(string Text, string? Heading, OivLink? Footer);

public sealed class OivContentSection
{
    public required string GameId { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required XmlElement Element { get; init; }
}

/// <summary>
/// An .oiv mod package: a ZIP with <c>assembly.xml</c>, an optional <c>icon.png</c> and (format 2.x) a
/// <c>content/</c> folder. Every rejection maps to an OpenIV error key.
/// </summary>
public sealed class OivPackage : IDisposable
{
    public const string TitleLoading = "LOADING_ERROR_TITLE";
    public const string TitleReading = "READING_ERROR_TITLE";

    static readonly string[] SupportedVersions = ["1.0", "1.1", "2.0", "2.1", "2.2"];
    static readonly string[] Version1Games = ["IV", "EFLC", "Payne"];
    static readonly Regex GuidPattern = new(@"^\{[A-F0-9]{8}-([A-F0-9]{4}-){3}[A-F0-9]{12}\}$", RegexOptions.CultureInvariant);

    readonly ZipArchive zip;

    public string Path { get; }
    public string FormatVersion { get; }
    public bool IsVersion2 => FormatVersion.StartsWith('2');
    public XmlDocument Assembly { get; }

    public string? Id { get; private init; }
    public string[] Targets { get; private init; } = [];
    public string Name { get; private init; } = "";
    public string? VersionText { get; private init; }
    public string Author { get; private init; } = "";
    public string? AuthorLink { get; private init; }
    public string? Web { get; private init; }
    public string? Facebook { get; private init; }
    public string? Twitter { get; private init; }
    public string? YouTube { get; private init; }
    public OivTextSection Description { get; private init; } = new("", null, null);
    public OivTextSection? LargeDescription { get; private init; }
    public OivTextSection? Licence { get; private init; }

    /// <summary>ARGB colours from <c>&lt;colors&gt;</c>; 1.x packages use fixed defaults.</summary>
    public uint HeaderBackground { get; private init; } = 0xFF2B2B2E;
    public uint IconBackground { get; private init; } = 0xFF252526;
    public bool UseBlackTextColor { get; private init; }

    public byte[]? Icon { get; private init; }

    /// <summary>2.x: true if a top-level command adds/deletes an .rpf or opens an archive (enables mods-folder installs).</summary>
    public bool TouchesRpf { get; private init; }

    /// <summary>2.x: the <c>&lt;content&gt;</c> element; 1.x: null (see <see cref="ContentSections"/>).</summary>
    public XmlElement? Content { get; private init; }

    public List<OivContentSection> ContentSections { get; } = [];

    OivPackage(string path, ZipArchive zip, XmlDocument assembly, string version)
    {
        Path = path;
        this.zip = zip;
        Assembly = assembly;
        FormatVersion = version;
    }

    public void Dispose() => zip.Dispose();

    public static OivPackage Load(string path)
    {
        if (!File.Exists(path))
            throw new OivLoadException(TitleLoading, "LOADING_ERROR_FILE_NOT_EXISTS");
        FileStream stream;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new OivLoadException(TitleLoading, "LOADING_ERROR_FILE_NO_ACCESS", e.Message);
        }
        try
        {
            var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            if (ext is not (".oiv" or ".zip"))
                throw new OivLoadException(TitleLoading, "LOADING_ERROR_FILE_UNKNOWN_EXTENSION");
            ValidateZipStructure(stream);
            ZipArchive zip;
            try
            {
                stream.Position = 0;
                zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false, Encoding.UTF8);
            }
            catch (InvalidDataException e)
            {
                throw new OivLoadException(TitleLoading, "LOADING_ERROR_UNABLE_TO_OPEN_FILE", e.Message);
            }
            try
            {
                return Read(path, zip);
            }
            catch
            {
                zip.Dispose();
                throw;
            }
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    // Structural checks done before trusting the ZIP: end-of-central-directory within the last 64 KB, a complete
    // central directory, local headers where it says, known methods, no ZIP64, and only Stored/Deflate in use.
    static void ValidateZipStructure(Stream stream)
    {
        static OivLoadException Invalid(string why) => new(TitleLoading, "LOADING_ERROR_NOT_VALID_ZIP_FILE", why);
        long length = stream.Length;
        if (length < 22)
            throw Invalid("too short");
        int tail = (int)Math.Min(length, 65536 + 22);
        var buffer = new byte[tail];
        stream.Position = length - tail;
        stream.ReadExactly(buffer);
        int eocd = -1;
        for (int i = tail - 22; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(i)) == 0x06054B50)
            {
                eocd = i;
                break;
            }
        }
        if (eocd < 0)
            throw Invalid("end of central directory not found");
        int entries = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(eocd + 10));
        uint dirSize = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(eocd + 12));
        uint dirOffset = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(eocd + 16));
        if (dirOffset == 0xFFFFFFFF || dirSize == 0xFFFFFFFF || entries == 0xFFFF || dirOffset + (long)dirSize > length)
            throw Invalid("ZIP64 or truncated central directory");

        var directory = new byte[dirSize];
        stream.Position = dirOffset;
        stream.ReadExactly(directory);
        int[] knownMethods = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 12, 14, 18, 19, 97, 98];
        int pos = 0;
        Span<byte> local = stackalloc byte[30];
        for (int i = 0; i < entries; i++)
        {
            if (pos + 46 > directory.Length || BinaryPrimitives.ReadUInt32LittleEndian(directory.AsSpan(pos)) != 0x02014B50)
                throw Invalid("bad central directory record");
            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(directory.AsSpan(pos + 8));
            ushort method = BinaryPrimitives.ReadUInt16LittleEndian(directory.AsSpan(pos + 10));
            int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(directory.AsSpan(pos + 28));
            int extraLength = BinaryPrimitives.ReadUInt16LittleEndian(directory.AsSpan(pos + 30));
            int commentLength = BinaryPrimitives.ReadUInt16LittleEndian(directory.AsSpan(pos + 32));
            uint localOffset = BinaryPrimitives.ReadUInt32LittleEndian(directory.AsSpan(pos + 42));
            if (!knownMethods.Contains(method))
                throw Invalid($"unknown compression method {method}");
            if ((flags & 1) != 0)
                throw Invalid("encrypted entries are not supported");
            if (localOffset + 30L > length)
                throw Invalid("local header out of range");
            stream.Position = localOffset;
            stream.ReadExactly(local);
            if (BinaryPrimitives.ReadUInt32LittleEndian(local) != 0x04034B50)
                throw Invalid("bad local header");
            if (method is not (0 or 8))
                throw new OivLoadException(TitleLoading, "LOADING_ERROR_NOT_SUPPORTED_ZIP_COMPRESSION_METHOD", $"method {method}");
            pos += 46 + nameLength + extraLength + commentLength;
        }
    }

    /// <summary>Finds an entry by name: ASCII case-insensitive, first match, either slash style.</summary>
    public ZipArchiveEntry? FindEntry(string name)
    {
        var normalized = name.Replace('\\', '/');
        if (normalized.StartsWith('/'))
            normalized = normalized[1..];
        return zip.Entries.FirstOrDefault(e => string.Equals(e.FullName, normalized, StringComparison.OrdinalIgnoreCase))
            ?? zip.Entries.FirstOrDefault(e => string.Equals(e.FullName, normalized.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A file the package installs: 2.x sources are relative to <c>content/</c>, 1.x to the ZIP root.</summary>
    public ZipArchiveEntry? FindSource(string source) => FindEntry(IsVersion2 ? "content/" + source.Replace('\\', '/').TrimStart('/') : source);

    public byte[] ReadEntry(ZipArchiveEntry entry)
    {
        using var input = entry.Open();
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }

    static OivPackage Read(string path, ZipArchive zip)
    {
        var assemblyEntry = zip.Entries.FirstOrDefault(e => string.Equals(e.FullName, "assembly.xml", StringComparison.OrdinalIgnoreCase))
            ?? throw new OivLoadException(TitleReading, "READING_ERROR_ASSEMBLY_NOT_EXISTS");
        byte[] raw;
        using (var s = assemblyEntry.Open())
        using (var ms = new MemoryStream())
        {
            s.CopyTo(ms);
            raw = ms.ToArray();
        }
        var text = RepairVersion1(DecodeText(raw));

        var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        try
        {
            using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            doc.Load(reader);
        }
        catch (XmlException e)
        {
            throw new OivLoadException(TitleReading, "READING_ERROR_BAD_ASSEMBLY_XML", e.Message);
        }

        var root = doc.DocumentElement;
        if (root == null || root.LocalName != "package" || Attr(root, "version") is not { } versionAttr)
            throw new OivLoadException(TitleReading, "READING_ERROR_UNKNOWN_ASSEMBLY_XML");
        var version = versionAttr.Replace(',', '.');
        if (TryDelphiInt(version, out long asInt) && asInt == 1)
            version = "1.0";
        if (!SupportedVersions.Contains(version))
            throw new OivLoadException(TitleReading, "READING_ERROR_UNSUPPORTED_VERSION", version);

        return version.StartsWith('2') ? ReadVersion2(path, zip, doc, root, version) : ReadVersion1(path, zip, doc, root, version);
    }

    /// <summary>BOM selects UTF-8/UTF-16; otherwise strict UTF-8, falling back to the system ANSI code page.</summary>
    public static string DecodeText(byte[] raw)
    {
        if (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF)
            return Encoding.UTF8.GetString(raw, 3, raw.Length - 3);
        if (raw.Length >= 2 && raw[0] == 0xFF && raw[1] == 0xFE)
            return Encoding.Unicode.GetString(raw, 2, raw.Length - 2);
        if (raw.Length >= 2 && raw[0] == 0xFE && raw[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(raw, 2, raw.Length - 2);
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(raw);
        }
        catch (DecoderFallbackException)
        {
            return AnsiEncoding.GetString(raw);
        }
    }

    public static Encoding AnsiEncoding
    {
        get
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage);
        }
    }

    // Old 1.x manifests use archive:/text: prefixes without declaring them and contain bare "& ".
    static string RepairVersion1(string text)
    {
        int start = text.IndexOf("<package", StringComparison.Ordinal);
        if (start < 0)
            return text;
        int end = text.IndexOf('>', start);
        if (end < 0)
            return text;
        var tag = text[start..end];
        string[] markers = ["version=\"1.0\"", "version=\"1.1\"", "version=\"1\"", "version='1.0'", "version='1.1'", "version='1'"];
        if (!markers.Any(tag.Contains))
            return text;
        var repaired = text.Insert(start + "<package".Length,
            " xmlns:archive=\"http://www.openiv.com/oiv/11/archive/\" xmlns:text=\"http://www.openiv.com/oiv/11/text/\"");
        return repaired.Replace("& ", "&amp; ");
    }

    // ---- manifest lookup rules: case-insensitive names, first match wins ----

    public static XmlElement? Child(XmlElement parent, string name) =>
        parent.ChildNodes.OfType<XmlElement>().FirstOrDefault(e => string.Equals(e.LocalName, name, StringComparison.OrdinalIgnoreCase));

    public static string? Attr(XmlElement element, string name) =>
        element.Attributes.OfType<XmlAttribute>().FirstOrDefault(a => string.Equals(a.LocalName, name, StringComparison.OrdinalIgnoreCase))?.Value;

    /// <summary>
    /// An element's value: the text of its only child when that child is text (verbatim). Whitespace-only text
    /// between elements doesn't count; a CDATA child is not a value.
    /// </summary>
    public static string Value(XmlElement element)
    {
        var meaningful = element.ChildNodes.Cast<XmlNode>().Where(n => n is not XmlWhitespace and not XmlSignificantWhitespace).ToList();
        return meaningful is [XmlText text] ? text.Value ?? "" : "";
    }

    static string Trim(string s) => s.Trim(Enumerable.Range(0, 0x21).Select(i => (char)i).ToArray());

    /// <summary>Delphi StrToInt rules: optional leading spaces and sign, decimal, $hex or 0xhex, nothing trailing.</summary>
    public static bool TryDelphiInt(string text, out long value)
    {
        value = 0;
        int i = 0;
        while (i < text.Length && text[i] == ' ')
            i++;
        bool negative = false;
        if (i < text.Length && (text[i] == '-' || text[i] == '+'))
            negative = text[i++] == '-';
        bool hex = false;
        if (i < text.Length && text[i] == '$')
        {
            hex = true;
            i++;
        }
        else if (i + 1 < text.Length && text[i] == '0' && (text[i + 1] == 'x' || text[i + 1] == 'X'))
        {
            hex = true;
            i += 2;
        }
        var digits = text[i..];
        if (digits.Length == 0)
            return false;
        if (hex)
        {
            if (digits.Length > 8 || !uint.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint u))
                return false;
            value = negative ? -(long)u : u;
            return true;
        }
        if (!digits.All(char.IsAsciiDigit) || !long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out long d) || d > int.MaxValue + (negative ? 1L : 0L))
            return false;
        value = negative ? -d : d;
        return true;
    }

    /// <summary>Delphi StrToBool rules: a number (non-zero is true) or True/False in any case.</summary>
    public static bool TryDelphiBool(string text, out bool value)
    {
        value = false;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
        {
            value = number != 0;
            return true;
        }
        if (string.Equals(text, "true", StringComparison.OrdinalIgnoreCase))
            return value = true;
        return string.Equals(text, "false", StringComparison.OrdinalIgnoreCase);
    }

    static OivTextSection? ReadTextSection(XmlElement? element, string linkAttr, string titleAttr, bool withHeading)
    {
        if (element == null)
            return null;
        var children = element.ChildNodes.Cast<XmlNode>().Where(n => n is not XmlWhitespace and not XmlSignificantWhitespace).ToList();
        if (children is not [XmlCDataSection cdata])
            return null;
        OivLink? footer = null;
        if (Attr(element, linkAttr) is { } link)
            footer = new OivLink(Trim(link), Attr(element, titleAttr) is { } t ? Trim(t) : null);
        return new OivTextSection(cdata.Value ?? "", withHeading && Attr(element, "displayName") is { } h ? Trim(h) : null, footer);
    }

    static OivPackage ReadVersion2(string path, ZipArchive zip, XmlDocument doc, XmlElement root, string version)
    {
        const string corrupted = "READING_ERROR_ASSEMBLY_METADATA_CORRUPTED";
        if (Attr(root, "id") is not { } id || !GuidPattern.IsMatch(id.ToUpperInvariant()))
            throw new OivLoadException(TitleReading, "READING_ERROR_ASSEMBLY_BAD_PACKAGE_ID");
        var target = Attr(root, "target") ?? throw new OivLoadException(TitleReading, "READING_ERROR_ASSEMBLY_XML_CORRUPTED");

        var metadata = Child(root, "metadata") ?? throw new OivLoadException(TitleReading, "READING_ERROR_ASSEMBLY_METADATA_NOT_FOUND");
        if (Child(metadata, "name") is not { } nameEl || Child(metadata, "version") is not { } versionEl
            || Child(metadata, "author") is not { } authorEl || Child(metadata, "description") is not { } descriptionEl)
            throw new OivLoadException(TitleReading, corrupted, "name/version/author/description required");
        if (Child(versionEl, "major") is not { } majorEl || Child(versionEl, "minor") is not { } minorEl
            || !TryDelphiInt(Value(majorEl), out long major) || !TryDelphiInt(Value(minorEl), out long minor))
            throw new OivLoadException(TitleReading, corrupted, "bad version");
        var tag = Child(versionEl, "tag") is { } tagEl ? Trim(Value(tagEl)) : null;
        var displayName = Child(authorEl, "displayName") ?? throw new OivLoadException(TitleReading, corrupted, "author displayName required");

        string? youtube = null;
        if (Child(authorEl, "youtube") is { } yt)
        {
            if (version == "2.0")
            {
                youtube = "https://www.youtube.com/user/" + Value(yt);
            }
            else
            {
                youtube = Attr(yt, "linkKind") switch
                {
                    "user" => "https://www.youtube.com/user/" + Value(yt),
                    "channel" => "https://www.youtube.com/c/" + Value(yt),
                    _ => throw new OivLoadException(TitleReading, corrupted, "youtube linkKind must be user or channel"),
                };
            }
        }
        var description = ReadTextSection(descriptionEl, "footerLink", "footerLinkTitle", withHeading: false)
            ?? throw new OivLoadException(TitleReading, corrupted, "description must contain exactly one CDATA section");

        var colors = Child(root, "colors") ?? throw new OivLoadException(TitleReading, "READING_ERROR_ASSEMBLY_COLORS_NOT_FOUND");
        if (Child(colors, "headerBackground") is not { } headerEl || Child(colors, "iconBackground") is not { } iconEl
            || !TryDelphiInt(Value(headerEl), out long header) || !TryDelphiInt(Value(iconEl), out long iconColor)
            || Attr(headerEl, "useBlackTextColor") is not { } blackText || !TryDelphiBool(blackText, out bool useBlack))
            throw new OivLoadException(TitleReading, "READING_ERROR_ASSEMBLY_COLORS_CORRUPTED");

        var content = Child(root, "content") ?? throw new OivLoadException(TitleReading, "READING_ERROR_ASSEMBLY_CONTENT_NOT_FOUND");
        bool hasContentFolder = zip.Entries.Any(e => e.FullName.Replace('\\', '/').TrimStart('/').StartsWith("content/", StringComparison.Ordinal));
        if (!hasContentFolder)
            throw new OivLoadException(TitleReading, "READING_ERROR_PACKAGE_CONTENT_NOT_FOUND");

        bool touchesRpf = content.ChildNodes.OfType<XmlElement>().Where(e => e.Prefix.Length == 0).Any(e =>
            e.LocalName == "archive" || (e.LocalName is "add" or "delete" && Value(e).ToLowerInvariant().Contains(".rpf")));

        string? Link(string name) => Child(authorEl, name) is { } el ? Value(el) : null;
        var facebook = Link("facebook");
        var twitter = Link("twitter");
        var actionLink = Link("actionLink");
        return new OivPackage(path, zip, doc, version)
        {
            Id = id,
            Targets = [target],
            Name = Trim(Value(nameEl)),
            VersionText = $"{major}.{minor}" + (string.IsNullOrEmpty(tag) ? "" : $" ({tag})"),
            Author = Trim(Value(displayName)),
            AuthorLink = string.IsNullOrWhiteSpace(actionLink) ? null : actionLink,
            Web = Link("web"),
            Facebook = facebook == null ? null : "https://www.facebook.com/" + facebook,
            Twitter = twitter == null ? null : "https://twitter.com/" + twitter,
            YouTube = youtube,
            Description = description,
            LargeDescription = ReadTextSection(Child(metadata, "largeDescription"), "footerLink", "footerLinkTitle", withHeading: true),
            Licence = ReadTextSection(Child(metadata, "licence"), "footerLink", "footerLinkTitle", withHeading: false),
            HeaderBackground = unchecked((uint)header),
            IconBackground = unchecked((uint)iconColor),
            UseBlackTextColor = useBlack,
            Icon = ReadIcon(zip),
            TouchesRpf = touchesRpf,
            Content = content,
        };
    }

    static OivPackage ReadVersion1(string path, ZipArchive zip, XmlDocument doc, XmlElement root, string version)
    {
        const string corrupted = "READING_ERROR_ASSEMBLY_METADATA_CORRUPTED";
        var metadata = Child(root, "metadata") ?? throw new OivLoadException(TitleReading, "READING_ERROR_ASSEMBLY_METADATA_NOT_FOUND");
        if (Child(metadata, "name") is not { } nameEl || Child(metadata, "author") is not { } authorEl
            || Child(metadata, "target") is not { } targetEl || Child(metadata, "description") is not { } descriptionEl)
            throw new OivLoadException(TitleReading, corrupted);
        var targets = targetEl.ChildNodes.OfType<XmlElement>().Select(Value).Where(Version1Games.Contains).ToArray();

        var package = new OivPackage(path, zip, doc, version)
        {
            Targets = targets,
            Name = Trim(Value(nameEl)),
            Author = Trim(Value(authorEl)),
            Description = new OivTextSection(Value(descriptionEl), null, null),
            LargeDescription = ReadTextSection(Child(metadata, "largeDescription"), "link", "linkTitle", withHeading: false),
            Licence = ReadTextSection(Child(metadata, "licence"), "link", "linkTitle", withHeading: false),
            Icon = ReadIcon(zip),
        };
        foreach (var section in root.ChildNodes.OfType<XmlElement>().Where(e => e.Name == "content"))
        {
            if (Attr(section, "gameID") is not { } gameId || Attr(section, "name") is not { } name || Attr(section, "description") is not { } desc)
                throw new OivLoadException(TitleReading, "READING_ERROR_ASSEMBLY_CONTENT_CORRUPTED");
            package.ContentSections.Add(new OivContentSection { GameId = gameId, Name = name, Description = desc, Element = section });
        }
        return package;
    }

    static byte[]? ReadIcon(ZipArchive zip)
    {
        var entry = zip.Entries.FirstOrDefault(e => string.Equals(e.FullName, "icon.png", StringComparison.OrdinalIgnoreCase));
        if (entry == null)
            return null;
        using var s = entry.Open();
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>Whether this package can be installed for a game id (OpenIV ids: IV, EFLC, Payne, Five, RDR3).</summary>
    public bool SupportsGame(string gameId) => Targets.Contains(gameId, StringComparer.Ordinal);
}
