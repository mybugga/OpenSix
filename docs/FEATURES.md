# Feature parity checklist

What OpenIV 4.1 (build 1502, January 2022) offers, and where OpenSix stands. Written from black-box study of
OpenIV's behaviour, UI and shipped data files. Items marked **(new)** go beyond OpenIV.

Legend: `[ ]` not started, `[~]` in progress, `[x]` done.

## Games

| Game | Archives | Resources | OpenIV 4.1 | OpenSix |
|---|---|---|---|---|
| GTA IV / EFLC (PC) | IMG3, RPF2, RPF3 | RSC5 | yes | [~] game selection, archive browsing, editing and GXT. Retail archive verification and additional viewers remain |
| Max Payne 3 (PC) | RPF4 | RSC5 | yes | [~] game selection, archive browsing and editing. Retail archive verification and specialized viewers remain |
| GTA V Legacy (PC) | RPF7 (NG, AES, OPEN, none) | RSC7 | yes | [~] read and archive editing done |
| GTA V (PS3, Xbox 360, PS4) | Big-endian and Orbis RPF7 | RSC7 | yes | [~] console install selection, read-only nested browsing and extraction with local AES keys |
| GTA V Enhanced **(new)** | RPF7 (NG) | Gen9 RSC7 | no | [~] archive editing, texture editing, model and spatial viewers, XML metadata, and vehicle animation playback |
| RDR2 (PC) | RPF8 | RSC8 | yes | [~] select, browse and search nested archives, extract files and resources, view, edit and convert YLDB, view or export YTD, audio and metadata. One current Steam archive key and additional format support remain |
| GTA VI (Xbox Series) **(new)** | RPF9 | GTA VI resources (`z*`) | no | [~] select a folder copied from the console, browse, extract and edit archives with keys found in the user's executable, real file names resolved where possible; textures, models, audio, animations and more open in viewers; mods load through larp. See [GTA VI](#gta-vi-xbox-series) |
| RDR1 **(new)** | RPF6 | RSC6 | no | [ ] |

## Main window

- [x] Game selection on start (with command-line overrides, see below)
      The picker offers setup for every supported game and platform. Manually selected locations are remembered
      independently, including when two games share a folder. The Game page in Options can change a location.
      **(new)** Open folder in the picker browses any folder: it opens with the game installed there or whose files
      it holds, otherwise with the default or last game, and shows as its own root below the game. A Recent column
      lists the last 10 games (with their folders) and folders or archives opened from disk (with full paths), newest
      first, across every game; choosing one reopens it with the game it was opened with. Entries whose path is gone
      stay listed but disabled. The column appears once something was browsed, so a first start keeps OpenIV's layout.
