using System.Buffers.Binary;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>An addon weapon as its donor's weapon file gets it: the names of its own records and what differs from the donor.</summary>
/// <param name="Weapon">The weapon info's name (<c>WEAPON_*</c>), the hash scripts and the console give.</param>
/// <param name="Spec">The weapon spec's name (<c>WEAPONSPEC_*_DEFAULT</c>), the item the inventory and the catalog know.</param>
/// <param name="Slot">The weapon slot's name (<c>SLOT_*</c>): a slot of its own, so the weapon wheel keeps it beside the donor.</param>
/// <param name="Order">The slot's place in the weapon wheel's order (stock slots use 10 to 700).</param>
/// <param name="Range">The weapon's range in metres; null keeps the donor's.</param>
/// <param name="Model">The weapon's own model (a drawable of <c>models/weapons.rpf</c> with an archetype in its
/// <c>weapons.psin</c>, <see cref="Gta6WeaponModels"/>); null keeps the donor's look.</param>
/// <param name="Stats">Its own damage and magazine; null keeps the donor's.</param>
/// <param name="Audio">Its own weapon audio object (a GameObjects weapon record, <see cref="Gta6WeaponSounds"/>); null keeps the donor's sounds.</param>
/// <param name="Magazine">Its own magazine, for a weapon with a model of its own; null leaves it the donor's.</param>
public sealed record Gta6WeaponClone(string Weapon, string Spec, string Slot, int Order, float? Range = null, string? Model = null,
    Gta6WeaponStats? Stats = null, uint? Audio = null, Gta6WeaponMagazine? Magazine = null);

/// <summary>The magazine a weapon is fed by.</summary>
/// <param name="Rounds">The rounds it holds.</param>
/// <param name="Model">The model shown in the weapon and in the hand; null shows none (the weapon's model has its magazine in it).</param>
public sealed record Gta6WeaponMagazine(int Rounds, string? Model = null);

/// <summary>
/// The parts a weapon is held by, as Murmur64 names: its frame (or receiver) model and that of its pistol grip, or of its stock
/// when that has the grip, and the bone of the frame (its joaat) that part hangs from.
/// </summary>
public sealed record Gta6HeldParts(ulong Frame, ulong? Grip, uint Socket);

/// <summary>What a weapon does to what it hits, in GTA V's units, which GTA VI's weapons share (pistols 20 to 60, rifles 20 to 35).</summary>
/// <param name="Damage">The damage of a bullet, a pellet or a blow; null keeps the donor's.</param>
/// <param name="ClipSize">The rounds in its magazine; null keeps the donor's.</param>
/// <param name="FalloffStart">How far, in metres, it does its whole damage.</param>
/// <param name="FalloffEnd">How far, in metres, its damage has fallen to <paramref name="FalloffDamage"/> of itself.</param>
/// <param name="FalloffDamage">The share of its damage left past <paramref name="FalloffEnd"/>.</param>
/// <param name="ShotInterval">The seconds between its shots; null keeps the donor's.</param>
/// <param name="Automatic">Whether it fires on while the trigger is held, not once; null keeps the donor's.</param>
/// <param name="SpreadRatio">How wide its shots spread, against GTA V's usual gun of its group; null keeps the donor's spread.</param>
public sealed record Gta6WeaponStats(float? Damage = null, int? ClipSize = null, float FalloffStart = 0, float FalloffEnd = 0, float FalloffDamage = 1,
    float? ShotInterval = null, bool? Automatic = null, float? SpreadRatio = null);

/// <summary>
/// GTA VI's weapon definitions: <c>packs.rpf/packs/base/data/weapons/weapon_metadata.rpf</c>, mounted by the core pack's
/// changeset <c>core_weapon</c>, holds one PSO file per weapon (and shared ones: ammo, mods, pickups...), listed by its
/// manifest (<c>export/data/weapons</c>). A weapon file's root (0x70A06C31) is one list of named items of many types; the
/// game registers each, so a file can hold more than one weapon. An addon weapon is three of its donor's items copied into
/// the donor's file under new names (tested in game 2026-12-21): the weapon info (<see cref="InfoType"/>, the CWeaponInfo
/// of GTA V: name +8, slot +0x20, the audio object its sounds come from +0x24, range +0x1A4), the weapon spec (<see cref="SpecType"/>: name +8, weapon info +0xC) and
/// the slot (<see cref="SlotType"/>: name +8, wheel order +0xC). The copies share everything else with the donor (its
/// ammo, mods, model layout and pickups, reached through the same pointers). A weapon with a model of its own also gets
/// a model layout of its own (<see cref="LayoutType"/>: name +8, slots +0x30, the info naming it at +0x3C8): the donor's,
/// its frame (or receiver) slot showing a new element (<see cref="ElementType"/>: name +8, the model's Murmur64 +0x10 and
/// joaat +0x18, scale +0x40) whatever mod is fitted, its root as it is, and its other parts hidden. A weapon with stats of
/// its own gets its own ammo item (<see cref="AmmoType"/>: name +0x10, damage +0x18, falloff +0x78; the info lists it at
/// +0x58), falloff item (<see cref="FalloffType"/>: name +8, a list of distances and shares of the damage +0x10) and clip
/// (in the info, +0x80: rounds +0x10, rounds a reload animation puts in +0x14). How long a weapon's actions take is in a
/// record several weapons share (<see cref="TimingType"/>, in a file of its own: name +8, a map from an action to its seconds
/// +0x10), named by the info at +0x74; one with a rate of fire of its own gets its own copy there. The weapon files' own
/// names are not known (the archive lists them by hashes no tried name gives), which is why the copies go into the
/// donor's file rather than a file of their own.
/// </summary>
public static partial class Gta6WeaponMetadata
{
    public const string NestedPath = "packs/base/data/weapons/weapon_metadata";
    public const uint InfoType = 0x454C2E3B, SpecType = 0xBC92474A, SlotType = 0x308ADC12;
    public const uint LayoutType = 0x5AD6772F, ElementType = 0x85492DC3;
    public const uint AmmoType = 0xF6FF3137, FalloffType = 0x01FF1E21;
    /// <summary>The root of a weapon file (and of the shared ones): a list of items. The manifest's root is another type.</summary>
    const uint FileType = 0x70A06C31;
    /// <summary>A weapon info's flags, and the one of a gun that fires on while the trigger is held (names as GTA V's: "WeaponFlags", "Automatic").</summary>
    const uint FlagsMember = 0x2772D9CA, AutomaticFlag = 0xC08049E9;
    /// <summary>The flag of a weapon held with both hands (GTA V's "TwoHanded").</summary>
    const uint TwoHandedFlag = 0x56DF2692;
    const int NameAt = 0x08, SpecWeaponAt = 0x0C, InfoSlotAt = 0x20, InfoAudioAt = 0x24, InfoRangeAt = 0x1A4, SlotOrderAt = 0x0C;
    /// <summary>
    /// The slots of the part a weapon is held by, which a ported model's layout shows the model in: a pistol's (and a melee
    /// weapon's) frame, a rifle's, SMG's or shotgun's receiver. And the root's, which every part hangs from.
    /// </summary>
    static readonly uint[] FrameSlots = [GtaHash.Joaat("frame"), GtaHash.Joaat("receiver")];
    static readonly uint RootSlot = GtaHash.Joaat("root");
    /// <summary>The slots of a long gun's pistol grip: a rifle's or shotgun's "grip", an SMG's "pgrip".</summary>
    static readonly uint[] GripSlots = [GtaHash.Joaat("grip"), GtaHash.Joaat("pgrip")];
    /// <summary>The stock's slot: the part a long gun without a pistol grip (a hunting rifle, most shotguns) is held by.</summary>
    static readonly uint StockSlot = GtaHash.Joaat("stock");
    /// <summary>The receiver's bones a pistol grip and a stock hang from. The battle rifle's calls the first <see cref="OtherGripSocket"/>.</summary>
    internal static readonly uint GripSocket = GtaHash.Joaat("WAP_Pgrip"), OtherGripSocket = GtaHash.Joaat("WAP_Grip"), StockSocket = GtaHash.Joaat("WAP_Stock");
    /// <summary>The scale a hidden donor part is drawn at.</summary>
    const float HiddenScale = 0.0001f;
    const int InfoAmmoAt = 0x58, InfoClipsAt = 0x80, ClipRoundsAt = 0x10, ClipReloadRoundsAt = 0x14;
    const int AmmoNameAt = 0x10, AmmoDamageAt = 0x18, AmmoFalloffAt = 0x78, FalloffPointsAt = 0x10;
    const int InfoLayoutAt = 0x3C8, LayoutSlotsAt = 0x30, LayoutSlotOptionsAt = 0x08, ElementModelAt = 0x10, ElementJoaatAt = 0x18, ElementScaleAt = 0x40, ElementSurfaceAt = 0x50;
    /// <summary>A weapon part (a magazine, a grip, an optic...): what it sets is a list of pointers to records of a value's name and value.</summary>
    const uint PartType = 0xA5791C62;
    /// <summary>The value a magazine sets: the rounds the weapon holds with it, whatever its info's clip says.</summary>
    const uint RoundsValue = 0xDE83B1ED;
    /// <summary>The condition a layout's option is shown on when a part is fitted.</summary>
    const uint PartFittedType = 0x38D9AD3A;
    /// <summary>How long each action of a weapon takes, by the action's name.</summary>
    public const uint TimingType = 0x0FC5FF10;
    /// <summary>The action that lasts from one shot to the next: GTA V's TimeBetweenShots.</summary>
    const uint ShotAction = 0x297A5E32;
    /// <summary>How accurate a weapon is. GTA V's fields, in values of GTA VI's own: its guns spread 2 to 3 degrees, GTA V's 1 to 5.</summary>
    public const uint AccuracyType = 0xE771FEDC;
    /// <summary>The info's accuracy, which the game takes a shot's spread from (the next field names one it does not).</summary>
    const int InfoAccuracyAt = 0x90;
    const int InfoGroupAt = 0x2C, SpreadAt = 0x0C;
    /// <summary>The spreads the game takes for the usual one in two other states (exe 0xC919F0); below 0 where a weapon has none, 0.9 of the usual one in most.</summary>
    static readonly int[] StateSpreadsAt = [0x1C, 0x20];
    const int InfoTimingAt = 0x74, TimingActionsAt = 0x10, ActionSize = 0x10, ActionTimesAt = 0x08, UsualTimeAt = 0x08, TimeSecondsAt = 0x04;
    const int SpecPartsAt = 0x50, PartValuesAt = 0x10, ValueNameAt = 0x08, ValueAt = 0x20, OptionConditionAt = 0x08, FittedPartAt = 0x10;

