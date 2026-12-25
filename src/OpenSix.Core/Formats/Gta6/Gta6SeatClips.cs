using System.Collections.Concurrent;
using System.Numerics;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// How the game's own people sit in its vehicles, for a seat of one: the clips made for the vehicle or else those for how the
/// game says one sits there (<see cref="Gta6VehicleLayouts"/>). Where it says nothing, or by a name that isn't made of the
/// clips' words, it is those for the vehicle's other seats, or whose hands come nearest to its controls.
/// </summary>
/// <param name="skeleton">The skeleton of Lucia (true) or Jason.</param>
public sealed class Gta6SeatClips(Gta6SceneModels models, Gta6ClipLibrary clips, Gta6VehicleLayouts layouts, Func<bool, Gta6TargetSkeleton> skeleton)
{
    const string Vehicles = "gameplay@vehicles@", InSeat = "in_seat", Default = "default", Pilot = "pilot", Other = "passenger";

    // How the names of the dictionaries end whose clips sit there or start from it, the best first: the last is of changing seats.
    static readonly string[] Endings = ["@base", "@base@still", "@base@stance_centre", "@base@stance_left", "@steer@two_hand", "@shuffles@to_"];

    // The clips that sit still or start with that, the best first. A rider's feet are on the pedals or footpegs, not one on the ground.
    static readonly string[] Still = ["sit", "no_lean", "steer", "sit_to_still_lf", "still", "sit_still", "reference", "reference_still", "startengine_intro", "close_door", "close_opposite_door", "close_opposite_door_near", "shuffle_seat"];

    // What isn't how one usually sits there.
    static readonly string[] Special = ["dog", "female", "scripted", "buddy", "moving", "injured", "tired", "slope"];

    /// <summary>A dictionary of clips for a seat, such as gameplay@vehicles@car@in_seat@sports@default@front_left@normal@base.</summary>
    internal sealed class Seat
    {
        readonly string[] parts;
        // The words before the place: a group, and mostly a kind of it.
        readonly string[] words;
        readonly HashSet<uint> records, layouts;

        Seat(string dictionary, string[] parts, int place)
        {
            (Dictionary, this.parts, Place) = (dictionary, parts, parts[place]);
            words = [.. parts[2..place].Where(word => word != Default)];
            Rank = Array.FindIndex(Endings, ending => EndsWith(dictionary, ending)) * 100 + parts.Length;
            string[] stems = [.. Stems().Distinct()];
            records = [.. stems.SelectMany(stem => PlaceNames().Select(name => GtaHash.Joaat($"seat_anim_{stem}_{name}")))];
            layouts = [.. stems.Select(stem => GtaHash.Joaat("layout_" + stem))];
        }

        public string Dictionary { get; }
        public string Place { get; }
        public string Family => parts[0];
        public string Group => parts[2];

        /// <summary>The fewer the more it is the usual way to sit there.</summary>
        public int Rank { get; }

        /// <summary>Whether it is for all the vehicles of its group and not for one of them.</summary>
        public bool IsCommon => words.Length == 1;

        /// <summary>Reads a dictionary's name; null when it is none of a seat that one usually sits in like that.</summary>
        public static Seat? Of(string dictionary)
        {
            if (!dictionary.StartsWith(Vehicles, StringComparison.Ordinal))
                return null;
            string[] parts = dictionary[Vehicles.Length..].Split('@');
            int place = Array.FindIndex(parts, part => part.StartsWith("front", StringComparison.Ordinal) || part.StartsWith("rear", StringComparison.Ordinal) || part is "centre" or "center");
            return place > 2 && parts[1] == InSeat && !parts.Any(part => Special.Contains(part) || part.EndsWith("_combat", StringComparison.Ordinal) || part.EndsWith("turret", StringComparison.Ordinal))
                && Endings.Any(ending => EndsWith(dictionary, ending)) ? new Seat(dictionary, parts, place) : null;
        }

