using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// What the game's own files say of its weapons, for one run of the weapon porter: each part is read when it is first asked
/// for, and once. A run asks for the same files many times over (twice to place the weapons, and again for each weapon with
/// a model of its own). None of it may be changed.
/// </summary>
internal sealed class Gta6StockWeapons
{
    // Held with the rest: every archive opened in the run reads its names from this list.
    readonly Rpf9Names names = Rpf9Names.Shared();
    readonly Lazy<IReadOnlyList<Gta6WeaponMetadata.ItemFile>> items;
    readonly Lazy<IReadOnlyList<Gta6WeaponMetadata.WeaponFile>> files;
    readonly Lazy<IReadOnlyDictionary<uint, ulong>> elements;
    readonly Lazy<IReadOnlyDictionary<uint, Gta6WeaponMetadata.ElementLook>> looks;
    readonly Lazy<IReadOnlyList<Gta6WeaponMetadata.TimingFile>> timings;
    readonly Lazy<Gta6WeaponMetadata.AccuracyFile?> accuracies;
    readonly Lazy<byte[]> archetypes;

    public Gta6StockWeapons(string gameFolder, Rpf9Keys keys)
    {
        items = new(() => [.. Gta6WeaponMetadata.ItemFiles(Path.Combine(gameFolder, "packs.rpf"), keys)]);
        files = new(() => Gta6WeaponMetadata.Files(items.Value));
        elements = new(() => Gta6WeaponMetadata.ElementModels(items.Value));
        looks = new(() => Gta6WeaponMetadata.ElementLooks(items.Value));
        timings = new(() => Gta6WeaponMetadata.TimingFiles(items.Value));
        accuracies = new(() => Gta6WeaponMetadata.Accuracies(items.Value));
        archetypes = new(() => Gta6WeaponModels.Archetypes(gameFolder, keys));
    }

    public IReadOnlyList<Gta6WeaponMetadata.WeaponFile> Files => files.Value;
    public IReadOnlyDictionary<uint, ulong> Elements => elements.Value;
    public IReadOnlyDictionary<uint, Gta6WeaponMetadata.ElementLook> Looks => looks.Value;
    public IReadOnlyList<Gta6WeaponMetadata.TimingFile> Timings => timings.Value;
    public Gta6WeaponMetadata.AccuracyFile? Accuracies => accuracies.Value;
    /// <summary>The game's file of weapon archetypes (<see cref="Gta6WeaponModels.ArchetypeFile"/>).</summary>
    public byte[] Archetypes => archetypes.Value;

    /// <summary>The file that defines <paramref name="weapon"/>; null when the game has no such weapon.</summary>
    public Gta6WeaponMetadata.WeaponFile? FileOf(uint weapon) => Files.FirstOrDefault(file => file.Weapons.Contains(weapon));

    /// <summary>A weapon file's contents.</summary>
    public byte[] Data(Gta6WeaponMetadata.WeaponFile file) => items.Value.First(item => item.Entry.Index == file.Index).Data;

    /// <summary>Keeps what was read, and the names, until here.</summary>
    public void Held() => GC.KeepAlive(names);
}