    /// <summary>A weapon file of the game: its entry in <see cref="NestedPath"/> and the weapon infos it defines.</summary>
    public sealed record WeaponFile(int Index, string Path, IReadOnlyList<uint> Weapons);

    /// <summary>Every weapon file of <c>weapon_metadata.rpf</c> in <paramref name="packsPath"/> and the weapons each defines.</summary>
    public static IReadOnlyList<WeaponFile> Files(string packsPath, Rpf9Keys keys) => Files(ItemFiles(packsPath, keys));

    internal static IReadOnlyList<WeaponFile> Files(IEnumerable<ItemFile> itemFiles)
    {
        var files = new List<WeaponFile>();
        foreach (var (entry, _, pso) in itemFiles)
        {
            var weapons = Items(pso).Where(item => item.Type == InfoType).Select(item => Name(pso, item)).ToList();
            if (weapons.Count > 0)
                files.Add(new WeaponFile(entry.Index, entry.Path, weapons));
        }
        return files;
    }

    /// <summary>Every model element (<see cref="ElementType"/>) the files of <c>weapon_metadata.rpf</c> define: its name and its model's Murmur64.</summary>
    public static IReadOnlyDictionary<uint, ulong> ElementModels(string packsPath, Rpf9Keys keys) => ElementModels(ItemFiles(packsPath, keys));

    internal static IReadOnlyDictionary<uint, ulong> ElementModels(IEnumerable<ItemFile> itemFiles) => Elements(itemFiles, ElementModel);

    /// <summary>What a model element shows.</summary>
    /// <param name="Model">Its model's Murmur64.</param>
    /// <param name="ModelJoaat">Its model's joaat.</param>
    /// <param name="Surface">A name of <c>data/weapon_surface_presets.psin</c>: the model's finish and wear.</param>
    public readonly record struct ElementLook(ulong Model, uint ModelJoaat, uint Surface);

    /// <summary>What every model element the files of <c>weapon_metadata.rpf</c> define shows, by the element's name.</summary>
    public static IReadOnlyDictionary<uint, ElementLook> ElementLooks(string packsPath, Rpf9Keys keys) => ElementLooks(ItemFiles(packsPath, keys));

    internal static IReadOnlyDictionary<uint, ElementLook> ElementLooks(IEnumerable<ItemFile> itemFiles) =>
        Elements(itemFiles, (pso, element) => new ElementLook(ElementModel(pso, element), U32(pso, element, ElementJoaatAt), U32(pso, element, ElementSurfaceAt)));

    static Dictionary<uint, T> Elements<T>(IEnumerable<ItemFile> itemFiles, Func<Gta6Pso, Item, T> read)
    {
        var elements = new Dictionary<uint, T>();
        foreach (var (_, _, pso) in itemFiles)
            foreach (var item in Items(pso).Where(item => item.Type == ElementType))
                elements.TryAdd(Name(pso, item), read(pso, item));
        return elements;
    }

    /// <summary>A file of <see cref="NestedPath"/> with action timings (<see cref="TimingType"/>): the seconds between shots of each that has them, by its name.</summary>
    public sealed record TimingFile(string Path, byte[] Data, IReadOnlyDictionary<uint, float> ShotIntervals);

    /// <summary>Every file of <c>weapon_metadata.rpf</c> in <paramref name="packsPath"/> that has weapons' times between shots.</summary>
    public static IReadOnlyList<TimingFile> TimingFiles(string packsPath, Rpf9Keys keys) => TimingFiles(ItemFiles(packsPath, keys));

    internal static IReadOnlyList<TimingFile> TimingFiles(IEnumerable<ItemFile> itemFiles) =>
        [.. itemFiles.Select(file => new TimingFile(file.Entry.Path, file.Data, ShotIntervals(file.Pso))).Where(file => file.ShotIntervals.Count > 0)];

    /// <summary>The seconds between shots in each timing of <paramref name="file"/> that has them, by the timing's name.</summary>
    public static IReadOnlyDictionary<uint, float> ShotIntervals(byte[] file) => ShotIntervals(Gta6Pso.Load(file));

    static Dictionary<uint, float> ShotIntervals(Gta6Pso pso)
    {
        var intervals = new Dictionary<uint, float>();
        foreach (var item in Items(pso).Where(item => item.Type == TimingType))
            if (ShotTime(pso, item) is { } shot)
                intervals.TryAdd(Name(pso, item), F32At(pso, shot.Usual.Block, shot.Usual.Offset + TimeSecondsAt));
        return intervals;
    }

    /// <summary>The timing <paramref name="weapon"/>'s info in <paramref name="file"/> names.</summary>
    public static uint Timing(byte[] file, uint weapon)
    {
        var pso = Gta6Pso.Load(file);
        return U32(pso, Items(pso).First(item => item.Type == InfoType && Name(pso, item) == weapon), InfoTimingAt);
    }

    /// <summary>The name of <paramref name="weapon"/>'s own timing.</summary>
    static string TimingOf(string weapon) => weapon + "_TIMING";

