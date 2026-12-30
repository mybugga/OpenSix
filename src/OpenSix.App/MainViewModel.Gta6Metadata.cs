using System.IO;
using System.Text;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Rdr2;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    Gta6PsoNames? gta6PsoNames;
    Rpf9Names? gta6PsoNamesSource;

    /// <summary>
    /// Shows GTA VI metadata read-only in the text viewer: a PSO file (<c>.psin</c>) or a metadata resource
    /// (<c>.zmap</c>, <c>.ztyp</c>, <c>.zmt</c>, ...) as XML, and a text database (<c>.zldbmt</c>) as a "label = text" table.
    /// </summary>
    bool TryOpenGta6Metadata(BrowserNode node)
    {
        if (!IsGta6Metadata(node))
            return false;
        try
        {
            if (ReadBytes(node) is not { } data)
                return false;
            if (ReadGta6TextDatabase(node, data) is { } text)
            {
                var table = Viewers.TextViewerWindow.CreateGta6TextDatabaseViewer(settings, node.Name, data, text);
                table.Owner = Application.Current.MainWindow;
                table.ShowViewer();
                return true;
            }
            var document = ReadGta6Metadata(node, data);
            var viewer = Viewers.TextViewerWindow.CreateGta6MetadataViewer(settings, node.Name, data, document.Xml);
            viewer.Owner = Application.Current.MainWindow;
            viewer.ShowViewer();
            if (document.Issues.Count != 0)
                StatusMessage = $"{node.Name} contains {document.Issues.Count:N0} fields that could not be decoded.";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or ArgumentException or UnauthorizedAccessException or OverflowException)
        {
            ReportOpenFailure(node.Name, error);
        }
        return true;
    }

    bool TryPreviewGta6Metadata(BrowserNode node)
    {
        if (node.Size is not <= 256 * 1024 || !IsGta6Metadata(node) || ReadBytes(node) is not { } data)
            return false;
        string text = ReadGta6TextDatabase(node, data) ?? Encoding.UTF8.GetString(ReadGta6Metadata(node, data).Xml);
        PreviewText = text[..Math.Min(text.Length, 8192)].TrimStart('﻿');
        return true;
    }

    bool IsGta6Metadata(BrowserNode node) => node switch
    {
        Rpf9FileNode { Entry: { IsResource: false, DetectedExtension: "psin" } } => true,
        Rpf9FileNode { Entry: { IsResource: true } entry } => Gta6Pso.IsMetadataResourceKind(entry.Flags),
        DiskFileNode => Game is { Kind: GameKind.GtaVi } && node.Name.EndsWith(".psin", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    /// <summary>
    /// GTA VI's own PSO layout, the RDR2 one (PSIN, PMAP, PSCH) that a few GTA VI files still use, or a metadata
    /// resource. Hash values are named from the learned names and the game's archive paths.
    /// </summary>
    Gta6PsoDocument ReadGta6Metadata(BrowserNode node, byte[] data)
    {
        if (node is Rpf9FileNode { Entry.ResourceFlags: ulong flags })
            return Gta6PsoXml.Write(Gta6Pso.LoadResource(data, flags), Gta6MetadataNames());
        if (Gta6Pso.IsGta6Pso(data))
            return Gta6PsoXml.Read(data, Gta6MetadataNames());
        var document = Rdr2MetadataDocument.Read(data, MetaNames);
        return new Gta6PsoDocument(document.Xml, document.Issues);
    }

    /// <summary>A text database resource (<c>.zldbmt</c>) as "label = text" lines; null for other metadata.</summary>
    string? ReadGta6TextDatabase(BrowserNode node, byte[] data)
    {
        if (node is not Rpf9FileNode { Entry: { ResourceFlags: ulong flags } entry } || entry.Flags != Gta6Pso.TextDatabaseKind)
            return null;
        return Gta6TextDatabase.TryRead(Gta6Pso.LoadResource(data, flags))?.ToText(hash => MetaNames.HashValue(hash));
    }

    Gta6PsoNames Gta6MetadataNames()
    {
        var paths = KeyStore.Rpf9Names;
        if (gta6PsoNames == null || !ReferenceEquals(paths, gta6PsoNamesSource))
        {
            gta6PsoNames = new Gta6PsoNames(MetaNames, paths?.Paths);
            gta6PsoNamesSource = paths;
        }
        return gta6PsoNames;
    }
}
