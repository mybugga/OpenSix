using System.Globalization;
using System.IO;
using System.Xml.Linq;
using OpenSix.App.Browsing;
using OpenSix.Core.Archives;
using OpenSix.Core.Formats;
using OpenSix.Core.Mods;

namespace OpenSix.App.Services;

internal sealed partial class CoreStartupProfile
{
    XElement? ConfiguredGame(GameInstallation install) =>
        ConfiguredGames().FirstOrDefault(pair => pair.Platform == install.ArchivePlatform &&
            ReadGame(pair.Game.Attribute("id")?.Value, pair.Platform) == install.Kind).Game;

    internal List<RecentArchive> ReadRecentArchives(GameInstallation install)
    {
        var files = ConfiguredGame(install)?.Element("Recent")?.Element("list")?.Elements("file");
        return files?.Select(entry => new RecentArchive(entry.Value.Trim(), bool.TryParse(entry.Attribute("pin")?.Value, out bool pin) && pin))
            .Where(item => Path.IsPathFullyQualified(item.Path))
            .DistinctBy(item => item.Path, StringComparer.OrdinalIgnoreCase).ToList() ?? [];
    }

    internal SearchArea ReadGlobalSearchArea(GameInstallation install)
    {
        var section = ConfiguredGame(install)?.Element("settings")?.Element("Tools.GlobalSearch");
        return (SearchArea)ReadIndex(section, "SearchAreaIndex", (int)SearchArea.ModsFolderOnly, (int)SearchArea.Everywhere);
    }

    internal PackageInstallerDimensions? ReadPackageInstallerSize(GameInstallation install)
    {
        var section = ConfiguredGame(install)?.Element("settings")?.Element("Tools.PackageInstaller");
        return section == null ? null : new(ReadPositive(section, "ClientWidth", 0), ReadPositive(section, "ClientHeight", 0));
    }

    internal (int Type, string Name)? ReadWadActor(GameInstallation install)
    {
        var section = ConfiguredGame(install)?.Element("settings")?.Element("Tools.AnimationViewer.GTAIV");
        string? name = section?.Element("PedName")?.Value.Trim();
        if (string.IsNullOrWhiteSpace(name))
            return null;
        int type = ReadInt(section, "PedType") ?? 0;
        return type is 0 or 1 ? (type, name) : null;
    }

    internal IvAnimationViewportPreferences ReadIvAnimationViewport(GameInstallation install)
    {
        var section = ConfiguredGame(install)?.Element("settings")?.Element("Tools.AnimationViewer");
        var preferences = new IvAnimationViewportPreferences();
        preferences.FreeCamera = ImportViewport(section, preferences.Viewport, preferences.FreeCamera);
        return preferences;
    }

    internal ViewportSettings ReadIvPlacementViewport(GameInstallation install)
    {
        var section = ConfiguredGame(install)?.Element("settings")?.Element("Tools.PlacementSearch");
        var viewport = new ViewportSettings { SidebarWidth = 240, ShowGrid = false };
        ImportViewport(section, viewport, freeCamera: true);
        return viewport;
    }

    internal void ApplySelectedGameSettings(AppSettings settings, GameInstallation install)
    {
        if (ConfiguredGame(install)?.Element("settings") is not { } section)
            return;

        var lastSession = section.Element("LastSession");
        settings.RestoreLastSession = ReadBoolean(lastSession, "Reuse");
        if (settings.RestoreLastSession)
            settings.LastSession = ReadLastSession(lastSession, install.Folder);
        settings.PackageInstallerShowConfirmDialog = ReadBoolean(section.Element("Tools.PackageInstaller"), "ShowConfirmDialog", true);
        var mods = section.Element("ModsFolder");
        settings.EditingOutOfModsFolderNotification = ReadBoolean(mods, "EditingOutOfModsFolderNotification", true);
        settings.AllowEditModeOnlyInModsFolder = ReadBoolean(mods, "AllowEditModeOnlyInModsFolder");
        if (install.IsGtaV && !install.IsConsole &&
            bool.TryParse(mods?.Element("OutdateUpdateRpfNotification")?.Value, out bool outdated) &&
            mods?.Element("UpdateCreationVsLastWriteTimeForTest")?.Value.Trim() is { Length: > 0 } oldKey &&
            new ModsFolder(install.Folder).ConvertLegacyUpdateRpfTimeKey(oldKey) is { } currentKey)
        {
            settings.UpdateRpfTimeKey = currentKey;
            settings.UpdateRpfOutdated = outdated;
        }
        settings.EditModeHelpCount = ReadIndex(section.Element("Help"), "EditMode", 5, settings.EditModeHelpCount);

        ImportBrowser(section.Element("UI.MainWindow"), settings);
        ImportTextEditor(section.Element("Tools.TextEditor"), settings);
        ImportTools(section, settings);
        ImportViewports(section, settings);
    }