    /// <summary>
    /// A file of timings (<see cref="TimingFiles"/>) with one of its own for each of <paramref name="weapons"/>: a copy of the
    /// timing <c>Stock</c> with <c>Interval</c> seconds between shots. Every other action is the stock one's, by the same
    /// pointer, and so are the shot's times on conditions (a weapon by its name, a way of firing).
    /// </summary>
    public static byte[] AddTimings(byte[] file, IReadOnlyList<(string Weapon, uint Stock, float Interval)> weapons)
    {
        var pso = Gta6Pso.Load(file);
        if (pso.ChecksumValid != true)
            throw new InvalidDataException("The timing file's checksum does not match.");
        var items = Items(pso);
        var growth = new Gta6PsoGrowth(pso);
        var added = new List<ulong>();
        foreach (var (weapon, stock, interval) in weapons)
        {
            var item = items.First(item => item.Type == TimingType && Name(pso, item) == stock);
            var shot = ShotTime(pso, item) ?? throw new InvalidDataException($"Timing 0x{stock:X8} has no time between shots.");
            var usual = pso.Block(shot.Usual.Block).Slice(shot.Usual.Offset, StructSize(pso, shot.Usual.Block)).ToArray();
            BinaryPrimitives.WriteSingleLittleEndian(usual.AsSpan(TimeSecondsAt), interval);
            var times = pso.Block(shot.Times.Block).Slice(shot.Times.Offset, StructSize(pso, shot.Times.Block)).ToArray();
            BinaryPrimitives.WriteUInt64LittleEndian(times.AsSpan(UsualTimeAt), growth.Append(shot.Usual.Block, usual, like: shot.UsualPointer));
            var actions = pso.Block(shot.Actions.Block).Slice(shot.Actions.Offset, shot.Actions.Count * ActionSize).ToArray();
            BinaryPrimitives.WriteUInt64LittleEndian(actions.AsSpan(shot.Index * ActionSize + ActionTimesAt), growth.Append(shot.Times.Block, times, like: shot.TimesPointer));
            var copy = Copy(pso, item);
            Write(copy, NameAt, GtaHash.Joaat(TimingOf(weapon)));
            BinaryPrimitives.WriteUInt64LittleEndian(copy.AsSpan(TimingActionsAt + 8), growth.Append(shot.Actions.Block, actions, like: shot.Actions.Pointer));
            added.Add(growth.Append(item.Block, copy, like: item.Pointer));
        }
        return AddRootItems(file, pso, growth, added);
    }

    /// <summary>
    /// The file of <c>weapon_metadata.rpf</c> with the weapons' accuracies (<see cref="AccuracyType"/>): the spread of each, by
    /// its name, and between which spreads the game's own weapons of each group are, by the group's.
    /// </summary>
    public sealed record AccuracyFile(string Path, byte[] Data, IReadOnlyDictionary<uint, float> Spreads, IReadOnlyDictionary<uint, (float Least, float Most)> Groups)
    {
        /// <summary>The spread <paramref name="ratio"/> times that of the accuracy <paramref name="stock"/>, kept within those of <paramref name="group"/>'s weapons.</summary>
        public float Scaled(uint stock, uint group, float ratio) =>
            Groups.TryGetValue(group, out var range) ? Math.Clamp(Spreads[stock] * ratio, range.Least, range.Most) : Spreads[stock];
    }

    /// <summary>The accuracies of the weapons in <paramref name="packsPath"/>; null when no file, or more than one, has any.</summary>
    public static AccuracyFile? Accuracies(string packsPath, Rpf9Keys keys) => Accuracies(ItemFiles(packsPath, keys));

    internal static AccuracyFile? Accuracies(IEnumerable<ItemFile> itemFiles)
    {
        var files = new List<(string Path, byte[] Data, Dictionary<uint, float> Spreads)>();
        var weapons = new List<(uint Group, uint Accuracy)>();
        foreach (var (entry, data, pso) in itemFiles)
        {
            var items = Items(pso);
            weapons.AddRange(items.Where(item => item.Type == InfoType).Select(item => (U32(pso, item, InfoGroupAt), U32(pso, item, InfoAccuracyAt))));
            if (Spreads(pso, items) is { Count: > 0 } spreads)
                files.Add((entry.Path, data, spreads));
        }
        if (files.Count != 1)
            return null;
        var file = files[0];
        var groups = weapons.Where(w => file.Spreads.GetValueOrDefault(w.Accuracy) > 0).GroupBy(w => w.Group, w => file.Spreads[w.Accuracy])
            .ToDictionary(group => group.Key, group => (group.Min(), group.Max()));
        return new AccuracyFile(file.Path, file.Data, file.Spreads, groups);
    }

    /// <summary>The spread of each accuracy in <paramref name="file"/>, by its name.</summary>
    public static IReadOnlyDictionary<uint, float> Spreads(byte[] file)
    {
        var pso = Gta6Pso.Load(file);
        return Spreads(pso, Items(pso));
    }

    static Dictionary<uint, float> Spreads(Gta6Pso pso, List<Item> items)
    {
        var spreads = new Dictionary<uint, float>();
        foreach (var item in items.Where(item => item.Type == AccuracyType))
            spreads.TryAdd(Name(pso, item), F32At(pso, item.Block, item.Offset + SpreadAt));
        return spreads;
    }

    /// <summary>The accuracy and the group <paramref name="weapon"/>'s info in <paramref name="file"/> names.</summary>
    public static (uint Accuracy, uint Group) Accuracy(byte[] file, uint weapon)
    {
        var pso = Gta6Pso.Load(file);
        var info = Items(pso).First(item => item.Type == InfoType && Name(pso, item) == weapon);
        return (U32(pso, info, InfoAccuracyAt), U32(pso, info, InfoGroupAt));
    }

    /// <summary>The name of <paramref name="weapon"/>'s own accuracy.</summary>
    static string AccuracyOf(string weapon) => weapon + "_ACCURACY";

    /// <summary>
    /// The file of accuracies (<see cref="Accuracies"/>) with one of its own for each of <paramref name="weapons"/>: a copy of
    /// the accuracy <c>Stock</c> with the spread <c>Spread</c>, those of its other states scaled with it.
    /// </summary>
    public static byte[] AddAccuracies(byte[] file, IReadOnlyList<(string Weapon, uint Stock, float Spread)> weapons)
    {
        var pso = Gta6Pso.Load(file);
        if (pso.ChecksumValid != true)
            throw new InvalidDataException("The accuracy file's checksum does not match.");
        var items = Items(pso);
        var growth = new Gta6PsoGrowth(pso);
        var added = new List<ulong>();
        foreach (var (weapon, stock, spread) in weapons)
        {
            var item = items.First(item => item.Type == AccuracyType && Name(pso, item) == stock);
            float usual = F32At(pso, item.Block, item.Offset + SpreadAt);
            var copy = Copy(pso, item);
            Write(copy, NameAt, GtaHash.Joaat(AccuracyOf(weapon)));
            BinaryPrimitives.WriteSingleLittleEndian(copy.AsSpan(SpreadAt), spread);
            foreach (int at in StateSpreadsAt)
                if (usual > 0 && F32At(pso, item.Block, item.Offset + at) is > 0 and var other)
                    BinaryPrimitives.WriteSingleLittleEndian(copy.AsSpan(at), other * spread / usual);
            added.Add(growth.Append(item.Block, copy, like: item.Pointer));
        }
        return AddRootItems(file, pso, growth, added);
    }

    static int StructSize(Gta6Pso pso, int block) =>
        (pso.Struct(pso.Blocks[block - 1].TypeHash) ?? throw new InvalidDataException($"Block {block} has no structure.")).Size;

    // Where a timing has its time between shots: its map of actions (pairs of a name and a pointer), the shot's place in it,
    // the shot's times and the one that counts when none on a condition does. Null when it has none.
    sealed record ShotTimes(SmallList Actions, int Index, (int Block, int Offset) Times, ulong TimesPointer, (int Block, int Offset) Usual, ulong UsualPointer);

    static ShotTimes? ShotTime(Gta6Pso pso, Item timing)
    {
        var actions = SmallArray(pso, timing.Block, timing.Offset + TimingActionsAt + 8);
        for (int i = 0; i < actions.Count; i++)
        {
            int at = actions.Offset + i * ActionSize;
            if (U32At(pso, actions.Block, at) != ShotAction)
                continue;
            ulong timesPointer = BinaryPrimitives.ReadUInt64LittleEndian(pso.Block(actions.Block)[(at + ActionTimesAt)..]);
            if (pso.Resolve(timesPointer) is not { } times)
                return null;
            ulong usualPointer = BinaryPrimitives.ReadUInt64LittleEndian(pso.Block(times.Block)[(times.Offset + UsualTimeAt)..]);
            return pso.Resolve(usualPointer) is { } usual ? new ShotTimes(actions, i, times, timesPointer, usual, usualPointer) : null;
        }
        return null;
    }

    /// <summary>A file of <c>weapon_metadata.rpf</c> that is a list of items.</summary>
    internal readonly record struct ItemFile(Rpf9Entry Entry, byte[] Data, Gta6Pso Pso);