        static bool EndsWith(string dictionary, string ending) => ending[^1] == '_' ? dictionary.Contains(ending, StringComparison.Ordinal) : dictionary.EndsWith(ending, StringComparison.Ordinal);

        // What the game's records can call it: sport_bike of motorbike is a bike_sport there, and cargobob of heli a heli_cargobob.
        IEnumerable<string> Stems()
        {
            string word = words[^1];
            string[] turned = [.. word.Split('_').Reverse()], families = Family switch { "motorbike" => ["bike"], "flyers" => ["plane", "heli"], _ => [Family] };
            foreach (string name in new[] { word, word.Replace("_", ""), string.Join('_', turned), string.Concat(turned) })
                foreach (string stem in families.Select(family => $"{family}_{name}").Append(name))
                    yield return stem;
            if (words.Length > 1)
            {
                yield return $"{words[0]}_{words[1]}";
                yield return $"{words[1]}_{words[0]}";
            }
        }

        IEnumerable<string> PlaceNames() => Place switch
        {
            "front" or "front_left" or "centre" => [Place, "driver"],
            "front_right" or "rear" => [Place, Other],
            _ => [Place],
        };

        /// <summary>Whether it is made for a vehicle, whose name it has.</summary>
        public bool IsFor(string vehicle) => words.Contains(vehicle);

        /// <summary>Whether its name is the end of a vehicle's, as streamer is of 216cstreamer.</summary>
        public bool IsLike(string vehicle) => words.Any(word => word.Length > 4 && vehicle.EndsWith(word, StringComparison.Ordinal));

        /// <summary>What the dictionary would be called that is for the drivers of the whole group.</summary>
        public string Usual => $"{Vehicles}{Family}@{InSeat}@{Group}@{Default}@{(Place.EndsWith("_left", StringComparison.Ordinal) || Place.EndsWith("_right", StringComparison.Ordinal) ? "front_left" : "front")}@normal{Endings[0]}";

        public bool IsRecord(uint name) => records.Contains(name);
        public bool IsLayout(uint name) => layouts.Contains(name);
        public bool Has(string part) => parts.Contains(part);
    }

    readonly Lazy<Seat[]> seats = new(() =>
    {
        var known = clips.Names.Select(Seat.Of).OfType<Seat>().ToArray();
        // Some that no file of the game names, such as the quads', are called like the others of their group.
        return [.. known, .. known.Select(seat => seat.Usual).Distinct().Except(known.Select(seat => seat.Dictionary)).Where(clips.Has).Select(Seat.Of).OfType<Seat>()];
    });

    // The clip of a dictionary that sits still, and where its hands' palms are from the seat.
    internal sealed record Sitting(string Clip, Vector3 Left, Vector3 Right);

    readonly ConcurrentDictionary<string, Sitting?> measured = [];

    /// <summary>The clip the game's people sit still with in a vehicle's seat, by its dictionary and name. It starts with that pose.</summary>
    public (string Dictionary, string Clip) Find(Gta6SceneObject vehicle, string seat) => Choose(vehicle, seat) is { } found ? (found.Dictionary, Of(found)!.Clip)
        : throw new ArgumentException($"The game has no clips of sitting in {seat} of {vehicle.Model}.");

