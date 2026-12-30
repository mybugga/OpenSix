using System.IO;
using System.Windows;
using System.Windows.Input;
using OpenSix.App.Browsing;
using OpenSix.App.Viewers;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    /// <summary>
    /// Completes a GTA VI drawable whose models stream part of their mesh from vertex stream resources (<c>.zvert</c>, the
    /// big props of <c>levels/americas/props/vehicles_static</c>): the streams beside it in its archive are read and their
    /// clusters added to the model. Returns the status bar message telling how many were added; empty for other drawables.
    /// </summary>
    string AttachGta6VertexStreams(BrowserNode node, Gta6DrawableFile drawables)
    {
        var needed = drawables.StreamHashes.ToHashSet();
        if (needed.Count == 0)
            return "";
        var streams = new Dictionary<ulong, Gta6VertexStreams>();
        foreach (var sibling in node.Parent?.Children.OfType<Rpf9FileNode>() ?? [])
        {
            if (sibling.Entry is not { IsResource: true, Flags: Gta6VertexStreams.ResourceKind, NameHash: ulong hash, ResourceFlags: ulong flags } ||
                !needed.Contains(hash))
                continue;
            try
            {
                streams[hash] = Gta6VertexStreams.Load(sibling.Extract(), flags);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or OverflowException)
            {
                System.Diagnostics.Trace.WriteLine($"{sibling.Name} can't be read. {error.Message}");
            }
        }
        int clusters = drawables.Drawables.Sum(drawable => drawable.StreamedClusters.Count);
        int attached = drawables.AttachVertexStreams(hash => streams.GetValueOrDefault(hash));
        return attached == clusters
            ? $"{node.Name}: {attached:N0} mesh clusters streamed from {streams.Count:N0} vertex stream files (.zvert) beside it were added."
            : $"{node.Name}: {clusters - attached:N0} of its {clusters:N0} streamed mesh clusters are missing, as {needed.Count - streams.Count:N0} " +
              "of its vertex stream files (.zvert) were not found beside it.";
    }

    /// <summary>
    /// Shows a GTA VI vertex stream resource (<c>.zvert</c>, type 18). Its buffers hold vertices only; the triangles that
    /// draw them are in the drawable that streams it, so the drawable beside it whose models name it is found, and the
    /// clusters it draws from this stream are shown in the model viewer. Without that drawable, the buffers are described
    /// as XML in the text viewer.
    /// </summary>
    bool TryOpenGta6VertexStreams(BrowserNode node)
    {
        if (node is not Rpf9FileNode { Entry: { IsResource: true, Flags: Gta6VertexStreams.ResourceKind, ResourceFlags: ulong flags } entry } file)
            return false;
        var cursor = Mouse.OverrideCursor;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            var streams = Gta6VertexStreams.Load(file.Extract(), flags);
            var (ownerName, owner) = entry.NameHash is ulong hash ? FindGta6StreamOwner(file, hash) : (null, null);
            if (owner != null && entry.NameHash is ulong streamHash && owner.StreamOnly(streamHash, streams, Path.GetFileNameWithoutExtension(node.Name)) is { } part)
            {
                Mouse.OverrideCursor = cursor;
                ShowGta6Drawable(node, part, Gta6Textures(),
                    $"{node.Name}: {streams.Buffers.Count:N0} vertex buffers ({streams.Buffers.Sum(buffer => buffer.VertexCount):N0} vertices), " +
                    $"drawn with the triangles of {ownerName}, which streams them. Open {ownerName} to see the whole model.");
                return true;
            }
            var xml = streams.ToXml(ownerName, owner?.Drawables.SelectMany(drawable => drawable.StreamedClusters)
                .Where(cluster => cluster.StreamHash == entry.NameHash));
            var viewer = Viewers.TextViewerWindow.CreateGta6MetadataViewer(settings, node.Name, file.Extract(), xml, "Grand Theft Auto VI vertex streams");
            viewer.Owner = Application.Current.MainWindow;
            viewer.ShowViewer();
            StatusMessage = $"{node.Name}: no drawable beside it draws these vertex buffers, so they are described rather than shown.";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or
            OverflowException)
        {
            ReportOpenFailure(node.Name, error);
        }
        finally
        {
            Mouse.OverrideCursor = cursor;
        }
        return true;
    }

    /// <summary>
    /// The drawable beside a vertex stream resource that streams it: the one whose system section holds the stream's path
    /// hash (its models' stream table), read and checked to list the stream among its clusters.
    /// </summary>
    static (string? Name, Gta6DrawableFile? Drawables) FindGta6StreamOwner(Rpf9FileNode stream, ulong hash)
    {
        Span<byte> pattern = stackalloc byte[8];
        BitConverter.TryWriteBytes(pattern, hash);
        foreach (var sibling in stream.Parent?.Children.OfType<Rpf9FileNode>() ?? [])
        {
            if (sibling.Entry is not { IsResource: true, ResourceFlags: ulong flags } entry || !Gta6DrawableFile.IsDrawableKind(entry.Flags))
                continue;
            var system = sibling.ReadSystemData(int.MaxValue);
            if (system.Length > 0 && system.AsSpan().IndexOf(pattern) < 0)
                continue;
            try
            {
                var drawables = Gta6DrawableFile.Load(sibling.Extract(), flags, entry.Flags);
                if (drawables.StreamHashes.Contains(hash))
                    return (sibling.Name, drawables);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or OverflowException)
            {
                System.Diagnostics.Trace.WriteLine($"{sibling.Name} can't be read. {error.Message}");
            }
        }
        return (null, null);
    }
}
