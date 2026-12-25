using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// The clips an animation can be started from: the game's own, some 53,000 dictionaries in the nested archives of
/// <c>anim.rpf</c>, by name, and those of animation files (<see cref="Extensions"/>).
/// </summary>
public sealed class Gta6ClipLibrary
{
    const string Extension = ".zcd";
    // Dictionaries that were read last and are kept, as one is asked for more than once while an animation is worked on.
    const int MostKept = 8;

    /// <summary>The kinds of files that clips are taken from: a clip dictionary of GTA VI, or what <see cref="Gta6AnimationReaders"/> puts onto a ped.</summary>
    public static IEnumerable<string> Extensions => [Extension, .. Gta6AnimationReaders.NativeExtensions, .. Gta6AnimationReaders.BlenderExtensions];

    /// <summary>What people look for, and the words that the names of the game's dictionaries for it have.</summary>
    public static readonly IReadOnlyList<(string Title, string Words)> Topics =
    [
        ("Walking and running: Jason", "locomotion male_character@jason standing"),
        ("Walking and running: Lucia", "locomotion female_character@lucia standing"),
        ("Ways to walk", "locomotion personality walk"),
        ("Standing around", "scenarios@stand"),
        ("Sitting", "scenarios@sit"),
        ("Leaning", "scenarios@lean"),
        ("Lying", "scenarios@lying"),
        ("Dancing", "dance"),
        ("Gestures", "gameplay@gestures"),
        ("Greetings", "greet"),
        ("Hugs", "hug"),
        ("Carrying someone", "interaction_ped@carry"),
        ("Carrying things", "interaction_prop@carry"),
        ("Picking things up", "interaction_prop@pickup"),
        ("Putting things down", "interaction_prop@put_down"),
        ("Climbing and jumping", "traversal"),
        ("Swimming", "locomotion@swim"),
        ("Fist fights", "melee@unarmed"),
        ("Aiming and shooting", "ready_fire"),
        ("Reloading", "reload"),
        ("Taking cover", "gameplay@cover"),
        ("Shooting from a vehicle", "vehicles@driveby"),
        ("In a car", "vehicles@car in_seat"),
        ("On a motorbike", "vehicles@motorbike in_seat"),
        ("On a bicycle", "vehicles@bicycle in_seat"),
        ("In a boat", "vehicles@boat in_seat"),
        ("Flying a plane", "flyers in_seat@plane"),
        ("Flying a helicopter", "flyers in_seat@heli"),
        ("Eating", "iteminteraction@eat"),
        ("Drinking", "iteminteraction@drink"),
        ("Smoking", "iteminteraction@smoke"),
        ("On the phone", "cellphone"),
        ("Working out", "workout"),
        ("Yoga", "yoga"),
        ("Golf", "sports@golf"),
        ("Basketball", "sports@basketball"),
        ("Fishing", "sports@fishing"),
        ("Hurt", "injured"),
        ("Afraid", "cower"),
        ("Drunk", "drunk"),
    ];

    /// <summary>The clip of <see cref="Walk"/> and <see cref="Run"/> that goes straight ahead and can go on and on.</summary>
    public const string Ahead = "move";

    /// <summary>The dictionary of Jason's or Lucia's own walk.</summary>
    public static string Walk(bool female) => female ? "gameplay@locomotion@female_character@lucia@relaxed@standing@walk@stance_neutral" : "gameplay@locomotion@male_character@jason@normal@standing@proto@walk@stance_neutral";

    /// <summary>The dictionary of Jason's or Lucia's own run.</summary>
    public static string Run(bool female) => female ? "gameplay@locomotion@female_character@lucia@normal@standing_heels@run@stance_neutral" : "gameplay@locomotion@male_character@jason@normal@standing@proto@run@stance_neutral";

    readonly string gameFolder;
    readonly Rpf9Keys keys;
    // By the hash of a dictionary's name, the entries that lead to it: that of its archive in anim.rpf, and its own there.
    readonly Lazy<(Dictionary<ulong, int[]> Places, string[] Names)> stock;
    readonly LinkedList<(string Source, bool Female, DateTime Written, Gta6ClipDictionary Clips)> kept = [];

    public Gta6ClipLibrary(string gameFolder, Rpf9Keys keys)
    {
        this.gameFolder = gameFolder;
        this.keys = keys;
        stock = new(Scan);
    }

    /// <summary>The names of the game's clip dictionaries, in order. The first call takes some seconds.</summary>
    public IReadOnlyList<string> Names => stock.Value.Names;

    /// <summary>Whether the game has a dictionary of a name, also one that isn't among <see cref="Names"/> because none of its files says it.</summary>
    public bool Has(string name) => stock.Value.Places.ContainsKey(Rpf9Names.Hash(name));