    static void ImportBrowser(XElement? layout, AppSettings settings)
    {
        settings.ShowMenuBar = ReadBoolean(layout, "DisplayMainMenu", settings.ShowMenuBar);
        settings.ShowDirectoryTree = ReadBoolean(layout, "DisplayDirectoryTree", settings.ShowDirectoryTree);
        settings.ShowToolBar = ReadBoolean(layout, "DisplayToolBar", settings.ShowToolBar);
        settings.ShowSearchAndAddressBar = ReadBoolean(layout, "DisplayAddressBar", settings.ShowSearchAndAddressBar);
        settings.ShowStatusBar = ReadBoolean(layout, "DisplayStatusBar", settings.ShowStatusBar);
        settings.ShowLivePreview = ReadBoolean(layout, "DisplayPreviewPane", settings.ShowLivePreview);
        settings.ViewMode = ReadInt(layout, "FileListStyle") switch
        {
            0 => "LargeIcons", 1 => "Details", 2 => "SmallIcons", 3 => "List", 4 => "Tiles", _ => settings.ViewMode,
        };
        settings.BrowserWidth = ReadPositive(layout, "ClientWidth", settings.BrowserWidth);
        settings.BrowserHeight = ReadPositive(layout, "ClientHeight", settings.BrowserHeight);
        settings.TreeSidebarWidth = ReadPositive(layout, "TreeSidebarWidth", settings.TreeSidebarWidth);
        settings.BrowserSortColumn = BrowserColumn(ReadInt(layout, "ArchiveListSortByColumnIndex"));
        settings.BrowserSortDescending = ReadInt(layout, "ArchiveListSortByDirection") == 1;
        settings.BrowserGroupColumn = ReadInt(layout, "ArchiveListGroupByColumnIndex") is int groupIndex
            ? BrowserColumn(groupIndex) ?? MainViewModel.NoFileGroups : null;
        settings.BrowserGroupDescending = ReadInt(layout, "ArchiveListGroupByDirection") == 1;
    }

    static string? BrowserColumn(int? index) => index switch
    {
        0 => nameof(BrowserNode.Name), 1 => nameof(BrowserNode.TypeName), 2 => nameof(BrowserNode.Size),
        3 => nameof(BrowserNode.Attributes), 4 => nameof(BrowserNode.StoredSize), _ => null,
    };

    static void ImportTextEditor(XElement? editor, AppSettings settings)
    {
        settings.TextViewerWidth = ReadPositive(editor, "ClientWidth", settings.TextViewerWidth);
        settings.TextViewerHeight = ReadPositive(editor, "ClientHeight", settings.TextViewerHeight);
        settings.TextViewerWordWrap = ReadBoolean(editor, "WordWrap", settings.TextViewerWordWrap);
        settings.TextViewerShowWhitespace = ReadBoolean(editor, "ShowSpecialChars", settings.TextViewerShowWhitespace);
        settings.TextSearchMode = (TextSearchMode)ReadIndex(editor, "SearchModeIndex", 2, (int)settings.TextSearchMode);
        settings.TextSearchInSelection = ReadIndex(editor, "SearchAreaIndex", 1, 0) == 1;
        settings.TextSearchAsYouType = ReadBoolean(editor, "SearchOnTyping", settings.TextSearchAsYouType);
        settings.TextSearchMatchCase = ReadBoolean(editor, "SearchCaseSensitive", settings.TextSearchMatchCase);
        settings.TextSearchWholeWords = ReadBoolean(editor, "SearchWholeWords", settings.TextSearchWholeWords);
        settings.TextSearchWrap = ReadBoolean(editor, "SearchWrapAround", settings.TextSearchWrap);
        settings.TextSearchHighlightResults = ReadBoolean(editor, "SearchHighlightResults", settings.TextSearchHighlightResults);
    }

