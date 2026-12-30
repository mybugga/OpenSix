using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Input;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    /// <summary>
    /// Shows a GTA VI animation helper resource read-only as XML in the text viewer, as metadata resources are: joint limits
    /// (<c>.zjd</c>), frame filters (<c>.zfd</c>), rigs (<c>.zrd</c>), secondary motion (<c>.zsm</c>, <c>.zsmam</c>),
    /// parameterized motions (<c>.zpm</c>), the pose matcher (<c>.zpmd</c>) and motion matching databases (<c>.zmmd</c>).
    /// Bone ids are named from the game's skeletons, other hashes from the learned names and the archive paths.
    /// </summary>
    bool TryOpenGta6AnimationData(BrowserNode node)
    {
        if (node is not Rpf9FileNode { Entry: { ResourceFlags: ulong flags } entry } || !Gta6AnimationData.IsKind(entry.Flags))
            return false;
        var cursor = Mouse.OverrideCursor;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            if (ReadBytes(node) is not { } data)
                return false;
            var document = Gta6AnimationData.Write(entry.Flags, data, flags, Gta6AnimationNamesForXml());
            var viewer = Viewers.TextViewerWindow.CreateGta6MetadataViewer(settings, node.Name, data, document.Xml);
            viewer.Owner = Application.Current.MainWindow;
            viewer.ShowViewer();
            if (document.Issues.Count != 0)
                StatusMessage = $"{node.Name} contains {document.Issues.Count:N0} parts that could not be decoded.";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or ArgumentException or UnauthorizedAccessException or OverflowException)
        {
            ReportOpenFailure(node.Name, error);
        }
        finally
        {
            Mouse.OverrideCursor = cursor;
        }
        return true;
    }

    bool TryPreviewGta6AnimationData(BrowserNode node)
    {
        if (node is not Rpf9FileNode { Entry: { ResourceFlags: ulong flags } entry } || !Gta6AnimationData.IsKind(entry.Flags) ||
            node.Size is not <= 256 * 1024 || ReadBytes(node) is not { } data)
            return false;
        string text = Encoding.UTF8.GetString(Gta6AnimationData.Write(entry.Flags, data, flags, Gta6AnimationNamesForXml()).Xml);
        PreviewText = text[..Math.Min(text.Length, 8192)].TrimStart('﻿');
        return true;
    }

    /// <summary>
    /// Bone names (the list gathered from the skeletons, once it is there; asking starts the gathering), learned names and
    /// the archive paths.
    /// </summary>
    Gta6AnimationNames Gta6AnimationNamesForXml()
    {
        var task = Gta6BoneNamesAsync();
        var bones = gta6BoneNames ??= task.IsCompletedSuccessfully ? task.Result : null;
        return new Gta6AnimationNames(bones ?? Gta6BoneNames.TryLoad(Gta6BoneNames.DefaultFile), Gta6MetadataNames(), KeyStore.Rpf9Names);
    }
}
