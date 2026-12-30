using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Text;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Viewers;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    /// <summary>
    /// Shows a GTA VI ray-tracing BVH (<c>.zbdr</c>, <c>.zbft</c>) or BVH dictionary (<c>.zbdd</c>) read-only in the text
    /// viewer as XML: the tree's bounds, counts, levels and leaves (the files hold no positions; the game rebuilds the
    /// boxes from the matching drawable), or the dictionary's drawables and the <c>.zbdr</c> each one uses.
    /// </summary>
    bool TryOpenGta6RayTracingBvh(BrowserNode node)
    {
        if (!IsGta6RayTracingBvh(node, out var file, out ulong flags))
            return false;
        try
        {
            var data = file.Extract();
            var viewer = Viewers.TextViewerWindow.CreateGta6MetadataViewer(settings, node.Name, data, ReadGta6RayTracingBvh(file, data, flags));
            viewer.Owner = Application.Current.MainWindow;
            viewer.ShowViewer();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or OverflowException)
        {
            ReportOpenFailure(node.Name, error);
        }
        return true;
    }

    bool TryPreviewGta6RayTracingBvh(BrowserNode node)
    {
        if (node.Size is not <= 4 * 1024 * 1024 || !IsGta6RayTracingBvh(node, out var file, out ulong flags))
            return false;
        string text = Encoding.UTF8.GetString(ReadGta6RayTracingBvh(file, file.Extract(), flags, treeLimit: 200));
        PreviewText = text[..Math.Min(text.Length, 8192)].TrimStart('﻿');
        return true;
    }

    static bool IsGta6RayTracingBvh(BrowserNode node, [NotNullWhen(true)] out Rpf9FileNode? file, out ulong flags)
    {
        if (node is Rpf9FileNode { Entry: { ResourceFlags: ulong resourceFlags } entry } candidate && Gta6RayTracingBvh.IsBvhResourceKind(entry.Flags))
        {
            (file, flags) = (candidate, resourceFlags);
            return true;
        }
        (file, flags) = (null, 0);
        return false;
    }

    byte[] ReadGta6RayTracingBvh(Rpf9FileNode file, byte[] data, ulong flags, int treeLimit = 4096)
    {
        if (file.Entry.Flags != Gta6RayTracingBvh.DictionaryKind)
            return Gta6RayTracingBvh.Load(data, flags).ToXml(file.Name, treeLimit);
        // A dictionary names its BVHs by their archive name hash; they sit beside it in the same archive.
        var paths = file.Owner.Archive.Entries.Where(entry => entry.NameHash != null)
            .GroupBy(entry => entry.NameHash!.Value).ToDictionary(group => group.Key, group => Path.GetFileName(group.First().Path));
        var names = Gta6MetadataNames();
        return Gta6RayTracingBvhDictionary.Load(data, flags).ToXml(hash => names.HashValue(hash), hash => paths.GetValueOrDefault(hash));
    }
}