- [x] Explorer layout: back/forward, address bar, Edit mode toggle (F6), search box
- [~] Menu bar (File, Edit, New, View, Favorites, Tools, Help) and toolbar; tree context menu
      The main window follows OpenIV 4.1 as observed live: caption-less frame, breadcrumb address bar, OpenIV menu order,
      captions and shortcuts (New only in Edit mode), icon toolbar, and the status bar fields. The file list uses OpenIV's
      type names, rounded KB sizes, folder item counts, attribute flags, a Tags column, and default grouping by type.
      The tree uses Explorer-style rows. Unlike OpenIV, the game's User documents folder is not a second root; File >
      Open user documents opens it. Folders and archives opened from outside the game follow under a "Recently opened"
      divider, below the game.
      The game picker, Options (with flagged Actual/Outdated language tiles), Search, Hash Generator, ASI Manager,
      Organize Favorites, About, Archive information, the Defragmenter, the Package Installer and the read-only Edit
      mode help follow OpenIV's layouts and captions. Startup shows a splash laid out as OpenIV's preloader (logo, loading
      line with a marquee bar, game platform and version). The game picker shows a picture for each game, as OpenIV's
      does, and lists Episodes from Liberty City on GTA IV's row instead of a row of its own. Organize Favorites edits a copy that Save applies, with
      drag-and-drop ordering. Back and forward are Explorer-style orbs. Browser icons are filled colored drawings in
      OpenIV's style (drawn for OpenSix, not copied). The texture viewer, model viewer, text viewer, audio player and
      collision/navmesh viewer were rebuilt against live OpenIV captures: OpenIV's model list and text overlay (HUD
      links for camera, grid, geometry, edges, points and level of detail; F1 help, F2 more information, G, L, and
      hold H to hide the overlay), the text tool's Home/Search ribbon with JCL-style gutter and XML folding, the audio
      player's media transport and natural (JCL CompareNaturalText) track order, and collision surfaces tinted by
      material. Special folders (data, levels, models, movies, textures, and the game's update and x64) carry
      OpenIV-style badges and colors, leaf archive folders show no expander, particle effects open in the Model
      Viewer, and the GTA IV GXT viewer follows OpenIV's form. Toolbar icon artwork and the GTA IV animation viewer's
      Direct3D start screen (not capturable without GTA IV) remain. The SCO Viewer follows OpenIV's
      TRageScriptWindow: High Level Code, Control Flow ASM code and ASM code tabs.
- [x] Help menu in OpenIV's order: How to verify and restore game files | Join OpenSix community, Join OpenSix
      discussion, Support OpenSix | Go to website, Send Feedback, Report a bug, Check for updates, Record steps to
      reproduce a problem | About. The web items open the project's pages and stay hidden, with any separator left
      without items, while the build has no address for them (see [Project links](#project-links)). OpenIV opens its
      community dialog for some of them; OpenSix opens the page directly.
- [x] Folder tree (left), file list (centre), live preview pane (right), status bar
- [x] File list views include large icons, small icons, list, details, and tiles. Sorting and grouping work in all five.
      Group headers can be collapsed individually or together. Filtering retains group state, and revealing a result
      expands its group. Verified across generated PC and console RPF7, RPF2, RPF4, and RPF8 archives.
      Loose files on disk that carry their own icon (.exe, .ico, .lnk and .url shortcuts, .msi) show their real Windows
      icon, as Explorer does, so GTA5.exe and PlayGTAV.exe look like themselves: the shell's small icon in the details,
      list and small icon views and its large icon in the large icon and tile views, and in Search results. Icons are
      read once per file on a background thread and reloaded when the file changes; until then, or if the shell gives
      none, the file keeps OpenSix's own icon. Every other type, and files inside archives, keep OpenSix's icons.
- [x] Notification banners: admin mode, install plugin, editing outside mods folder, update.rpf outdated (mods folder v2 is dormant in OpenIV)
- [x] Status bar shows item count, selection count, game and platform, with actions for archive properties and version check.
- [x] Full-screen mode (F11), persistent toggles for menu bar (F10), directory tree, toolbar, search and address bar, status bar and preview pane
- [x] Drag and drop out of archives to Windows Explorer. Drop archives or folders onto the directory tree to open them,
      or drop one OIV package to open the Package Installer. Dropping onto the file list adds files in Edit mode,
      including alternate folder drop.
- [x] File > Open Archive and Open Folder clear the file filter after a selection. Open Folder remembers its last
      confirmed folder for each game and platform, discovers new subfolders, reuses existing folder mounts, and
      collapses other branches while keeping the selected path visible. An archive outside the game folder opens as its
      own root at the bottom of the tree, collapsing the other branches the same way; one already
      in an open folder opens there instead of as a second root. Open Game Folder clears the filter when
      returning to the game root and expands the root. The clear-filter preference also applies when a typed path
      opens an archive at a subfolder. The address bar and startup accept quoted paths and OpenIV's pipe archive
      separator. Invalid addresses report an error and retain the current location. Verified the folder, address,
      history, and filter workflows on generated RPF7, RPF2, RPF4, and RPF8 archives.
- [x] File > Open file in opens compatible loose files in the selected viewer while preserving the browser location,
      filter, and history. File types follow the active game and platform. Loose text edits can be saved from the
      Text editor in Edit mode. Desktop verification also changed and saved the mip count on a copy of a stock
      GTA V Legacy texture dictionary. Menu captions cover all 17 interface languages.
- [x] Favorites, recent archives and the navigation history menu
      Favorites can be organized in nested folders. Opening a saved folder or archive restores its filter.
      A companion OpenIV `Favorites.xml` is imported into the selected `-core` profile. Later edits are saved locally.
      Recent archives are stored by game and platform. Native `Core.xml` lists and pins are imported, and existing
      OpenSix entries migrate to the matching installation. Right-click a recent archive to pin or unpin it.
      The list retains up to 15 entries and removes older unpinned entries first.
- [x] File-list filter actions set the search field from a name, extension or full item name.
- [~] Global search covers loose files and nested archives across the game and mods folders. Results offer extraction,
      Save content, and Shift-revealed Save raw content. GTA V AWC track search matches names discovered from game tables and
      learned names, or displays unresolved hashes. Open selects a matching track in the audio viewer when playable.
      Extract writes the original files and keeps same-named results from different archives in separate destinations.
      The imported GTA V AWC key enables search in whole-file encrypted containers. GTA IV, EFLC, Max Payne 3 and RDR2
      file and folder search also covers nested archives and reports skipped archives. GTA IV, EFLC and RDR2 audio track
      search matches names from the local OpenIV lists and unresolved hashes, and opens the matching track in the player.
      Max Payne 3 also searches loose AWC files and nested RPF4 archives by track name or hash and opens the matching
      track. The archive data import reads its audio names from a selected OpenIV installation. GTA V console Search
      finds audio tracks in the selected installation or standalone archive and opens the matching track. Generated
      PS3, Xbox 360, and indexed-AES PS4 archives verified the desktop Search, player selection, and byte-identical
      original bank export.
- [x] Global Search takes the browser filter as its query and starts searching immediately. Reopening Search for
      the same scope reuses the existing window. Enter on a result reveals it in the browser and can reopen a
      closed archive. Escape stops an active search or closes an idle window. The result list supports Ctrl+A to
      select all, Ctrl+S to extract the selection, and Ctrl+Shift+S to extract all results. The search area, action
      labels, and result counts use the selected interface language.
      Search and the browser filter use the same OpenIV filename masks. Wildcard queries support ranges and exclusions,
      and malformed masks fall back to literal text. Verified loose and archived matches.
- [x] Global Search uses the mounted archive as its scope when browsing outside the selected game's folder. It uses
      the same archive reader as browsing. An unencrypted standalone RPF7, IMG3, RPF2, RPF4, or RPF8 can be searched
      and exported before choosing a game. Returning to the game folder restores its saved Search area.
- [x] Tools imports local RDR2 archive name lists independently of key import. Browsing and Search use the saved names
      for matching entries. Verified recovery and extraction of a retail `common_0.rpf` entry using a tagged-key-only setup.
- [x] RDR2 Search accepts exact archive file hashes with or without their fallback extensions. Go To and extraction use
      the resolved name when available. The CLI also resolves older paths that use hash names for nested archives and files.
- [x] RDR2 Search reuses open archive tables within an export batch. A 192-file retail batch used one archive open and
      continued past a stale result. Managed allocations fell from about 78 MB to 1.4 MB with identical exported bytes.
      Folder selections share the same archive chain with selected files. A mixed selection from a mounted copy of
      retail `common_0.rpf` exported 19 files byte-for-byte.
- [x] The `opensix rpf8` CLI lists, searches, inspects, and extracts RDR2 files through nested archives. Verified retail
      resource and archive outputs and a 240 MB encrypted Oodle file against independent extraction hashes.

## Archive operations

- [x] Open game folder, open archive, open folder (Ctrl+Shift+O, Ctrl+O, Shift+Alt+O)
- [x] Browse nested archives, including GTA IV IMG3 inside RPF2 and nested Max Payne 3 RPF4 and RDR2 RPF8
- [x] Close archive (Ctrl+F4) closes the innermost archive and returns to its containing folder. Close all archives
      releases browser archive handles and keeps mounted folders. Close all folders removes the additional folder mounts
      and closes archives inside them. The address bar reuses existing mounts. Desktop checks exercised the File menu on
      generated PC and Xbox 360 RPF7, RPF2, RPF4 and RPF8 archives.
- [x] Extract (Ctrl+E) uses the selection. Extract all (Ctrl+Shift+E) starts at the open archive's root, including when
      the browser displays a filtered subfolder. Inside a nested archive it uses that archive's own root. Original RPF8
      extraction streams stored files and packaged resources from the browser and global search. Verified byte-for-byte
      on a stock 1.15 GB nested archive.
      Extract all also verified all 33 files in a stock GTA V Legacy nested cutscene archive, including byte comparisons
      for an encrypted CUT and a YCD resource. Generated browser and Search checks covered RPF2, RPF4, console RPF7 and RPF8.
      RPF7 extraction streams stored files and unencrypted packaged resources. Large DEFLATE and RPF8 decoded binaries
      use a seekable temporary file, including the stock 240 MB Oodle shader database. Search exported the stock
      204 MB `componentpeds_csb.rpf` byte-for-byte with under 5 MB of managed allocations. The CLI also extracted
      the nested archive as its original file with the same hash.
      Browser batches continue after an individual failure and report each skipped path.
      Extract, Extract all, Save content, and Save raw content share the last confirmed destination with the
      corresponding Global Search commands. The destination survives game changes and restarts within a profile.
      The normal desktop picker verified a byte-identical export of a stock GTA V Legacy texture from a nested RPF7.
- [x] Global Search can export tab-separated names and byte counts or full virtual paths through nested archives.
- [x] Global Search extracts archive folders as well as files. It preserves relative paths and explicit empty folders,
      copies contained RPFs as archives, gives same-named folders separate destinations, and continues after individual
      write failures. Desktop checks covered nested RPF2, RPF4, RPF7, and RPF8 files and a locked destination.
      The status bar shows the current item and its position during longer exports. A desktop batch verified 2,500 files.
- [x] Global Search reuses open archive tables for RPF7 and legacy IMG3 and RPF2–4 exports. The 64 files selected
      from the stock GTA V Legacy weapons archive exported byte-for-byte. The same batch of reads used one outer
      archive open and reduced managed allocations from 3.65 MB to 178 KB. Generated encrypted RPF4 files
      verified reuse across file and folder reads, recovery after a missing result, and release of archive handles.
      The desktop Search commands exported nested files and folders from generated GTA IV and Max Payne 3 archives.
- [~] Read-only console RPF7 browsing and extraction supports PS3 DEFLATE, Xbox 360 XMem/LZX, and PS4 Orbis indexed AES with
      stored and DEFLATE entries. The desktop discovers console installs from their archives, searches the selected game folder
      or a standalone archive, and exports original resources. Raw content export also decodes PS3 and Xbox 360 resource
      segments from the browser and global search. The CLI can list, search, verify, and extract these archives. Generated
      archives and independent LZX payloads verified these routes. PS3 CBN/CBD and Xbox 360 XBN/XBD collision files
      open from the File menu, at startup, and from archive YBN/YBD aliases. The viewer isolates transformed child bounds,
      displays material IDs, and skips malformed dictionary members. Geometry and BVH bounds display decoded triangle
      meshes with stored materials and composite transforms. The inspector draws capsules, cylinders, and discs with
      stored dimensions. Generated loose and archived version-42 assets verified both consoles, including transformed
      child isolation and dictionary selection. Malformed data uses the stored extents. Additional shapes and retail
      validation remain.
- [~] Save content (Ctrl+S) exports selected archive files into a folder. It routes GXT2 to OXT and supported GTA V Legacy
      YTD, YDR, YDD, YBN, and YBD resources to OTD, ODR, ODD, OBN, and OBD, applying relevant export preferences.
      Other files are extracted. Failed conversions preserve the original resource where possible and appear in the report.
      Global search uses the same exporters and preferences. Additional format exporters remain.
- [~] The extended item menu and global search save GXT2 as a raw TXT listing and RSC5, RSC7, and RSC8 resource
      segments as `.sys`, `.gfx`, and `.full` files. Other binary entries use file extraction. RSC5 segment export
      was verified with generated IMG3 and RPF4 archives. Retail RSC5 verification remains.
      RSC8 streams stored and DEFLATE segments and uses a disk-backed decoder for large Oodle resources.
      Re-exporting a resource replaces its exact segment set. A failed replacement restores the previous output.
- [x] Edit mode and Read mode for GTA V, GTA IV, EFLC and Max Payne 3, with auto-save, a warning, and a hint.
      RDR2 Edit mode, a OpenSix extension, only changes files in folders; RPF8 archives stay read-only as in OpenIV.
- [x] Edit (Ctrl+Enter) opens the selected supported file for editing in Edit mode. Normal Open and View as
      text keep text, interpreted metadata, and texture previews read-only. Select All (Ctrl+A) selects the current
      file list. Generated nested RPF7, RPF2 and RPF4 archives verified saving text, textures, GTA V PSO and Max Payne 3 CUT changes.
- [x] **(new)** Edited archives stay NG-encrypted, so the unmodified game reads them without any plugin
      (OpenIV's plain "OPEN" archives are available as an option)
- [x] Add (Insert), replace (Shift+Insert), remove (Delete), rename (F2), and new folder (Ctrl+D) work in supported
      editable archives and loose folders. IMG3 adds files by basename and has no explicit folders.
      Renaming a nested PC RPF7 updates its NG table for the new name or writes a plain table according to the
      encryption setting. It preserves the stored file bytes and validates the table before changing the entry.
- [x] Create archive (Ctrl+Shift+N) and new archive in place (Ctrl+N) support RPF7, IMG3 and RPF2–4 for their respective games.
- [x] Archive properties window. The File Properties handler in OpenIV build 1502 calls a stub.
- [x] Defragmentation (Ctrl+Shift+R) supports RPF7, IMG3 and RPF2–4, including nested archives.
- [x] Copy name, copy path (Ctrl+Shift+C), copy file list, and show in Windows Explorer. Copy file list marks directory
      names with brackets and includes the matching entries in collapsed groups.
- [x] Copy to mods folder, show in mods folder (list and tree menus, banner)
- [x] View as hex (Ctrl+H), view as text (Ctrl+T). The hex viewer reads the visible bytes from loose files and
      stored or packaged RPF8 entries.

## Mods folder and game integration

- [x] Mods folder service (v1 behaviour; v2 and its event log are dormant in OpenIV 4.1)
- [x] The GTA V title-update warning compares the version text in the base and mods copies of `update.rpf`.
      It can import a matching OpenIV timestamp cache and rechecks changed archives on browser refresh.
      The confirmed update stages the complete copy before replacing the mods archive. Desktop checks confirmed that a
      locked destination preserves the original mods archive and that retrying replaces it byte-for-byte and restores the
      open folder.
- [x] ASI loader and mod-loading plugin install: OpenSix ships its own open-source loader (dinput8.dll for Legacy,
      version.dll for Enhanced) and OpenSix.asi, which redirects archive loads to the "mods" folder by hooking the
      Windows file functions, so it does not depend on the game build **(new: also GTA V Enhanced)**
- [x] ASI manager window (state detection, install/update/uninstall, "create mods folder" offer)
- [x] GTA VI (larp) ASI loader: OpenSix's xinput1_4.dll beside larp.exe loads every `*.asi` in `<game>\asi` once larp
      has mapped the game image (`larp-image-*`), with or without a mods folder; log in larp's `logs\opensix-asi.log`.
      Installing mods support for GTA VI makes the `asi` folder **(new)**
- [x] Package installer for `.oiv` packages, including formats 1.0 and 1.1 for GTA IV, EFLC and Max Payne 3,
      and formats 2.0–2.2 for GTA V. Legacy packages select a matching content section and use the game folder.
      The installer checks package sources before changing files and reports failures in its installation log. It restores
      its window size for the selected game, including after closing OpenSix with an installer window open.
- [x] Run game from the File menu or Package Installer, with preferences to close archives and minimize OpenSix.
- [x] Verify game files opens Rockstar's guidance from Help.
- [x] Windows Explorer Open with registration for supported archive, package and viewer extensions, including `.rpf`, `.img`, `.gxt`, `.yldb`,
      `.wad`, `.wnv`, and `.wtd`. Options groups the types by package, archive, and resource and lists the supported games.
      Startup matches loose resources, package targets, and paths inside archives to a compatible installed game. Game-dependent
      files can open compatible setup first and resume opening the original target. Verified
      with stock loose RDR2 metadata and a generated GTA IV package using the Windows folder picker. Other checks covered
      registration in an isolated registry key, a stock nested RDR2 archive, and direct opening of archived GTA V audio.
      Loose text CUT files select GTA IV or EFLC and open in the cutscene viewer. Stock GTA V PSO CUT files open as XML.
      Console associations include PS3 CTD, CBN and CBD, Xbox 360 XTD, XDR, XDD, XFT, XPT, XBN and XBD,
      and PS4 texture, drawable, fragment and particle files. Installed game
      folders resolve shared PC and PS4 headers and the GXT format shared by GTA IV, EFLC and Max Payne 3. A console archive
      limits the startup picker to its platform when the picker is requested.
      Windows controls default apps.

## Viewers and editors

- [~] Texture editor supports GTA V Legacy and Enhanced YTD files, including DDS/PNG/BMP/JPEG export and
      DDS/PNG/TGA/BMP/JPEG add and regular-texture replacement. Raster adds offer a pixel format and a saved mipmap preference.
      Split and thumbnail views share a name filter with `*` and `?` wildcards and remember the layout, thumbnail size,
      original-size preview, checkerboard, and divider. Standalone and embedded texture windows save separate sizes.
      Texture Properties changes pixel format and mip count for regular textures. Verified Properties and serialization on
      stock Legacy and Enhanced YTDs.
- [~] The PC GTA V model viewer can replace pixels in regular embedded textures in Edit mode. Replacement keeps the
      texture name, dimensions, format, mip layout, and model metadata. Saving and reopening copies of retail Legacy
      and Enhanced YDRs verified exact replacement pixels and matching bytes outside the changed texture.
- [~] GTA IV and EFLC PC WTD viewing, mip selection, image export, and editing for supported regular textures. The editor
      adds, replaces, renames, and removes textures, changes pixel format and mip count, and saves changes back to editable archives.
      Verified DDS and PNG export from generated IMG3 and RPF2 archives and saving edits to a generated IMG3 archive.
      Dictionaries with skipped entries open read-only. Retail verification remains.
- [~] RDR2 PC YTD preview and image export use the existing texture viewer, including full DDS output for cube maps
      and BC6H textures. Save content from the browser or global search exports the images together using the
      default texture export format where supported. Signed and unsigned BC6H render in previews and thumbnails.
      The viewer selects individual cube faces and array layers at each mip level. Save PNG writes the displayed
      image. DDS export retains all surfaces and mips. Other platforms remain.
- [~] GTA V PlayStation 3 CTD opens as a loose file or from a PS3 RPF7 archive in the read-only texture viewer.
      The viewer displays each mip of regular 2D BC1, BC2, BC3, ARGB8, L8, L16, and linear A1R5G5B5, A4R4G4B4,
      and R5G6B5 textures. DDS export keeps the mip chain, and PNG export uses the selected level. Generated fixtures
      verified both dictionary layouts, packed alpha and colors, exact DDS bytes, and pixels from lower mip levels.
      One-dimensional textures display and export as single-row images, including linear and swizzled mip chains
      and packed 16-bit colors. Verified loose and archived CTD files and their archive aliases.
      Packed 16-bit 2D textures with one row or up to two columns also open when swizzled texels follow row order.
      Wider swizzled packed layouts, other texture types, and retail validation remain.
- [~] GTA V Xbox 360 XTD opens as a loose file or from an Xbox RPF7 archive in the read-only texture viewer.
      It displays and exports mip chains for supported regular 2D textures, including tiled BC1, BC2, BC3, ARGB8
      and DXT3A/DXT5A single-channel textures, plus linear A4R4G4B4. DXN preview and export reconstruct the third
      normal component for linear and tiled surfaces. Generated assets verified both dictionary layouts, exact packed DDS
      output, and DDS and PNG pixels for the expanded formats. Tiled A4R4G4B4, additional texture types, and retail
      validation remain.
- [~] GTA V Xbox 360 XDR and XDD open in the read-only viewer from loose and archived files, including archived YDR and YDD
      aliases. The model viewer displays supported static triangle meshes, stored LODs, normals, UVs and sibling XTD diffuse
      textures. Packed skin weights transform positions and normals in the stored bind pose. Rigid attachments follow
      their bone while unbound meshes keep their authored placement. Embedded dictionaries supply model materials,
      browser previews and PNG exports. The collision inspector shows spheres, boxes and composite children, with
      extents for other recognized shapes. Generated files verified weighted poses, rigid attachments, per-member
      textures, and child isolation. Animation, additional weight layouts, editing, and retail verification remain.
- [~] GTA V Xbox 360 XFT opens the main fragment drawable in the model viewer, including loose files, archived XFT
      and archived YFT aliases. Generated assets verified geometry, LOD selection, and embedded and sibling textures.
      The root collision inspector shows stored bounds and materials in local coordinates. Loose XFT selects Xbox 360
      on startup and opens from the File menu. Intact and damaged children from the stored physics LOD use the fragment's
      shared materials and can be hidden independently. The viewer overlays or isolates intact and damaged child
      collision bounds using the stored child and parent bone transforms. The collision inspector lists each shape
      and its material. Generated loose and archived files verified both variants and collision-only rendering.
      The physics LOD selector starts at the stored slot, updates child geometry and collision together, and remembers
      visibility in each available slot. Generated loose and archived fragments verified switching between sparse slots.
      An independent cloth drawable displays its stored geometry with the fragment materials in both damage modes and
      across physics LODs. Generated loose and archived files verified the cloth toggle and optional geometry handling.
      Cloth simulation and retail verification remain. Build 1502 returns no alternate main damage drawable on Xbox 360.
- [~] GTA V PlayStation 4 regular 2D texture dictionaries open from Orbis RPF7 or loose binary OTD files. The read-only
      viewer decodes supported linear and Morton-tiled layouts, including padded rows, and displays available mip levels.
      Generated indexed-AES archives verified preview, mip selection, exact DDS output, and PNG pixels. Retail validation
      and additional layouts remain.
- [~] GTA V PlayStation 4 particle resources open as loose OPT files or archived OPT and YPT entries. The viewer displays
      indexed meshes and applies diffuse textures from the drawable or particle file. Meshes with unresolved textures
      use a neutral material. Generated indexed-AES archives verified geometry, stored LOD selection, material binding,
      mip inspection, and image export. Retail particle files, additional shader parameters, and particle simulation remain.
- [~] GTA V PlayStation 4 drawables open from loose or archived ODR and ODD files and from YDR and YDD files
      in PS4 archives. The viewer selects an available LOD and uses embedded or sibling textures. Generated archives verified
      individual models and dictionaries. Packed and float4 skin weights position vertices and normals in the stored bind pose
      for drawables, dictionaries, particles, and fragments. Generated archive and loose-file checks verified geometry, UVs,
      and materials. The viewer can overlay or isolate each drawable's collision bounds, including bounds on individual
      dictionary entries. Generated loose and archived files verified bound-only viewing and camera framing. Retail files and
      skeletal animation remain.
- [~] GTA V PlayStation 4 version-162 fragments open from loose or archived OFT files and YFT files in PS4 archives.
      The viewer displays the root and bind-positioned children of each stored physics LOD with embedded or sibling
      textures. Switching physics LOD preserves the camera and mesh LOD, and the viewer remembers child visibility per
      level. Expandable groups use the stored hierarchy and streamed names. Damaged view uses the available root and
      child variants. Generated indexed-AES and loose files verified transforms, materials, child visibility, and selection
      with gaps between stored LODs.
      Collision bounds can be overlaid or viewed on their own for the selected physics LOD and damage state. Generated
      indexed-AES and loose fixtures verified matching bound transforms and child visibility.
      Cloth, skeletal animation, and retail verification remain.
- [~] Model viewer: YDR/YDD/YFT with LODs, textures, skeletons and fragment children (vehicle wheels), also for GTA V Enhanced **(new)**.
      Orbit and Free camera modes have mouse and keyboard controls. Drawable and fragment profiles independently remember
      window size, model-list width, grid, edges, vertices, edge color, and camera help. YDD files can render checked
      models together and remember the mode. Embedded texture inspection and image export follow the selected model.
      Verified stock Legacy and Enhanced YDRs and model changes in a generated GTA IV WDD. DDS export preserves mip data.
      Fragment trees control attached parts and bind-pose vehicle geometry,
      remember descendant hiding, and show stored damaged geometry. Additional physics LOD selection,
      ped rendering, collision overlays, and older games remain.
- [~] GTA IV and EFLC PC WFT fragments open in the model viewer with LOD selection, embedded and external WTD textures,
      attached parts, skeletons and damaged geometry. The normal Open workflow was verified with generated IMG3 and RPF2
      archives, including the shared vehicle texture dictionary. Save content exports supported WFTs as OFT bundles with
      mesh, skeleton, child and image sidecars. The exporter covers selected shaders and sphere, capsule, box,
      positive-volume mesh, and BVH mesh child bounds.
      Save content preserves the original file when conversion fails. Batch import rebuilds the root drawable, skeleton,
      and supported physical groups. Verified static and weighted meshes and normal and damaged child models in generated
      RPF2 and IMG3 archives. Groups can hold multiple independent children and retain their native bone links and mass
      totals. Desktop checks edited the second damaged child while retaining the other children and their transforms.
      An intact child can retain its model and transform with an empty collision slot when the fragment has another
      valid intact bound. Generated archives verified reimport with the affected child's damaged collision preserved.
      Desktop round trips verified changes to damaged capsules, boxes and meshes while preserving the intact bounds.
      BVH import rebuilds the acceleration tree, polygon links, and root extents after editing either child variant.
      Damaged composite child bounds preserve sparse nested shapes, materials, and transforms in generated IMG3 and
      RPF2 round trips.
      Intact and damaged curved geometry preserve their vertices, curved edges, and physics fields. Generated
      IMG3 and RPF2 files verified editing a damaged edge and changing the bound's placement.
      OFT light sidecars preserve supported point and spot lights. Generated archives verified editing a light's
      color and range, reimporting the WFT, and preserving a second light.
      View mode displays intact and damaged child bounds using their stored transforms and follows child visibility.
      A root collision inspector displays recursive composite bounds with individual shape isolation and framing.
      Intact composite conversion, other collision shapes in OpenFormats, additional child layouts, and retail verification remain.
- [~] GTA IV and EFLC PC WDR and WDD open in the model viewer with selectable LODs and embedded or adjacent WTD textures.
      The WDD member names use the available hash list, and Placement Search uses the same dictionary index. Verified in
      a generated IMG3 archive. Retail files and additional shader and mesh types remain.
- [x] The GTA IV and EFLC model viewer can load a loose WTD or select one from an archive, including a nested IMG or RPF.
      Loading the dictionary updates the displayed materials while keeping the current camera. Generated GTA IV IMG3 and
      EFLC RPF2 fragments verified both routes and the resulting material pixels.
- [~] Max Payne 3 PC WDR, WDD and WFT models open in the model viewer with LOD selection, embedded and adjacent WTD
      textures, and diffuse materials. Packed skin weights and bone palettes position vertices and normals in the
      stored pose. WFT displays the intact drawable and individually selectable rigid children in their stored
      bone poses. The damaged view substitutes the authored child variants and keeps unchanged parts
      visible. A loose type-0x95 WFT selects Max Payne 3 on startup. Generated nested RPF4 archives verified intact
      and damaged transforms, shared textures, and replacing and reopening a WFT. The viewer resolves installed
      weapon and vehicle shared texture dictionaries, including multiplayer vehicle textures, with adjacent WTDs
      taking precedence. The collision inspector shows root,
      main, intact-child, and damaged-child bounds in local coordinates, including boxes, spheres, and transformed
      composites. Capsules and supported Geometry and BVH triangles show their stored dimensions, topology and materials.
      Nonvehicle fragments show their named physics groups and nested child ranges. Vehicle fragments use the skeleton
      hierarchy and link named bone groups to their fragment parts. Desktop tests verified independent part and
      main-drawable controls, collision labels, and visibility across damage states. Bone toggles recompute positions
      and normals on supported packed-skinned vehicle primary meshes, preserving the authored weights and unbound vertices.
      Other recognized shapes display their stored extents. Retail packages, additional collision topology,
      skeletal animation, and shader rendering remain. The OpenIV 4.1 build 1502 level-viewer command calls a stub.
- [~] Max Payne 3 PC regular WTD textures support mip selection, image export, and editing within the native row-layout limits.
      Verified normal Open, a mip edit, and saving back to a generated RPF4 archive. Cubemap viewing, export and OTD batch
      import preserve all six faces and mip levels in classic DDS. Generated nested RPF4 files verified face selection and
      reimport. The texture editor also adds and replaces complete classic DDS cubes directly, including replacement between
      regular and cube textures. A locked archive test preserved the pending edits and allowed Save to be retried.
      Volume WTD viewing selects a depth slice at each mip. Browser and Search export complete volume DDS payloads through
      OTD, and batch import and direct DDS replacement save volumes in nested RPF4 archives. Partial cubemaps, DX10 DDS
      variants, and retail verification remain.
- [~] GTA V Legacy and Enhanced YCD clip dictionaries open like models: the model viewer plays the first fitting clip on a
      model chosen without asking. It tries a `va_<model>` vehicle or a model named like the dictionary or one of its clips
      beside it, the `creatures@<animal>@` animal, and otherwise the stock business man or, for female clips, woman. A
      confident match drives at least half of the clip's animated bones; without one the user picks a model, and cancelling
      shows the clip list. Component peds show their default body parts on one shared skeleton, listed by part name.
      Every clip and list segment can be chosen from the player, and Clip list opens the inspector, which plays its selection
      in the same viewer. Change model swaps the model and keeps the clip and position. Load animation applies a YCD from
      the model's archive, a game search or a loose file to any open YDR, YDD or YFT, and a WAD to GTA IV models.
      Vehicle YFT playback still loads a matching `va_<model>.ycd` alongside the model.
      Verified with the stock Legacy business man and woman walking, the boar grazing, the Felon GT roof and a DLC prop clip,
      through UI Automation in the light and dark appearances. Segment blending and GTA V cutscenes remain.
- [~] One time controller serves every animation preview: GTA V clips, GTA IV actors, map animations and cutscenes, and the
      GTA IV track graph. It has play and pause, stop, reverse, first, previous, next and last frame, a scrubber that poses
      the model while dragging, the time and frame read-out, speeds from 0.1× to 10× and repeat, which the viewer remembers.
      In the model viewer Space plays or pauses, Left and Right step a frame, and Home and End go to the ends.
- [~] GTA IV and EFLC PC WAD animation dictionaries open from IMG3 and RPF2 archives. The inspector filters animations by
      name or hash and shows duration, frames, track metadata, and sequence counts and sizes. A track graph supports playback,
      pause, and seeking for raw, constant, and quantized scalar, vector, and quaternion samples. A selected clip can animate a
      compatible WDR, WDD, or WFT model from the same folder or a loose file. The viewer matches bone tags for local translation
      and rotation. Registered player archives supply known WDR components, and registered component archives supply
      named default WDD members. Each registered player component uses its own companion WTD for matching materials.
      The viewer animates both assembled actor types on a shared skeleton. Opening a WAD plays its first playable clip on the
      remembered actor, a model beside it or a registered player when one fits, with every clip listed in the player and the
      inspector reachable from Clip list; otherwise the inspector opens as before. GTA IV is not installed here, so this path
      is untested on retail files. The actor preview uses the shared time controller.
      Scrubbing pauses playback and resumes it if the preview was playing. Change model switches between compatible actors
      in the same preview and starts the selected clip from frame one. Verified the player and component picker paths
      and playback controls in generated RPF2 and IMG3 archives. Retail actors, alternative outfits,
      bone retargeting, synchronized audio and facial playback, and editing remain.
      The preview restores the last registered player or component actor separately for GTA IV and EFLC. The component
      picker preselects the saved WDD. Desktop checks imported native player and IMG3 entry settings from XML, rendered
      both actor types, and restored the saved actor after reloading the local profile.
      Actor, map animation, and cutscene previews share the game’s animation viewport preferences. The OpenIV XML
      profile supplies window size, sidebar width where used, camera mode, camera controls, grid, edges, and vertices.
      Desktop checks verified independent GTA IV and EFLC preferences, animated overlays, and persistence after reopening.
      Audio and facial event tracks and unsigned action flags can be scrubbed with exact 32-bit values.
      The inspector can export a selected clip as an OAD bundle with one ONIM sidecar.
- [~] GTA IV and EFLC Map animation viewer finds animated models in registered IDE files, loads the matching IMG archive,
      and previews WDR, WDD, or WFT objects with their WAD animations and WTD textures. Whole-model translation and rotation
      apply to rigid meshes and compose with bone motion on skinned models. Supported clips animate texture coordinates
      on individual materials, including UV-only objects. Face edges and vertex points follow the animated model during
      playback and seeking. Solid faces can be hidden independently. Switch to another object from the same IDE in the
      current preview. An unavailable object leaves the active preview intact. Generated GTA IV and TLAD installations
      verified the Tools menu workflow, model and IDE filtering, episode archive resolution, and object switching.
      Retail verification remains.
- [~] GTA IV and EFLC CUT viewer opens cutscenes from registered archives. It resolves section WADs and registered models and
      synchronizes skeletal and rigid motion, default player and NPC components, and the authored camera on a shared timeline.
      The Tools menu lists CUT files from installed base-game and episode archives, filters by name or wildcard, and opens
      the selected file in the same inspector. Generated GTA IV and TLAD archives verified filtering and full playback.
      Supported participant clips animate texture coordinates on their target material in participant, section, and full-cutscene previews.
      Wireframe follows the posed actors and rigid props during playback and seeking, and stays enabled when sections change.
      NPC components use a shared skeleton and same-name WTD when available. Primary and secondary clips apply bone and model
      transforms on the same timeline. OpenIV's animation dictionary order determines which clip supplies a shared channel.
      Each player component resolves textures from its own companion WTD. Generated GTA IV and TLAD files verified that
      overlapping texture names resolve correctly during participant, section, and full playback.
      Cutscene vehicle materials use their own WTD first, followed by shared vehicle and truck textures from the registered
      episode archives. Generated GTA IV and TLAD files verified the shared textures during previews and playback.
      Generated TLAD archives verified skinned and rigid secondary motion, including playback and seeking.
      Timed NPC drawable variations apply in chronological order, including cues before playback starts. Generated files
      verified independent head and hair changes, backward seeking and section transitions.
      Play cutscene advances across sections in one viewer. It updates the actors and camera, retains the soundtrack, and
      reports missing sections. Generated EFLC archives verified the scene transitions and soundtrack cues.
      Models, animations and textures load in the background. Playback starts when the soundtrack is ready or falls back to
      silent playback if audio is unavailable. Closing the inspector cancels preparation.
      Orbit and Free adopt the position, direction, and roll of the current shot. Manual camera framing persists across
      sections, and the navigation grid follows the manual-view setting. The forward soundtrack resolves registered episode and base
      audio and follows the section cue. Verified play, pause, seeking, mute, field of view, and camera cuts in generated TLAD
      archives. CUT camera and Map Animation rigid motion sample the active WAD sequence at overlapping frame boundaries,
      with the incoming key, authored cut flags, and reverse seeking verified on generated files. Authored views display the
      timed camcorder overlay using the installed `pc/textures/cutscene.wtd` assets when available. Generated TLAD files
      verified cue endpoints, section offsets, seeking and switching to the manual camera. Outfit textures, player variants,
      facial animation events, effects, and retail verification remain.
- [~] Desktop YBN collision, YBD dictionary, and YNV surface viewers for GTA V Legacy and Enhanced. The collision inspector
      selects dictionary members and child bounds, lists material IDs, and can frame or isolate a selected bound. The navmesh
      inspector shows polygon, vertex, edge, portal, and navigation bound counts. Both viewers remember window size, inspector
      width, grid, edges, vertices, and camera help. Collision can show polygon normals, and navmesh can show navigation bound
      spheres. Both save Orbit/Free separately and use the live QWERTY/AZERTY setting. Legacy version-40 YBD opens its three
      bounds from the stock destruction set-piece archive. Triangle Geometry and BVH export as `Version 43 31` OBD and
      reimport as v43 with the material assignments and sibling links intact. Version-40 composite and color-table support,
      navigation links, editing, and older game formats remain.
- [~] GTA IV and EFLC PC WNV opens in the spatial viewer with sector polygons, navigation bounds, portal connections,
      and radar tiles under the mesh. Geometry, bounds, and portals have independent saved toggles. Verified normal Open
      from generated RPF2 and IMG3 archives. Retail files and live OpenIV interoperability remain to verify.
- [~] Max Payne 3 PC WNV opens in the read-only spatial viewer, showing navigation triangles, portals, and sector metadata.
      Generated nested RPF4 files verified surface coordinates, the portal overlay, and byte-identical extraction. Loose
      type-2 WNV selects Max Payne 3. The sector tree lists polygon references, overlays the selected sector’s stored
      world bounds, and frames it in the viewport. A damaged tree leaves the surface available. Individual quantized
      leaf box projection, editing, and retail verification remain.
- [~] GTA IV and EFLC PC WBN and WBD open in the collision viewer with selectable dictionary members and composite
      children. The viewer shows supported primitives and triangle geometry with material IDs. Verified normal Open and
      isolation in generated RPF2 and IMG3 archives. Grid inspection lists the stored children and isolates their
      individual geometry and materials. The full grid, ribbon, and surface show their declared extents.
      Retail verification remains.
- [~] GTA IV and EFLC type-0x24 WPFL files open from IMG3 and RPF2 archives and as loose files. The viewer displays
      individual particle drawables using their shared textures. Texture-only files open in the Texture Viewer.
      A selected drawable exports to ODR while retaining references to shared textures. Generated files verified
      that the exported geometry can be imported as WDR. Particle simulation and retail verification remain.
- [~] Max Payne 3 PC WBN and WBD open in the read-only collision viewer. Generated nested RPF4 files verified
      compound bounds, triangle and capsule display, shape isolation, numeric material IDs, and dictionary
      names. The inspector resolves surface names from the installed material table and falls back to numeric IDs.
      A malformed dictionary entry leaves valid members available. Loose type-0x28 files select Max Payne 3.
      Retail verification and editing remain.
- [~] Max Payne 3 PC WBN and WBD export to Version 40 20 OBN and OBD from browser and Search Save content. The output
      follows the dormant `Formats.MP3Collisions.Export` workers in OpenIV 4.1: fields in Physics4 offset order, OpenIV's
      number format, ASCII text, and one OBN per dictionary member in a sidecar folder. Like OpenIV, it keeps only each
      material's index, writes capsule dimensions twice, and has no import. OpenIV registers these workers but never
      offers the export for Max Payne 3 collisions. Generated files verified composites, primitives, mesh, BVH and curved
      bounds, and dictionaries. Retail verification and live OpenIV comparison remain.
- [~] RDR2 version-47 static collision viewer for archived and loose YBN files. This OpenSix extension reuses the collision
      inspector and camera controls.
- [~] GTA V Legacy YPT viewer with selectable embedded models, resolved names, and read-only embedded texture previews.
      Verified 1,240 stock files and 990 model entries. Xbox 360 XPT and YPT open the stored drawable LODs and shared
      textures, with PNG and DDS export. Generated loose and archived files verified geometry, texture-only dictionaries,
      and recovery from malformed members. Loose XPT and Xbox YPT select Xbox 360 on startup and open from the File
      menu's Particle viewer. Max Payne 3 WPFL displays embedded models and shared textures, with a texture viewer for
      dictionaries that contain only textures. Generated nested RPF4 files verified model selection, hash names, and
      malformed-member handling. Loose WPFL selects Max Payne 3 on startup and opens from the File menu.
      Retail Xbox and Max Payne 3 files and particle simulation remain.
- [~] GTA V AWC playback and WAV export for PCM banks and IMA ADPCM banks and streams. The imported AWC key enables
      encrypted bank chunks, encrypted stream blocks, and whole-file encrypted containers.
      The player remembers play on open, automatic next track, sort by name or duration, sort direction, and track hash display.
      Track names use the container name and known channel suffixes where they match. Opening from search also uses resolved
      search names. Import GTA V keys also accepts the user's own OpenIV.exe (4.1 build 1502) and imports its GTA V track
      name list (187,361 names), which then names tracks in the player as OpenIV does. Enhanced codec 7 plays MPEG Layer III banks and multichannel streams, including MPEG-1 frame overlap,
      and exports decoded WAV. Two stock radio tracks with overlap matched FFmpeg within one PCM unit. One earlier song fixture
      showed a brief difference between decoders at the opening. Broader name coverage and older overlap layouts remain.
- [~] GTA V console AWC banks open in the audio player. Generated PS3, Xbox 360, and PS4 RPF7 files and a loose
      big-endian bank verified preview, PCM and IMA ADPCM playback, and WAV export. PS3 and Xbox 360 banks use
      unframed IMA ADPCM, while PS4 retains its framed layout. PS3 and Xbox 360 V0 IMA ADPCM streams play and
      export individual channels and the combined mix without FFmpeg. With an FFmpeg build that
      supports XMA2 on PATH, Xbox 360 mono XMA bank tracks play and export to WAV. Without a decoder they show metadata.
      WAV export from the Search-opened player matched all 7,680 reference samples. Unencrypted Xbox 360 V0 XMA streams
      now play and export individual channels or combined stereo. Generated archive and loose-file checks matched
      13,680 reference samples across two channels, including overlap removal and channel order. Encrypted audio,
      other big-endian stream codecs, and retail verification remain.
- [~] GTA IV and EFLC PCM and IMA ADPCM bank and stream reading, with the audio player, WAV export, original file
      extraction, and track search across loose audio and nested RPF3 archives. Track names can use the local OpenIV
      dictionary. Save Content from the browser and global search exports each track as WAV, verified in generated RPF2
      and nested RPF3 archives. Retail audio and audio editing remain.
- [~] Max Payne 3 PC AWC viewer for supported unencrypted audio. Verified normal Open and WAV sample output for a
      generated PCM bank as a loose file and inside RPF4. Verified global search and Open with OpenIV's track name
      dictionary and a generated nested RPF4 archive. Retail audio verification remains.
- [~] RDR2 AWC playback and WAV export through the same player. Stock PCM, IMA ADPCM and Vorbis banks and streams were verified.
      Browser and Search resolve imported names, and the player supports seeking and six-channel WAV export. The stock piano
      bank's 23 MIDI sequences export byte-for-byte. Rendering MIDI with the game's instruments remains.
- [x] Audio Player Export all writes bank WAV and MIDI tracks in one batch. Streams offer multichannel WAV, separate channel
      WAVs, stereo and mono. Exports keep existing files when names collide. Verified stock Legacy and RDR2 banks.
- [x] Audio Player Previous and Next follow the playable tracks in the displayed order. Volume and mute persist across tracks
      and player windows. Verified navigation, automatic advance, and saved settings on stock GTA V Legacy audio.
- [~] The Text Viewer opens in read-only mode. Edit opens the Text Editor and saves back into archives in Edit mode,
      preserving encoding, BOM and line endings. XML syntax checks are available.
      GTA V meta files include PSO, YMT, YMAP, YTYP and YMF. The editor shows supported assets as XML and saves them
      back as binary. GTA V RBF is read-only. Tools > Learn names resolves identifiers from the installed game files.
      GXT2 tables show as OpenIV does, "label = text" with a blank line between and sorted by label, and save back
      from that text. Labels come from OpenIV's GTA V TextKeys list once imported (Import GTA V keys accepts
      OpenIV.exe) and from learned names; OpenIV names some further labels from a source not yet identified.
      Values with line breaks stay read-only. GTA V nametables have a read-only list, preview, hex view
      and text export. The editor highlights XML, JSON, INI, and SCO disassembly with the active color theme.
      The context menu supports duplicate and remove current line, uppercase and lowercase selection, undo, and redo.
      Ctrl+D duplicates the current line. Verified an RPF7 save preserving a UTF-8 BOM and mixed CRLF, LF, and CR delimiters.
      F11 toggles full screen and restores the previous window bounds.
- [~] GTA IV, EFLC and Max Payne 3 WPL preview, read-only viewing, OPL export from the browser or global search,
      and OPL batch import into a folder or editable archive. Verified both PC placement versions using generated archives.
      Retail placement verification remains.
- [~] Max Payne 3 RBF0 CUT files open as XML with the original bytes available in Hex. Edit saves supported value
      changes with their original binary types. Save content exports `.cut.xml`, and openFormats batch import can rebuild
      supported structures from that XML. Generated loose and nested RPF4 files verified startup, editing, export, import,
      and preservation of the original file when conversion or writing fails. Retail verification remains.
- [x] RDR2 YLDB preview, text viewer and UTF-8 TXT export through Save content, using known text labels
      from the local OpenIV name list when available. The view leaves a blank line after each entry as OpenIV's does.
      Edit opens a loose table in the text editor and saves it back as a rebuilt table. Names appear only where they
      hash back to their label.
- [~] RDR2 PSO6, RSC8 metadata and RBF0 preview and XML export for YMT, YMF, YAS, YCH, YMAP and YTYP.
      Raw export writes segments for RSC8 and preserves the original binary for other metadata. Unknown names appear
      as hashes. Browser export works on archive entries and loose files. Three stock files reproduced the archived
      XML output and expected raw bytes when exported loose. The viewer switches between read-only XML and the
      original binary in Hex mode, and Save As exports the active view. The metadata reader was checked on 882 stock files.
- [~] GTA IV, EFLC and Max Payne 3 GXT viewers support table switching, filtering, label resolution and text export.
      Browser, Search and openFormats commands convert GXT and OXT. Generated RPF4 archives verified exact 8-bit and
      16-bit Max Payne 3 round trips and labels from a local OpenIV installation. Retail GXT verification remains.
- [~] GTA IV and EFLC scripts (SCO) open in OpenIV's SCO Viewer from loose files and IMG3 archives, in plain, AES-encrypted
      and AES/zlib containers. High Level Code is OpenSix's own decompiler: it rebuilds if/else, while and switch from
      the control flow graph, expressions from the stack, native and script calls, locals, statics (l_U) and globals (g_U),
      and names and types variables as OpenIV does (main, sub_N, iVar3, fParam0, Result). Patterns it cannot express stay
      as inline ASM comments. Control Flow ASM code groups the instructions into functions and if/while/switch blocks.
      ASM code lists decimal addresses with OpenIV's opcode filter, jump to address, << Back, copy line and colors. Both
      code tabs have a function list (Hide list), folding, and Save as text or HTML. View as Text keeps the plain
      disassembly. Verified on generated scripts. Retail script verification, OpenIV's pattern-named helper functions,
      and the full native catalog remain.
- [x] **(new)** GTA V `.ysc` scripts open as decompiled code, read-only with C-like highlighting, through the user's own
      copy of njames93's GTA V Script Decompiler. OpenSix does not include that tool; it runs the configured copy on the
      script and shows the file the tool writes, unchanged. Open, Edit > Decompile script and the file context menu start it
      without blocking the window, with Cancel and a five-minute limit. Tools > Options > Tools takes the tool's folder or
      executable and finds a copy in the usual places otherwise; without one the command says how to set it up. An option
      makes Save content write `.ysc` scripts as `.c` code; Save raw content and Extract stay byte-exact. Seven stock GTA V
      Legacy scripts (664 bytes to freemode.ysc's 3.4 MB) gave SHA-256-identical output to the tool's own command line.
      RDR 2 scripts are not offered, since the tool switches to RDR 2 only through its own settings.
- [~] GTA IV and EFLC Placement Search matches exact model names or hashes in loose and archived WPL instances and parked
      cars. The window shows XYZ coordinates, a selectable XY plot over the available `radar.img` tiles, loose IDE definitions,
      and source-file links. Preview 3D shows the selected drawable at its recorded world position and rotation over available
      radar tiles. A result selector switches positions in the same preview and reveals the selected loose or archived WPL.
      Open definition jumps to the exact IDE line in the Text Viewer. The preview prioritizes the matching IDE's WTD and
      TXDP parent dictionaries. Generated fixtures verified the displayed textures with conflicting sibling WTDs,
      alongside parked-car WFT placement in both games. Other matches use the same model at each placement's transform within
      201 units of the camera and switch to markers farther away. Full scene and terrain rendering and retail verification remain.
- [x] Hash generator tool with remembered algorithm, output format and generate-on-typing preference
- [~] The hex viewer supports 64-bit byte offsets, hex and UTF-8 search, byte selection, clipboard commands,
      fullscreen, and full text dumps. Verified Go to offset above 4 GiB on a sparse file and navigation to the end of
      a 114 MB stock RPF8 resource.

## openFormats

- [x] GXT2 ↔ OXT text-table import and export for loose GTA V files and archives, with GUI and CLI entry points.
- [~] RDR2 YLDB ↔ Version 5 40 OXT, the format of OpenIV's unregistered RDR3 text workers, through Import openFormats,
      Import OXT, Export YLDB as OXT, the text editor, and `opensix yldb`. Rebuilt tables follow the stock layout and
      use the installation's Oodle library. All 55,237 stock tables round-tripped with identical entries,
      and 10,371 rebuilt byte for byte. Desktop verification remains.
- [~] GTA IV and EFLC GXT ↔ Version 4 OXT, with named and hashed labels, single and multiple tables, 8-bit text and
      UTF-16 text, and the Russian game font encoding. Verified through Save Content and import in generated IMG3 and RPF2
      archives. Retail interoperability remains.
- [~] Legacy GTA V YTD ↔ OTD for Regular textures, with OTX and DDS, PNG, BMP, or JPEG images in the desktop app.
      The portable CLI supports DDS bundles. Additional texture types and games remain.
- [~] GTA IV and EFLC WTD ↔ OTD for supported regular textures. Save content uses the openFormats image and texture
      placement preferences. Verified generated IMG3 round trips with DDS and PNG sidecars. Retail interoperability remains.
- [~] Max Payne 3 PC Save content exports regular WTD textures to Version 11 20 OTD and OTX, with the chosen image format
      and sidecar location. Batch import rebuilds supported native WTDs. Verified PNG export and DDS round-trips through
      generated RPF4 archives. Other texture types and retail interoperability remain.
- [~] Max Payne 3 PC WDR and WDD resources convert to Version 11 20 ODR and ODD with Version 11 21 mesh sidecars.
      Browser and Search Save content and desktop batch import support the default shader layouts with external
      textures, static colors and UVs, and the stored LOD bounds and distances. Packed and 64-byte aligned vertex
      declarations preserve their stored components. ODD exports each member as a separate ODR and preserves named
      and numeric dictionary keys on import. Generated nested RPF4 archives verified editing an aligned child while
      keeping the other child and LOD intact. Supported packed skinned meshes round-trip weights, bone indices,
      and Version 11 21 skeleton sidecars. Generated nested RPF4 files verified reopening a skinned vertex edit and
      an unchanged dictionary round trip. Embedded texture references export to OTX within the bundle. Regular textures
      follow the selected openFormats image format. Cubemaps and volumes use DDS. Desktop checks verified DDS and PNG
      export, byte-identical reimport, and reopening textured models from nested RPF4. Unreferenced dictionary textures,
      protected meshes, advanced skeleton data, other shaders and declarations, and retail validation remain.
- [~] GTA IV and EFLC WDR ↔ ODR and WDD ↔ ODD use Version 110 12 descriptors with mesh, texture, and skeleton sidecars.
      Supports PC declarations `0x59` and `0x5F`, including common four-influence skinning, with `gta_default`,
      `gta_alpha`, `gta_decal`, and `null` shaders. Verified static import and rendering in generated IMG3 and RPF2,
      and tested skeleton and skinning round-trips. Editable `.light` sidecars preserve each drawable's lights.
      Generated IMG3 and RPF2 files verified color and range edits and byte preservation for untouched lights.
      Protected meshes, additional declarations and shaders, and retail interoperability remain.
- [~] GTA IV and EFLC WAD ↔ Version 1 2 OAD uses Version 8 2 ONIM sidecars for supported animation tracks.
      Verified browser and global search export from IMG3 and desktop import into generated RPF2 and IMG3 archives.
      Audio and facial event tracks retain their 32-bit hashes, and can use names from local OpenIV data. Desktop
      round-trips preserved those hashes and full-range unsigned action flags in both archive formats.
      Retail interoperability remains.
- [~] GTA V Legacy PCM and IMA ADPCM AWC banks and IMA ADPCM streams ↔ Version 1 11 OAC with WAV sidecars.
      Save Content and the audio viewer export supported animation and event metadata. Desktop batch import rebuilds the
      bank or stream and its seek table. Verified stock PCM with exact samples and verified ADPCM banks and streams
      with exact decoded export and lossy native-style re-encoding on import. Native MIDI tracks use raw `.midi` sidecars.
      Stock ambient and vehicle banks round-trip their extended descriptors `0x2B`, `0x5A`, and `0xD9` byte-for-byte.
      Native-style PCM reimport regenerates cached peaks and preserves the original samples. MIDI verification uses a generated bank.
      Additional codecs and game profiles remain.
- [~] Max Payne 3 PC PCM and unframed IMA ADPCM banks and V0 ADPCM streams ↔ Version 1 2 OAC. Supported bank
      metadata includes WAN animation sidecars, events, and the native marker. Verified browser, search, and player export
      and desktop batch import using generated RPF4 archives. Retail verification remains.
- [~] GTA IV and EFLC WNV ↔ Version 1 1 ONV preserves the mesh, portals, and sector tree. Import rebuilds the derived
      polygon centers and bounds. Verified Save Content, import, and opening in the spatial viewer from generated archives.
      Retail files and live OpenIV interoperability remain to verify.
- [~] GTA IV and EFLC WBN and WBD ↔ Version 32 11 OBN and OBD. Browser and search export primitives, composites,
      mesh geometry, and BVH bounds. Desktop import rebuilds supported primitives and regular meshes with material IDs
      and child transforms. BVH import rebuilds quantized acceleration trees and preserves mesh adjacency. Verified in
      generated RPF2 and IMG3 archives, including independent tree traversal and subtree coverage. Curved geometry
      preserves edge data, and the inspector shows the base mesh, its materials, and the edge count. Generated archives
      verified editing a curved edge and reimporting it. Curve tessellation and retail verification remain.
- [~] Legacy GTA V YDR ↔ ODR and YDD ↔ ODD for triangle meshes with `cpv_only.sps`, `default.sps`,
      `normal.sps`, `normal_spec.sps`, `spec.sps`, and 16 variants in those shader families, including alpha, decal,
      and cutout presets, plus 41 presets used by stock skinned and skeleton drawables, such as the `ped*`,
      `weapon_*`, `normal_spec_*`, emissive, minimap and radar presets. Supports multiple models, geometries and LODs,
      optional protected imports, and every vertex declaration with the standard component types that uses
      position, blend weights and indices, normal, two colors, two UV sets and a tangent. Skeletons export to
      Version 165 30 `.skel` sidecars and joint limits to `.joints` sidecars. Models can follow a bone or be skinned,
      with blend weights, bone indices and compact bone mappings. Import regenerates the bone map, child and parent
      tables, transforms and CRCs. Dictionaries share one skeleton when every member has the same one. Shader
      samplers support external references, null values, and embedded OTX textures with DDS, PNG, BMP, or JPEG
      sidecars in the desktop app. The portable CLI supports DDS bundles. 2,850 stock `x64e` and `x64v` YDR and
      YDD files with skeletons or skinned meshes were checked: all 1,822 skeletons were read, and 2,725 files
      exported and imported with identical bones, skeleton CRCs and tables, bone mappings, vertices and indices.
      The regenerated bone matrices were within 3e-6 of the stock values. Drawable lights export to Version
      165 30 `.light` sidecars and embedded collision bounds to Version 43 31 `.bound` sidecars, referenced by
      the `Light` and `Bound` lines. Import computes each bound's volume and inertia factor with OpenIV's
      formulas, including its box formula for cylinders. All 85 stock `x64e` and `x64v` drawables with bounds,
      which are all weapons, exported and imported with identical bound text, headers, child matrices, extents
      and flags, skeletons and geometry. The recomputed volumes and inertia factors differ from the stock values
      by a few units in the last place. No `x64e` or `x64v` drawable has lights. Across the other Legacy archives,
      5,064 of 8,228 drawables with lights or bounds converted, with 8,154 lights byte for byte identical. The
      rest use unsupported shaders. Geometry vertices take OpenIV's quantization step, so they move by up to 0.6 mm.
      Geometry inertia, OpenIV's BVH layout, unreferenced embedded textures, other shaders and declarations, YFT
      drawables, and live OpenIV interoperability remain.
- [~] Batch import stages GTA V OXT, OTD, OVR, and supported ODR, ODD, OBN, and OBD files for a folder or RPF7.
      GTA V Legacy also imports supported OAC audio banks.
      GTA IV, EFLC and Max Payne 3 import supported OPL and their respective OTD files into folders and editable archives.
      GTA IV and EFLC also support OXT, ONV, and supported ODR, ODD, OFT, OAD, OBN, and OBD bundles.
      Failed files are reported together. Drawable bundles can resolve shared sidecars within a selected containing folder.
- [~] GTA V Legacy v43 YBN and YBD convert to and from OBN and OBD in the desktop and CLI workflows.
      The v42 composite and BVH dictionaries also export to OBD and rebuild as v43. Browser Save Content, batch import, and
      the collision viewer verified both retail v42 dictionaries. Export writes OpenIV's `Version 43 31` header, which
      OpenIV's reader requires, and import also accepts the `Version 43 32` header from earlier OpenSix builds. Import
      uses OpenIV's geometry quantization step and computes the volume and inertia factor of primitive and composite
      bounds. Plane bounds import from OBN and OBD with their material, as `phBoundPlaneImportWorker` reads them, and
      reimport unchanged. Empty tables written without braces, as OpenIV writes them, also import. Tests cover a plane
      in a composite written in OpenIV's grammar. No stock plane was found to verify against. Geometry inertia,
      additional v40 layouts, and live OpenIV import verification remain.
- [~] GTA V YVR vehicle recordings convert to and from Version 1 30 OVR in the desktop and CLI workflows. Browser and
      search Save Content export Legacy and Enhanced files, and batch import rebuilds them. Export reproduces OpenIV's
      24-bit x87 number formatting and matched six OpenIV 4.1 exports byte for byte. All 15,063 stock Legacy and
      Enhanced recordings parse and rebuild byte for byte. Import rounds to the nearest step rather than
      OpenIV's floor, so velocities, axes, steering and pedals survive a round trip; positions keep seven digits.
      Live OpenIV import comparison remains.
- [ ] Broader openFormats support for fragment physics, animation event tracks, audio containers, and other game profiles.
- [~] OpenFormats validation and failed imports use OpenIV's validator window ("openFormats validator - OpenSix"): a navy
      heading (openFormats import report or openFormats validator), "Some files not imported, more information below.",
      then each error after a blank line, and Close. Errors are worded with OpenIV's messages: `file(Line n): message`,
      `Fatal error: File "..." not found.`, `file(Line n): Property "..." not found.`. The line comes from each importer's
      own message ("Line 4.", "ONV line 4:", "on OXT line 4", XML positions), so importers report errors unchanged.
      Tools > openFormats > Validate openFormats files checks every format the batch import supports for the current
      game (OXT, OTD, ODR/ODD, OBN/OBD, OAC, OVR, OPL, ONV, OFT, OAD and the cutscene XML) by running the import
      conversion into a temporary folder; Validate OXT and Validate OTD report there too, with entry and texture counts.

## Application

- [~] Options window (F4) with General, Game, "mods" folder and Tools pages.
  - [x] General includes default installation, startup picker and work mode, file associations, default texture export format,
        session restore, archive filter clearing, exit and delete confirmation, recycle bin and reopen-after-rebuild.
  - [x] General also has the extended item menu, alternate folder drop, launch preferences and optional update checks.
  - [x] File associations list supported games and separate packages, archives, and resources across all 17 interface locales.
  - [x] Game shows the active installation and switches to another validated GTA V, GTA IV, EFLC, Max Payne 3 or RDR2 folder.
        After a change it shows OpenIV's "Current directory:" with the folder in use until Options closes (build 1502's
        form keeps the caption but no longer places it).
  - [x] The "mods" folder page controls outside-mods warnings and editing restrictions.
  - [x] Tools has Light/Dark appearance, package install confirmation, viewport background, antialiasing, QWERTY/AZERTY camera layout,
        OpenSix editor color schemes and mono/stereo/multichannel playback for supported AWC streams. As in OpenIV, the
        surround sound note shows under the playback list while multichannel playback is chosen.
        The dark appearance covers every window: viewers, side panes, help overlays, the ASI Manager, Options and dialogs
        use theme colors whose light values are OpenIV's, so the light appearance is unchanged. `-appearance:dark|light`
        shows one run in that appearance without saving it.
  - [~] The openFormats page sets an image format for OTD textures and embedded drawable textures, independently of the
        general texture export format. OTD sidecars can be saved beside the descriptor or in a subfolder.
        Its protected-mesh default seeds the per-batch checkbox for GTA V Legacy ODR and ODD imports.
        Build 1502 hides its shader description action.
  - [~] The Languages page switches the main menus, browser context menus, navigation, toolbar, file-column headers,
        game picker, Options, file association controls, and the shared text and hex viewer across all 17 interface locales.
        File type descriptions, other viewers, and some tool messages still need localization. The translation contributor
        action needs a published OpenSix contributor destination.
- [~] Text and hex views remember normal, PCRE2 regular expression, and wildcard search, whole-document or captured-selection
      scope, incremental search, case, whole words, wraparound, and match highlighting. Find All places carets at match ends
      for grouped edits and undo. In the text view, Ctrl-click adds a caret and Ctrl+Shift-click adds carets across rows at the
      previous caret's column. Navigation, Shift selection, clipboard commands, and grouped editing work across the carets.
      Go to Line supports absolute and relative lines. The text view remembers word wrap and visible whitespace. Differences
      between PCRE versions and multi-caret virtual space remain.
- [x] Embedded original catalogs supply the localized interface resources, with English fallback.
- [x] Errors nothing else handles open OpenIV's application error window (TErrorWindow, 700 by 540, blue): ":(",
      "OpenSix ran into a problem that it couldn't handle, and now it needs to restart.", the time, type and message,
      report links to the project's site, forum and bug page when the build has them, and Additional tools (Copy error
      information, which copies the details with the stack trace, and Record steps to reproduce a problem). As in OpenIV,
      the window is modeless and closing it closes OpenSix (saving the session, without the exit confirmation), since
      the error may have left the application in an unknown state. Errors on other threads, which end the process, show
      the window modally first; unobserved task errors are reported like UI errors. Debug builds accept
      `-debug.crash:ui`, `-debug.crash:thread` and `-debug.crash:task` to open it.
- [~] Command line supports the startup picker override and game IDs `Five`, `FiveEnhanced`, `IV`, `EFLC`, `Payne` and `RDR3`,
      paths to supported files and folders, and `/search:<text>`. `-core:<file>` loads the OpenIV XML profile's game paths,
      supported preferences, and saved archive session. OpenSix stores changes in a separate local profile for each XML file.
      Browser layout and ordering, archive session and filter, and supported editor and viewer preferences follow the
      selected game and platform. Language, appearance and other global preferences are shared within the profile.
      Global Search and the package installer import the saved search area and window size for the selected game and platform.
      Search scope changes and resized installer windows persist in the local profile. Verified across GTA V, GTA IV and EFLC,
      including matching entries in separate base-game and mods archives.
      The GTA IV and EFLC animation viewer imports viewport preferences and the registered actor type and name or IMG3 entry index.
      Named OpenIV text editor color schemes select the corresponding OpenSix palettes.
      Verified switching between GTA IV and EFLC, restarting with a different game, and migrating an existing local profile.
      `-config.installed:false` opens language and game setup. With `-core.game:Five`, native platform IDs `cell`, `xenon`,
      and `orbis` select the matching console. A requested game with no available installation opens its folder setup.
      Additional legacy preference values remain.
- [x] Releases check for updates at startup and from Help. A copy installed with the setup downloads the new setup, checks
      its signature, size and hash, installs it and opens again; a copy from the zip opens the release page. Options turns
      the startup check off, or installs updates without asking.

### GTA VI (Xbox Series)

The game picker lists Grand Theft Auto VI after Grand Theft Auto V, with one platform, Xbox Series. A folder copied
from the console is recognized by its `MicrosoftGame.Config` (display name "Grand Theft Auto VI" or the executable
`game_scarlett_master.exe`); `-core.game:Six` selects it, and the status bar shows "Grand Theft Auto VI" and "Xbox
Series". The game can't be run from OpenSix.

- [x] RPF9 archives open as read-only folders in the tree and file list, including nested archives, which share the
      file stream of the archive that holds them; levels.rpf (76 GB) lists its 2,078 entries without being read.
      The reader (`OpenSix.Core.Archives.Rpf9`) is based on forge9 by nineforge0 (MIT): the table after the 64-byte
      header is decrypted with a 13-round T-table cipher in CBC mode, trying each of the nine key schedules until one
      gives a valid table of file records (offset, stored size, size). Payloads are plain or chains of zlib streams.
- [x] Most nested archives list their files as 20-byte **resource records** (column `4B1B2D23FB0A18BA`) instead of, or
      besides, 24-byte file records: the resource's two page-flag words, whose sizes with the low four bits cleared add
      up to the inflated size (as in RDR2's RPF8), then the stored size / 16, the offset / 16 and a kind. A resource's
      data is 16 zero bytes followed by its zlib chain. Records are found where the column descriptions place them:
      after the descriptions comes an index list (each entry's row in every column kept in the table, a byte each under
      255 entries, otherwise 16 bits), then the column data at the next 8-byte boundary. Mixed tables number the file
      records first, then the resource records, in the order of the name column. `Rpf9Entry.IsResource` and
      `ResourceFlags` expose them.
- [x] A resource record's kind is RAGE's resource type ID (numbered as in RDR2's RPF8), so resources are named by type
      instead of `.bin`, with the game's own names: the executable's two type tables (0x1462FCD30 for IDs 0 to 18,
      0x14618D9E0 for 64 to 115), read by the engine with platform 0, give `z` where GTA V and RDR2 have `y` (`.zdr`,
      `.zft`, `.zdd`, `.ztd`, `.zbn`, `.zmt`, `.zcd`, `.zmap`, `.ztyp`, `.zpt`, `.znv`, `.zfd`, ...) and name the types
      new in GTA VI (`.zbdr` batch drawables, the most common with 250k, `.zbft`, `.zbdd`, `.zsm`, `.zascd`, `.zldbmt`,
      `.zkit`, `.zscript` compiled scripts, ...). The IDs agree with every resolved name checked (clip dictionaries under
      `ambient@scenarios@...` are 67, `*_metadata` archetypes 74, `ocean_control_maps` textures 5, `core` particles 72,
      `bicycle`/`player` frame filters 86, `*_batchlod` batch drawables 15). The browser describes a `z` type as its `y`
      counterpart (`.zdr` is a drawable object). Many now open in their own viewers (textures, models,
      audio, clip dictionaries); the rest open as hex.
- [x] The tables hold each entry's path only as a hash (MurmurHash3 x64 128-bit, first half, seed 0, of the lower-case
      forward-slash path from the mount root, such as `data/levels/americas/weather.xml`). OpenSix resolves the real
      paths from the user's own install and shows them in the tree and file list; entries whose hash is not resolved
      keep the forge9 name, by payload offset and a type recognized from the content (`0000b000.xml`, `00690000.rpf`,
      `.psin`, `.bk2`, `.awc`, `.txt`, otherwise `.bin`). XML and text entries open in the text viewer; others as hex.
- [x] The path list is built in the background from the install itself: every string that could be a path in the
      executable, the loose files and the archive entries (meta, text and other small files) is hashed as written, from
      each of its folders down, without its extension, in the folders already found, and with its numbers counted
      through (map tiles and numbered parts). Found entries show real names; the rest keep the offset name. The list is
      kept in `%LOCALAPPDATA%\OpenSix\Names\gta6-paths.txt` and rebuilt only when its format version changes. Nothing is
      shipped — the names come from the user's data. On the Xbox master dump this resolves 73% of the top-level entries
      (levels.rpf 97%, movies.rpf 100%, anim.rpf 89%, navmeshes 97%), the exceptions being audio and script packs whose
      names are not spelled out anywhere readable.
- [x] **GTA VI name lists build themselves in the background.** When a GTA VI install is selected (or OpenSix starts
      with one), every list OpenSix generates that is missing or out of date is built in one background job while the
      browser stays usable: the script VM's built-in methods from `game_scarlett_master.exe` (under a second), the archive
      paths (the build above, keeping the paths already found; about ten minutes for the whole install) and the bone
      names from the game's skeletons (about ten seconds). A blue banner above the file list says it is running, with
      Cancel and Hide; the status bar shows how far it got and ends with the counts. Lists that are current are not
      built again. **Tools > Rebuild GTA VI name lists** starts the same job for every list. All of these names are built
      from the user's own game files and saved in the Names folder; OpenSix ships none.
- [x] Local builds only: setting `OpenSixEmbedNames` to `true` in the git-ignored `src/OpenSix.Core/OpenSix.local.props`
      (see `src/OpenSix.Core/EmbeddedNames.targets`) embeds the user's own lists from `%LOCALAPPDATA%\OpenSix\Names`
      (those that exist, gzipped) in OpenSix.Core. A list is then read from the user's file first, then the embedded
      copy, then none. Public and CI builds never set the switch and embed nothing.
- [x] Resources name each other: models, fragments, clips and the like hold the names of the entries they use in their
      system section (the first of a resource's two sections; the graphics section after it is not inflated). After the
      tables are read, the system sections of the resource types that do (`zdr`, `zft`, `zdd`, `ztd`, `zcd`, `zpm`,
      `zpmd`, `zpt`, `zad`, `zas`, `zmmd`, `zldbmt`; sampled, the others name nothing) are searched in parallel and each
      string is tried at once against the table hashes. This takes the list from 13,728 to 340,426 paths and the named
      entries from about 20,000 to about 500,000 of 1.24 million: 166,387 of 166,938 drawables, 55,217 of 55,488
      fragments, 61,113 of 62,384 clip dictionaries, all 25,608 `zad` and 22,438 of 22,440 `zbft`, 127,859 of 250,434
      batch drawables. Map placements (`zmap`), collisions, navmeshes and most GTA VI-only types stay unnamed: nothing
      readable spells their paths. The build takes about 6.5 minutes on the dump, as before; strings are not kept, so
      it does not hold the millions of bone, shader and material names the resources also carry.
- [x] **Names as archives open.** Each archive is also named on its own the moment it is listed, in the background:
      the strings in the executable and loose files (read once), in its own meta, text and naming resources, then every
      file and folder name the list knows (models, bounds and clips are named after one another across archives) in
      its folders and with its entries' extensions, and the numbers in the names found counted through. Found names
      appear in place (the tree stays where it is, and a nested archive that gets its real name keeps its place in the
      browser) and are saved for next time. A map archive whose 2,648 names were removed from the list got 2,646 back in
      2.8 s; without any saved list, `data.rpf` gets 288 names in 2.5 s. The whole-install build still runs once, in
      the background, while the saved list is marked partial; once it has finished, a later start uses the list at once.
      The archive opened last is named first (one being named is put back), the install's strings are read in the
      background from the start and an archive opened before they are ready is named without them at once and again
      later, and nested archives open below a renamed one stay open: opening `dn_interiors.rpf` with its 2,453 names
      removed showed 2,321 of them 1.6 s after it was listed. The file list now virtualizes its groups, so an archive of
      thousands of entries no longer holds the window while every row is laid out.
- [x] Navmesh tiles are named by their map grid cell, as in GTA V (`navmesh[x][y]`, shared by a tile's `.znv` and
      `.zsp`); nothing spells most of them, so the name build and the per-archive namer try every cell. On the dump this
      names 48,960 navmesh entries (navmeshes.rpf from 0.1% to 75.7% named).
- [x] Each entry's path hash is taken from the name column's row that the table's index list gives it, as the crypt rows
      are, not by record order: in an archive of resources and one plain file (every vehicle archive), the file's name
      comes after the resources', and reading in order had given every model the next one's name (`jubilee.zft` held
      `emerus`). Paths are hashed without their extension, so a nested archive and the `.psin` manifest beside it share one.
- [x] Extract, Save raw content and drag-out stream entries and nested archives; large compressed entries inflate to a
      temporary file. A nested archive extracted from the browser matched its stored bytes.
- [x] **Encrypted payloads.** What looked like a second, unidentified codec (149 of common.rpf's 418 entries, all
      compiled scripts, `data/settings`, `data/gameconfig`) is the usual zlib chain with parts of it encrypted. The table
      names them: the crypt column (`FB89A758A3306028`) has a 64-byte row for each encrypted entry, found through the
      index list after the column descriptions, holding a key ID (`0x10000029` to `0x10000030`), the algorithm (17,
      counter mode), a 16-byte IV, and the encrypted ranges (the first `head` bytes, then `enc_len` of every
      `enc_len + clear_len`, and the last `tail` bytes, counted from the payload start, after a resource's 16 zero
      bytes). The cipher is a second 13-round T-table cipher with its own tables (executable 0x146040F30) and eight
      keys (0x1466F0560, magic `5D CE 18 27`), run in big-endian CTR mode over the IV plus the block number; reading an
      entry decrypts those ranges on the fly (`Rpf9PayloadCipher`, `Rpf9PayloadEncryption`). Found by tracing the
      game's decrypting read (sub_141331470, block function sub_1456437C0).
- [x] A chain chunk that is not zlib was stored uncompressed: 64 KB of the output, or the rest (textures.rpf's entry at
      0xB6CA000 is five zlib chunks, then 638,284 such bytes). Older tables (version 4) store some files as one raw
      DEFLATE stream, marked by record flag 0x100 (0x10B; data.rpf's nested UI archive holds 156). Newer tables
      (version 7) put a hash table before the column descriptions and have columns of 80-byte records; the descriptions
      are found wherever they are.
- [x] In a sweep of all 22 top-level archives and their nested archives (1.25 million entries) every entry reads: of the
      1,398 encrypted entries (745 of them compiled scripts, `zscript`), all 1,397 checked (all but one over 16 MB)
      decrypt and inflate to exactly their declared size, and no entry is left in an unknown form.
- [x] All 22 top-level archives and every nested archive open. OpenSix once read only file records and took the
      tables that hold resource records for ones no key decrypts (thought to be keyed per archive); they decrypt with
      the nine schedules. In a sweep of all 22 top-level archives every one of the 4,351 nested archives decrypts
      (before: about 520, the rest salvaged), listing 1,248,505 entries, 1,153,559 of them resources; the smallest
      resource of each archive inflates to exactly its declared size, except 50 (of 4,074) that use the unidentified
      codec above.
      A table that still matches no schedule is **salvaged** as a fallback: the data region is scanned for the chains
      of zlib streams the game stores files as, each listed by its offset (`Rpf9Archive.IsSalvaged`, labelled
      "Encrypted (table, not decrypted – recovered files)"). No archive in the dump needs it.
- [x] **Movies play.** GTA VI's `.bk2` videos are Bink 2 revision `KB2n`, newer than the PC Bink libraries other
      Rockstar games ship, which reject them. The game folder holds the Xbox build of the library, `Bink2Scarlett.dll`:
      an ordinary x64 DLL importing standard Windows API sets, XAudio2 and the Xbox GDK's `xmem.dll`. OpenSix supplies
      a 2 KB stand-in for `xmem.dll` (`XMemAlloc`/`XMemFree` over `VirtualAlloc`; source in
      `src/OpenSix.Core/Media/Native/xmem.c`) and plays the movies with the user's own library (`Bink2Video`): frames are
      decoded in order (skipped frames still decoded, as each depends on the one before; seeks back or far ahead use the
      library's seek) into the shared transport bar's player window, and the first sound track plays through XAudio2
      while the video runs forward at normal speed. 1080p decodes at about 10 ms a frame.
- [x] **Textures.** Texture dictionaries (`.ztd`, resource type 5) open in the texture viewer, read-only
      (`Gta6TextureDictionary`). The dictionary is laid out as RDR2's, each texture a 0x70-byte block (+0x08 stored
      elements, +0x0C element size, +0x18 pixels, +0x30 name, +0x38 width, +0x3A height, +0x3C depth, +0x3E dimension,
      +0x3F DXGI format, +0x40 swizzle mode, +0x42 mips). The pixels are in the Xbox GPU's tiled layout: AMD's 4 KB
      standard swizzle (mode 5; GFX10 SW_4KB_S, SW_4KB_S3 for volumes), with the smallest mips packed in a tail block
      and the mips in reverse order. OpenSix undoes it into linear mips; arrays, cube maps and volumes read (a volume's
      tail mips not yet). All 1,365 dictionaries of textures.rpf load, matching the reference decoder byte for byte; the
      few textures in formats the viewer does not decode (half floats, signed BC4/BC5) are listed as issues.
- [x] **Audio.** GTA VI's `.awc` banks and streams play in the audio viewer (`Gta6Awc`). The container is RAGE's ADAT
      AWC with RDR2's 32-byte format chunk and 24-byte stream block rows, plus two new header blocks (flag 0x40, a split
      offset; 0x20, a tag and a second hash per entry). Nearly all audio (99.9%) is **Opus**: raw single-frame packets
      packed into 2048-byte units as `u16 length + packet`, decoded with Concentus (a C# port of the Opus reference
      decoder), dropping the encoder's 312-frame lookahead. The encoder was fed the source PCM unresampled, so the
      samples play at the format's rate (32 kHz speech, 48 kHz music). A stream block repeats its neighbours' edges, so
      only the packets in its [skip, samples) range make up the stream. The few XMA2 sounds decode through FFmpeg when
      it is installed; stereo is a left and right track, played together for streams.
- [x] **Animations.** Clip dictionaries (`.zcd`, resource type 67) open in a clip viewer, read-only
      (`Gta6ClipDictionary`): the clips with their duration, frame rate and animations, each clip's tracks (bone hash,
      named for the main skeleton bones, and track type) and a graph of the selected track over the clip, driven by the
      shared transport bar. The layout is GTA V's reorganised: u64 map keys, an inline animation dictionary, 12-byte
      tracks with joaat bone and track-type hashes, and clips that play several animations at once, the same motion split
      by sample rate (`_0` at 30 fps, `_1` at 15, `_2` at 10…), whose tracks are merged. Sequences pack channels as GTA
      V's, with 11 kinds: kinds 0–5 and 7 decode with the GTA V reader, kind 8 marks a quaternion stored whole and
      normalized, and kind 10 is a new 8-lane delta coding (kind 9, its 4-lane twin, is implemented but unseen).
      Dictionaries from across anim.rpf decode with unit quaternions and match the reference decoder (zcd6.py). Vehicle
      dictionaries (`va_*.zcd`) hold single-animation clips (type 1), which keep their animation, start, end and rate
      inline. Gaps: clip tags and properties, the meaning of the time-warp points (read as a clip-time mapping), and the
      unnamed mover and IK track types.
- [x] **Bone names in the clip viewer.** Track bone ids are the joaat hash of the bone's name, or, in dictionaries kept
      from GTA V's era (`_legacy`), its 16-bit bone tag (`ElfHash(UPPER(name)) % 0xFE8F + 0x170`, which GTA VI skeletons
      still store; the ID column marks them "(tag)"). Both resolve to names (`Gta6BoneNames`) from the vehicle beside a
      `va_` dictionary at once, and from a table of the game's skeletons (the ped body and bound fragments and every
      vehicle, about 19,700 names), gathered in the background the first time (half a minute) and saved as
      `%LOCALAPPDATA%\OpenSix\Names\gta6-bones.txt`. A current ped clip names all but 2 of its 111 animated bones.
- [x] **Clips play live on models.** A clip dictionary opens in one window: the clip list on the left, and on the right
      a 3D render (the model viewer's, embedded as `AnimatedModelViewport`: its camera, meshes, skinning, floor grid and
      yellow text overlay) where the selected clip plays at once, looping, on a model, with the shared transport under it
      (play and pause, scrubbing, frame steps, speed, repeat). Selecting another clip plays it straight away; the clip's
      tracks and the graph of the selected track fold away below (Tracks and curves) and follow the transport. The Model
      list picks the model: Automatic (the default), the default man or woman, or any model; it loads in the background
      while the window stays usable, and the overlay names it and how many of the clip's animated bones it has. Automatic
      chooses the vehicle beside a `va_` dictionary (its `_hi` model; the windsor2's convertible roof folds, the jubilee's
      sunroof slides), the creature the clips are for, or the default man or woman (the one the dictionary names first)
      when the clips fit them; when nothing fits, the clips play on the default man and the render says so. Open in model
      viewer shows the same model and clips in the model viewer, where Change model and Load animation work as for GTA V.
      A vehicle `.zft` opened beside its `va_<vehicle>.zcd` lists those clips, and Load animation reads any `.zcd`.
      Tracks bind to bones by id, or by tag in legacy clips (`Gta6ClipMatch`): a current getup clip drives 109 of the
      man's 111 animated bones, a legacy one 89 of 133. Gaps: the mover, IK, facial and camera tracks are not applied,
      wheels (separate fragment children) are not drawn, and peds are untextured (their shaders have no diffuse slot).
- [x] **Creatures.** Animals are built like peds: a kit's body fragment in `metaped_fragments.rpf`
      (`crb_crane_whooping_m_00`) holds the skeleton and the parts named after it in `metapeds_c.rpf`
      (`crb_crane_whooping_m_00_body_00`, `_feather_00`, `_scapulars_00`) the meshes. Kits are named
      `cr?_<species>_<m|f>_NN`, the letter after `cr` the kind: `cra_` amphibians, `crb_` birds, `crc_` crustaceans,
      `crf_` fish, `cri_` insects, `crm_` mammals, `crr_` reptiles (301 kits in the path list). `Gta6CreatureKits` reads
      the kits and their parts from the archive path list, wears the first variation of each slot (`_body_00`, the
      medium fur layer), and finds the kit a dictionary is for by the species its animations name
      (`bird_large_land_q5@crb_crane_whooping…`), the dictionary names (`…@bird@whooping_crane`, in either word order),
      or, failing those, the animal it names (`…@mammal@bear`); the first kit whose skeleton the clips fit is shown,
      textured from the texture database. The whooping crane's poses drive 109 of their 118 animated bones on its kit.
      Gaps: the parts a named creature wears (its `.zkit`) are not read, and facial clips (facial tracks) do not play.
- [x] **Cutscenes.** Each cutscene archive (`pack/story000/story000.rpf/anim/cinematic/anim/<cutscene>.rpf`, e.g.
      `air_final.rpf`: 80 takes, 854 sections) holds a clip dictionary per take (`cin@air_final_ext_p0_t00.zcd`) and the
      take's sections beside it (`cin@air_final_ext_p0_t00-1.zad`, `-2`…; 25,608 `.zad` files, resource type 78). A
      section is an animation dictionary on its own (`Gta6AnimationDictionary`), the same structure every clip
      dictionary holds inside as `<name>-0`, and the take lists its sections after it by the hash of their names. Sections
      are not time ranges: each holds one kind of actor's animations, the camera (`cinematic_q8@player@0@60_0`), men
      (`@biped@`), women (`@female@`), faces (`face_q8@…`) or one vehicle, prop or creature
      (`cinematic_q8@jet-jet_base_spec_preset0`, `@prop_am_ticket_plane_01a`, `@crb_gull_herringamerican_m_00`), at 60 fps,
      each animation packing several actors' shots one after another. A take's clips are its actors (`lucia`, `raul`,
      `jet`, `lucia_face`) and camera cuts (`rs_camera_2`): an actor clip plays one range of one animation per camera cut,
      the cuts one after another, their lengths adding up to the take's. Opening a take attaches its sections from the
      same archive (`Gta6Cutscene`) and lists its clips with what each animates; the selected actor plays the whole take
      live on its own model: the default man or woman, the creature's kit, or the vehicle or prop its animation names,
      found by name in the vehicle and prop archives of `levels.rpf` (indexed in the background the first time, a few
      seconds). Camera cuts don't move a model. A `.zad` opened on its own lists its animations as clips, each played whole
      on the model its name calls for, and Load animation in the model viewer reads `.zad` files and attaches a take's
      sections. In `air_final` every take finds all its sections and all 5,240 clip parts resolve their animations.
      Gaps: the actors play one at a time, without their mover (world placement) or the cutscene's camera; faces and
      facial controls don't play; some props (`ib_cellphone`, inventory items) are not found; the take's own scene
      description (`anim/cinematic/animscene/<cutscene>.rpf`, `.zas`, type 87) is not read.
- [~] **Peds.** Peds are modular. `metapeds.psin` names each ped model's body fragment (`ambient_malebody` for 1,491
      ped models, `ambient_femalebody` for 906, a few XXL, bodybuilder, child and animal ones), a fragment in
      `metaped_fragments.rpf` whose skeleton is the full ped skeleton (560 bones for men, 596 for women) and whose only
      mesh is a ground plane. The visible parts (heads, hands, clothing) are drawable dictionaries in `metapeds_*.rpf`
      that carry no skeleton or only a few garment bones (`GM_*`): each model lists the ids of the bones its blend indices
      address, and those are the body's bones. The default man and woman are the story's players, Jason
      (`player_story000_01`) and Lucia (`player_story000_00`), dressed as their character kits dress them
      (`Gta6CharacterKits`): `kitped_definitions.psin` lists each ped's outfits, the default first, and the ped's `.zkit`
      (with `character_kits_streamed.psin` for shared kits) what they are made of, a kit without a drawable of its own
      taking its parent kit's. Jason wears a T-shirt, cargo shorts and canvas shoes, Lucia a cropped tank top, denim
      shorts and sneakers, both with their hair, brows, lashes (and his beard). Hair is strands: groom drawables hold one
      placeholder triangle, and the characters' secondary motion asset map links each to hair setups (`.zsm`) of guide
      strands rooted on a growth mesh, which are shown as cards skinned to the head (`Gta6HairSetup`); body hair is left
      out. Opening `ambient_malebody.zft` or `ambient_femalebody.zft` shows the body in the same outfit, and a ped part
      picked as the clip window's model is worn on the default body (`Gta6PedAssembly`). Garment bones the body lacks
      follow the body bone their name points at (`GM_L01_L_Calf02_CB` follows `SKEL_L_Calf`) or the nearest one. Gaps:
      the body under the clothes (genitals) is not in the dump; hair is cards, not the game's interpolated strands;
      garment bones and hair are not simulated; kit tints and materials are not applied.
