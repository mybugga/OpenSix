using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// An effect of one's own being made in the Particle Builder: the game's effect it starts from, its name, and what is
/// different. It is kept as JSON in a <c>.o6fx</c> file, which holds nothing of the game's.
/// </summary>
public sealed record Gta6ParticleProject
{
    public const string Extension = ".o6fx";
    const int Version = 1;

    static readonly JsonSerializerOptions Json = new(Gta6AnimationEdit.Json) { WriteIndented = true, Converters = { new ColourConverter() } };

    sealed record SavedProject(int Version, string Name, string? Label, string? Author, string Dictionary, string Effect, Gta6ParticleChanges Changes);

    /// <summary>The effect's name, and its dictionary's: what the console and scripts play it by.</summary>
    public string Name { get; init; } = "my_effect";
    /// <summary>What the in-game menu calls it; null for its name.</summary>
    public string? Label { get; init; }
    public string? Author { get; init; }
    /// <summary>The game's dictionary with the effect this one starts from.</summary>
    public required string Dictionary { get; init; }
    public required string Effect { get; init; }
    public Gta6ParticleChanges Changes { get; init; } = new();

    public string Save() => JsonSerializer.Serialize(new SavedProject(Version, Name, Label, Author, Dictionary, Effect, Changes), Json);

    public static Gta6ParticleProject Load(string text)
    {
        try
        {
            var saved = JsonSerializer.Deserialize<SavedProject>(text, Json);
            if (saved is not { Version: > 0, Name: not null, Dictionary: not null, Effect: not null, Changes: { Layers: not null, Keys: not null } })
                throw new InvalidDataException("This is not a particle project.");
            if (saved.Version > Version)
                throw new InvalidDataException("This particle project was made with a newer OpenSix.");
            if (saved.Changes.Layers.Values.Contains(null) || saved.Changes.Keys.Any(key => key is not { Rule: not null, Property: not null, Keys: not null }))
                throw new InvalidDataException("This particle project is damaged.");
            Gta6ParticleAddon.ValidateName(saved.Name, "effect");
            Gta6ParticleAddon.Validate(saved.Changes);
            return new Gta6ParticleProject
            {
                Name = saved.Name, Label = saved.Label, Author = saved.Author, Dictionary = saved.Dictionary, Effect = saved.Effect, Changes = saved.Changes,
            };
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            throw new InvalidDataException($"The particle project can't be read. {error.Message}", error);
        }
    }

    /// <summary>What is changed on a layer, or on the whole effect when it is null.</summary>
    public Gta6ParticleAdjustment Adjustment(string? layer) => layer == null ? Changes : Changes.Layers.GetValueOrDefault(layer) ?? new Gta6ParticleAdjustment();

    /// <summary>The project with a layer's settings, or the whole effect's, changed.</summary>
    public Gta6ParticleProject Adjust(string? layer, Func<Gta6ParticleAdjustment, Gta6ParticleAdjustment> change)
    {
        if (layer == null)
            return this with { Changes = (Gta6ParticleChanges)change(Changes) };
        var layers = new Dictionary<string, Gta6ParticleAdjustment>(Changes.Layers) { [layer] = change(Adjustment(layer)) };
        if (layers[layer] == new Gta6ParticleAdjustment())
            layers.Remove(layer);
        return this with { Changes = Changes with { Layers = layers } };
    }

    /// <summary>The addon dictionary, from the game's one the effect is in.</summary>
    public Gta6BuiltParticles Build(byte[] data, ulong flags) => Gta6ParticleAddon.Build(data, flags, Effect, Name, Name, Changes);

    public static Vector3 ParseColour(string text) =>
        text.TrimStart('#') is { Length: 6 } hex && int.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int rgb)
            ? new Vector3(rgb >> 16, rgb >> 8 & 0xFF, rgb & 0xFF) / 255
            : throw new ArgumentException($"A colour is RRGGBB (such as FF8000), not \"{text}\".");

    public static string ColourText(Vector3 colour)
    {
        static int Byte(float part) => (int)MathF.Round(Math.Clamp(part, 0, 1) * 255);
        return $"{Byte(colour.X):X2}{Byte(colour.Y):X2}{Byte(colour.Z):X2}";
    }

    sealed class ColourConverter : JsonConverter<Vector3>
    {
        public override Vector3 Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String ? ParseColour(reader.GetString()!) : throw new JsonException("A colour is a text such as \"FF8000\".");

        public override void Write(Utf8JsonWriter writer, Vector3 value, JsonSerializerOptions options) => writer.WriteStringValue(ColourText(value));
    }
}

/// <summary>
/// One change of a particle project as the command line gives it, alone or as JSON in a list. What is not given stays as
/// it is; the settings are of one layer, or of the whole effect without one.
/// </summary>
public sealed record Gta6ParticleEdit
{
    /// <summary>The colour text that gives the particles their own colours back.</summary>
    public const string OwnColour = "own";

    /// <summary>The game's effect to start from, with its dictionary. Everything set before is dropped.</summary>
    public string? Dictionary { get; init; }
    public string? Effect { get; init; }

    public string? Name { get; init; }
    public string? Label { get; init; }
    public string? Author { get; init; }

    /// <summary>The layer the rest is for: its name, or an ending or part of it that no other layer has.</summary>
    public string? Layer { get; init; }