    /// <summary>The names that have every word of a text in them.</summary>
    public IEnumerable<string> Find(string text)
    {
        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return Names.Where(name => words.All(word => name.Contains(word, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The dictionaries that a text means: the one whose whole name it is, though others go on after it, and else those that have every word of it.</summary>
    public IReadOnlyList<string> Meant(string text)
    {
        string name = text.Trim().ToLowerInvariant();
        return stock.Value.Places.ContainsKey(Rpf9Names.Hash(name)) ? [name] : [.. Find(text)];
    }

    /// <summary>A dictionary of the game's by its name, or the animations of a file, put onto a ped.</summary>
    /// <param name="ped">The skeleton of Lucia (<paramref name="female"/>) or Jason, for a file's.</param>
    public Gta6ClipDictionary Read(string source, bool female, Gta6TargetSkeleton ped)
    {
        lock (kept)
        {
            bool file = File.Exists(source);
            string name = file ? Path.GetFullPath(source) : source.Trim().ToLowerInvariant();
            // A file may have been changed since, in Blender for example.
            var written = file ? File.GetLastWriteTimeUtc(name) : default;
            var known = kept.FirstOrDefault(item => item.Source == name && item.Written == written && (item.Female == female || !file));
            if (known.Clips != null)
                return known.Clips;
            var clips = file ? Import(name, female, ped) : Load(name);
            kept.AddFirst((name, female, written, clips));
            if (kept.Count > MostKept)
                kept.RemoveLast();
            return clips;
        }
    }

    /// <summary>The clip of a name, or the only one there is.</summary>
    public static Gta6Clip Choose(Gta6ClipDictionary clips, string? name)
    {
        var found = name == null ? clips.Clips.Count == 1 ? clips.Clips[0] : null : clips.Clips.FirstOrDefault(clip => clip.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
        const int MostNamed = 40;
        return found ?? throw new ArgumentException((name == null ? "Say which clip" : $"There is no clip \"{name}\"") +
            $": {string.Join(", ", clips.Clips.Take(MostNamed).Select(clip => clip.Name))}{(clips.Clips.Count > MostNamed ? $" and {clips.Clips.Count - MostNamed} more" : "")}.");
    }

    // What the clips of those who do something together are told apart by.
    static readonly string[] Persons = ["jason", "lucia", "male", "female", "m", "f", "ped", "ped1", "ped2", "a", "b", "00", "01", "02", "0", "1", "2", "player", "target", "victim", "attacker"];

    /// <summary>The clips of those who a clip's ped does it with: they last as long, and only who they are for differs in their names.</summary>
    public static IReadOnlyList<Gta6Clip> Partners(Gta6Clip clip, IEnumerable<Gta6Clip> others)
    {
        const float SameTime = 0.05f;
        string[] words = clip.Name.Split('_');
        return [.. others.Where(other => other.Name != clip.Name && MathF.Abs(other.Duration - clip.Duration) < SameTime && other.Name.Split('_') is var theirs && theirs.Length == words.Length &&
            words.Zip(theirs).Where(pair => pair.First != pair.Second).ToArray() is { Length: 1 } differ && Persons.Contains(differ[0].First) && Persons.Contains(differ[0].Second))];
    }

    static Gta6ClipDictionary Import(string file, bool female, Gta6TargetSkeleton ped)
    {
        if (Path.GetExtension(file).Equals(Extension, StringComparison.OrdinalIgnoreCase))
        {
            // Of the page flags, which such a file doesn't have, only the size matters.
            byte[] own = File.ReadAllBytes(file);
            return Gta6ClipDictionary.Load(own, (ulong)own.Length);
        }
        var (data, flags, _) = Gta6AnimationImporter.Build("taken", [file], ped, gtavSkeleton: () => Gta6AnimationReaders.LoadGtavSkeleton(
            GtavAudioFolder.FindInstalled() ?? throw new InvalidOperationException("A GTA V .ycd moves GTA V's skeleton, which is read from its game folder: none was found."), female));
        return Gta6ClipDictionary.Load(data, flags);
    }

    // ------------------------------------------------------------------ the game's

    Rpf9Archive Open() => Rpf9Archive.Open(Path.Combine(gameFolder, "anim.rpf"), keys, Rpf9Names.Shared());

    (Dictionary<ulong, int[]>, string[]) Scan()
    {
        var places = new Dictionary<ulong, int[]>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        using var anim = Open();
        Look(anim, []);
        return (places, [.. names.Order(StringComparer.Ordinal)]);

        void Look(Rpf9Archive archive, int[] place)
        {
            foreach (var entry in archive.Entries)
            {
                if (entry.IsArchive)
                {
                    using var nested = archive.OpenNested(entry);
                    Look(nested, [.. place, entry.Index]);
                }
                else if (entry is { IsResource: true, Flags: Gta6ClipDictionary.ResourceKind, NameHash: { } hash } && places.TryAdd(hash, [.. place, entry.Index]) && entry.IsNamed)
                    names.Add(NameOf(entry));
            }
        }
    }

    static string NameOf(Rpf9Entry entry)
    {
        string name = entry.Path[(entry.Path.LastIndexOf('/') + 1)..].ToLowerInvariant();
        return name.EndsWith(Extension, StringComparison.Ordinal) ? name[..^Extension.Length] : name;
    }

    Gta6ClipDictionary Load(string name)
    {
        if (!stock.Value.Places.TryGetValue(Rpf9Names.Hash(name), out var place))
        {
            var near = Find(name).Take(5).ToArray();
            throw new ArgumentException($"The game has no clip dictionary \"{name}\"." + (near.Length > 0 ? $" Did you mean {string.Join(", ", near)}?" : " anim-clips finds them by words of their names."));
        }
        using var anim = Open();
        return Load(anim, place);
    }

    static Gta6ClipDictionary Load(Rpf9Archive archive, ReadOnlySpan<int> place)
    {
        int index = place[0];
        var entry = archive.Entries.First(entry => entry.Index == index);
        if (place.Length > 1)
        {
            using var nested = archive.OpenNested(entry);
            return Load(nested, place[1..]);
        }
        var clips = Gta6ClipDictionary.Load(archive.Extract(entry), entry.ResourceFlags!.Value);
        return Gta6Cutscene.IsTake(clips) ? Gta6Cutscene.AttachSections(clips, archive) : clips;
    }
}