    /// <summary>The files of <c>weapon_metadata.rpf</c> that are lists of items, one after the other.</summary>
    internal static IEnumerable<ItemFile> ItemFiles(string packsPath, Rpf9Keys keys)
    {
        using var packs = Rpf9Archive.Open(packsPath, keys, Rpf9Names.Shared());
        using var archive = OpenNested(packs);
        foreach (var entry in archive.Entries.Where(e => !e.IsArchive && !e.IsResource))
        {
            var data = archive.Extract(entry);
            if (!Gta6Pso.IsGta6Pso(data))
                continue;
            var pso = Gta6Pso.Load(data);
            if (pso.Blocks[pso.RootIndex - 1].TypeHash == FileType)
                yield return new ItemFile(entry, data, pso);
        }
    }

    /// <summary>The weapon file at <paramref name="index"/> of <c>weapon_metadata.rpf</c>, as the archive holds it.</summary>
    public static byte[] Extract(string packsPath, Rpf9Keys keys, int index)
    {
        using var packs = Rpf9Archive.Open(packsPath, keys, Rpf9Names.Shared());
        using var archive = OpenNested(packs);
        return archive.Extract(archive.Entries[index]);
    }

    /// <summary>The spec <paramref name="weapon"/>'s file gives it (the first spec item whose weapon info is it).</summary>
    public static uint Spec(byte[] file, uint weapon)
    {
        var pso = Gta6Pso.Load(file);
        foreach (var item in Items(pso).Where(item => item.Type == SpecType))
            if (U32(pso, item, SpecWeaponAt) == weapon)
                return Name(pso, item);
        throw new InvalidDataException($"The weapon file defines no spec of weapon 0x{weapon:X8}.");
    }

    /// <summary>The audio object <paramref name="weapon"/>'s info names, which its sounds come from (most weapons' own name).</summary>
    public static uint Audio(byte[] file, uint weapon)
    {
        var pso = Gta6Pso.Load(file);
        var info = Items(pso).FirstOrDefault(item => item.Type == InfoType && Name(pso, item) == weapon)
            ?? throw new InvalidDataException($"The weapon file does not define weapon 0x{weapon:X8}.");
        return U32(pso, info, InfoAudioAt);
    }

    /// <summary>
    /// The Murmur64 names of the models <paramref name="donor"/>'s frame (or receiver) slot and pistol grip slot show first:
    /// its usual frame part, which a ported model replaces, and its pistol grip (a long gun's receiver leaves the grip bone
    /// the hand takes the weapon by to it); null when its layout has no frame. Parts the file doesn't define (a long gun's
    /// grips are in a file of shared parts) are looked up in <paramref name="elements"/> (<see cref="ElementModels"/>).
    /// </summary>
    public static Gta6HeldParts? HeldParts(byte[] file, uint donor, IReadOnlyDictionary<uint, ulong>? elements = null)
    {
        var pso = Gta6Pso.Load(file);
        var items = Items(pso);
        if (items.FirstOrDefault(item => item.Type == InfoType && Name(pso, item) == donor) is not { } info)
            return null;
        uint layoutName = U32(pso, info, InfoLayoutAt);
        if (items.FirstOrDefault(item => item.Type == LayoutType && Name(pso, item) == layoutName) is not { } layout)
            return null;
        var (slotsBlock, slotsAt, slotCount, _) = Array(pso, layout.Block, layout.Offset + LayoutSlotsAt);
        if (slotCount == 0)
            return null;
        int slotSize = pso.Struct(pso.Blocks[slotsBlock - 1].TypeHash)!.Size;
        ulong? ModelOf(int slot)
        {
            var (optionsBlock, optionsAt, count, _) = slot < 0 ? default : Array(pso, slotsBlock, slotsAt + slot * slotSize + LayoutSlotOptionsAt);
            if (count == 0)
                return null;
            uint elementName = U32At(pso, optionsBlock, optionsAt);
            if (items.FirstOrDefault(item => item.Type == ElementType && Name(pso, item) == elementName) is { } element)
                return ElementModel(pso, element);
            return elements != null && elements.TryGetValue(elementName, out ulong model) ? model : null;
        }
        int SlotOf(params uint[] names) => Enumerable.Range(0, slotCount).FirstOrDefault(i => names.Contains(U32At(pso, slotsBlock, slotsAt + i * slotSize)), -1);
        if (ModelOf(FrameSlot(pso, slotsBlock, slotsAt, slotCount, slotSize)) is not { } frame)
            return null;
        return ModelOf(SlotOf(GripSlots)) is { } grip ? new Gta6HeldParts(frame, grip, GripSocket) : new Gta6HeldParts(frame, ModelOf(SlotOf(StockSlot)), StockSocket);
    }

    /// <summary>
    /// The model (Murmur64) of the magazine the weapon <paramref name="donor"/> of <paramref name="file"/> shows with its standard
    /// one fitted; null when it has none. Parts the file doesn't define are looked up in <paramref name="elements"/>.
    /// </summary>
    public static ulong? MagazineModel(byte[] file, uint donor, IReadOnlyDictionary<uint, ulong> elements)
    {
        var pso = Gta6Pso.Load(file);
        var items = Items(pso);
        if (items.FirstOrDefault(item => item.Type == InfoType && Name(pso, item) == donor) is not { } info
            || items.FirstOrDefault(item => item.Type == SpecType && U32(pso, item, SpecWeaponAt) == donor) is not { } spec
            || StandardMagazine(pso, items, info, spec) is not { } standard)
            return null;
        uint element = StandardElement(pso, items, info, standard);
        return items.FirstOrDefault(item => item.Type == ElementType && Name(pso, item) == element) is { } own ? ElementModel(pso, own)
            : elements.TryGetValue(element, out ulong model) ? model : null;
    }

    // The element the layout's option for the `standard` magazine shows.
    static uint StandardElement(Gta6Pso pso, List<Item> items, Item info, StandardPart standard)
    {
        uint layoutName = U32(pso, info, InfoLayoutAt);
        var layout = items.First(item => item.Type == LayoutType && Name(pso, item) == layoutName);
        var (slotsBlock, slotsAt, _, _) = Array(pso, layout.Block, layout.Offset + LayoutSlotsAt);
        var (block, at, _, _) = Array(pso, slotsBlock, slotsAt + standard.Slot * pso.Struct(pso.Blocks[slotsBlock - 1].TypeHash)!.Size + LayoutSlotOptionsAt);
        return U32At(pso, block, at + standard.Option * pso.Struct(pso.Blocks[block - 1].TypeHash)!.Size);
    }

    static ulong ElementModel(Gta6Pso pso, Item element) => BinaryPrimitives.ReadUInt64LittleEndian(pso.Block(element.Block)[(element.Offset + ElementModelAt)..]);

    // The layout slot of the part the weapon is held by (FrameSlots), or else its first slot past the root that shows a part.
    static int FrameSlot(Gta6Pso pso, int slotsBlock, int slotsAt, int slotCount, int slotSize)
    {
        uint SlotName(int slot) => U32At(pso, slotsBlock, slotsAt + slot * slotSize);
        bool Shows(int slot) => Array(pso, slotsBlock, slotsAt + slot * slotSize + LayoutSlotOptionsAt).Count > 0;
        int frame = Enumerable.Range(0, slotCount).FirstOrDefault(i => FrameSlots.Contains(SlotName(i)) && Shows(i), -1);
        return frame >= 0 ? frame : Enumerable.Range(0, slotCount).FirstOrDefault(i => SlotName(i) != RootSlot && Shows(i), -1);
    }

    /// <summary>
    /// Whether <paramref name="edited"/> still fits the chunks of <paramref name="original"/>: files are read in zlib chunks
    /// of 64 KB, listed in the archive's table, and a redirect that needs more chunks than the entry lists has its list put
    /// in memory of the plugin's own, which can fail (it did for a carbine file grown past 192 KB: the game kept its own).
    /// </summary>
    public static bool FitsChunks(byte[] original, byte[] edited) => (edited.Length + 0xFFFF) / 0x10000 <= (original.Length + 0xFFFF) / 0x10000;