- [x] **Models.** Drawables (`.zdr`, type 2), fragments (`.zft`, type 3, their main drawable) and drawable
      dictionaries (`.zdd`, type 4) open in the model viewer, read-only, with their LODs and skeletons
      (`Gta6DrawableFile`, `Gta6Drawable`, `Gta6Skeleton`). The objects keep RAGE's layout (drawable, shader group,
      models, geometries), but the vertex data is new: each vertex element is its own stream, placed by a 52-slot
      declaration (offset, stride and DXGI format per slot); positions are 64-bit fixed point (24, 24 and 16 bits over the
      geometry's box, the 16-bit axis the thinnest), normals octahedral in 10 + 10 bits, texture coordinates 16-bit in
      1/8192 units. Triangles are stored as meshlets of up to 128 vertices and 128 triangles: three 7-bit local indices
      per triangle and a list mapping each meshlet's vertices to the buffer. Bones carry the joaat hash of their name
      (the id clip dictionaries use; `Gta6Skeleton.BoneNames` maps ids to names) as well as GTA V's 16-bit tag. Skinned
      models (vehicles, clothing) show in their bind pose; their blend weights and indices (up to eight per vertex, the
      four heaviest kept) are read so clips can pose them. Drawables name their textures only by hash. The few textures
      they embed are shown, and diffuse textures come from the texture database below, read in the background before the
      viewer opens (vehicles and props draw textured). In a sweep of the whole dump (every archive, pack/ included) 271,953 of the
      271,969 drawable resources load (383,988 drawables, 4.3 million geometries, 2.78 billion triangles, 1.12 million
      bones), matching the reference decoder (zdr6.py) on the sampled files; the other 16 do not extract to valid data
      (15 inflate short), an archive-level problem. Gaps: fragment physics (groups, children, damaged and
      cloth parts), shader parameters beyond the texture slots, and tangents.
- [x] **Texture database.** Most prop, vehicle, ped and map textures are kept outside the archives, in
      `data/ttdb/**/*.ttpf` and each pack's `data/ttdb` (59 files, 57 GB, 357,115 textures). The format is new (magic
      `RDS5`, `Gta6TexturePack`), a paged virtual file in 4 KB pages:
      - **Blocks.** Pages are stored in blocks, mostly zlib. A block table gives each block's file offset, first page and
        codec.
      - **Index.** Page 0 holds the index (`ETPF`): a 16-byte description per texture (size, mip count, DXGI format,
        depth, dimension, tiling, first page) and the textures' name hashes, sorted.
      - **Hashes.** The name hash is MurmurHash3 of the texture's name, the same as RPF9's path hash. Drawables store it in
        each texture's name record, so models find their textures directly.
      - **Split files.** A file named `_<i>_<n>` holds the hashes with `hash & n == i`.
      - **Pixels.** The pixel data is laid out as in texture dictionaries (4 KB standard swizzle), or in 64 KB blocks with
        AMD's display pattern for textures the game streams whole.

      `Gta6TextureDatabase` indexes every file the first time a texture is looked up (about 0.2 s) and decodes single
      textures on demand, reading only the mips wanted. `.ttpf` files on disk open in the texture viewer, read-only:
      the first 800 textures, up to 512 pixels, named when the name list knows their hash. Decoded textures match the
      reference decoder (ttpf6.py) byte for byte.

      About 7% of textures are stored in blocks compressed with the Xbox's hardware **BCPack** codec, which the game
      decompresses through DirectStorage and which is not decoded. A texture whose large mips are in BCPack is read from
      its largest other mip. Of all textures, 88.3% decode whole, 4.2% from a lower mip and 7.3% not at all (mostly
      terrain and UI).

      Gaps: BCPack, cube maps (567 textures, layout unknown), and an unused trailing block of the index. Ped clothing
      shaders sample no `DiffuseTex`; their colour comes from other textures the model viewer doesn't use yet, so clothing
      still draws untextured.
