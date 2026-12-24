using System.Text;
using System.Text.Json;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

/// <summary>The addon weapons' gunshots stay together with addon sounds installed and removed after them.</summary>
public sealed class Gta6WeaponSoundRebuildTests : IDisposable
{
    const uint DonorAudio = 0x657065D6;
    const string Weapon = "WEAPON_TEST_GUN", First = "O6_TEST_FIRST", Second = "O6_TEST_SECOND";
    static readonly string[] SharedModules = [Gta6WeaponSounds.SoundsFile, Gta6WeaponSounds.AudioConfigFile, Gta6WeaponSounds.AudioConfigNames];

    static string Game => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6SoundsFactAttribute : FactAttribute
    {
        public Gta6SoundsFactAttribute()
        {
            if (!OperatingSystem.IsWindows() || !File.Exists(Path.Combine(Game, "audio.rpf")) || !File.Exists(Path.Combine(Game, "packs.rpf"))
                || !File.Exists(Path.Combine(Game, Rpf9Keys.ExecutableName)) || !File.Exists(Rpf9Keys.DefaultFile))
                Skip = "The GTA VI files, its executable or OpenSix's GTA VI keys are not available.";
        }
    }

    readonly string mods = Directory.CreateTempSubdirectory("opensix-sounds-").FullName;
    readonly Lazy<Rpf9Keys> keys = new(() => Rpf9Keys.Load(Rpf9Keys.DefaultFile));
    readonly Lazy<byte[]> bank;

    public Gta6WeaponSoundRebuildTests() => bank = new(() => Gta6WeaponSounds.Template(Game, keys.Value));

    public void Dispose() => Directory.Delete(mods, recursive: true);

    string Audio => Path.Combine(mods, "audio.rpf");

    static string BankOf(string name) => "o6w_" + name.ToLowerInvariant();

    // The game's audio.rpf (28 GB) with only what installing sounds reads: its tables, the audio metadata and the tables of
    // the resident archive.
    void CopyAudio() =>
        Gta6SparseCopy.Make(Path.Combine(Game, "audio.rpf"), Audio, keys.Value, [Gta6WeaponSounds.MetadataArchive], [Gta6WeaponSounds.ResidentArchive]);

    // One addon weapon with a gunshot of its own, as the porter leaves it in the mods folder.
    void AddWeapon()
    {
        var weapon = new Gta6WeaponAddon { Name = Weapon, DisplayName = "Test Gun", Group = "GROUP_PISTOL", Order = 900, Sound = BankOf(Weapon) };
        string state = Path.Combine(mods, Gta6WeaponPort.StateFile), shot = Path.Combine(mods, Gta6ModsPaths.WeaponModels, Weapon, weapon.Sound + ".awc");
        Directory.CreateDirectory(Path.GetDirectoryName(state)!);
        Directory.CreateDirectory(Path.GetDirectoryName(shot)!);
        File.WriteAllText(state, JsonSerializer.Serialize(new Gta6WeaponAddonState { Weapons = [weapon] }, Gta6PortOptions.Json));
        File.WriteAllBytes(shot, bank.Value);
    }

    // Installs exactly these addon sounds as another owner does: the three modules it shares with the weapons, and its banks.
    void InstallAddonSounds(params string[] names)
    {
        Rpf9Manifest.Remove(mods, Gta6AssetAddons.Group);
        var modules = Gta6WeaponSounds.Edit(Game, Audio, [], keys.Value, [.. names.Select(name => new Gta6WeaponSound(name, DonorAudio, BankOf(name), 0))],
            [.. names.Select(name => (BankOf(name), bank.Value))]);
        var lines = modules.Where(module => SharedModules.Contains(module.Path))
            .Select(module => Gta6AddonParts.RedirectNestedFile(Audio, keys.Value, Gta6WeaponSounds.MetadataArchive, module.Path, module.Data).Redirect.ToLine())
            .Concat(names.Select(name => Gta6AddonParts.AddFile(Audio, keys.Value, Gta6WeaponSounds.ResidentArchive, Gta6WeaponSounds.FindTemplate,
                BankOf(name) + ".awc", bank.Value).ToLine())).ToList();
        Rpf9Manifest.Write(mods, Rpf9ManifestLayer.AssetAddons, Gta6AssetAddons.Group, [new Rpf9ManifestSection(Gta6AssetAddons.Group, lines)]);
    }

