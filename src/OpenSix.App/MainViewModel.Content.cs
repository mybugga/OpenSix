using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.App.Tools;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Formats.MaxPayne3;
using OpenSix.Core.Formats.Meta;
using OpenSix.Core.Formats.Rdr2;
using OpenSix.Core.Imaging;
using OpenSix.Core.Resources;
using Microsoft.Win32;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    enum ContentFormat
    {
        Original, TextListing, TextTable, TextureDictionary, Drawable, Collision, ResourceSegments,
        Rdr2Metadata, Rdr2LanguageTable, Rdr2Textures, LegacyPlacement, LegacyTextTable, IvTextureDictionary, IvFragment,
        IvDrawable, IvNavmesh, IvAnimation, IvCollision, IvAudio, IvAudioCandidate, MaxPayneTextureDictionary, MaxPayneAudio,
        MaxPayneCutscene, MaxPayneDrawable, MaxPayneCollision, GtaVAudio, VehicleRecording, DecompiledScript,
    }

    internal enum ContentExportMode { Original, Content, RawContent }

    internal readonly record struct OpenedContent(Stream Input, bool IsResource, bool IsRpf3File = false,
        Rpf7Platform ArchivePlatform = Rpf7Platform.Pc);

    internal sealed record ContentExportSource(string Name, string Location, Func<OpenedContent> Open)
    {
        public bool ConvertGtaVFormats { get; init; } = true;
        public bool ConvertAwcOpenFormats { get; init; }
        public byte[]? AwcKey { get; init; }
        public Func<byte[], Rdr2MetadataDocument>? ReadRdr2Metadata { get; init; }
        public Rdr2ArchiveSession? Rdr2Session { get; init; }
        public LegacyArchiveSession? LegacySession { get; init; }
        /// <summary>Saves .ysc scripts as the code this decompiler writes; null keeps them as they are.</summary>
        public ScriptDecompiler? ScriptDecompiler { get; init; }
    }

    static bool IsContentFile(BrowserNode node) => node is ArchiveContentNode or BrowserArchiveNode { ReadRaw: not null } ||
        (node is DiskFileNode { Parent: DiskFolderNode { ArchiveSession: not null } } && Rdr2MetadataDocument.IsMetadataName(node.Name));

    async void SaveSelectedContent(IReadOnlyList<BrowserNode> selected, bool raw)
    {
        var files = selected.Where(IsContentFile).ToArray();
        if (IsBusy || files.Length == 0 || Application.Current.MainWindow is not { } owner)
            return;
        string title = ContentActionTitle(raw);
        if (ChooseArchiveExportFolder(owner, title) is not { } folder)
            return;

        await SaveWithProgress(owner, title, files.Length, ContentExportSummary,
            (reportItem, issues) => RunContentExport(files, folder, raw, issues, reportItem));
    }

    /// <summary>
    /// Runs a save with a window that names each file as it is saved (decompiling a large script can take a while).
    /// Cancel stops it once the current file is done. Problems are listed in a report afterwards.
    /// </summary>
    internal async Task SaveWithProgress(Window owner, string title, int total, Func<int, string> summary,
        Func<Action<string>, List<string>, Task<int>> save)
    {
        var issues = new List<string>();
        using var cancel = new CancellationTokenSource();
        var progress = new Tools.ProgressWindow(owner, title, title, cancel.Cancel);
        progress.Show();
        int position = 0;
        void ReportItem(string path)
        {
            cancel.Token.ThrowIfCancellationRequested();
            int current = Interlocked.Increment(ref position);
            Application.Current.Dispatcher.BeginInvoke(() =>
                progress.Report($"{title} · {current:N0}/{total:N0} · {path}", (current - 1) / (double)total));
        }
        int saved;
        try
        {
            saved = await save(ReportItem, issues);
        }
        catch (OperationCanceledException)
        {
            progress.Close();
            StatusMessage = $"{title} was cancelled after {Math.Max(0, position - 1):N0} of {total:N0} files.";
            return;
        }
        progress.Close();
        StatusMessage = summary(saved);
        if (issues.Count > 0)
            new OpenFormatsImportReportWindow(owner, StatusMessage, issues, title).Show();
    }

    internal string? ChooseArchiveExportFolder(Window owner, string title)
    {
        string? previous = settings.LastArchiveExportFolder;
        var dialog = new OpenFolderDialog
        {
            Title = title,
            InitialDirectory = Directory.Exists(previous) ? previous! : "",
        };
        if (dialog.ShowDialog(owner) != true)
            return null;
        settings.LastArchiveExportFolder = dialog.FolderName;
        settings.Save();
        return dialog.FolderName;
    }

    internal static string ContentActionTitle(bool raw) =>
        InterfaceLocalization.Text(raw ? "Ui.Browser.SaveRawContent" : "Ui.Main.SaveContent").Replace("_", "").TrimEnd('.', '…');

    internal static string ContentExportSummary(int saved) =>
        saved == 1 ? "Saved content for 1 file." : $"Saved content for {saved:N0} files.";

    internal Task<int> RunContentExport(IReadOnlyList<BrowserNode> files, string folder, bool raw, List<string> issues,
        Action<string>? reportItem = null, ScriptDecompiler? scriptDecompiler = null)
    {
        scriptDecompiler ??= ContentScriptDecompiler(files, raw, issues);
        return RunContentExport(files.Where(IsContentFile).Select(file => new ContentExportSource(file.Name, file.DisplayPath,
            () => OpenBrowserContent(file))
            {
                ConvertGtaVFormats = UsesGtaVFormats(file),
                ConvertAwcOpenFormats = Game?.Kind != GameKind.GtaVEnhanced,
                AwcKey = KeyStore.Current?.AwcKey,
                ReadRdr2Metadata = raw ? null : Rdr2MetadataReader(file),
                Rdr2Session = Rdr2ContentSession(file),
                LegacySession = file is LegacyArchiveFileNode ? LegacySessionFor(file) : null,
                ScriptDecompiler = IsDecompilableScript(file) ? scriptDecompiler : null,
            }).ToArray(), folder, raw ? ContentExportMode.RawContent : ContentExportMode.Content, issues, reportItem: reportItem);
    }

    /// <summary>
    /// The decompiler Save content uses for GTA V scripts when that option is on. Without one the scripts are saved as
    /// they are, and the report says why.
    /// </summary>
    ScriptDecompiler? ContentScriptDecompiler(IReadOnlyList<BrowserNode> files, bool raw, List<string> issues)
    {
        if (raw || !settings.SaveScriptsAsDecompiledCode || !files.Any(IsDecompilableScript))
            return null;
        if (settings.FindScriptDecompiler() is { } executable)
            return new ScriptDecompiler(executable);
        issues.Add(InterfaceLocalization.Text("Ui.Script.SavedOriginal"));
        return null;
    }

    static OpenedContent OpenBrowserContent(BrowserNode file) => file switch
    {
        DiskFileNode disk => OpenLooseContent(disk.Info.FullName),
        ArchiveFileNode rpf7 => new(rpf7.Owner.Archive.OpenFile(rpf7.File), rpf7.File is Rpf7ResourceFile,
            ArchivePlatform: rpf7.Owner.Archive.Platform),
        ArchiveContentNode item => new(item.OpenFile(), item is Rpf8FileNode { IsResource: true }
            or LegacyArchiveFileNode { IsResource: true }, item is LegacyArchiveFileNode { IsRpf3File: true }),
        _ => new(((BrowserArchiveNode)file).OpenRawStream(), false),
    };

    internal static OpenedContent OpenLooseContent(string path)
    {
        var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        try
        {
            Span<byte> signature = stackalloc byte[sizeof(uint)];
            bool isResource = input.ReadAtLeast(signature, signature.Length, throwOnEndOfStream: false) == signature.Length &&
                BinaryPrimitives.ReadUInt32LittleEndian(signature) is Rsc5Resource.Magic or Rsc7Resource.Magic or Rsc8Resource.Magic;
            input.Position = 0;
            return new OpenedContent(input, isResource);
        }
        catch
        {
            input.Dispose();
            throw;
        }
    }

    internal static OpenedContent OpenArchivedContent(byte[] bytes, bool isResource, bool isRpf3File = false,
        Rpf7Platform archivePlatform = Rpf7Platform.Pc) =>
        new(new MemoryStream(bytes, 0, bytes.Length, writable: false, publiclyVisible: true), isResource, isRpf3File, archivePlatform);

    internal async Task<int> RunContentExport(IReadOnlyList<ContentExportSource> sources, string folder, ContentExportMode mode,
        List<string> issues, Func<int>? extractFolders = null, Action<string>? reportItem = null)
    {
        if (IsBusy)
            return 0;
        TextureImageFormat imageFormat = OpenFormatsImageFormat;
        TextureImageFormat textureFormat = Enum.IsDefined(settings.DefaultTextureExportFormat)
            ? settings.DefaultTextureExportFormat : TextureImageFormat.Dds;
        bool texturesBesideDescriptor = settings.KeepOtdTexturesBesideDescriptor;
        IsBusy = true;
        try
        {
            return await Task.Run(() =>
            {
                int saved = SaveContentFiles(sources, folder, mode, imageFormat, textureFormat, texturesBesideDescriptor, issues, reportItem);
                return saved + (extractFolders?.Invoke() ?? 0);
            });
        }
        finally
        {
            IsBusy = false;
        }
    }

    int SaveContentFiles(IReadOnlyList<ContentExportSource> sources, string folder, ContentExportMode mode, TextureImageFormat imageFormat,
        TextureImageFormat textureFormat, bool texturesBesideDescriptor, List<string> issues, Action<string>? reportItem)
    {
        bool raw = mode == ContentExportMode.RawContent;
        var jobs = sources.Select(source => (Source: source, Format: source switch
        {
            _ when mode == ContentExportMode.Original => ContentFormat.Original,
            { ScriptDecompiler: not null } when !raw => ContentFormat.DecompiledScript,
            { ConvertGtaVFormats: true } => GetContentFormat(source.Name, raw, source.ConvertAwcOpenFormats),
            { Rdr2Session: not null } when !raw && IsRdr2LanguageTableName(source.Name) => ContentFormat.Rdr2LanguageTable,
            { Rdr2Session: not null } when !raw && source.Name.EndsWith(".ytd", StringComparison.OrdinalIgnoreCase) => ContentFormat.Rdr2Textures,
            { ReadRdr2Metadata: not null } when !raw => ContentFormat.Rdr2Metadata,
            { LegacySession: not null } when !raw && IsLegacyPlacementName(source.Name) => ContentFormat.LegacyPlacement,
            { LegacySession.Kind: GameKind.GtaIv or GameKind.Eflc or GameKind.MaxPayne3 } when !raw &&
                source.Name.EndsWith(".gxt", StringComparison.OrdinalIgnoreCase) => ContentFormat.LegacyTextTable,
            { LegacySession.Kind: GameKind.GtaIv or GameKind.Eflc } when !raw && source.Name.EndsWith(".wtd", StringComparison.OrdinalIgnoreCase)
                => ContentFormat.IvTextureDictionary,
            { LegacySession.Kind: GameKind.GtaIv or GameKind.Eflc } when !raw && source.Name.EndsWith(".wft", StringComparison.OrdinalIgnoreCase)
                => ContentFormat.IvFragment,
            { LegacySession.Kind: GameKind.GtaIv or GameKind.Eflc } when !raw &&
                Path.GetExtension(source.Name).ToLowerInvariant() is ".wdr" or ".wdd" => ContentFormat.IvDrawable,
            { LegacySession.Kind: GameKind.GtaIv or GameKind.Eflc } when !raw && source.Name.EndsWith(".wnv", StringComparison.OrdinalIgnoreCase)
                => ContentFormat.IvNavmesh,
            { LegacySession.Kind: GameKind.GtaIv or GameKind.Eflc } when !raw && source.Name.EndsWith(".wad", StringComparison.OrdinalIgnoreCase)
                => ContentFormat.IvAnimation,
            { LegacySession.Kind: GameKind.GtaIv or GameKind.Eflc } when !raw &&
                Path.GetExtension(source.Name).ToLowerInvariant() is ".wbn" or ".wbd" => ContentFormat.IvCollision,
            { LegacySession.Kind: GameKind.GtaIv or GameKind.Eflc } when !raw && GtaIvAudio.IsAudioName(source.Name)
                => ContentFormat.IvAudio,
            { LegacySession.Kind: GameKind.MaxPayne3 } when !raw && source.Name.EndsWith(".wtd", StringComparison.OrdinalIgnoreCase)
                => ContentFormat.MaxPayneTextureDictionary,
            { LegacySession.Kind: GameKind.MaxPayne3 } when !raw &&
                Path.GetExtension(source.Name).ToLowerInvariant() is ".wdr" or ".wdd" => ContentFormat.MaxPayneDrawable,
            { LegacySession.Kind: GameKind.MaxPayne3 } when !raw &&
                Path.GetExtension(source.Name).ToLowerInvariant() is ".wbn" or ".wbd" => ContentFormat.MaxPayneCollision,
            { LegacySession.Kind: GameKind.MaxPayne3 } when !raw && source.Name.EndsWith(".awc", StringComparison.OrdinalIgnoreCase)
                => ContentFormat.MaxPayneAudio,
            { LegacySession.Kind: GameKind.MaxPayne3 } when !raw && IsMaxPayneCutsceneName(source.Name)
                => ContentFormat.MaxPayneCutscene,
            _ => ContentFormat.Original,
        })).ToArray();
        var originalNames = sources.Select(source => source.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var savedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int saved = 0;
        // Export original files first, so sidecars cannot replace other entries from the selection.
        foreach (var (source, plannedFormat) in jobs.OrderBy(job => job.Format != ContentFormat.Original))
        {
            reportItem?.Invoke(source.Location);
            try
            {
                string name = source.Name;
                if (!IsValidName(name) || name.EndsWith('.') || name.EndsWith(' '))
                    throw new IOException($"The name '{name}' cannot be exported.");
                var opened = source.Open();
                using var input = opened.Input;
                var format = plannedFormat switch
                {
                    ContentFormat.Original when raw && opened.IsResource => ContentFormat.ResourceSegments,
                    ContentFormat.Original when mode == ContentExportMode.Content && opened.IsRpf3File && !opened.IsResource &&
                        source.LegacySession?.Kind is GameKind.GtaIv or GameKind.Eflc && GtaIvAudio.IsArchiveAudioCandidate(name)
                        => ContentFormat.IvAudioCandidate,
                    _ => plannedFormat,
                };
                bool duplicate = savedNames.Contains(name);
                string destination = duplicate ? CreateContentFolder(folder, name, originalNames) : folder;
                if (format == ContentFormat.Original)
                    WriteContentFile(Path.Combine(destination, name), input.CopyTo);
                else
                    SaveConvertedOrOriginal(source, opened, format, destination, imageFormat, textureFormat, texturesBesideDescriptor,
                        duplicate ? [] : originalNames, issues);
                savedNames.Add(name);
                saved++;
            }
            catch (Exception e) when (IsOpenFormatsFileError(e))
            {
                issues.Add($"{source.Location}\n{e.Message}");
            }
        }
        return saved;
    }

    void SaveConvertedOrOriginal(ContentExportSource source, OpenedContent opened, ContentFormat format, string folder, TextureImageFormat imageFormat,
        TextureImageFormat textureFormat, bool texturesBesideDescriptor, HashSet<string> originalNames, List<string> issues)
    {
        string name = source.Name;
        var input = opened.Input;
        try
        {
            if (format == ContentFormat.ResourceSegments && TrySaveRawRsc8(input, folder, name, source.Rdr2Session))
                return;
            byte[] bytes = ReadContentForConversion(input);
            switch (format)
            {
                case ContentFormat.TextListing:
                    string rawTextPath = GetContentOutputPath(folder, name, ".txt", originalNames);
                    var text = Gxt2File.Load(bytes).ToRawText(hash => MetaNames.HashValue(hash) ?? MetaNames.Identifier(hash));
                    var encoding = CodePagesEncodingProvider.Instance.GetEncoding(0) ?? new UTF8Encoding(false);
                    WriteContentText(rawTextPath, text, encoding);
                    break;
                case ContentFormat.TextTable:
                    string oxt = GetContentOutputPath(folder, name, ".oxt", originalNames);
                    string document = Gxt2File.Load(bytes).ToOxt();
                    WriteContentText(oxt, document, OxtEncoding);
                    break;
                case ContentFormat.TextureDictionary:
                    string otd = GetContentOutputPath(folder, name, ".otd", originalNames);
                    OtdFile.Save(otd, TextureDictionary.Load(bytes), texturesBesideDescriptor, imageFormat, TextureFileImages.Encode);
                    break;
                case ContentFormat.Drawable:
                    string descriptor = GetContentOutputPath(folder, name, DrawableOpenFormats.DescriptorExtension(name)!, originalNames);
                    DrawableOpenFormats.Export(bytes, name, descriptor, imageFormat, TextureFileImages.Encode);
                    break;
                case ContentFormat.Collision:
                    string collision = GetContentOutputPath(folder, name, CollisionOpenFormats.DescriptorExtension(name)!, originalNames);
                    CollisionOpenFormats.Export(bytes, name, collision);
                    break;
                case ContentFormat.GtaVAudio:
                    string oac = GetContentOutputPath(folder, name, ".oac", originalNames);
                    AwcOpenFormats.Export(oac, bytes, source.AwcKey);
                    break;
                case ContentFormat.VehicleRecording:
                    string ovr = GetContentOutputPath(folder, name, ".ovr", originalNames);
                    WriteContentText(ovr, VehicleRecordingOpenFormats.Export(bytes), VehicleRecordingOpenFormats.TextEncoding);
                    break;
                case ContentFormat.ResourceSegments:
                    if (bytes.Length >= sizeof(uint) && BinaryPrimitives.ReadUInt32LittleEndian(bytes) == Rsc5Resource.Magic)
                    {
                        var (virtualSegment, physicalSegment) = Rsc5Resource.ReadSegments(bytes);
                        SaveRawResource(folder, name, virtualSegment, physicalSegment);
                    }
                    else
                    {
                        var resource = opened.ArchivePlatform switch
                        {
                            Rpf7Platform.Xbox360 => Rsc7Resource.LoadXbox360(bytes),
                            Rpf7Platform.PlayStation3 => Rsc7Resource.LoadBigEndian(bytes),
                            _ => Rsc7Resource.Load(bytes),
                        };
                        SaveRawResource(folder, name, resource.Virtual, resource.Physical);
                    }
                    break;
                case ContentFormat.Rdr2Metadata:
                    var metadata = source.ReadRdr2Metadata!(bytes);
                    string xmlPath = GetContentOutputPath(folder, name, Path.GetExtension(name) + ".xml", originalNames);
                    WriteContentFile(xmlPath, output => output.Write(metadata.Xml));
                    if (metadata.Issues.Count > 0)
                        issues.Add($"{source.Location}\nSaved XML with {metadata.Issues.Count:N0} undecoded fields. {metadata.Issues[0]}");
                    break;
                case ContentFormat.Rdr2LanguageTable:
                    string languagePath = GetContentOutputPath(folder, name, ".txt", originalNames);
                    string languageText = source.Rdr2Session!.ReadLanguageTable(bytes);
                    WriteContentText(languagePath, languageText, Encoding.UTF8);
                    break;
                case ContentFormat.Rdr2Textures:
                    var textures = Rdr2TextureDictionary.Load(source.Rdr2Session!.ReadResource(bytes));
                    if (textures.Issues.Count > 0 && textures.Dictionary.Textures.Count == 0)
                        throw new InvalidDataException(textures.Issues[0]);
                    SaveTextureImages(folder, name, textures.Dictionary, textureFormat);
                    if (textures.Issues.Count > 0)
                        issues.Add($"{source.Location}\nSkipped {textures.Issues.Count:N0} textures. {textures.Issues[0]}");
                    break;
                case ContentFormat.LegacyPlacement:
                    string placementPath = GetContentOutputPath(folder, name, ".opl", originalNames);
                    string placement = ReadLegacyPlacement(bytes, source.LegacySession);
                    WriteContentText(placementPath, placement, Encoding.UTF8);
                    break;
                case ContentFormat.LegacyTextTable:
                    string legacyOxt = GetContentOutputPath(folder, name, ".oxt", originalNames);
                    WriteLegacyOxt(legacyOxt, ReadLegacyTextTable(name, bytes, source.LegacySession), source.LegacySession?.TextNames);
                    break;
                case ContentFormat.IvTextureDictionary:
                    string ivOtd = GetContentOutputPath(folder, name, ".otd", originalNames);
                    WtdOpenFormats.Export(ivOtd, bytes, texturesBesideDescriptor, imageFormat, TextureFileImages.Encode);
                    break;
                case ContentFormat.IvFragment:
                    string oft = GetContentOutputPath(folder, name, ".oft", originalNames);
                    WftOpenFormats.Export(oft, bytes, imageFormat, TextureFileImages.Encode);
                    break;
                case ContentFormat.IvDrawable:
                    string ivDrawable = GetContentOutputPath(folder, name,
                        name.EndsWith(".wdd", StringComparison.OrdinalIgnoreCase) ? ".odd" : ".odr", originalNames);
                    GtaIvDrawableOpenFormats.Export(ivDrawable, bytes, imageFormat, TextureFileImages.Encode,
                        source.LegacySession!.FindPlacementName);
                    break;
                case ContentFormat.IvNavmesh:
                    string onv = GetContentOutputPath(folder, name, ".onv", originalNames);
                    WriteContentText(onv, NavmeshOpenFormats.ToText(bytes), Encoding.UTF8);
                    break;
                case ContentFormat.IvAnimation:
                    string oad = GetContentOutputPath(folder, name, ".oad", originalNames);
                    WadOpenFormats.Export(oad, bytes, source.LegacySession!.ResolveAnimationTrackValue);
                    break;
                case ContentFormat.IvCollision:
                    string ivCollision = GetContentOutputPath(folder, name,
                        name.EndsWith(".wbd", StringComparison.OrdinalIgnoreCase) ? ".obd" : ".obn", originalNames);
                    GtaIvCollisionOpenFormats.Export(ivCollision, bytes, source.LegacySession!.FindPlacementName);
                    break;
                case ContentFormat.IvAudio:
                case ContentFormat.IvAudioCandidate:
                    SaveIvAudioContent(folder, name, bytes, source.LegacySession!.AudioTrackNames,
                        allowNonAudio: format == ContentFormat.IvAudioCandidate);
                    break;
                case ContentFormat.MaxPayneTextureDictionary:
                    string mpOtd = GetContentOutputPath(folder, name, ".otd", originalNames);
                    MaxPayneWtdOpenFormats.Export(mpOtd, bytes, texturesBesideDescriptor, imageFormat, TextureFileImages.Encode);
                    break;
                case ContentFormat.MaxPayneDrawable:
                    string mpDrawable = GetContentOutputPath(folder, name,
                        name.EndsWith(".wdd", StringComparison.OrdinalIgnoreCase) ? ".odd" : ".odr", originalNames);
                    MaxPayneDrawableOpenFormats.Export(mpDrawable, bytes, source.LegacySession!.FindPlacementName, imageFormat, TextureFileImages.Encode);
                    break;
                case ContentFormat.MaxPayneCollision:
                    string mpCollision = GetContentOutputPath(folder, name, MaxPayneCollisionOpenFormats.DescriptorExtension(name)!, originalNames);
                    MaxPayneCollisionOpenFormats.Export(mpCollision, bytes, source.LegacySession!.FindPlacementName);
                    break;
                case ContentFormat.MaxPayneAudio:
                    string mpOac = GetContentOutputPath(folder, name, ".oac", originalNames);
                    source.LegacySession!.ExportMaxPayneAudio(mpOac, name, bytes);
                    break;
                case ContentFormat.DecompiledScript:
                    string codePath = GetContentOutputPath(folder, name, ".c", originalNames);
                    // Already on a worker thread; the tool's file is written exactly as it produced it.
                    byte[] code = source.ScriptDecompiler!.DecompileAsync(bytes, name).GetAwaiter().GetResult();
                    WriteContentFile(codePath, output => output.Write(code));
                    break;
                case ContentFormat.MaxPayneCutscene:
                    string cutXml = GetContentOutputPath(folder, name, Path.GetExtension(name) + ".xml", originalNames);
                    WriteContentText(cutXml, RbfFile.ToXml(bytes), MetaXmlWriter.Utf8WithBom);
                    break;
            }
        }
        catch (Exception e) when (IsOpenFormatsFileError(e) || e is JsonException)
        {
            try
            {
                input.Position = 0;
                WriteContentFile(Path.Combine(folder, name), input.CopyTo);
            }
            catch (Exception copyError) when (IsOpenFormatsFileError(copyError))
            {
                throw new IOException($"{e.Message}\nSaving the original file also failed. {copyError.Message}", copyError);
            }
            issues.Add($"{source.Location}\nSaved the original file. {e.Message}");
        }
    }

    internal static byte[] ReadContentForConversion(Stream input)
    {
        if (input is MemoryStream memory && memory.TryGetBuffer(out var buffer) &&
            buffer is { Offset: 0, Array: { } original } && buffer.Count == original.Length)
            return original;

        var bytes = new byte[checked((int)input.Length)];
        input.ReadExactly(bytes);
        return bytes;
    }

    static ContentFormat GetContentFormat(string name, bool raw, bool convertAwc)
    {
        string extension = Path.GetExtension(name).ToLowerInvariant();
        if (extension == ".gxt2")
            return raw ? ContentFormat.TextListing : ContentFormat.TextTable;
        if (raw)
            return ContentFormat.Original;
        return extension switch
        {
            ".ytd" => ContentFormat.TextureDictionary,
            ".ydr" or ".ydd" => ContentFormat.Drawable,
            ".ybn" or ".ybd" => ContentFormat.Collision,
            ".awc" when convertAwc => ContentFormat.GtaVAudio,
            ".yvr" => ContentFormat.VehicleRecording,
            _ => ContentFormat.Original,
        };
    }

    static string CreateContentFolder(string root, string originalName, HashSet<string> originalNames)
    {
        string stem = Path.GetFileNameWithoutExtension(originalName);
        int number = 2;
        while (true)
        {
            string name = FormattableString.Invariant($"{stem}_{number++}");
            string path = Path.Combine(root, name);
            if (!originalNames.Contains(name) && !originalNames.Contains(name + ".ytd") &&
                !Directory.Exists(path) && !File.Exists(path))
                return Directory.CreateDirectory(path).FullName;
        }
    }

    static string GetContentOutputPath(string folder, string name, string extension, HashSet<string> originalNames)
    {
        string output = Path.ChangeExtension(name, extension);
        if (originalNames.Contains(output))
            throw new IOException($"The selection already contains a file named '{output}'.");
        return Path.Combine(folder, output);
    }

    internal static void WriteContentFile(string destination, Action<Stream> write)
    {
        string staging = Path.Combine(Path.GetDirectoryName(destination)!, $".opensix-{Guid.NewGuid():N}.tmp");
        var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output)
                write(output);
            File.Move(staging, destination, overwrite: true);
        }
        finally
        {
            File.Delete(staging);
        }
    }

    static void WriteContentText(string destination, string text, Encoding encoding) =>
        WriteContentFile(destination, output =>
        {
            using var writer = new StreamWriter(output, encoding);
            writer.Write(text);
        });

    static bool TrySaveRawRsc8(Stream input, string folder, string name, Rdr2ArchiveSession? session)
    {
        Span<byte> signature = stackalloc byte[sizeof(uint)];
        long start = input.Position;
        int size = input.ReadAtLeast(signature, signature.Length, throwOnEndOfStream: false);
        input.Position = start;
        if (!Rsc8Resource.HasSignature(signature[..size]))
            return false;

        WriteRawResourceFolder(folder, name, staging =>
        {
            string systemPath = Path.Combine(staging, name + ".sys");
            string graphicsPath = Path.Combine(staging, name + ".gfx");
            using (var system = File.Create(systemPath))
            using (var graphics = File.Create(graphicsPath))
            using (var combined = File.Create(Path.Combine(staging, name + ".full")))
            {
                if (session == null)
                    Rsc8Resource.CopySegments(input, system, graphics, combined);
                else
                    session.CopyResourceSegments(input, system, graphics, combined);
            }
            if (new FileInfo(systemPath).Length == 0)
                File.Delete(systemPath);
            if (new FileInfo(graphicsPath).Length == 0)
                File.Delete(graphicsPath);
        });
        return true;
    }

    static void SaveRawResource(string folder, string name, ReadOnlyMemory<byte> virtualSegment, ReadOnlyMemory<byte> physicalSegment)
    {
        WriteRawResourceFolder(folder, name, staging =>
        {
            if (!virtualSegment.IsEmpty)
                File.WriteAllBytes(Path.Combine(staging, name + ".sys"), virtualSegment.Span);
            if (!physicalSegment.IsEmpty)
                File.WriteAllBytes(Path.Combine(staging, name + ".gfx"), physicalSegment.Span);
            using var combined = File.Create(Path.Combine(staging, name + ".full"));
            combined.Write(virtualSegment.Span);
            combined.Write(physicalSegment.Span);
        });
    }

    static void WriteRawResourceFolder(string folder, string name, Action<string> populate) =>
        WriteContentFolder(folder, name.Replace('.', '_'), populate, [name + ".sys", name + ".gfx"]);

    static void SaveTextureImages(string folder, string name, TextureDictionary dictionary, TextureImageFormat preferredFormat)
    {
        WriteContentFolder(folder, Path.GetFileNameWithoutExtension(name), staging =>
        {
            foreach (var texture in dictionary.Textures)
            {
                string stem = Path.GetFileNameWithoutExtension(texture.Name);
                if (!IsValidName(stem) || stem.EndsWith('.') || stem.EndsWith(' '))
                    throw new InvalidDataException($"The texture '{texture.Name}' cannot be exported as a file.");
                var format = texture.SurfaceCount > 1 || texture.Format == TextureFormat.BC6H
                    ? TextureImageFormat.Dds : preferredFormat;
                string extension = format switch
                {
                    TextureImageFormat.Png => ".png",
                    TextureImageFormat.Bmp => ".bmp",
                    TextureImageFormat.Jpeg => ".jpg",
                    _ => ".dds",
                };
                using var output = new FileStream(Path.Combine(staging, stem + extension), FileMode.CreateNew, FileAccess.Write);
                TextureFileImages.Encode(output, texture, format);
            }
        });
    }

    static void WriteContentFolder(string folder, string name, Action<string> populate, IReadOnlyList<string>? replaceMissingFiles = null)
    {
        if (!IsValidName(name) || name.EndsWith('.') || name.EndsWith(' '))
            throw new IOException($"The name '{name}' cannot be used as an export folder.");
        string destination = Path.Combine(folder, name);
        string staging = Directory.CreateDirectory(Path.Combine(folder, $".opensix-{Guid.NewGuid():N}")).FullName;
        bool keepStaging = false;
        try
        {
            populate(staging);

            if (!Directory.Exists(destination))
            {
                Directory.Move(staging, destination);
            }
            else
            {
                string[] files = Directory.GetFiles(staging);
                string[] obsolete = replaceMissingFiles?.Where(file => !File.Exists(Path.Combine(staging, file)))
                    .Select(file => Path.Combine(destination, file)).Where(File.Exists).ToArray() ?? [];
                if ((File.GetAttributes(destination) & FileAttributes.ReparsePoint) != 0 ||
                    files.Select(file => Path.Combine(destination, Path.GetFileName(file))).Concat(obsolete).Any(path => Directory.Exists(path) ||
                        (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)))
                    throw new IOException($"A directory or link blocks the export for '{name}'.");
                var installed = new List<(string Target, string? Backup)>();
                try
                {
                    foreach (string source in files)
                    {
                        string target = Path.Combine(destination, Path.GetFileName(source));
                        if (File.Exists(target))
                        {
                            string backup = source + ".previous";
                            File.Replace(source, target, backup);
                            installed.Add((target, backup));
                        }
                        else
                        {
                            File.Move(source, target);
                            installed.Add((target, null));
                        }
                    }
                    foreach (string target in obsolete)
                    {
                        string backup = Path.Combine(staging, Path.GetFileName(target) + ".previous");
                        File.Move(target, backup);
                        installed.Add((target, backup));
                    }
                }
                catch (Exception error) when (IsOpenFormatsFileError(error))
                {
                    try
                    {
                        for (int index = installed.Count - 1; index >= 0; index--)
                        {
                            var (target, backup) = installed[index];
                            if (backup == null)
                                File.Delete(target);
                            else
                                File.Move(backup, target, overwrite: true);
                        }
                    }
                    catch (Exception rollbackError) when (IsOpenFormatsFileError(rollbackError))
                    {
                        keepStaging = true;
                        throw new IOException($"{error.Message}\nPrevious files are available in '{staging}'. {rollbackError.Message}", rollbackError);
                    }
                    throw;
                }
            }
        }
        finally
        {
            if (!keepStaging && Directory.Exists(staging))
                Directory.Delete(staging, recursive: true);
        }
    }
}