    static void ImportTools(XElement section, AppSettings settings)
    {
        var texture = section.Element("Tools.TextureEditor");
        settings.TextureEditorWidth = ReadPositive(texture, "RenderWidth", settings.TextureEditorWidth);
        settings.TextureEditorHeight = ReadPositive(texture, "RenderHeight", settings.TextureEditorHeight);
        settings.TextureEditorOriginalSize = ReadBoolean(texture, "OriginalSize", settings.TextureEditorOriginalSize);
        settings.TextureEditorAlphaBackground = ReadBoolean(texture, "AlphaBackgound", settings.TextureEditorAlphaBackground);
        settings.TextureEditorThumbnailView = !ReadBoolean(texture, "SplitView", !settings.TextureEditorThumbnailView);
        settings.TextureEditorThumbnailSize = ReadIndex(texture, "ThumbnailSize", 6, settings.TextureEditorThumbnailSize);
        settings.TextureEditorGenerateMipmaps = ReadBoolean(texture, "autoMipMaps", settings.TextureEditorGenerateMipmaps);
        settings.TextureEditorSidebarWidth = ReadPositive(texture, "SidePanelWidth", settings.TextureEditorSidebarWidth);

        var embeddedTexture = section.Element("Tools.EmbeddedTextureEditor");
        settings.EmbeddedTextureEditorWidth = ReadPositive(embeddedTexture, "RenderWidth", settings.EmbeddedTextureEditorWidth);
        settings.EmbeddedTextureEditorHeight = ReadPositive(embeddedTexture, "RenderHeight", settings.EmbeddedTextureEditorHeight);

        var audio = section.Element("Tools.AudioPlayer");
        settings.AudioPlayWhenOpen = ReadBoolean(audio, "PlayWhenOpen", settings.AudioPlayWhenOpen);
        settings.AudioAutoPlayNext = ReadBoolean(audio, "AutoPlayNext", settings.AudioAutoPlayNext);
        settings.AudioSortByName = ReadBoolean(audio, "SortByName", settings.AudioSortByName);
        settings.AudioSortAscending = ReadBoolean(audio, "SortOrderAsc", settings.AudioSortAscending);
        settings.AudioShowTrackHash = ReadBoolean(audio, "ShowTrackHash", settings.AudioShowTrackHash);

        var hash = section.Element("Tools.HashGenerator");
        settings.HashGeneratorWidth = ReadPositive(hash, "RenderWidth", settings.HashGeneratorWidth);
        settings.HashGeneratorHeight = ReadPositive(hash, "RenderHeight", settings.HashGeneratorHeight);
        settings.HashGeneratorAlgorithm = ReadIndex(hash, "HashAlgorithm", 2, settings.HashGeneratorAlgorithm);
        settings.HashGeneratorOutputFormat = ReadIndex(hash, "OutputFormat", 2, settings.HashGeneratorOutputFormat);
        settings.HashGeneratorAutoGenerate = ReadBoolean(hash, "AutoGen", settings.HashGeneratorAutoGenerate);
        settings.WadAnimationRepeat = ReadBoolean(section.Element("Tools.AnimationViewer"), "RepeatMode", settings.WadAnimationRepeat);

        var script = section.Element("Tools.ScriptViewer");
        settings.ScoViewerWidth = ReadPositive(script, "ClientWidth", settings.ScoViewerWidth);
        settings.ScoViewerHeight = ReadPositive(script, "ClientHeight", settings.ScoViewerHeight);
    }

    static void ImportViewports(XElement section, AppSettings settings)
    {
        var drawable = section.Element("Tools.DrawableViewer");
        var fragment = section.Element("Tools.FragmentsViewer");
        var collision = section.Element("Tools.CollisionViewer");
        var navmesh = section.Element("Tools.NavmeshViewer");
        settings.DrawableViewerFreeCamera = ImportViewport(drawable, settings.DrawableViewport, settings.DrawableViewerFreeCamera);
        settings.FragmentViewerFreeCamera = ImportViewport(fragment, settings.FragmentViewport, settings.FragmentViewerFreeCamera);
        settings.CollisionViewerFreeCamera = ImportViewport(collision, settings.CollisionViewport, settings.CollisionViewerFreeCamera);
        settings.NavmeshViewerFreeCamera = ImportViewport(navmesh, settings.NavmeshViewport, settings.NavmeshViewerFreeCamera);
        settings.DrawableMultipleRendering = ReadBoolean(drawable, "MultipleRendering", settings.DrawableMultipleRendering);
        settings.FragmentHideDescendants = ReadBoolean(fragment, "AlsoHideChildren", settings.FragmentHideDescendants);
        settings.ShowCollisionNormals = ReadBoolean(collision, "ShowNormals", settings.ShowCollisionNormals);
        settings.ShowNavmeshBounds = ReadBoolean(navmesh, "ShowBounds", settings.ShowNavmeshBounds);
    }

    static bool ImportViewport(XElement? section, ViewportSettings viewport, bool freeCamera)
    {
        viewport.Width = ReadPositive(section, "RenderWidth", viewport.Width);
        viewport.Height = ReadPositive(section, "RenderHeight", viewport.Height);
        viewport.SidebarWidth = ReadPositive(section, "SidePanelWidth", viewport.SidebarWidth);
        viewport.ShowGrid = ReadBoolean(section, "DisplayGrid", viewport.ShowGrid);
        viewport.ShowControls = ReadBoolean(section, "ShowHelpBox", viewport.ShowControls);
        viewport.ShowEdges = ReadBoolean(section, "EdgedFaces", viewport.ShowEdges);
        viewport.ShowVertices = ReadBoolean(section, "EdgedPoints", viewport.ShowVertices);
        if (ReadColor(section?.Element("EdgeColorValue")?.Value.Trim()) is { } color)
            viewport.EdgeColor = "#" + Convert.ToHexString(color);
        return ReadInt(section, "CameraMode") switch { 0 => false, 1 => true, _ => freeCamera };
    }

    static int? ReadInt(XElement? section, string name) =>
        int.TryParse(section?.Element(name)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : null;

    static double ReadPositive(XElement? section, string name, double fallback) =>
        ReadInt(section, name) is int size && size > 0 ? size : fallback;

    static int ReadIndex(XElement? section, string name, int maximum, int fallback) =>
        ReadInt(section, name) is int value && value >= 0 && value <= maximum ? value : fallback;
}
