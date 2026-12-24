using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Crypto;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

/// <summary>The gunshots of ported weapons: GTA V's rendered, in a bank and records of their own; and where a gun is held.</summary>
public class Gta6WeaponSoundsTests
{
    const int Rate = 48000;

    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6AudioFactAttribute : FactAttribute
    {
        public Gta6AudioFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "audio.rpf")) || !File.Exists(Rpf9Keys.DefaultFile))
                Skip = "The GTA VI Xbox Series files or OpenSix's GTA VI keys are not available.";
        }
    }

    static string GtavFolder => Environment.GetEnvironmentVariable("OPENSIX_GTAV") ?? @"E:\Epic Games\Grand Theft Auto V Legacy";

    sealed class GtavFactAttribute : FactAttribute
    {
        public GtavFactAttribute()
        {
            if (!GtavAudioFolder.IsGtav(GtavFolder) || !File.Exists(Path.Combine(GtaVKeys.DefaultDirectory, GtaVKeys.AesKeyFile)))
                Skip = "GTA V (PC) and its keys are not available.";
        }
    }

    // A dat54 file of these sounds.
    static GtavAudioRel Sounds(params (uint Name, byte[] Data)[] sounds)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(54);
        writer.Write(sounds.Sum(s => s.Data.Length));
        foreach (var (_, data) in sounds)
            writer.Write(data);
        writer.Write(4);
        writer.Write(0);
        writer.Write(sounds.Length);
        int at = 0;
        foreach (var (name, data) in sounds)
        {
            writer.Write(name);
            writer.Write(at);
            writer.Write(data.Length);
            at += data.Length;
        }
        writer.Flush();
        return GtavAudioRel.Load(stream.ToArray());
    }

    // A simple sound with a volume (hundredths of a dB).
    static byte[] Simple(uint wave, short volume) =>
        [12, .. BitConverter.GetBytes(1u << 2), .. BitConverter.GetBytes(volume), .. BitConverter.GetBytes(7u), .. BitConverter.GetBytes(wave), 0];

    [Fact]
    public void AMultitrackMixesItsSoundsAtTheirVolumes()
    {
        byte[] mix = [13, 0, 0, 0, 0, 3, .. BitConverter.GetBytes(2u), .. BitConverter.GetBytes(3u), .. BitConverter.GetBytes(4u)];
        var rel = Sounds((1, mix), (2, Simple(20, 0)), (3, Simple(30, -2000)), (4, Simple(40, 0)));
        var renderer = new GtavSoundRenderer([rel], (container, wave) => container == 7 && wave != 40 ? (Enumerable.Repeat((short)8192, 100).ToArray(), Rate) : null, Rate);

        var sound = renderer.Render(1);

        // A quarter of full scale, and a tenth of that at -20 dB.
        Assert.Equal(100, sound.Length);
        Assert.Equal(0.275, sound[50], 2);
        Assert.Equal(2, renderer.Waves);
        Assert.Equal((7u, 40u), Assert.Single(renderer.Missing));
        Assert.Empty(renderer.Render(99));
    }

    [Fact]
    public void AWeaponIsHeldByTheMiddleOfItsGrip()
    {
        var grip = new Vector3(-0.0948f, -0.0167f, -0.0614f);

        var gun = Gta6WeaponModels.HeldPoint([("Gun_Root", default), ("Gun_GripR", grip), ("Gun_Trigger_Pr", new(0.0067f, 0, -0.0067f))]);
        // A bat, whose shaft stands on the origin: its bone is beside it, the hand on it.
        var bat = Gta6WeaponModels.HeldPoint([("Gun_Root", default), ("Gun_GripR", new(-0.0459f, 0.0021f, 0.0119f))]);

        // Ahead of and above the bone, in the gun's middle plane, close under and behind the trigger.
        Assert.NotNull(gun);
        Assert.Equal(0, gun.Value.Y);
        Assert.InRange(gun.Value.X, -0.055f, -0.035f);
        Assert.InRange(gun.Value.Z, -0.045f, -0.025f);
        Assert.NotNull(bat);
        Assert.InRange(bat.Value.X, -0.01f, 0.01f);
        Assert.Null(Gta6WeaponModels.HeldPoint([("Gun_Root", default)]));
    }

    [GtavFact]
    public void GtavsGunsHaveTheirShotsTheSemiAutomaticAndTheOldestPacksToo()
    {
        using var gtav = GtavAudioFolder.Open(GtavFolder, GtaVKeys.LoadFromDirectory(GtaVKeys.DefaultDirectory));
        var log = new List<string>();

        foreach (string item in new[] { "AUDIO_ITEM_COMBATPISTOL", "AUDIO_ITEM_CARBINERIFLE", "AUDIO_ITEM_HEAVYPISTOL" })
        {
            var shot = Gta6WeaponSounds.RenderShot(gtav, item, "WEAPON_TEST", log);
            Assert.NotNull(shot);
            Assert.InRange(shot.Samples.Length, Rate / 10, 3 * Rate);
        }

        Assert.All(log, line => Assert.Contains("its gunshot is", line));
    }

    [Gta6AudioFact]
    public void AShotsBankPlaysItOnceWhateverItsTemplateDoes()
    {
        byte[] template = Gta6WeaponSounds.Template(Gta6Folder, Rpf9Keys.Load(Rpf9Keys.DefaultFile));
        var samples = Enumerable.Range(0, Rate).Select(i => (short)(20000 * Math.Sin(i * 0.06) * Math.Exp(-i / 6000.0))).ToArray();

        byte[] bank = Gta6WeaponSounds.Bank(template, new Gta6Sound(samples, Rate, 1));

        var track = Assert.Single(Gta6Awc.Load(bank).Tracks);
        Assert.Equal(Assert.Single(Gta6Awc.Load(template).Tracks).Id, track.Id);
        Assert.Equal(samples.Length, track.SampleCount);
        Assert.InRange(track.Decode().Max(s => Math.Abs((int)s)), 12000, 26000);
        // A shot at half the level is played 6 dB louder.
        byte[] quiet = Gta6WeaponSounds.Bank(template, new Gta6Sound([.. samples.Select(s => (short)(s / 2))], Rate, 1));
        Assert.InRange(Gta6WeaponSounds.Boost(quiet) - Gta6WeaponSounds.Boost(bank), 550, 650);
        // The template is a horn, which loops from its start; the shot has no loop start.
        Assert.Equal(0, LoopStart(template));
        Assert.Equal(-1, LoopStart(bank));
    }

    // The loop start in the format chunk (0x76) of a bank's only sound.
    static int LoopStart(byte[] bank)
    {
        int header = BinaryPrimitives.ReadInt32LittleEndian(bank.AsSpan(12));
        for (int at = header - 8; at >= 16; at -= 8)
        {
            ulong chunk = BinaryPrimitives.ReadUInt64LittleEndian(bank.AsSpan(at));
            if (chunk >> 56 == 0x76)
                return BinaryPrimitives.ReadInt32LittleEndian(bank.AsSpan((int)(chunk & 0x0FFFFFFF) + 4));
        }
        throw new InvalidDataException("The bank has no format chunk.");
    }

    [Gta6AudioFact]
    public void AnAutomaticGunsShotIsRepeatedWhileTheTriggerIsHeld()
    {
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        uint donorAudio = GtaHash.Joaat("weapon_smg_micro"), loud = GtaHash.Joaat("weapon_test_a_o6_loud");
        var edited = Gta6WeaponSounds.Edit(Gta6Folder, Path.Combine(Gta6Folder, "audio.rpf"), [], keys,
            [new Gta6WeaponSound("WEAPON_TEST_A", donorAudio, "o6w_test_a", 850, 0.1f), new Gta6WeaponSound("WEAPON_TEST_B", donorAudio, "o6w_test_b", 850),
                new Gta6WeaponSound("WEAPON_TEST_C", donorAudio, "o6w_test_c", 850, 0.3f, Once: true)],
            [("o6w_test_a", Gta6WeaponSounds.Template(Gta6Folder, keys)), ("o6w_test_b", Gta6WeaponSounds.Template(Gta6Folder, keys)), ("o6w_test_c", Gta6WeaponSounds.Template(Gta6Folder, keys))])
            .ToDictionary(file => file.Path, file => file.Data);
        var sounds = new Gta6AudioRel(edited[Gta6WeaponSounds.SoundsFile]);

        // Wrapper, variables, layers, retriggering sound: each copy links the next, the donor's other layer is silent.
        int[] chain = [.. Enumerable.Range(0, 4).Select(i => sounds.At(GtaHash.Joaat($"weapon_test_a_o6_auto0_{i}")))];
        Assert.Equal([6, 0x1B, 0x0E, 9], chain.Select(at => (int)sounds.ByteAt(at)));
        List<uint> Links(int at) => [.. sounds.Relocations(Gta6AudioRel.LinkList, at).Select(link => sounds.Link(sounds.WordAt(link))!.Value.Name)];
        Assert.Equal([GtaHash.Joaat("weapon_test_a_o6_auto0_1")], Links(chain[0]));
        Assert.Equal([GtaHash.Joaat("weapon_test_a_o6_auto0_2")], Links(chain[1]));
        Assert.Equal([0xE38FCF16, GtaHash.Joaat("weapon_test_a_o6_auto0_3")], Links(chain[2]));
        // The shot is the first sound and the repeated one, up to 500 times; there is no end sound.
        Assert.Equal([loud, loud], Links(chain[3]));
        Assert.Equal(500u, sounds.WordAt(chain[3] + 0x0C));
        Assert.Equal(uint.MaxValue, sounds.WordAt(chain[3] + 0x24));
        // Again at the weapon's own rate, or at the donor's: the micro SMG is heard every 43 ms.
        float Interval(string name) => BitConverter.UInt32BitsToSingle(sounds.WordAt(Gta6WeaponSounds.VariableAt(sounds, sounds.At(GtaHash.Joaat(name)), sounds.WordAt(chain[3] + 0x18))!.Value));
        Assert.Equal((0.1f, 0.043f), (Interval("weapon_test_a_o6_auto0_1"), Interval("weapon_test_b_o6_auto0_1")));
        // A gun of one shot a pull has it as the first sound only.
        Assert.Equal([GtaHash.Joaat("weapon_test_c_o6_loud"), 0xE38FCF16], Links(sounds.At(GtaHash.Joaat("weapon_test_c_o6_auto0_3"))));
        // The other ways of firing play it once.
        Assert.Equal(-400, Gta6WeaponSounds.WrapperVolume(sounds, sounds.At(GtaHash.Joaat("weapon_test_a_o6_gun"))));
        Assert.False(sounds.Has(GtaHash.Joaat("weapon_test_a_o6_auto1_0")));
        Assert.Empty(Gta6SoundAddon.GameOrderProblems(edited[Gta6WeaponSounds.SoundsFile]));
    }

    [Gta6AudioFact]
    public void TheSoundModulesTakeAWeaponsOwnShot()
    {
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        byte[] template = Gta6WeaponSounds.Template(Gta6Folder, keys);
        const uint donorAudio = 0x657065D6;

        var edited = Gta6WeaponSounds.Edit(Gta6Folder, Path.Combine(Gta6Folder, "audio.rpf"), [], keys,
            [new Gta6WeaponSound("WEAPON_TEST_A", donorAudio, "o6w_test_a", 850)], [("o6w_test_a", template)]).ToDictionary(file => file.Path, file => file.Data);

        var game = new Gta6AudioRel(edited[Gta6WeaponSounds.GameObjectsFile]);
        var sounds = new Gta6AudioRel(edited[Gta6WeaponSounds.SoundsFile]);
        Assert.True(game.Has(GtaHash.Joaat("WEAPON_TEST_A")));
        Assert.True(game.Has(donorAudio));
        int shot = sounds.At(GtaHash.Joaat("weapon_test_a_o6_shot"));
        Assert.Equal(Gta6SoundAddon.BankHash(@"Core.Resident\o6w_test_a"), sounds.WordAt(shot + 2));
        Assert.Single(sounds.Relocations(Gta6AudioRel.BankList, shot));
        int loud = sounds.At(GtaHash.Joaat("weapon_test_a_o6_loud"));
        // This donor's gun layer is 4 dB down, which the shot is raised by.
        Assert.Equal(-400, Gta6WeaponSounds.WrapperVolume(sounds, sounds.At(GtaHash.Joaat("weapon_test_a_o6_gun"))));
        Assert.Equal(850 + 400, (short)(sounds.WordAt(loud + 4) & 0xFFFF));
        Assert.Equal((GtaHash.Joaat("weapon_test_a_o6_shot"), Gta6AudioRel.SoundLink), sounds.Link(sounds.WordAt(Assert.Single(sounds.Relocations(Gta6AudioRel.LinkList, loud)))));
        int gun = sounds.At(GtaHash.Joaat("weapon_test_a_o6_gun"));
        Assert.Equal((GtaHash.Joaat("weapon_test_a_o6_loud"), Gta6AudioRel.SoundLink), sounds.Link(sounds.WordAt(Assert.Single(sounds.Relocations(Gta6AudioRel.LinkList, gun)))));
        Assert.Empty(Gta6SoundAddon.GameOrderProblems(edited[Gta6WeaponSounds.SoundsFile]));
        Assert.Contains(Gta6AudioConfig.WaveSlots(edited[Gta6WeaponSounds.AudioConfigFile]).Values, slot => slot.Bank == GtaHash.Joaat("Core.Resident/o6w_test_a"));
        // The donor's own records are as they were: reading and writing a module changes nothing else.
        Assert.Equal(game.WordAt(game.At(donorAudio)), new Gta6AudioRel(game.Write()).WordAt(game.At(donorAudio)));
    }
}
