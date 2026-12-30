using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    /// <summary>The text viewer's content kind for GTA VI script listings; it picks the disassembly highlighting.</summary>
    internal const string Gta6ScriptKind = "GTA VI script disassembly";

    Gta6ScriptNames? gta6ScriptNames;
    Rpf9Names? gta6ScriptNamesSource;
    int gta6ScriptNamesCount;
    Gta6ScriptNatives? gta6ScriptNamesTables;

    /// <summary>For each archive of scripts, its modules by the joaat in their headers (read once, when an import's name
    /// is not known).</summary>
    static readonly ConditionalWeakTable<Rpf9Archive, Dictionary<uint, Rpf9Entry>> Gta6ScriptModules = new();

    /// <summary>
    /// Opens a GTA VI compiled script (<c>.zscript</c>) in the script viewer, as a script opens in OpenIV: the decompiled
    /// code, the disassembly listing and the instruction list.
    /// </summary>
    bool TryOpenGta6Script(BrowserNode node)
    {
        if (!IsGta6Script(node))
            return false;
        var cursor = Mouse.OverrideCursor;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            if (ReadBytes(node) is not { } data)
                return false;
            var script = Gta6Script.Load(data);
            var source = new Viewers.Gta6ScriptViewerSource(script, Gta6ScriptNamesForListing(), Gta6ScriptImports(node));
            new Viewers.ScoViewerWindow(settings, node.Name, source) { Owner = Application.Current.MainWindow }.ShowViewer();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        {
            ReportOpenFailure(node.Name, error);
        }
        finally
        {
            Mouse.OverrideCursor = cursor;
        }
        return true;
    }

    /// <summary>View as Text shows the disassembly listing.</summary>
    bool TryViewGta6ScriptText(BrowserNode node, byte[] data)
    {
        if (!IsGta6Script(node) || !Gta6Script.HasSignature(data))
            return false;
        string listing = Gta6ScriptListing.Write(Gta6Script.Load(data), Gta6ScriptNamesForListing());
        new Viewers.TextViewerWindow(settings, node.Name, data, hex: false, contentKind: Gta6ScriptKind, displayText: listing,
            textExportName: Path.ChangeExtension(node.Name, ".txt")) { Owner = Application.Current.MainWindow }.ShowViewer();
        return true;
    }

    bool TryPreviewGta6Script(BrowserNode node)
    {
        if (node.Size is not <= 8 * 1024 * 1024 || !IsGta6Script(node) || ReadBytes(node) is not { } data || !Gta6Script.HasSignature(data))
            return false;
        PreviewText = Gta6ScriptListing.Summary(Gta6Script.Load(data), Gta6ScriptNamesForListing());
        return true;
    }

    bool IsGta6Script(BrowserNode node) => node switch
    {
        Rpf9FileNode { Entry: { IsResource: true, DetectedExtension: "zscript" } } => true,
        DiskFileNode => Game is { Kind: GameKind.GtaVi } && node.Name.EndsWith(".zscript", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    /// <summary>
    /// The modules a script imports, for the decompiler to measure calls into them: from the same archive, found by name
    /// (a module's archive path is its name) or, for a module whose name is not known, by reading the archive's script
    /// headers once. Runs on the viewer's background thread.
    /// </summary>
    Func<uint, Gta6Script?> Gta6ScriptImports(BrowserNode node)
    {
        if (node is not Rpf9FileNode file)
            return _ => null;
        var archive = file.Owner.Archive;
        var names = Gta6ScriptNamesForListing();
        var loaded = new Dictionary<uint, Gta6Script?>();
        return hash =>
        {
            lock (loaded)
            {
                if (loaded.TryGetValue(hash, out var module))
                    return module;
                Rpf9Entry? entry = null;
                if (names.Module(hash) is { } name)
                {
                    ulong pathHash = Rpf9Names.Hash(name);
                    entry = archive.Entries.FirstOrDefault(candidate => candidate.IsResource && candidate.NameHash == pathHash);
                }
                if (entry == null)
                    lock (Gta6ScriptModules)
                        Gta6ScriptModules.GetValue(archive, IndexGta6Scripts).TryGetValue(hash, out entry);
                try
                {
                    module = entry != null && archive.Extract(entry) is var data && Gta6Script.HasSignature(data) ? Gta6Script.Load(data) : null;
                }
                catch (Exception error) when (error is IOException or InvalidDataException)
                {
                    module = null;
                }
                loaded[hash] = module;
                return module;
            }
        };
    }

    static Dictionary<uint, Rpf9Entry> IndexGta6Scripts(Rpf9Archive archive)
    {
        var modules = new Dictionary<uint, Rpf9Entry>();
        foreach (var entry in archive.Entries)
        {
            if (!entry.IsResource || entry.DetectedExtension != "zscript")
                continue;
            try
            {
                if (archive.Extract(entry) is var data && Gta6Script.HasSignature(data))
                    modules.TryAdd(BitConverter.ToUInt32(data, 0x10), entry);
            }
            catch (Exception error) when (error is IOException or InvalidDataException)
            {
            }
        }
        return modules;
    }

    /// <summary>
    /// Module names for script listings, from the GTA VI archive paths: a script is named by joaat of its archive path.
    /// Rebuilt when the path list changes or grows, or the built-in methods (whose names it includes) are read.
    /// </summary>
    Gta6ScriptNames Gta6ScriptNamesForListing()
    {
        var paths = KeyStore.Rpf9Names;
        var tables = Gta6ScriptNatives.Shared;
        if (gta6ScriptNames == null || !ReferenceEquals(paths, gta6ScriptNamesSource) || (paths?.Count ?? 0) != gta6ScriptNamesCount ||
            !ReferenceEquals(tables, gta6ScriptNamesTables))
        {
            gta6ScriptNames = new Gta6ScriptNames(paths?.Paths);
            gta6ScriptNamesSource = paths;
            gta6ScriptNamesCount = paths?.Count ?? 0;
            gta6ScriptNamesTables = tables;
        }
        return gta6ScriptNames;
    }
}
