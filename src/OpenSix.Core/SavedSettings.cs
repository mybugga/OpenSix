using System.Text.Json;

namespace OpenSix.Core;

/// <summary>
/// Reads values the OpenSix app saved in settings.json, so the command line and other tools can use the game folder
/// and Blender the user already chose there. Read only: the app owns the file.
/// </summary>
public static class SavedSettings
{
    // The app's GameKind.GtaVi, which System.Text.Json saves as its number.
    const int GtaViKind = 8;

    public static string File => System.IO.Path.Combine(AppDataFolder.Path, "settings.json");

    /// <summary>The GTA VI folder the app last used or keeps as default, when it still holds packs.rpf.</summary>
    public static string? Gta6GameFolder()
    {
        using var settings = Load();
        if (settings == null)
            return null;
        var root = settings.RootElement;
        IEnumerable<string?> candidates =
        [
            IsGta6(root, "DefaultGameKind") ? Text(root, "DefaultGameFolder") : null,
            .. root.TryGetProperty("GameFolders", out var folders) && folders.ValueKind == JsonValueKind.Array
                ? folders.EnumerateArray().Where(folder => IsGta6(folder, "Kind")).Select(folder => Text(folder, "Folder"))
                : [],
            IsGta6(root, "LastGameKind") ? Text(root, "LastGameFolder") : null,
        ];
        return candidates.FirstOrDefault(folder => !string.IsNullOrEmpty(folder) && System.IO.File.Exists(System.IO.Path.Combine(folder, "packs.rpf")));
    }

    /// <summary>The folder of the program that runs GTA VI, chosen in the app, when it still holds one.</summary>
    public static string? Gta6RunnerFolder()
    {
        using var settings = Load();
        return settings != null && Text(settings.RootElement, "Gta6RunnerFolder") is { Length: > 0 } folder && Mods.ModsFolder.IsRunnerFolder(folder) ? folder : null;
    }

    /// <summary>The blender.exe chosen in the app's options, when it still exists.</summary>
    public static string? BlenderPath()
    {
        using var settings = Load();
        return settings != null && Text(settings.RootElement, "BlenderPath") is { Length: > 0 } path && System.IO.File.Exists(path) ? path : null;
    }

    static JsonDocument? Load()
    {
        try
        {
            using var stream = System.IO.File.OpenRead(File);
            return JsonDocument.Parse(stream);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    static bool IsGta6(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var kind) &&
        (kind.ValueKind == JsonValueKind.Number && kind.TryGetInt32(out int number) && number == GtaViKind ||
         kind.ValueKind == JsonValueKind.String && kind.GetString() == "GtaVi");

    static string? Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
