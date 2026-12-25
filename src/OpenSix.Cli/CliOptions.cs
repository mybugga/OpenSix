using System.Globalization;

// Typed option values, with an error that names the option instead of a bare FormatException.
static class CliOptions
{
    public static int Int(Dictionary<string, string> options, string name, int fallback) =>
        !options.TryGetValue(name, out var text) ? fallback
        : int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value
        : throw new ArgumentException($"--{name} must be a whole number, not \"{text}\".");

    public static int? IntOrNull(Dictionary<string, string> options, string name) => options.ContainsKey(name) ? Int(options, name, 0) : null;

    public static float Float(Dictionary<string, string> options, string name, float fallback) =>
        !options.TryGetValue(name, out var text) ? fallback
        : float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ? value
        : throw new ArgumentException($"--{name} must be a number, not \"{text}\".");

    public static float? FloatOrNull(Dictionary<string, string> options, string name) => options.ContainsKey(name) ? Float(options, name, 0) : null;

    public static T Choice<T>(string option, string text) where T : struct, Enum =>
        Enum.TryParse<T>(text, ignoreCase: true, out var value) && Enum.IsDefined(value) ? value
        : throw new ArgumentException($"--{option} does not know \"{text}\"; use {string.Join(", ", Enum.GetNames<T>().Select(n => n.ToLowerInvariant()))}.");
}