    internal Seat? Choose(Gta6SceneObject vehicle, string seat)
    {
        string name = models.StockOf(vehicle.Model ?? "");
        var model = models.Load(vehicle);
        string[] places = Places(seat);
        bool drives = Gta6SeatControls.IsFor(model, seat);
        var known = seats.Value.Where(known => places.Contains(known.Place) && !known.Has(drives ? Other : Pilot)).OrderBy(known => Array.IndexOf(places, known.Place)).ThenBy(known => known.Rank).ToArray();
        Seat? Best(Func<Seat, bool> fits) => known.Where(fits).FirstOrDefault(known => Of(known) != null);
        if (Best(known => known.IsFor(name)) is { } own)
            return own;
        if (layouts.Of(name, seat) is var (layout, sits))
        {
            var others = layouts.With(sits);
            if ((Best(known => known.IsRecord(sits)) ?? Best(known => known.IsLayout(layout)) ?? Best(known => others.Any(known.IsLayout))) is { } said)
                return said;
            foreach (var (_, other) in layouts.Seats(name))
                if (seats.Value.FirstOrDefault(known => known.IsRecord(other)) is { } near && Best(known => known.IsCommon && (known.Family, known.Group) == (near.Family, near.Group)) is { } together)
                    return together;
        }
        if (Best(known => known.IsLike(name)) is { } like)
            return like;
        string[] families = Families(models.ClassOf(Gta6ObjectKind.Vehicle, name) ?? "", model);
        var rest = known.Where(known => families.Contains(known.Family) && known.IsCommon && Of(known) != null).ToArray();
        if (drives)
            return rest.MinBy(known => Off(Of(known)!, model, seat));
        // They sit as those of the vehicle whose driver sits most like this one's.
        string? group = Gta6SeatControls.Driver(model) is { } driver && driver != seat ? Choose(vehicle, driver)?.Group : null;
        return rest.FirstOrDefault(known => known.Group == group) ?? rest.FirstOrDefault();
    }

    static string[] Families(string vehicleClass, Gta6SceneModel model) => vehicleClass switch
    {
        _ when vehicleClass == "flyers" || Gta6SeatControls.Flies(model) => ["flyers"],
        _ when vehicleClass.StartsWith("boats", StringComparison.Ordinal) || vehicleClass == "coastguard" => ["boat"],
        "motorbikes" or "quads" => ["motorbike"],
        "bicycles-scooters-mobility" => ["bicycle", "motorbike", "utility"],
        "construction" or "farm" or "industrial" or "utility" or "military" => [vehicleClass, "car"],
        "trains" => ["industrial"],
        _ => ["car"],
    };

    // What the clips call a seat, the most fitting first.
    static string[] Places(string seat)
    {
        if (seat is "seat_f" or "seat_r")
            return seat == "seat_f" ? ["front", "front_left", "centre", "center"] : ["rear", "rear_left"];
        string[] parts = seat.Split('_');
        string side = parts[1] == "dside" ? "left" : "right", row = parts[^1];
        if (row.Length > 0 && row[0] != 'r')
            return side == "left" ? ["front_left", "front", "centre", "center"] : ["front_right"];
        return row.Length > 1 ? [$"rear_{side}_{row[1..]}", $"rear_{side}", "rear"] : [$"rear_{side}", "rear"];
    }

    Sitting? Of(Seat seat) => measured.GetOrAdd(seat.Dictionary, name =>
    {
        var jason = skeleton(false);
        var found = clips.Read(name, false, jason).Clips;
        foreach (var clip in Still.Select(wanted => found.FirstOrDefault(clip => clip.Name == wanted)).OfType<Gta6Clip>())
        {
            var project = new Gta6AnimationProject();
            try
            {
                Gta6ClipPoses.Read(clip, jason, clip.FramesPerSecond, 0, 0).KeyOn(project.Peds[0], 0);
            }
            catch (ArgumentException)
            {
                // Some move only the vehicle.
                continue;
            }
            var scene = new Gta6Scene(project, new Gta6SceneAssets(_ => jason, models.Load));
            Vector3 Palm(string hand) => scene.Spot(project.Peds[0].Name, hand, 0).Apply(Gta6Scene.Palm);
            return new Sitting(clip.Name, Palm("SKEL_L_Hand"), Palm("SKEL_R_Hand"));
        }
        return null;
    });

    // How far the hands are from a vehicle's controls, in metres.
    internal static float Off(Sitting sitting, Gta6SceneModel model, string seat)
    {
        float OfHand(Vector3 palm, int side) => Gta6SeatControls.Near(model, seat, side, model.Spots[seat].Apply(palm)) is { } control ? Vector3.Distance(model.Spots[seat].Apply(palm), control) : 0;
        return (OfHand(sitting.Left, 1) + OfHand(sitting.Right, -1)) / 2;
    }
}
