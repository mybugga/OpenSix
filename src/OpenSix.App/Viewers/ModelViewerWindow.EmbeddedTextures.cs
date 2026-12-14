using System.IO;
using System.Windows;
using System.Windows.Controls;
using OpenSix.App.Services;
using OpenSix.Core.Formats.Gtav;
using Microsoft.Win32;

namespace OpenSix.App.Viewers;

public partial class ModelViewerWindow
{
    /// <summary>
    /// For a game whose embedded textures are written at once (GTA VI, in Edit mode): the Embedded textures window offers
    /// Replace, which calls this with the texture and the chosen image (see <see cref="TextureViewerWindow"/>'s replaceInGame).
    /// </summary>
    internal Func<Texture, string, Task<Texture?>>? ReplaceEmbeddedInGame { get; set; }

    internal void EnableEmbeddedTextureReplacement(string fileName, byte[] modelBytes, Func<bool> canEdit,
        Func<byte[]?> readCurrent, Func<byte[], string?> saveBack)
    {
        if (!entries.Any(entry => entry.Drawable.EmbeddedTextures is { Textures.Count: > 0 }))
            return;
        var dictionaries = GetEmbeddedDictionaries();
        var edit = new MenuItem { Header = "Replace embedded textures…", ToolTip = "Edit mode is required to replace pixels in the existing texture layout." };
        ToolTipService.SetShowOnDisabled(edit, true);
        DisplayMenu.Items.Add(edit);
        Drawables.SelectionChanged += (_, _) => UpdateEditAction();
        DisplayMenu.SubmenuOpened += (_, _) => UpdateEditAction();
        UpdateEditAction();

        void UpdateEditAction()
        {
            var dictionary = Current?.EmbeddedTextures;
            edit.Visibility = dictionary is { Textures.Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
            edit.IsEnabled = canEdit() && dictionary?.Textures.Any(CanReplace) == true;
        }

        bool CanReplace(Texture texture) => EmbeddedTextureReplacement.CanReplace(texture, AllTextures());
        Texture[] AllTextures() => dictionaries.SelectMany(dictionary => dictionary.Textures).ToArray();

        edit.Click += (_, _) =>
        {
            if (!canEdit() || Current?.EmbeddedTextures is not { } original || !original.Textures.Any(CanReplace))
                return;
            var baseline = original.Textures.ToArray();
            var draft = new TextureDictionary { IsGen9 = original.IsGen9 };
            draft.Textures.AddRange(baseline);
            (Texture Original, Texture Replacement)[] changes = [];

            byte[] Serialize()
            {
                changes = baseline.Zip(draft.Textures).Where(pair => !pair.First.Data.AsSpan().SequenceEqual(pair.Second.Data))
                    .Select(pair => (pair.First, pair.Second)).ToArray();
                return EmbeddedTextureReplacement.Apply(modelBytes, changes, AllTextures());
            }

            string? Save(byte[] data)
            {
                if (changes.Length == 0)
                    return null;
                if (!canEdit())
                    return "The model is no longer available in Edit mode.";
                if (readCurrent() is not { } live || !live.AsSpan().SequenceEqual(modelBytes))
                    return "The model changed on disk. Reopen it before replacing embedded textures.";
                if (saveBack(data) is { } saveError)
                    return saveError;

                modelBytes = data;
                baseline = draft.Textures.ToArray();
                foreach (var dictionary in dictionaries)
                    for (int index = 0; index < dictionary.Textures.Count; index++)
                    {
                        var existing = dictionary.Textures[index];
                        foreach (var (source, replacement) in changes)
                        {
                            if (!EmbeddedTextureReplacement.SharesResourceBlock(existing, source))
                                continue;
                            dictionary.Textures[index] = replacement;
                            textures.ReplaceCached(existing, replacement);
                            break;
                        }
                    }
                try
                {
                    BuildScene(resetCamera: false);
                }
                catch (Exception error) when (error is InvalidDataException or ArgumentException or InvalidOperationException or NotSupportedException)
                {
                    Status.Content = $"Saved {fileName}. The preview could not refresh. {error.Message}";
                }
                return null;
            }

            new TextureViewerWindow(fileName, draft, Save, settings, serialize: Serialize, canReplaceEmbedded: CanReplace, embeddedTextures: true)
                { Owner = this }.ShowDialog();
        };
    }

    IReadOnlyList<TextureDictionary> GetEmbeddedDictionaries()
    {
        var dictionaries = new HashSet<TextureDictionary>();
        var seen = new HashSet<Drawable>();
        var pending = new Stack<Drawable>(entries.Select(entry => entry.Drawable));
        while (pending.TryPop(out var model))
        {
            if (!seen.Add(model))
                continue;
            if (model.EmbeddedTextures != null)
                dictionaries.Add(model.EmbeddedTextures);
            if (model.DamagedDrawable != null)
                pending.Push(model.DamagedDrawable);
            foreach (var part in model.Parts.Concat(model.DamagedParts))
                pending.Push(part.Drawable);
        }
        return dictionaries.ToArray();
    }

    void ConfigureEmbeddedTextures(string fileName, TextureDictionary? sharedTextures)
    {
        if (sharedTextures is not { Textures.Count: > 0 } &&
            !entries.Any(entry => entry.Drawable.EmbeddedTextures is { Textures.Count: > 0 }))
            return;

        var view = new MenuItem { Header = "Embedded textures…" };
        var export = new MenuItem { Header = "Export embedded textures…" };
        view.Click += (_, _) =>
        {
            if (SelectedTextures() is { Textures.Count: > 0 } dictionary)
                new TextureViewerWindow(fileName, dictionary, null, settings, readOnlyGame: "Embedded textures", embeddedTextures: true,
                    replaceInGame: ReplaceEmbeddedInGame) { Owner = this }.Show();
        };
        export.Click += (_, _) =>
        {
            if (SelectedTextures() is { Textures.Count: > 0 } dictionary)
                ExportEmbeddedTextures(dictionary);
        };
        DisplayMenu.Items.Add(view);
        DisplayMenu.Items.Add(export);
        // OpenIV's overlay links for the same two actions.
        ViewEmbeddedTextures.Click += (_, e) => view.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        ExportEmbeddedTexturesLink.Click += (_, e) => export.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Drawables.SelectionChanged += (_, _) => UpdateActions();
        UpdateActions();

        TextureDictionary? SelectedTextures() => sharedTextures is { Textures.Count: > 0 } ? sharedTextures : Current?.EmbeddedTextures;

        void UpdateActions() => view.Visibility = export.Visibility = ViewEmbeddedTextures.Visibility =
            ExportEmbeddedTexturesLink.Visibility = SelectedTextures() is { Textures.Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
    }

    void ExportEmbeddedTextures(TextureDictionary dictionary)
    {
        var picker = new OpenFolderDialog { Title = "Export embedded textures to" };
        if (picker.ShowDialog(this) != true)
            return;

        try
        {
            int ddsFallback = TextureFileImages.ExportMany(picker.FolderName, dictionary.Textures, settings.DefaultTextureExportFormat);
            Status.Content = $"Exported {dictionary.Textures.Count:N0} embedded textures." +
                (ddsFallback > 0 ? $" Saved {ddsFallback:N0} as DDS." : "");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException or NotSupportedException)
        {
            AppMessageBox.Show(this, error.Message, "Export embedded textures", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