    /// <summary>Puts the layer (or the whole effect with all its layers) back as the game has it, before the rest.</summary>
    public bool? Reset { get; init; }
    public bool? On { get; init; }

    /// <summary>As RRGGBB, or <see cref="OwnColour"/>.</summary>
    public string? Colour { get; init; }
    public float? Size { get; init; }
    public float? Speed { get; init; }
    public float? Amount { get; init; }
    public float? Life { get; init; }
    public float? Rise { get; init; }
    public float? Tilt { get; init; }
    public float? Turn { get; init; }

    public static IReadOnlyList<Gta6ParticleEdit> Read(string json)
    {
        try
        {
            var edits = JsonSerializer.Deserialize<List<Gta6ParticleEdit>>(json, Gta6AnimationEdit.Json);
            return edits is { Count: > 0 } && !edits.Contains(null!) ? edits : throw new ArgumentException("There are no edits: give a list such as [{\"layer\":\"dust\",\"size\":2}].");
        }
        catch (JsonException error)
        {
            throw new ArgumentException($"The edits can't be read. {error.Message}", error);
        }
    }

    /// <summary>Makes every edit, or none when one has a mistake.</summary>
    /// <param name="load">Reads one of the game's particle dictionaries.</param>
    public static Gta6ParticleProject ApplyAll(Gta6ParticleProject project, IEnumerable<Gta6ParticleEdit> edits, Func<string, Gta6ParticleEffects> load) =>
        edits.Aggregate(project, (current, edit) => edit.Apply(current, load));

    public Gta6ParticleProject Apply(Gta6ParticleProject project, Func<string, Gta6ParticleEffects> load)
    {
        if (Dictionary != null || Effect != null)
            project = project with { Dictionary = Dictionary ?? project.Dictionary, Effect = Effect ?? project.Effect, Changes = new Gta6ParticleChanges() };
        var layers = Gta6ParticleAddon.Layers(FindEffect(load(project.Dictionary), project.Effect));
        if (Name != null)
        {
            Gta6ParticleAddon.ValidateName(Name, "effect");
            project = project with { Name = Name };
        }
        project = project with { Label = Label ?? project.Label, Author = Author ?? project.Author };
        project = project.Adjust(Layer == null ? null : FindLayer(layers, Layer), Adjust);
        Gta6ParticleAddon.Validate(project.Changes);
        return project;
    }

    Gta6ParticleAdjustment Adjust(Gta6ParticleAdjustment now)
    {
        if (Reset == true)
            now = now is Gta6ParticleChanges ? new Gta6ParticleChanges() : new Gta6ParticleAdjustment();
        return now with
        {
            Off = On is { } on ? !on : now.Off,
            Colour = Colour == null ? now.Colour : Colour.Equals(OwnColour, StringComparison.OrdinalIgnoreCase) ? null : Gta6ParticleProject.ParseColour(Colour),
            Size = Size ?? now.Size,
            Speed = Speed ?? now.Speed,
            Amount = Amount ?? now.Amount,
            Life = Life ?? now.Life,
            Rise = Rise ?? now.Rise,
            Tilt = Tilt ?? now.Tilt,
            Turn = Turn ?? now.Turn,
        };
    }

    public static Gta6ParticleEffectRule FindEffect(Gta6ParticleEffects dictionary, string effect) =>
        dictionary.EffectRules.FirstOrDefault(rule => rule.Name.Equals(effect, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"{dictionary.Name} has no effect {effect}.");

    /// <summary>A layer by its name, or by an ending or a part of it that only one has.</summary>
    public static string FindLayer(IReadOnlyList<Gta6ParticleLayer> layers, string text)
    {
        foreach (var fits in new Func<string, bool>[]
        {
            name => name.Equals(text, StringComparison.OrdinalIgnoreCase),
            name => name.EndsWith("_" + text, StringComparison.OrdinalIgnoreCase),
            name => name.Contains(text, StringComparison.OrdinalIgnoreCase),
        })
        {
            var found = layers.Where(layer => fits(layer.Name)).ToList();
            if (found.Count == 1)
                return found[0].Name;
            if (found.Count > 1)
                throw new ArgumentException($"Several layers fit {text}: {string.Join(", ", found.Select(layer => layer.Name))}.");
        }
        throw new ArgumentException($"The effect has no layer {text} (it has {string.Join(", ", layers.Select(layer => layer.Name))}).");
    }

    /// <summary>What the edit does, in words.</summary>
    public string Describe()
    {
        var parts = new List<string>();
        void Add(string what, object? value)
        {
            if (value != null)
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{what} {value}"));
        }
        Add("starts from", Effect ?? Dictionary);
        Add("name", Name);
        Add("label", Label);
        Add("author", Author);
        if (Reset == true)
            parts.Add("as the game has it");
        if (On is { } on)
            parts.Add(on ? "on" : "off");
        Add("colour", Colour);
        Add("size", Size);
        Add("speed", Speed);
        Add("amount", Amount);
        Add("life", Life);
        Add("rise", Rise);
        Add("tilt", Tilt);
        Add("turn", Turn);
        return $"{Layer ?? "whole effect"}: {(parts.Count == 0 ? "nothing" : string.Join(", ", parts))}";
    }
}