    IReadOnlyList<string> Rebuild() => Gta6WeaponPort.RebuildSounds(Game, mods, keys.Value);

    bool? Current() => Gta6WeaponPort.SoundsAreCurrent(Game, mods, keys.Value);

    // The names of ours that each of the three tables the game reads holds.
    void AssertTablesHold(params string[] expected)
    {
        var lines = Rpf9Manifest.AllLines(mods).ToList();
        byte[] Read(string path) => Gta6AddonParts.RedirectedNestedFile(Audio, keys.Value, Gta6WeaponSounds.MetadataArchive, path, lines)!;
        byte[] sounds = Read(Gta6WeaponSounds.SoundsFile), config = Read(Gta6WeaponSounds.AudioConfigFile);
        var records = new Gta6AudioRel(sounds);
        var listed = Gta6SoundAddon.BankNames(sounds, Gta6SoundKeys.FindInExecutable(Path.Combine(Game, Rpf9Keys.ExecutableName))!);
        var slots = Gta6AudioConfig.WaveSlots(config);
        var slotList = Gta6AudioConfig.SlotList(config);
        var rows = Gta6AudioConfig.BankRows(config);
        var names = Encoding.ASCII.GetString(Read(Gta6WeaponSounds.AudioConfigNames)).Split('\0');

        string[] all = [Weapon, First, Second];
        string[] Holding(Func<string, bool> holds) => [.. all.Where(holds)];
        uint Hash(string name) => GtaHash.Joaat($"{Gta6WeaponSounds.Pack}/{BankOf(name)}");
        Assert.Equal(expected, Holding(name => records.Has(GtaHash.Joaat(name.ToLowerInvariant() + "_o6_shot"))));
        Assert.Equal(expected, Holding(name => listed.Contains($@"{Gta6WeaponSounds.Pack}\{BankOf(name)}")));
        Assert.Equal(expected, Holding(name => slots.Any(slot => slot.Value.Bank == Hash(name) && slotList.Contains(slot.Key))));
        Assert.Equal(expected, Holding(name => rows.Contains(Hash(name))));
        Assert.Equal(expected, Holding(name => names.Contains($"{Gta6WeaponSounds.Pack}.{BankOf(name)}", StringComparer.OrdinalIgnoreCase)));
        Assert.Empty(Gta6ModsRewind.Validate(mods, keys.Value, [Audio]));
    }

    [Gta6SoundsFact]
    public void AddonSoundsAddedAndRemovedAfterTheWeaponsKeepBothOwnersEntries()
    {
        CopyAudio();
        AddWeapon();
        InstallAddonSounds(First);
        Rebuild();
        AssertTablesHold(Weapon, First);

        InstallAddonSounds(First, Second);
        // The weapons' modules load last and don't know the new sound yet.
        AssertTablesHold(Weapon, First);
        Assert.False(Current());
        Rebuild();
        AssertTablesHold(Weapon, First, Second);
        Assert.True(Current());

        InstallAddonSounds(First);
        Assert.False(Current());
        Rebuild();
        AssertTablesHold(Weapon, First);
    }

    [Fact]
    public void WithoutWeaponSoundsThereIsNothingToBeOutOfDate() => Assert.Null(Gta6WeaponPort.SoundsAreCurrent(Game, mods, Rpf9ArchiveTests.Synthetic.Value));

    [Gta6SoundsFact]
    public void AFailedRebuildSaysSoAndLeavesTheSoundsAsTheyWere()
    {
        CopyAudio();
        AddWeapon();
        InstallAddonSounds(First);
        Rebuild();
        InstallAddonSounds(First, Second);
        var before = Rpf9Manifest.AllLines(mods).ToList();
        long end = Rpf9Redirect.DataEnd(Audio);
        File.Delete(Path.Combine(mods, Gta6ModsPaths.WeaponModels, Weapon, BankOf(Weapon) + ".awc"));

        var error = Assert.Throws<InvalidOperationException>(Rebuild);

        Assert.Contains("could not be rebuilt; they are as they were", error.Message);
        Assert.Equal(before, Rpf9Manifest.AllLines(mods));
        Assert.Equal(end, Rpf9Redirect.DataEnd(Audio));
        AssertTablesHold(Weapon, First);
    }
}