- [x] **Metadata.** GTA VI's binary metadata (`.psin`: 11,213 files across data, levels, script, anim, packs, navmesh
      and appdata archives) opens as read-only XML in the text viewer, and small files preview as XML (`Gta6Pso`,
      `Gta6PsoXml`). The format is new: still a chunk file starting `PSIN`, but holding a little-endian resource image
      (PSIN data blocks, LSCH structures, LENM enums, LSNS name strings, LGID GUIDs, LRSC header, CHKS size and
      checksum), with RAGE's unified member types and new containers (swiss-table and open-addressing hash maps and
      sets, 32-bit-count arrays, inline 15-character strings, 64-bit MurmurHash3 name hashes). All 11,151 files in this
      layout decode with no unreadable field, and every checksum matches; the 62 that still use RDR2's PSIN/PMAP/PSCH
      layout open with the RDR2 reader (47 of them with a field or two it cannot read). Structure, member and enum names
      are case-sensitive joaat hashes, named from the learned names; hash values are also named from the archives' file
      and folder names, so model and texture references read. Unknown names show as `UNK_TYPE_0x…`, `UNK_MEMBER_0x…` and
      `0x…`, as in other PSO files. Gaps: no GTA VI name list is gathered from the game's text files yet, and the LSNS
      strings (encrypted) are not used. `data/settings` is a nested archive holding the gamepad control layouts (an
      RBF), not graphics presets; `data/gameconfig` is a 96 KB PSO.
