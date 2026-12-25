using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>A weapon as the game has it before anything is changed on it.</summary>
/// <param name="Name">The name of its weapon info (<c>weapon_*</c>).</param>
/// <param name="Spec">The hash the game gives it by.</param>
/// <param name="ShotInterval">The seconds from one shot to the next; null when its timing has none.</param>
/// <param name="Damage">The damage of a shot or blow; null when a file of shared ammunition has it.</param>
/// <param name="Parts">The models it is put together from.</param>
public sealed record Gta6StandardWeapon(string Name, uint Spec, bool TwoHanded, bool Automatic, float? ShotInterval, float? Damage, IReadOnlyList<Gta6StandardPart> Parts);

/// <param name="Model">The 64-bit hash of its model's name.</param>
/// <param name="IsRoot">Whether it is there for the others to hang from.</param>
/// <param name="Others">The models of what else could be in its place.</param>
public sealed record Gta6StandardPart(ulong Model, float Scale, bool IsRoot, IReadOnlyList<ulong> Others);

// Which parts a weapon shows with what it comes with. A slot of its layout shows the first of its options whose condition holds.
public static partial class Gta6WeaponMetadata
{
    /// <summary>What a layout's slot is for: the part the others hang from, or what only a reload shows (a round, a magazine's follower).</summary>
    const int SlotUseAt = 0x04;
    const uint RootUse = 2, ReloadUse = 1;

    /// <summary>The conditions made of others: any of them, all of them, and not that one.</summary>
    const uint AnyOfType = 0xFED5F24B, AllOfType = 0xE6B9CF20, NotType = 0x53EB52D6;
    const int ConditionsAt = 0x10;

    [GeneratedRegex("weapon_[a-z0-9_]+")]
    private static partial Regex WeaponName();

    /// <summary>The game's weapons that show something in the hand, by their names.</summary>
    /// <param name="catalog">The item catalog (<see cref="Gta6ItemCatalog"/>): it has the parts a weapon comes with.</param>
    public static IReadOnlyList<Gta6StandardWeapon> Standard(string packsPath, Rpf9Keys keys, byte[] catalog)
    {
        ItemFile[] files = [.. ItemFiles(packsPath, keys)];
        var names = Names(packsPath, keys);
        var elements = Elements(files, (pso, element) => (Model: ElementModel(pso, element), Scale: F32At(pso, element.Block, element.Offset + ElementScaleAt)));
        var intervals = files.SelectMany(file => ShotIntervals(file.Pso)).DistinctBy(timing => timing.Key).ToDictionary();
        var weapons = files.SelectMany(file => Weapons(file.Pso)).Where(weapon => names.ContainsKey(weapon.Name)).DistinctBy(weapon => weapon.Name).ToArray();
        var fitted = Gta6ItemCatalog.PartsOf(catalog, weapons.Select(weapon => weapon.Spec).ToHashSet());
        return
        [
            .. weapons.Select(weapon => new Gta6StandardWeapon(names[weapon.Name], weapon.Spec, HasFlag(weapon.Pso, weapon.Info, TwoHandedFlag), HasFlag(weapon.Pso, weapon.Info, AutomaticFlag),
                intervals.TryGetValue(U32(weapon.Pso, weapon.Info, InfoTimingAt), out float interval) ? interval : null,
                MainAmmo(weapon.Pso, weapon.Items, weapon.Info) is { } ammo ? F32At(weapon.Pso, ammo.Item.Block, ammo.Item.Offset + AmmoDamageAt) : null,
                [.. Shown(weapon.Pso, weapon.Layout, (fitted.GetValueOrDefault(weapon.Spec) ?? []).ToHashSet()).Where(part => elements.ContainsKey(part.Element))
                    .Select(part => new Gta6StandardPart(elements[part.Element].Model, elements[part.Element].Scale, part.IsRoot, [.. part.Others.Where(elements.ContainsKey).Select(other => elements[other].Model)]))]))
                .Where(weapon => weapon.Parts.Any(part => !part.IsRoot)).OrderBy(weapon => weapon.Name, StringComparer.Ordinal),
        ];
    }

