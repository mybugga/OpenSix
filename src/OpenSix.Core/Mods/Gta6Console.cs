using OpenSix.Core.Formats.Gta6.Port;

namespace OpenSix.Core.Mods;

/// <summary>
/// The in-game console of OpenSix's GTA VI plugin: a panel that drops over the game on a key, for commands (spawn, weapons,
/// teleport, model checks ...). Its key is in <see cref="Gta6ModsPaths.ConsoleSettings"/> ("key = TILDE", or "key = off");
/// without that file the plugin leaves the console out and hooks nothing. Key names are the plugin's own
/// (plugins/larp/larp_console_text.cpp, KeyFromName).
/// </summary>
public static class Gta6Console
{
    /// <summary>The key OpenSix suggests: ` (TILDE), which neither larp, its forks nor the game uses.</summary>
    public const string DefaultKey = "TILDE";

    static readonly (string Name, int VirtualKey)[] NamedKeys =
    [
        ("TILDE", 0xC0), ("INSERT", 0x2D), ("DELETE", 0x2E), ("HOME", 0x24), ("END", 0x23), ("PAGEUP", 0x21), ("PAGEDOWN", 0x22),
        ("UP", 0x26), ("DOWN", 0x28), ("LEFT", 0x25), ("RIGHT", 0x27), ("PAUSE", 0x13), ("SCROLLLOCK", 0x91), ("MULTIPLY", 0x6A),
        ("ADD", 0x6B), ("SUBTRACT", 0x6D), ("DIVIDE", 0x6F), ("DECIMAL", 0x6E),
    ];

    /// <summary>
    /// Keys larp's forks act on themselves whatever else is open. Both: F5 on-foot mode, F6 cursor lock, F8 auto-centre, F10 the menu.
    /// Tequila also: F3 neural rendering, F7 first person, F9 its performance figures, F11 puts its warnings away.
    /// </summary>
    static readonly (string Program, string Name, string[] Keys)[] RunnerKeys =
    [
        ("vodka.exe", "VODKA", ["F5", "F6", "F8", "F10"]),
        ("tequila.exe", "Tequila", ["F3", "F5", "F6", "F7", "F8", "F9", "F10", "F11"]),
    ];

    /// <summary>The plugin's name for a Windows virtual key, or null for a key the console can't open on.</summary>
    public static string? KeyName(int virtualKey) => virtualKey switch
    {
        >= 'A' and <= 'Z' or >= '0' and <= '9' => ((char)virtualKey).ToString(),
        >= 0x70 and <= 0x87 => $"F{virtualKey - 0x70 + 1}",
        >= 0x60 and <= 0x69 => $"NUMPAD{virtualKey - 0x60}",
        _ => NamedKeys.FirstOrDefault(key => key.VirtualKey == virtualKey).Name,
    };

    /// <summary>Whether the plugin knows a key name (any case).</summary>
    public static bool IsKeyName(string name) =>
        Enumerable.Range(1, 254).Any(virtualKey => string.Equals(KeyName(virtualKey), name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>How a key name reads to the user: TILDE as `, the rest as they are.</summary>
    public static string Display(string key) => key.Equals("TILDE", StringComparison.OrdinalIgnoreCase) ? "` (TILDE)" : key.ToUpperInvariant();

    static string SettingsFile(string modsFolder) => Gta6ModsPaths.In(modsFolder, Gta6ModsPaths.ConsoleSettings);

    /// <summary>Whether OpenSix has set the console up (on or off) for this mods folder.</summary>
    public static bool IsSet(string modsFolder) => File.Exists(SettingsFile(modsFolder));

    /// <summary>The key that opens the console, or null when it is off (or not set up).</summary>
    public static string? ReadKey(string modsFolder)
    {
        string file = SettingsFile(modsFolder);
        if (!File.Exists(file))
            return null;
        string? key = null;
        foreach (string raw in File.ReadLines(file))
        {
            string line = raw.Trim().TrimStart('﻿');
            int equals = line.IndexOf('=');
            if (line.Length == 0 || line[0] is ';' or '#' || equals <= 0 || !line[..equals].Trim().Equals("key", StringComparison.OrdinalIgnoreCase))
                continue;
            string value = line[(equals + 1)..].Trim();
            key = IsKeyName(value) ? value.ToUpperInvariant() : null;
        }
        return key;
    }

    /// <summary>Sets the console's key; null turns it off. The plugin reads it the next time the game starts.</summary>
    public static void WriteKey(string modsFolder, string? key)
    {
        if (key != null && !IsKeyName(key))
            throw new ArgumentException($"\"{key}\" is not a key the console can open on.", nameof(key));
        string file = SettingsFile(modsFolder);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "; OpenSix's in-game console: the key that opens it, or off.\r\n" +
            $"key = {(key == null ? "off" : key.ToUpperInvariant())}\r\n");
    }

    /// <summary>Whether the console was given names of a kind.</summary>
    public static bool HasNames(string modsFolder, string kind) => Gta6ModsPaths.In(modsFolder, Gta6ModsPaths.ConsoleNames) is var file && File.Exists(file) && File.ReadLines(file).Any(line => IsOf(line, kind));

    /// <summary>
    /// Has the console know names of the game's own, for Tab and to say what something is, from the game's next start: those of a kind the
    /// plugin knows (<c>vehicle</c>, <c>object</c>, <c>particle</c> ..., plugins/larp/larp_names.cpp) in place of the ones it had. Other kinds stay.
    /// </summary>
    public static void WriteNames(string modsFolder, string kind, IEnumerable<string> names)
    {
        string file = Gta6ModsPaths.In(modsFolder, Gta6ModsPaths.ConsoleNames);
        var others = File.Exists(file) ? File.ReadAllLines(file).Where(line => !IsOf(line, kind)) : [];
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllLines(file, [.. others, .. names.Order(StringComparer.Ordinal).Select(name => $"{kind} {name}")]);
    }

    static bool IsOf(string line, string kind) => line.StartsWith(kind + " ", StringComparison.OrdinalIgnoreCase);

    /// <summary>What else acts on <paramref name="key"/> in the game larp runs from <paramref name="runnerFolder"/>, or null when nothing OpenSix knows of.</summary>
    public static string? Clash(string key, string? runnerFolder)
    {
        foreach (var (program, name, keys) in RunnerKeys)
            if (runnerFolder != null && keys.Contains(key, StringComparer.OrdinalIgnoreCase) && File.Exists(Path.Combine(runnerFolder, program)))
                return $"{name} uses {key.ToUpperInvariant()} itself, so it would act on it too.";
        return key.Length == 1 && char.IsLetterOrDigit(key[0]) ? $"{key.ToUpperInvariant()} is a game control; it would also reach the game while the console is closed." : null;
    }
}