- [~] **Scripts.** GTA VI's compiled scripts (`.zscript`, resource type 89: 745 in `story000_script.rpf`, 1 in
      `script.rpf`) open as a read-only listing in the text viewer, with the disassembly highlighting, and preview their
      header (`Gta6Script`, `Gta6ScriptListing`). A script is a module of a new, C#-like VM: classes (136-byte
      descriptors on .NET built-ins such as `System.Object`), method records, imports of other modules by joaat name with
      the content hash each was built against, and code in 530 opcodes stored as `op × 0x843D` with XOR-and-multiply
      encoded operands. The listing shows the name, hashes, code and data sizes, imports, entry points, types and
      methods, then the code with jump and switch labels, a separator per function, calls named by module, and pushed
      joaat values named (`; joaat("minigolf")`). Instruction lengths come from the interpreter's handlers and decode all
      746 scripts (32.7 million instructions, 117 MB of code) to the exact end of their code, with every jump and switch case landing on an
      instruction. Modules are named from the archive paths: a script's archive path is its own name (`minigolf`,
      `shared`, `gamemodes.story000`). Very large modules show their first 400,000 instructions. Gaps: many opcode
      names are guesses from the handlers, the tables at header +0xA8/+0xB0 are encrypted, no script holds plain
      text (names are pushed as joaat hashes), and there is no decompiler. Built-in method names (`callnative`) are
      read from the user's own `game_scarlett_master.exe` when a GTA VI folder is selected and cached in the Names
      folder (`gta6-script-builtins-exe.tsv`); a `gta6-script-builtins.tsv` of the user's own takes their place.
      OpenSix ships no names for engine functions (`callcpp`): they show by address unless the user puts their own
      table (`gta6-script-natives.tsv`, and optionally `gta6-script-modules.txt`) in the Names folder.
