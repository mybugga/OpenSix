using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>
/// GTA V component peds keep each body part variation as a named entry of the ped's drawable dictionary:
/// "head_000_r", "uppr_001_u" and so on, by component, drawable index and texture race. Only the entry hashes are stored.
/// </summary>
public static class PedComponents
{
    /// <summary>The component slots, in the game's order.</summary>
    public static IReadOnlyList<string> Slots { get; } = ["head", "berd", "hair", "uppr", "lowr", "hand", "feet", "teef", "accs", "task", "decl", "jbib"];

    static readonly string[] Races = ["u", "r", "m", "l", "w", "b", "a", "c", "k", "s"];
    const int MaximumIndex = 100;

    static readonly Lazy<Dictionary<uint, (string Name, int Slot, int Index)>> Names = new(() =>
    {
        var names = new Dictionary<uint, (string, int, int)>();
        for (int slot = 0; slot < Slots.Count; slot++)
            for (int index = 0; index < MaximumIndex; index++)
                foreach (string race in Races)
                {
                    string name = $"{Slots[slot]}_{index:000}_{race}";
                    names.TryAdd(GtaHash.Joaat(name), (name, slot, index));
                }
        return names;
    });

    /// <summary>The component entry name for a drawable dictionary hash, or null when it is not a component.</summary>
    public static string? Name(uint hash) => Names.Value.TryGetValue(hash, out var entry) ? entry.Name : null;

    /// <summary>
    /// The ped's default look: the lowest drawable index of every component slot the dictionary has, in slot order.
    /// Empty when no entry is a recognised component.
    /// </summary>
    public static IReadOnlyList<Drawable> DefaultOutfit(IEnumerable<Drawable> drawables) =>
        drawables.Select(drawable => (Drawable: drawable, Found: Names.Value.TryGetValue(drawable.DictionaryHash, out var entry), Entry: entry))
            .Where(row => row.Found)
            .GroupBy(row => row.Entry.Slot)
            .OrderBy(group => group.Key)
            .Select(group => group.OrderBy(row => row.Entry.Index).ThenBy(row => row.Entry.Name, StringComparer.Ordinal).First().Drawable)
            .ToArray();
}
