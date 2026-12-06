using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenSix.App.Services;

[AttributeUsage(AttributeTargets.Property)]
internal sealed class GamePreferenceAttribute : Attribute { }

public sealed partial class AppSettings
{
    static readonly PropertyInfo[] gamePreferences = typeof(AppSettings).GetProperties()
        .Where(property => property.IsDefined(typeof(GamePreferenceAttribute))).ToArray();

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    internal bool UsesCoreGamePreferences { get; private set; }

    internal CoreStartupProfile? CoreProfile { get; set; }
    string? coreGameSettingsPath;
    HashSet<string>? legacyGamePreferenceNames;

    string GameSettingsPath(GameInstallation game) => Path.Combine(Path.GetDirectoryName(settingsPath)!, "Games",
        Path.GetFileNameWithoutExtension(settingsPath), GameSettingsScope(game) + ".json");

    internal bool ChangesCoreGame(GameInstallation game) => CoreProfile != null &&
        !string.Equals(coreGameSettingsPath, GameSettingsPath(game), StringComparison.OrdinalIgnoreCase);

    internal void UseCoreGamePreferences(GameInstallation game)
    {
        if (CoreProfile is not { } core || !ChangesCoreGame(game))
            return;

        string path = GameSettingsPath(game);
        var saved = ReadGamePreferences(path);
        if (!UsesCoreGamePreferences && LoadedFromDisk && LastGameFolder is { Length: > 0 } folder)
        {
            var previous = GameInstallations.Find(CoreInstallations, folder, LastGameKind, LastGamePlatform)
                ?? GameInstallations.TryCreate(folder, LastGameKind ?? GameKind.Unknown, LastGamePlatform);
            if (previous != null)
            {
                string previousPath = GameSettingsPath(previous);
                if (!File.Exists(previousPath))
                {
                    var preferences = CaptureGamePreferences(legacyGamePreferenceNames);
                    WriteSettingsFile(previousPath, preferences);
                    if (string.Equals(path, previousPath, StringComparison.OrdinalIgnoreCase))
                        saved = preferences;
                }
            }
        }

        var defaults = new AppSettings();
        core.ApplySelectedGameSettings(defaults, game);
        foreach (var property in gamePreferences)
        {
            object? value = property.GetValue(defaults);
            if (saved != null && saved.TryGetValue(property.Name, out var entry))
            {
                try
                {
                    var restored = entry.Deserialize(property.PropertyType);
                    if (restored != null || property.PropertyType != typeof(ViewportSettings))
                        value = restored;
                }
                catch (JsonException) { }
            }
            property.SetValue(this, value);
        }
        coreGameSettingsPath = path;
        legacyGamePreferenceNames = null;
        UsesCoreGamePreferences = true;
    }

    Dictionary<string, JsonElement> CaptureGamePreferences(HashSet<string>? savedNames = null) => gamePreferences
        .Where(property => savedNames == null || savedNames.Contains(property.Name))
        .ToDictionary(property => property.Name,
            property => JsonSerializer.SerializeToElement(property.GetValue(this), property.PropertyType));

    internal void SaveCoreGamePreferences()
    {
        if (coreGameSettingsPath != null)
            WriteSettingsFile(coreGameSettingsPath, CaptureGamePreferences());
    }

    static Dictionary<string, JsonElement>? ReadGamePreferences(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(path)) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