- [x] **Metadata resources.** Map placements (`.zmap`), archetypes (`.ztyp`), metadata (`.zmt`), animation scenes
      (`.zas`, `.zascd`), character kits (`.zkit`) and navmesh cover (`.zcov`) open as read-only XML in the text viewer,
      like `.psin` (`Gta6Pso.LoadResource`). These resources hold the same parMetadata as the PSO files, as the game
      loads it: `{u64 0; page map*}`, then the `0DRP` header at 0x10 with real pointers to the structure, enum and
      block tables and the name sections; the data keeps the block-index pointers, and big blocks lie in the graphics
      section. Each file carries its own schema, and the structure and member hashes are GTA V's where the type exists
      there, so maps read as `CMapData` (`streamingExtentsMin`, `instancedData`, `lodDist`, ...) and archetypes as
      `CMapTypes` with `CBaseArchetypeDef` items. Five more member types are read: an owning pointer (10, bit 63 set),
      `double` (35), an array with 32-bit count after the pointer (86), a 32-bit-count array whose data pointer is owning (94) and
      the pointer-based bit set (103). Across the whole Xbox Series dump all 290,214 resources of these eight types
      carry the `0DRP` header (no other type does) and 290,099 decode with no unreadable field: every `.zmt` (28,328),
      `.ztyp` (6,308), `.zas` (15,067), `.zascd` (32,878), `.zkit` (2,715), `.zcov` (8,415) and `.zldbmt` (30,511), and
      165,957 of 166,072 `.zmap`; the other 115 maps are among the entries the RPF9 reader can't inflate (a second,
      unidentified compression after the first zlib stream). Gaps: most GTA VI-only structure and member names are
      unknown (`UNK_TYPE_0x…`), and other resource types (`.zbn`, `.znv`, `.zpt`, `.zsm`, ...) still open as hex.