    /// <summary>
    /// <paramref name="file"/> (the weapon file defining <paramref name="donor"/>) with a copy of the donor's weapon info,
    /// spec and slot for each of <paramref name="clones"/>: the copies at the ends of their types' blocks
    /// (<see cref="Gta6PsoGrowth"/>), their pointers inserted after the stock items in the root list, where it is (the data
    /// after it in its block moves, and every pointer to it with it), so the file grows by little more than the copies.
    /// A magazine of a clone's own has the look of the donor's but for its model, looked up in <paramref name="looks"/>
    /// (<see cref="ElementLooks"/>) where a file of shared parts defines that (the micro SMG's). A clone with a rate of fire
    /// of its own names its own timing when the donor's is one of <paramref name="timings"/>; the file of those gets it
    /// (<see cref="AddTimings"/>). One with a spread of its own names its own accuracy in the same way (<paramref name="accuracies"/>,
    /// <see cref="AddAccuracies"/>).
    /// </summary>
    public static byte[] AddWeapons(byte[] file, uint donor, IReadOnlyList<Gta6WeaponClone> clones, IReadOnlyDictionary<uint, ElementLook>? looks = null,
        IReadOnlySet<uint>? timings = null, IReadOnlySet<uint>? accuracies = null)
    {
        var pso = Gta6Pso.Load(file);
        if (pso.ChecksumValid != true)
            throw new InvalidDataException("The weapon file's checksum does not match.");
        var items = Items(pso);
        var info = items.FirstOrDefault(item => item.Type == InfoType && Name(pso, item) == donor)
            ?? throw new InvalidDataException($"The weapon file does not define weapon 0x{donor:X8}.");
        var spec = items.FirstOrDefault(item => item.Type == SpecType && U32(pso, item, SpecWeaponAt) == donor)
            ?? throw new InvalidDataException($"The weapon file defines no spec of weapon 0x{donor:X8}.");
        uint donorSlot = U32(pso, info, InfoSlotAt);
        var slot = items.FirstOrDefault(item => item.Type == SlotType && Name(pso, item) == donorSlot)
            ?? throw new InvalidDataException($"The weapon file does not define the donor's slot 0x{donorSlot:X8}.");

        var growth = new Gta6PsoGrowth(pso);
        var added = new List<ulong>();
        foreach (var clone in clones)
        {
            uint weapon = GtaHash.Joaat(clone.Weapon), slotName = GtaHash.Joaat(clone.Slot);
            var infoCopy = Copy(pso, info);
            Write(infoCopy, NameAt, weapon);
            Write(infoCopy, InfoSlotAt, slotName);
            if (clone.Range is float range)
                BinaryPrimitives.WriteSingleLittleEndian(infoCopy.AsSpan(InfoRangeAt), range);
            if (clone.Audio is uint audio)
                Write(infoCopy, InfoAudioAt, audio);
            if (clone.Stats?.ShotInterval > 0 && timings?.Contains(U32(pso, info, InfoTimingAt)) == true)
                Write(infoCopy, InfoTimingAt, GtaHash.Joaat(TimingOf(clone.Weapon)));
            if (clone.Stats?.SpreadRatio > 0 && accuracies?.Contains(U32(pso, info, InfoAccuracyAt)) == true)
                Write(infoCopy, InfoAccuracyAt, GtaHash.Joaat(AccuracyOf(clone.Weapon)));
            if (clone.Stats?.Automatic is bool automatic)
            {
                var (at, mask) = FlagAt(pso, AutomaticFlag);
                infoCopy[at] = (byte)(automatic ? infoCopy[at] | mask : infoCopy[at] & ~mask);
            }
            var magazine = clone is { Model: not null, Magazine: not null } ? StandardMagazine(pso, items, info, spec) : null;
            if (clone.Model is { } model)
                added.AddRange(OwnLayout(pso, growth, items, info, infoCopy, clone.Weapon, model, magazine, clone.Magazine, looks));
            if (clone.Stats is { } stats)
                added.AddRange(OwnStats(pso, growth, items, info, infoCopy, clone.Weapon, stats));
            var specCopy = Copy(pso, spec);
            Write(specCopy, NameAt, GtaHash.Joaat(clone.Spec));
            Write(specCopy, SpecWeaponAt, weapon);
            if (magazine != null)
                added.Add(OwnMagazine(pso, growth, items, spec, specCopy, clone.Weapon, magazine.Part, clone.Magazine!.Rounds));
            var slotCopy = Copy(pso, slot);
            Write(slotCopy, NameAt, slotName);
            BinaryPrimitives.WriteInt32LittleEndian(slotCopy.AsSpan(SlotOrderAt), clone.Order);
            added.Add(growth.Append(info.Block, infoCopy, like: info.Pointer));
            added.Add(growth.Append(spec.Block, specCopy, like: spec.Pointer));
            added.Add(growth.Append(slot.Block, slotCopy, like: slot.Pointer));
        }

        return AddRootItems(file, pso, growth, added);
    }

