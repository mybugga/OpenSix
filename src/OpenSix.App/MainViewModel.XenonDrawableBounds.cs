using System.Buffers.Binary;
using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Viewers;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Resources;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    bool TryOpenXenonDrawableBounds(BrowserNode node)
    {
        try
        {
            if (TryOpenXenonFragment(node))
                return true;
            if (!IsXenonDrawable(node))
                return false;
            var file = ReadXenonDrawable(node);
            Window viewer;
            if (file.Drawables.Count > 0)
            {
                viewer = new ModelViewerWindow(node.Name, file, XenonDrawableTextures(node), settings);
            }
            else if (file.Collision.Entries.Count > 0)
            {
                viewer = SpatialViewerWindow.CreateXenonDrawableCollision(node.Name, file.Collision, settings);
            }
            else
            {
                viewer = new TextViewerWindow(settings, node.Name, [], hex: false, contentKind: "GTA V Xbox 360 drawable",
                    displayText: DescribeXenonDrawable(file), textExportName: node.Name + ".txt");
            }
            viewer.Owner = Application.Current.MainWindow;
            viewer.Show();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or NotSupportedException or OverflowException)
        {
            StatusMessage = $"Can't open {node.Name}. {error.Message}";
        }
        return true;
    }

    bool TryPreviewXenonDrawableBounds(BrowserNode node, string summary)
    {
        if (node.Size is not < 64 * 1024 * 1024)
            return false;
        if (TryPreviewXenonFragment(node, summary))
            return true;
        if (!IsXenonDrawable(node))
            return false;
        var file = ReadXenonDrawable(node);
        var thumbnail = file.Drawables.SelectMany(drawable => drawable.EmbeddedTextures?.Textures ?? []).FirstOrDefault();
        if (thumbnail != null)
            PreviewImage = Thumbnail(thumbnail, 256);
        PreviewText = summary + "\n\n" + DescribeXenonDrawable(file);
        return true;
    }

    bool IsXenonDrawable(BrowserNode node)
    {
        string extension = Path.GetExtension(node.Name).ToLowerInvariant();
        return IsXenonResource(node, extension is ".xdr" or ".xdd", extension is ".ydr" or ".ydd",
            XenonDrawableBounds.ResourceVersion);
    }

    bool IsXenonResource(BrowserNode node, bool nativeName, bool pcName, uint version)
    {
        if (node is ArchiveFileNode archive)
            return (nativeName || pcName) && archive.Owner.Archive.Platform == Rpf7Platform.Xbox360 &&
                archive.File is Rpf7ResourceFile resource && resource.Version == version;
        if (node is not DiskFileNode disk || (!nativeName && !(pcName && Game?.ArchivePlatform == Rpf7Platform.Xbox360)))
            return false;
        Span<byte> header = stackalloc byte[16];
        using var input = disk.Info.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return input.ReadAtLeast(header, header.Length, false) == header.Length &&
            BinaryPrimitives.ReadUInt32BigEndian(header) == Rsc7Resource.Magic &&
            BinaryPrimitives.ReadUInt32BigEndian(header[4..]) == version;
    }

    TextureLookup XenonDrawableTextures(BrowserNode node)
    {
        string baseName = Path.GetFileNameWithoutExtension(node.Name);
        bool pcTextureNames = node is ArchiveFileNode || Game?.ArchivePlatform == Rpf7Platform.Xbox360;
        var candidates = (node.Parent?.Children ?? [])
            .Where(candidate => candidate.Name.EndsWith(".xtd", StringComparison.OrdinalIgnoreCase) ||
                pcTextureNames && candidate.Name.EndsWith(".ytd", StringComparison.OrdinalIgnoreCase))
            .OrderBy(candidate => Path.GetFileNameWithoutExtension(candidate.Name).Equals(baseName, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .Select(candidate => (candidate.Name, (Func<byte[]>)(() => ReadBytes(candidate) ?? [])));
        return new TextureLookup(candidates, bytes => XenonTextureDictionary.Load(bytes).Dictionary);
    }

    static XenonDrawableFile ReadXenonDrawable(BrowserNode node) => XenonDrawableFile.Load(ReadBytes(node)
        ?? throw new InvalidDataException("The Xbox 360 drawable data is unavailable."), node.Name);

    static string DescribeXenonDrawable(XenonDrawableFile file)
    {
        var lines = new List<string> { $"{file.Drawables.Count:N0} displayable drawables" };
        lines.AddRange(file.Drawables.Select(DescribeXenonGeometry));
        var collision = file.Collision;
        lines.Add($"{collision.Entries.Count:N0} drawable collision {(collision.Entries.Count == 1 ? "bound" : "bounds")}");
        foreach (var (hash, bound) in collision.Entries)
        {
            string name = hash == 0 ? "Collision" : $"0x{hash:X8}";
            lines.Add($"{name} · {bound.Type}" + (bound.Children.Count > 0 ? $" · {bound.Children.Count:N0} children" : ""));
        }
        lines.AddRange(file.Issues);
        lines.AddRange(collision.Issues);
        return string.Join('\n', lines);
    }

    static string DescribeXenonGeometry(Drawable drawable)
    {
        var geometries = drawable.Lods.SelectMany(lod => lod);
        long triangles = geometries.Sum(mesh => (long)mesh.Indices.Length / 3);
        int textures = drawable.EmbeddedTextures?.Textures.Count ?? 0;
        string textureSummary = textures > 0 ? $" · {textures:N0} embedded {(textures == 1 ? "texture" : "textures")}" : "";
        string skinSummary = geometries.Any(mesh => mesh.HasPackedBoneWeights) ? " · Skinned geometry (bind pose)" : "";
        string rigidSummary = geometries.Any(mesh => mesh.RigidBoneIndex != null) ? " · Rigid bone attachment" : "";
        return $"{drawable.Name} · {triangles:N0} {(triangles == 1 ? "triangle" : "triangles")} across LODs{textureSummary}{skinSummary}{rigidSummary}";
    }
}