- [x] **Subtitles.** The language archives (`data/lang/<language>_final.rpf`) hold the game's dialogue lines and
      subtitles as text databases (`.zldbmt`, `Gta6TextDatabase`): metadata resources whose root is one swiss-table map
      from a label hash to an entry with a `char*`. The text is plain UTF-8 with `~...~` markup (`~sl:0:2.41~` line
      timing, `~COLOR_SUBTITLE_FOREIGN_DIALOGUE~`); it only looks scrambled in the raw resource because the hash-table
      groups come first. They open as read-only "label = text" lines (labels as `0x…` hashes, as GTA V's text tables
      show unnamed labels), ordered by label. All 30,511 decode; the labels' names are not known (OpenSix's name
      lists resolve none of them).
- [~] **"mods" folder and in-place editing (experimental).** Edit mode can replace files in GTA VI archives that are
      in the game's `mods` folder ("Copy to mods folder" makes the copy), so the original files stay untouched. A
      replacement that fits the entry's slot is written in place: only the entry's bytes change, and the archive's table
      and the rest of the file stay as they were; entries of nested archives are replaced in place the same way.
      `opensix gta6` in the command-line tool lists entries, replaces them in place (or, for larger replacements, by
      rewriting the table, which the game may not accept), and imports or removes a GTA V ped.