    /// <summary>
    /// A PSO file whose root is a list of items (<see cref="FileType"/>: weapon files, weapons.psin) with the data in
    /// <paramref name="growth"/> and the items <paramref name="added"/> points at inserted after its own in the root list,
    /// where it is: the data after the list in its block moves, and every pointer to it with it.
    /// </summary>
    internal static byte[] AddRootItems(byte[] file, Gta6Pso pso, Gta6PsoGrowth growth, IReadOnlyList<ulong> added)
    {
        var (listAt, listPointer, count) = RootList(pso);
        var target = pso.Resolve(listPointer) ?? throw new InvalidDataException("The file's root list is empty.");
        var copied = growth.Apply(file);
        var withCopies = Gta6Pso.Load(copied);
        // Every pointer into the list's block past the list moves with the inserted pointers: the copies' own too.
        var places = Gta6PsoFields.PointerPlaces(withCopies, added.Select(pointer =>
        {
            var at = withCopies.Resolve(pointer)!.Value;
            return (at.Block, at.Offset, withCopies.Blocks[at.Block - 1].TypeHash);
        }));
        var inserted = new byte[added.Count * 8];
        for (int i = 0; i < added.Count; i++)
            BinaryPrimitives.WriteUInt64LittleEndian(inserted.AsSpan(i * 8), added[i]);
        var data = Gta6Pso.SpliceBlock(copied, target.Block, target.Offset + count * 8, 0, inserted, places);
        var grown = Gta6Pso.Load(data);
        int root = grown.Blocks[grown.RootIndex - 1].Offset + listAt;
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(root), (uint)(count + added.Count));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(root + 4), (uint)(count + added.Count));
        Gta6Pso.UpdateChecksum(data);
        if (Gta6Pso.Load(data).ChecksumValid != true)
            throw new InvalidDataException("The edited file's checksum does not verify.");
        return data;
    }

    /// <summary>Whether <paramref name="weapon"/> of <paramref name="file"/> fires on while the trigger is held.</summary>
    public static bool Automatic(byte[] file, uint weapon) => HasFlag(file, weapon, AutomaticFlag);

    /// <summary>Whether <paramref name="weapon"/> of <paramref name="file"/> is held with both hands.</summary>
    public static bool TwoHanded(byte[] file, uint weapon) => HasFlag(file, weapon, TwoHandedFlag);

    static bool HasFlag(byte[] file, uint weapon, uint flag)
    {
        var pso = Gta6Pso.Load(file);
        return HasFlag(pso, Items(pso).First(item => item.Type == InfoType && Name(pso, item) == weapon), flag);
    }

    static bool HasFlag(Gta6Pso pso, Item info, uint flag)
    {
        var (at, mask) = FlagAt(pso, flag);
        return (pso.Block(info.Block)[info.Offset + at] & mask) != 0;
    }

    // The byte of a weapon info that has the flag `name`, and its bit there: the flags are a bit set, whose bits the file names.
    static (int At, int Mask) FlagAt(Gta6Pso pso, uint name)
    {
        var flags = pso.Struct(InfoType)?.Members.FirstOrDefault(member => member.NameHash == FlagsMember)
            ?? throw new InvalidDataException("The weapon file's weapons have no flags.");
        long bit = pso.Enum(flags.Extra)?.Values.Where(value => value.NameHash == name).Select(value => (long?)value.Value).FirstOrDefault()
            ?? throw new InvalidDataException($"The weapon file's weapon flags have no 0x{name:X8}.");
        return (flags.Offset + (int)(bit / 8), 1 << (int)(bit % 8));
    }

    /// <summary>The name of the part <paramref name="weapon"/>'s own magazine is.</summary>
    public static string MagazineOf(string weapon) => weapon + "_MAGAZINE";

    /// <summary>
    /// The part <paramref name="weapon"/>'s standard magazine is, which one of its own is made from; null when it has none (a
    /// revolver, a tube, a bow, a melee weapon).
    /// </summary>
    public static uint? StandardMagazine(byte[] file, uint weapon)
    {
        var pso = Gta6Pso.Load(file);
        var items = Items(pso);
        return items.FirstOrDefault(item => item.Type == InfoType && Name(pso, item) == weapon) is { } info
            && items.FirstOrDefault(item => item.Type == SpecType && U32(pso, item, SpecWeaponAt) == weapon) is { } spec
            && StandardMagazine(pso, items, info, spec) is { } magazine ? Name(pso, magazine.Part) : null;
    }

    /// <summary>The rounds <paramref name="weapon"/>'s standard magazine gives it; null when it has none.</summary>
    internal static int? MagazineRounds(byte[] file, uint weapon)
    {
        var pso = Gta6Pso.Load(file);
        return StandardMagazine(file, weapon) is { } name ? RoundsOf(pso, Items(pso).First(item => item.Type == PartType && Name(pso, item) == name)) : null;
    }

    /// <summary>The magazines <paramref name="weapon"/>'s spec takes, in its order.</summary>
    internal static List<uint> Magazines(byte[] file, uint weapon)
    {
        var pso = Gta6Pso.Load(file);
        var items = Items(pso);
        return [.. Magazines(pso, items, items.First(item => item.Type == SpecType && U32(pso, item, SpecWeaponAt) == weapon)).Select(item => Name(pso, item))];
    }

    /// <summary>The models (Murmur64), scales and surfaces the slot of <paramref name="weapon"/>'s standard magazine shows, of those its file defines.</summary>
    internal static List<(ulong Model, float Scale, uint Surface)> MagazineElements(byte[] file, uint weapon)
    {
        var pso = Gta6Pso.Load(file);
        var items = Items(pso);
        var info = items.First(item => item.Type == InfoType && Name(pso, item) == weapon);
        uint layoutName = U32(pso, info, InfoLayoutAt);
        var layout = items.First(item => item.Type == LayoutType && Name(pso, item) == layoutName);
        var standard = StandardMagazine(pso, items, info, items.First(item => item.Type == SpecType && U32(pso, item, SpecWeaponAt) == weapon))!;
        var (slotsBlock, slotsAt, _, _) = Array(pso, layout.Block, layout.Offset + LayoutSlotsAt);
        var (block, at, count, _) = Array(pso, slotsBlock, slotsAt + standard.Slot * pso.Struct(pso.Blocks[slotsBlock - 1].TypeHash)!.Size + LayoutSlotOptionsAt);
        return [.. Enumerable.Range(0, count).Select(i => U32At(pso, block, at + i * pso.Struct(pso.Blocks[block - 1].TypeHash)!.Size))
            .Select(name => items.FirstOrDefault(item => item.Type == ElementType && Name(pso, item) == name)).OfType<Item>()
            .Select(element => (ElementModel(pso, element), F32At(pso, element.Block, element.Offset + ElementScaleAt), U32(pso, element, ElementSurfaceAt)))];
    }

    sealed record StandardPart(Item Part, int Slot, int Option);

    // The first magazine a spec takes, and the layout's option that shows it. The one a weapon comes with is named by the item
    // catalog (Gta6ItemCatalog), which is this one in nearly every stock weapon.
    static StandardPart? StandardMagazine(Gta6Pso pso, List<Item> items, Item info, Item spec)
    {
        uint layoutName = U32(pso, info, InfoLayoutAt);
        if (Magazines(pso, items, spec).FirstOrDefault() is not { } part
            || items.FirstOrDefault(item => item.Type == LayoutType && Name(pso, item) == layoutName) is not { } layout)
            return null;
        var (slotsBlock, slotsAt, slotCount, _) = Array(pso, layout.Block, layout.Offset + LayoutSlotsAt);
        for (int slot = 0; slot < slotCount; slot++)
        {
            int slotSize = pso.Struct(pso.Blocks[slotsBlock - 1].TypeHash)!.Size;
            var (block, at, count, _) = Array(pso, slotsBlock, slotsAt + slot * slotSize + LayoutSlotOptionsAt);
            for (int option = 0; option < count; option++)
                if (FittedPart(pso, block, at + option * pso.Struct(pso.Blocks[block - 1].TypeHash)!.Size) == Name(pso, part))
                    return new StandardPart(part, slot, option);
        }
        return null;
    }

    // The magazines (parts of the file that set the rounds) a spec takes, in its order.
    static IEnumerable<Item> Magazines(Gta6Pso pso, List<Item> items, Item spec)
    {
        var parts = items.Where(item => item.Type == PartType && RoundsOf(pso, item) != null).ToDictionary(item => Name(pso, item));
        var (block, at, count, _) = Array(pso, spec.Block, spec.Offset + SpecPartsAt);
        for (int i = 0; i < count; i++)
            if (parts.TryGetValue(U32At(pso, block, at + i * 4), out var part))
                yield return part;
    }

    static int? RoundsOf(Gta6Pso pso, Item part)
    {
        var (block, at, count, _) = Array(pso, part.Block, part.Offset + PartValuesAt);
        for (int i = 0; i < count; i++)
            if (pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(pso.Block(block)[(at + i * 8)..])) is { } value
                && U32At(pso, value.Block, value.Offset + ValueNameAt) == RoundsValue)
                return (int)U32At(pso, value.Block, value.Offset + ValueAt);
        return null;
    }

    // The part a layout's option is shown with; null when it is shown on something else.
    static uint? FittedPart(Gta6Pso pso, int block, int option) =>
        pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(pso.Block(block)[(option + OptionConditionAt)..])) is { } condition
        && pso.Blocks[condition.Block - 1].TypeHash == PartFittedType ? U32At(pso, condition.Block, condition.Offset + FittedPartAt) : null;

    // The copied spec's own magazine: a copy of the donor's standard one that gives `rounds`, in its place in a list of parts of
    // the spec's own, which takes none of the donor's other magazines (their rounds and looks are the donor's). A weapon that
    // shares the donor's parts holds the donor's rounds, whatever its info's clip says. Gives the root item added.
    static ulong OwnMagazine(Gta6Pso pso, Gta6PsoGrowth growth, List<Item> items, Item spec, byte[] specCopy, string weapon, Item standard, int rounds)
    {
        uint own = GtaHash.Joaat(MagazineOf(weapon)), first = Name(pso, standard);
        var part = growth.DeepCopy(standard.Block, standard.Offset, PartType);
        Write(part, NameAt, own);
        ulong values = BinaryPrimitives.ReadUInt64LittleEndian(part.AsSpan(PartValuesAt + 8));
        for (int i = 0; i < BinaryPrimitives.ReadInt32LittleEndian(part.AsSpan(PartValuesAt)); i++)
        {
            ulong value = BinaryPrimitives.ReadUInt64LittleEndian(growth.Read(values, i * 8, 8));
            if (BinaryPrimitives.ReadUInt32LittleEndian(growth.Read(value, ValueNameAt, 4)) == RoundsValue)
                growth.Write(value, ValueAt, BitConverter.GetBytes(rounds));
        }

        var others = Magazines(pso, items, spec).Select(item => Name(pso, item)).Where(name => name != first).ToHashSet();
        var (block, at, count, pointer) = Array(pso, spec.Block, spec.Offset + SpecPartsAt);
        var parts = Enumerable.Range(0, count).Select(i => U32At(pso, block, at + i * 4)).Where(name => !others.Contains(name)).ToList();
        var list = new byte[parts.Count * 4];
        for (int i = 0; i < parts.Count; i++)
            Write(list, i * 4, parts[i] == first ? own : parts[i]);
        WriteArray(specCopy, SpecPartsAt, growth.Append(block, list, 4, pointer), parts.Count);
        return growth.Append(standard.Block, part, like: standard.Pointer);
    }

    // The copied info's own layout: the donor's, the slot of the part it is held by (FrameSlot) showing `model` whatever
    // mod is fitted, its root as it is (every part hangs from the root's
    // bones and takes its scale), and every other part it shows hidden (a copy of each element scaled to nothing). The
    // donor's parts stay: they carry the bones the hands, the muzzle, the magazine and the
    // animations use (a gun with only a root and a frame was drawn but never aimed or fired, and one without its frame never
    // drawn), so the weapon works as its donor does, looking like the model. A slot of a name of its own is not drawn.
    // With a magazine of its own, the slot of the donor's `standard` one shows that only.
    // Gives the root items added.
    static IEnumerable<ulong> OwnLayout(Gta6Pso pso, Gta6PsoGrowth growth, List<Item> items, Item info, byte[] infoCopy, string weapon, string model,
        StandardPart? standard, Gta6WeaponMagazine? magazine, IReadOnlyDictionary<uint, ElementLook>? looks)
    {
        uint layoutName = U32(pso, info, InfoLayoutAt);
        var layout = items.FirstOrDefault(item => item.Type == LayoutType && Name(pso, item) == layoutName)
            ?? throw new InvalidDataException($"The weapon file does not define the donor's model layout 0x{layoutName:X8}.");
        var (slotsBlock, slotsAt, slotCount, slotsPointer) = Array(pso, layout.Block, layout.Offset + LayoutSlotsAt);
        int slotSize = (pso.Struct(pso.Blocks[slotsBlock - 1].TypeHash) ?? throw new InvalidDataException("A layout slot has no type.")).Size;
        int frame = FrameSlot(pso, slotsBlock, slotsAt, slotCount, slotSize);
        if (frame < 0)
            throw new InvalidDataException("The donor's model layout shows no part past its root.");

        var added = new List<ulong>();
        // The model's own element: a copy of the frame's first, showing the model at its full size.
        var (frameBlock, frameAt, _, _) = Array(pso, slotsBlock, slotsAt + frame * slotSize + LayoutSlotOptionsAt);
        uint frameElement = U32At(pso, frameBlock, frameAt);
        var held = items.FirstOrDefault(i => i.Type == ElementType && Name(pso, i) == frameElement)
            ?? throw new InvalidDataException($"The weapon file does not define the donor's element 0x{frameElement:X8}.");
        uint ownElement = GtaHash.Joaat(weapon + "_MODEL"), ownLayout = GtaHash.Joaat(weapon + "_LAYOUT");
        added.Add(OwnElement(pso, growth, held, ownElement, model));

        var hidden = new Dictionary<uint, uint>();
        uint Hidden(uint element)
        {
            if (hidden.TryGetValue(element, out uint copy))
                return copy;
            // Attachments the shared files define (optics, muzzles: shown by mods only) stay as they are.
            if (items.FirstOrDefault(i => i.Type == ElementType && Name(pso, i) == element) is not { } item)
                return element;
            var bytes = Copy(pso, item);
            copy = GtaHash.Joaat($"{weapon}_HIDDEN_{element:X8}");
            Write(bytes, NameAt, copy);
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(ElementScaleAt), HiddenScale);
            added.Add(growth.Append(item.Block, bytes, like: item.Pointer));
            return hidden[element] = copy;
        }

        // Makes the option of the donor's standard magazine the own one's: shown when that is fitted, at no size without a model. Its
        // element is made from the donor's, or from the held part's with the donor's look where a file of shared parts defines
        // it (the micro SMG's): with the held part's own look, a hidden one showed a second receiver in the place of the weapon.
        void ShowMagazine(byte[] option)
        {
            string name = MagazineOf(weapon);
            ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(option.AsSpan(OptionConditionAt));
            var at = pso.Resolve(pointer)!.Value;
            var condition = pso.Block(at.Block).Slice(at.Offset, pso.Struct(PartFittedType)!.Size).ToArray();
            Write(condition, FittedPartAt, GtaHash.Joaat(name));
            BinaryPrimitives.WriteUInt64LittleEndian(option.AsSpan(OptionConditionAt), growth.Append(at.Block, condition, like: pointer));
            uint stock = BinaryPrimitives.ReadUInt32LittleEndian(option), own = GtaHash.Joaat(name + "_MODEL");
            var element = items.FirstOrDefault(item => item.Type == ElementType && Name(pso, item) == stock);
            ElementLook? look = element == null && looks != null && looks.TryGetValue(stock, out var shared) ? shared : null;
            added.Add(OwnElement(pso, growth, element ?? held, own, magazine!.Model, look));
            Write(option, 0, own);
        }

        var slots = new List<byte>();
        for (int i = 0; i < slotCount; i++)
        {
            var slot = pso.Block(slotsBlock).Slice(slotsAt + i * slotSize, slotSize).ToArray();
            var (optionsBlock, optionsAt, optionCount, optionsPointer) = Array(pso, slotsBlock, slotsAt + i * slotSize + LayoutSlotOptionsAt);
            if (optionCount > 0)
            {
                int optionSize = (pso.Struct(pso.Blocks[optionsBlock - 1].TypeHash) ?? throw new InvalidDataException("A layout option has no type.")).Size;
                if (standard != null && standard.Slot == i)
                    (optionsAt, optionCount) = (optionsAt + standard.Option * optionSize, 1);
                var options = pso.Block(optionsBlock).Slice(optionsAt, optionCount * optionSize).ToArray();
                bool root = U32At(pso, slotsBlock, slotsAt + i * slotSize) == RootSlot;
                bool ownMagazine = standard != null && standard.Slot == i;
                if (ownMagazine)
                    ShowMagazine(options);
                for (int o = 0; o < optionCount && !root && !ownMagazine; o++)
                    Write(options, o * optionSize, i == frame ? ownElement : Hidden(BinaryPrimitives.ReadUInt32LittleEndian(options.AsSpan(o * optionSize))));
                if (!root)
                    WriteArray(slot, LayoutSlotOptionsAt, growth.Append(optionsBlock, options, like: optionsPointer), optionCount);
            }
            slots.AddRange(slot);
        }

        var layoutCopy = Copy(pso, layout);
        Write(layoutCopy, NameAt, ownLayout);
        WriteArray(layoutCopy, LayoutSlotsAt, growth.Append(slotsBlock, [.. slots], like: slotsPointer), slotCount);
        Write(infoCopy, InfoLayoutAt, ownLayout);
        added.Add(growth.Append(layout.Block, layoutCopy, like: layout.Pointer));
        return added;
    }

    // A copy of the model element `element` named `name`, showing `model` at its full size, or nothing (its own model at no
    // size); with `look` in the place of its own when given. Gives the root item added.
    static ulong OwnElement(Gta6Pso pso, Gta6PsoGrowth growth, Item element, uint name, string? model, ElementLook? look = null)
    {
        var copy = Copy(pso, element);
        Write(copy, NameAt, name);
        var shown = look ?? new ElementLook(ElementModel(pso, element), U32(pso, element, ElementJoaatAt), U32(pso, element, ElementSurfaceAt));
        if (model != null)
            shown = shown with { Model = Rpf9Names.Hash(model.ToLowerInvariant()), ModelJoaat = GtaHash.Joaat(model) };
        BinaryPrimitives.WriteUInt64LittleEndian(copy.AsSpan(ElementModelAt), shown.Model);
        Write(copy, ElementJoaatAt, shown.ModelJoaat);
        Write(copy, ElementSurfaceAt, shown.Surface);
        BinaryPrimitives.WriteSingleLittleEndian(copy.AsSpan(ElementScaleAt), model == null ? HiddenScale : 1f);
        return growth.Append(element.Block, copy, like: element.Pointer);
    }

    /// <summary>The damage and magazine of <paramref name="weapon"/> in its file.</summary>
    public static Gta6WeaponStats Stats(byte[] file, uint weapon)
    {
        var pso = Gta6Pso.Load(file);
        var items = Items(pso);
        var info = items.First(item => item.Type == InfoType && Name(pso, item) == weapon);
        var clips = SmallArray(pso, info.Block, info.Offset + InfoClipsAt);
        int? rounds = clips.Count == 0 ? null : (int)U32At(pso, clips.Block, clips.Offset + ClipRoundsAt);
        if (MainAmmo(pso, items, info) is not { } main)
            return new Gta6WeaponStats(ClipSize: rounds);
        var stats = new Gta6WeaponStats(F32At(pso, main.Item.Block, main.Item.Offset + AmmoDamageAt), rounds);
        if (FalloffOf(pso, items, main.Item) is not { } falloff)
            return stats;
        int last = falloff.Points.Offset + (falloff.Points.Count - 1) * 8;
        return stats with
        {
            FalloffStart = F32At(pso, falloff.Points.Block, falloff.Points.Offset),
            FalloffEnd = F32At(pso, falloff.Points.Block, last), FalloffDamage = F32At(pso, falloff.Points.Block, last + 4),
        };
    }

    // The copied info's own damage and magazine: a clip of its own size, and an ammo item of its own in the place of the
    // donor's (its other ammo, which mods load, stays), with a falloff of its own. Gives the root items added.
    static List<ulong> OwnStats(Gta6Pso pso, Gta6PsoGrowth growth, List<Item> items, Item info, byte[] infoCopy, string weapon, Gta6WeaponStats stats)
    {
        var added = new List<ulong>();
        var clips = SmallArray(pso, info.Block, info.Offset + InfoClipsAt);
        if (stats.ClipSize is int rounds and > 0 && clips.Count > 0)
        {
            var copy = pso.Block(clips.Block).Slice(clips.Offset, clips.Count * pso.Struct(pso.Blocks[clips.Block - 1].TypeHash)!.Size).ToArray();
            // A magazine goes in whole; a tube or a bolt gun is loaded a round at a time.
            if (U32At(pso, clips.Block, clips.Offset + ClipReloadRoundsAt) == U32At(pso, clips.Block, clips.Offset + ClipRoundsAt))
                Write(copy, ClipReloadRoundsAt, (uint)rounds);
            Write(copy, ClipRoundsAt, (uint)rounds);
            BinaryPrimitives.WriteUInt64LittleEndian(infoCopy.AsSpan(InfoClipsAt), growth.Append(clips.Block, copy, like: clips.Pointer));
        }
        if (stats.Damage is not (float damage and > 0) || MainAmmo(pso, items, info) is not { } main)
            return added;

        var ammo = growth.DeepCopy(main.Item.Block, main.Item.Offset, AmmoType);
        uint ammoName = GtaHash.Joaat(weapon + "_AMMO");
        Write(ammo, AmmoNameAt, ammoName);
        BinaryPrimitives.WriteSingleLittleEndian(ammo.AsSpan(AmmoDamageAt), damage);
        if (FalloffOf(pso, items, main.Item) is { } falloff)
        {
            bool falls = stats.FalloffEnd > stats.FalloffStart && stats.FalloffDamage is >= 0 and < 1;
            float[] values = falls ? [stats.FalloffStart, 1, stats.FalloffEnd, stats.FalloffDamage] : [0, 1, 1000, 1];
            var points = new byte[values.Length * 4];
            for (int i = 0; i < values.Length; i++)
                BinaryPrimitives.WriteSingleLittleEndian(points.AsSpan(i * 4), values[i]);
            var copy = Copy(pso, falloff.Item);
            uint falloffName = GtaHash.Joaat(weapon + "_FALLOFF");
            Write(copy, NameAt, falloffName);
            BinaryPrimitives.WriteUInt64LittleEndian(copy.AsSpan(FalloffPointsAt), growth.Append(falloff.Points.Block, points, like: falloff.Points.Pointer));
            BinaryPrimitives.WriteUInt16LittleEndian(copy.AsSpan(FalloffPointsAt + 8), 2);
            BinaryPrimitives.WriteUInt16LittleEndian(copy.AsSpan(FalloffPointsAt + 10), 2);
            added.Add(growth.Append(falloff.Item.Block, copy, like: falloff.Item.Pointer));
            Write(ammo, AmmoFalloffAt, falloffName);
        }
        added.Add(growth.Append(main.Item.Block, ammo, like: main.Item.Pointer));

        var names = pso.Block(main.List.Block).Slice(main.List.Offset, main.List.Count * 4).ToArray();
        Write(names, main.Index * 4, ammoName);
        BinaryPrimitives.WriteUInt64LittleEndian(infoCopy.AsSpan(InfoAmmoAt), growth.Append(main.List.Block, names, like: main.List.Pointer));
        return added;
    }

    // The ammo a weapon does its damage with: the first it lists that does any (a melee weapon's first often does none)
    // and that its file defines, with its place in the list and the list.
    static (Item Item, int Index, SmallList List)? MainAmmo(Gta6Pso pso, List<Item> items, Item info)
    {
        var list = SmallArray(pso, info.Block, info.Offset + InfoAmmoAt);
        for (int i = 0; i < list.Count; i++)
        {
            uint name = U32At(pso, list.Block, list.Offset + i * 4);
            if (items.FirstOrDefault(item => item.Type == AmmoType && U32(pso, item, AmmoNameAt) == name) is { } ammo
                && F32At(pso, ammo.Block, ammo.Offset + AmmoDamageAt) > 0)
                return (ammo, i, list);
        }
        return null;
    }

    // The falloff item an ammo names, when its file defines it with any points.
    static (Item Item, SmallList Points)? FalloffOf(Gta6Pso pso, List<Item> items, Item ammo)
    {
        uint name = U32(pso, ammo, AmmoFalloffAt);
        return items.FirstOrDefault(item => item.Type == FalloffType && Name(pso, item) == name) is { } falloff
            && SmallArray(pso, falloff.Block, falloff.Offset + FalloffPointsAt) is { Count: > 0 } points ? (falloff, points) : null;
    }

    readonly record struct SmallList(int Block, int Offset, int Count, ulong Pointer);

    // An atArray with 16-bit counts ({T* data; u16 count; u16 capacity}) at `at` in a block.
    static SmallList SmallArray(Gta6Pso pso, int block, int at)
    {
        var header = pso.Block(block)[at..];
        ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(header);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
        return count == 0 || pso.Resolve(pointer) is not { } data ? default : new SmallList(data.Block, data.Offset, count, pointer);
    }

    static float F32At(Gta6Pso pso, int block, int at) => BinaryPrimitives.ReadSingleLittleEndian(pso.Block(block)[at..]);

    static uint U32At(Gta6Pso pso, int block, int at) => BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(block)[at..]);

    // An atArray of 32-bit counts ({u32 count; u32 capacity; T* data}) at `at` in a block: its data's block and offset, its
    // count and its pointer.
    static (int Block, int Offset, int Count, ulong Pointer) Array(Gta6Pso pso, int block, int at)
    {
        var header = pso.Block(block)[at..];
        ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(header[8..]);
        int count = (int)BinaryPrimitives.ReadUInt32LittleEndian(header);
        if (count == 0 || pso.Resolve(pointer) is not { } data)
            return (0, 0, 0, pointer);
        return (data.Block, data.Offset, count, pointer);
    }

    // An atArray of `count` elements at `pointer`.
    static void WriteArray(byte[] data, int at, ulong pointer, int count = 1)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at), (uint)count);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at + 4), (uint)count);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(at + 8), pointer);
    }

    internal sealed record Item(int Block, int Offset, uint Type, ulong Pointer);

    static Rpf9Archive OpenNested(Rpf9Archive packs)
    {
        var entry = packs.Entries.FirstOrDefault(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(NestedPath))
            ?? throw new InvalidDataException($"packs.rpf has no {NestedPath}.");
        return packs.OpenNested(entry);
    }

    // The root's list of items (an atArray of pointers): where it is in the root, its pointer and its count.
    static (int At, ulong Pointer, int Count) RootList(Gta6Pso pso)
    {
        var root = pso.Blocks[pso.RootIndex - 1];
        var member = pso.Struct(root.TypeHash)?.Members.FirstOrDefault(m => m.Type is Gta6PsoType.AtArray32 or Gta6PsoType.AtArray32Owned)
            ?? throw new InvalidDataException("The weapon file's root has no list of items.");
        var block = pso.Block(pso.RootIndex);
        return (member.Offset, BinaryPrimitives.ReadUInt64LittleEndian(block[(member.Offset + 8)..]),
            (int)BinaryPrimitives.ReadUInt32LittleEndian(block[member.Offset..]));
    }

    internal static List<Item> Items(Gta6Pso pso)
    {
        var (_, pointer, count) = RootList(pso);
        var items = new List<Item>();
        if (pso.Resolve(pointer) is not { } list)
            return items;
        for (int i = 0; i < count; i++)
        {
            ulong item = BinaryPrimitives.ReadUInt64LittleEndian(pso.Block(list.Block)[(list.Offset + i * 8)..]);
            if (pso.Resolve(item) is { } at)
                items.Add(new Item(at.Block, at.Offset, pso.Blocks[at.Block - 1].TypeHash, item));
        }
        return items;
    }

    static uint Name(Gta6Pso pso, Item item) => U32(pso, item, NameAt);

    static uint U32(Gta6Pso pso, Item item, int at) => BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(item.Block)[(item.Offset + at)..]);

    static byte[] Copy(Gta6Pso pso, Item item) =>
        pso.Block(item.Block).Slice(item.Offset, (pso.Struct(item.Type) ?? throw new InvalidDataException($"Unknown item type 0x{item.Type:X8}.")).Size).ToArray();

    static void Write(byte[] data, int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at), value);
}
