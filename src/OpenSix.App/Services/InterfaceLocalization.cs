using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Markup;

namespace OpenSix.App.Services;

internal static class InterfaceLocalization
{
    internal sealed record LanguageChoice(string Code, string NativeName, string CultureName);

    internal static IReadOnlyList<LanguageChoice> Languages { get; } =
    [
        new("en", "English", "en-GB"),
        new("de", "Deutsch", "de-DE"),
        new("el", "Ελληνικά", "el-GR"),
        new("es", "Español", "es-ES"),
        new("fr", "Français", "fr-FR"),
        new("hr", "Hrvatski", "hr-HR"),
        new("hu", "Magyar", "hu-HU"),
        new("it", "Italiano", "it-IT"),
        new("ja", "日本語", "ja-JP"),
        new("ko", "한국어", "ko-KR"),
        new("pl", "Polski", "pl-PL"),
        new("pt-BR", "Português (Brasil)", "pt-BR"),
        new("ru", "Русский", "ru-RU"),
        new("tr", "Türkçe", "tr-TR"),
        new("uk", "Українська", "uk-UA"),
        new("zh-CN", "简体中文", "zh-CN"),
        new("zh-TW", "繁體中文", "zh-TW"),
    ];

    static readonly Dictionary<string, string> English = Read("en")
        ?? throw new InvalidOperationException("The English interface catalog is missing.");
    static ResourceDictionary? active;

    internal static string AvailableLanguage(string? language)
    {
        string requested = (language ?? "").Trim().Replace('_', '-');
        return Languages.FirstOrDefault(choice => string.Equals(choice.Code, requested, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(choice.CultureName, requested, StringComparison.OrdinalIgnoreCase))?.Code
            ?? ResolveRegionalLanguage(requested);
    }

    static string ResolveRegionalLanguage(string requested)
    {
        string neutral = requested.Split('-', 2)[0].ToLowerInvariant();
        return neutral switch
        {
            "pt" => "pt-BR",
            "zh" when requested.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase) ||
                requested.Equals("zh-HK", StringComparison.OrdinalIgnoreCase) ||
                requested.Equals("zh-MO", StringComparison.OrdinalIgnoreCase) => "zh-TW",
            "zh" => "zh-CN",
            _ => Languages.FirstOrDefault(choice => choice.Code == neutral)?.Code ?? "en",
        };
    }

    internal static string Text(string key) => Application.Current?.TryFindResource(key) as string ?? English[key];

    /// <summary>A text with values in its places ({0}, {1}), written as the interface's language does.</summary>
    internal static string Text(string key, params object[] values) => string.Format(CultureInfo.CurrentUICulture, Text(key), values);

    internal static void Apply(Application application, string? requested)
    {
        string code = AvailableLanguage(requested);
        var culture = CultureInfo.GetCultureInfo(Languages.First(choice => choice.Code == code).CultureName);
        var translations = new ResourceDictionary { ["Ui.Culture"] = XmlLanguage.GetLanguage(culture.Name) };
        foreach (var (key, value) in English)
            translations[key] = value;
        if (code != "en" && Read(code) is { } localized)
            foreach (var (key, value) in localized)
                translations[key] = value;

        var dictionaries = application.Resources.MergedDictionaries;
        CultureInfo.CurrentUICulture = culture;
        dictionaries.Add(translations);
        if (active != null)
            dictionaries.Remove(active);
        active = translations;
    }

    /// <summary>
    /// True when a translation covers every English caption. OpenIV lists such languages as "Actual" and the rest as
    /// "Outdated", whose missing captions show in English.
    /// </summary>
    internal static bool IsComplete(string language) =>
        language == "en" || Read(language) is { } catalog && English.Keys.All(catalog.ContainsKey);

    static Dictionary<string, string>? Read(string language)
    {
        using var input = typeof(InterfaceLocalization).Assembly.GetManifestResourceStream($"OpenSix.Localization.{language}.json");
        return input == null ? null : JsonSerializer.Deserialize<Dictionary<string, string>>(input);
    }
}