- [~] **larp plugin (experimental).** `plugins/larp` builds `xinput1_4.dll`, which is placed beside `larp.exe` (a PC
      runner for the Xbox Series build). It stands in for the system DLL and redirects the game's file reads to the
      `mods` folder, as `OpenSix.asi` does for GTA V; it changes nothing else. Whether a given edit works in game is
      not guaranteed.
- [~] **GTA V models on GTA VI peds (experimental).** In Edit mode, "Replace with GTA V model..." converts a GTA V ped
      part (`.ydd`/`.ydr`) to the GTA VI layout and fits it to the slot of the part it replaces, with its diffuse
      texture. **Tools > Import GTA V Ped** converts a whole add-on ped folder and dresses a GTA VI ped in it, in copies
      of the game's files in the `mods` folder, and can undo the import. Results in game are experimental.
- [x] Global search looks inside RPF9 archives.

Keys are handled as GTA V's are: nothing is shipped. When the GTA VI folder is selected, OpenSix scans the user's
`game_scarlett_master.exe` in the background for the table cipher's tables (20,480 bytes) and nine key schedules
(0x10F4 bytes each, starting `8E 9B 3B 4E`) and the payload cipher's tables and eight key schedules (starting
`5D CE 18 27`), recognizes each by its SHA-256 fingerprint, and saves them to
`%LOCALAPPDATA%\OpenSix\Keys\gta6-keys.bin` (format 2; a format 1 file, without the payload keys, still loads and
is completed from the executable). **Import keys** accepts the user's `tables.bin` and `keys.bin` (or another copy of
the executable) instead; those hold only the table cipher's keys, so encrypted payloads stay as stored until the
executable is found. Only the fingerprints are in the source. Tests read the key file from
`OPENSIX_GTA6_KEYS` or the default location and the dump from `OPENSIX_GTA6`, and skip without them.

- [x] The command line edits GTA VI files as Edit mode does, for scripts and mod installers: `opensix gta6 extract`,
      `mods-replace`, `mods-edits`, `mods-restore`, `textures`, `texture-export`, `texture-replace`, `sounds`,
      `sound-export`, `sound-replace`, `meta-export`, `script-export` and `anim-export`, and `ls` goes into nested
      archives. A path goes through the archive on disk and the archives nested in it (`C:\Game\data.rpf\models\
      weapons.rpf\w_me_baseballbat_01.zft`; `#<index>` and `0x<name hash>` name an entry too: `Gta6ArchivePath`).
      Changes go to the file's copy in the mods folder, made first (`Gta6ModsWriter`): in place when the new contents
      fit, else appended and redirected (`Gta6ModsEdits`), so the CLI's edits show in the app's list and the reverse. A
      resource of another size keeps its graphics section and grows its system one (the nine lightsaber models of a
      bat-and-baton mod, each 960 bytes longer, installed so), or takes `--flags`. Textures are read from PNG (written
      by `PngCodec`, without WPF), DDS or TGA and written as PNG or DDS; `--resize yes` scales an image of another size.
      Verified on the dump: nested listing and extraction, texture pack, dictionary and model texture listing, export
      and replacement (a 2048x2048 saber texture read back within 0.33 of 255 per channel), Opus sound listing and WAV
      export, PSO, script and parameterized-motion exports, replacement in place and redirected, and restoring.
      `sound-replace` uses the app's writer and the same write path, but was not run on the 28 GB `audio.rpf` copy.
      XMA sounds can't be decoded without the app's decoder.

### GTA V console keys

Choose an extracted game directory containing its RPF7 archives, or open a console RPF7 directly. For PS3 and Xbox 360,
OpenSix can read the original `encryption_key.bin` layout from the selected directory. For all three console platforms,
**Import keys** accepts a local AES key file. PS3 and Xbox 360 use one 32-byte key. PS4 uses a table of 101 successive
32-byte AES keys. The original OpenIV configuration references the PS3 and Xbox file in the selected game directory at
`GameConfig.Create` VAs `0x01AEC3B3` and `0x01AECA43`.

### Project links

The project's web pages are build properties in `src/OpenSix.App/OpenSix.App.csproj`, stored as assembly metadata and
read by `Services/ProjectLinks.cs`. All are empty by default, and a command or link whose address is empty is hidden.

| Property | Used by |
|---|---|
| `OpenSixWebsiteUrl` | Help > Go to website, the error window's "Visit official site" |
| `OpenSixFeedbackUrl` | Help > Send Feedback |
| `OpenSixBugReportUrl` | Help > Report a bug, the error window's "Report a bug" |
| `OpenSixCommunityUrl` | Help > Join OpenSix community |
| `OpenSixDiscussionUrl` | Help > Join OpenSix discussion, the error window's "Visit support forum" |
| `OpenSixSupportUrl` | Help > Support OpenSix |

Fill them in the project file's property group, or pass them to the build, for example
`dotnet build -p:OpenSixWebsiteUrl=https://example.org/ -p:OpenSixBugReportUrl=https://example.org/issues`.
Only absolute `http` and `https` addresses are used.

### Release feed

Set the build property `OpenSixUpdateFeed` to the HTTPS URL of the release manifest. Set `OpenSixUpdatePublicKey`
to the base64 DER SubjectPublicKeyInfo of the release signing key to enable installer downloads. Use an RSA key of at least
2,048 bits. The installer is the setup that `installer/OpenSix.iss` builds; only copies it installed update themselves.

The manifest has a `version` string and an HTTPS `releaseUrl`. The optional `installer` object has an HTTPS `url`, a
decimal byte `size`, a hexadecimal `sha256`, and a base64 `signature`. Generate the signature using RSA PKCS#1 v1.5 with SHA-256
over these UTF-8 lines, each ending in LF.

```text
OpenSix setup
<four-component version>
<decimal size>
<uppercase SHA-256>
```

OpenSix verifies the signature before downloading, then checks the exact size and hash before running the setup with
`/SILENT /NORESTART /RELAUNCH`. Automatic installation is opt-in and uses the same exit handling as closing the main window.

The release workflow does all of this: it builds the setup, writes the manifest as `update.json`
(`tools/updates/write-update-feed.ps1`) and attaches both to the release. `tools/updates/new-update-key.ps1` makes the
signing key once and stores it in the repository's Actions secret `OPENSIX_UPDATE_KEY` and variable
`OPENSIX_UPDATE_PUBLIC_KEY`. Without them the app only offers the release page.