    readonly record struct LaidOut(uint Name, uint Spec, Gta6Pso Pso, List<Item> Items, Item Info, Item Layout);

    // The weapons of a file that have a layout: not what an animal, a fall or a vehicle does harm with.
    static IEnumerable<LaidOut> Weapons(Gta6Pso pso)
    {
        var items = Items(pso);
        foreach (var info in items.Where(item => item.Type == InfoType))
        {
            uint name = Name(pso, info), layoutName = U32(pso, info, InfoLayoutAt);
            if (items.FirstOrDefault(item => item.Type == LayoutType && Name(pso, item) == layoutName) is { } layout
                && items.FirstOrDefault(item => item.Type == SpecType && U32(pso, item, SpecWeaponAt) == name) is { } spec)
                yield return new LaidOut(name, Name(pso, spec), pso, items, info, layout);
        }
    }

    // The weapons' names by their hashes: the archive's manifest has them as texts.
    static Dictionary<uint, string> Names(string packsPath, Rpf9Keys keys)
    {
        using var packs = Rpf9Archive.Open(packsPath, keys, Rpf9Names.Shared());
        using var archive = OpenNested(packs);
        var names = new Dictionary<uint, string>();
        foreach (var entry in archive.Entries.Where(entry => !entry.IsArchive && !entry.IsResource))
            foreach (Match name in WeaponName().Matches(Encoding.Latin1.GetString(archive.Extract(entry))))
                names.TryAdd(GtaHash.Joaat(name.Value), name.Value);
        return names;
    }

    // What each slot of a layout shows with these parts fitted, and what it could show instead; nothing for one that shows none.
    static IEnumerable<(uint Element, bool IsRoot, IEnumerable<uint> Others)> Shown(Gta6Pso pso, Item layout, IReadOnlySet<uint> fitted)
    {
        var (slotsBlock, slotsAt, slotCount, _) = Array(pso, layout.Block, layout.Offset + LayoutSlotsAt);
        for (int i = 0; i < slotCount; i++)
        {
            int slot = slotsAt + i * StructSize(pso, slotsBlock);
            uint use = U32At(pso, slotsBlock, slot + SlotUseAt);
            var (block, at, count, _) = Array(pso, slotsBlock, slot + LayoutSlotOptionsAt);
            if (use == ReloadUse || count == 0)
                continue;
            int size = StructSize(pso, block);
            int[] options = [.. Enumerable.Range(0, count).Select(option => at + option * size)];
            int shown = System.Array.FindIndex(options, option => Holds(pso, PointerAt(pso, block, option + OptionConditionAt), fitted));
            if (shown >= 0)
                yield return (U32At(pso, block, options[shown]), use == RootUse, options.Where((_, option) => option != shown).Select(option => U32At(pso, block, option)));
        }
    }

    // Whether the condition at a pointer holds with these parts fitted; none always does, and one of another kind never.
    static bool Holds(Gta6Pso pso, ulong pointer, IReadOnlySet<uint> fitted)
    {
        if (pso.Resolve(pointer) is not { } condition)
            return true;
        int at = condition.Offset + ConditionsAt;
        return pso.Blocks[condition.Block - 1].TypeHash switch
        {
            PartFittedType => fitted.Contains(U32At(pso, condition.Block, condition.Offset + FittedPartAt)),
            AnyOfType => Conditions().Any(other => Holds(pso, other, fitted)),
            AllOfType => Conditions().All(other => Holds(pso, other, fitted)),
            NotType => !Holds(pso, PointerAt(pso, condition.Block, at), fitted),
            _ => false,
        };

        IEnumerable<ulong> Conditions()
        {
            var (block, first, count, _) = Array(pso, condition.Block, at);
            return Enumerable.Range(0, count).Select(i => PointerAt(pso, block, first + i * 8));
        }
    }

    static ulong PointerAt(Gta6Pso pso, int block, int at) => BinaryPrimitives.ReadUInt64LittleEndian(pso.Block(block)[at..]);
}
