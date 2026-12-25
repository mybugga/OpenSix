using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// An addon weapon with a gunshot of its own: its name, its donor's audio object, the bank its shot is in and how much
/// louder than the bank holds it the shot is played (hundredths of a dB), before what the donor's gun layer takes off; and
/// the seconds between its shots, at which it is heard while the trigger is held (null: the donor's), or that it is heard once,
/// for a gun that fires one shot a pull.
/// </summary>
internal sealed record Gta6WeaponSound(string Weapon, uint DonorAudio, string Bank, short Boost, float? Interval = null, bool Once = false);

/// <summary>
/// The gunshots of ported weapons. GTA V's: the mod's audio item (<c>Audio</c> of its weapons meta, a dat151
/// WeaponAudioItem in the mod's or the game's metadata) names, for the player, weapon settings whose fire sound (an
/// automatic weapon's auto sound, which a GTA V automatic plays instead) is played once, offline (<see cref="GtavSoundRenderer"/>).
/// GTA VI's: a weapon info's audio object (+0x24) is a GameObjects record (kind 0x17) linking (+8) weapon settings
/// (0xA8), which link the fire record (0xDD), which links the SoundSets of each way of firing. In each, the row of
/// <see cref="GunLayerEvent"/> is the gun's own layer, the one that plays its core.weapons bank; the other rows are layers
/// every gun shares (tails, shells, slow motion). An addon weapon's gunshot is copies of the donor's records, the copied
/// sets' gun layer a wrapper copied from the donor's around one that sets the volume (<see cref="Boost"/>) around one
/// simple sound: the GTA V shot, in a Core.Resident bank of its own (a copy of <see cref="TemplateBank"/>, its one sound
/// replaced). While an automatic gun fires, the set of its held trigger is one running sound, whose gun layer reaches a
/// retriggering sound (<see cref="RetriggerKind"/>) that plays the shot again at the gun's rate and lets it ring out when
/// the trigger is let go: there the way down to it is copied too, and the shot is its first and its repeated sound. That
/// rate is the sound's own, whatever the weapon fires at: a variable it names, set by the sound of variables above it.
/// </summary>
public static class Gta6WeaponSounds
{
    public const string Pack = "Core.Resident";
    public const string ResidentArchive = "sfx/core.resident", MetadataArchive = "core.metadata";
    public const string GameObjectsFile = "config/game_common.dat581.rel", SoundsFile = "config/sounds_common.dat166.rel";
    public const string AudioConfigFile = "config/audioconfig_common.dat26.rel", AudioConfigNames = AudioConfigFile + ".nametable";
    /// <summary>The Core.Resident bank of one sound new banks are copies of, and its sound as simple sounds name it.</summary>
    public const string TemplateBank = "horn_electric";
    const uint TemplateWave = 0x882C2B9F;
    /// <summary>The gunshot a pack brings (<see cref="Gta6WeaponAddon.OwnShot"/>), in its weapon's folder.</summary>
    public const string ShotFile = "shot.wav";
    /// <summary>The stock bank whose category fields a new bank's registration copies.</summary>
    public const string LikeBank = "alarms";
    const uint GunLayerEvent = 0xE391E9E5;
    const byte FireKind = 0xDD, SoundSetKind = 0x31, WrapperKind = 6, SimpleKind = 0x0C, LayersKind = 0x0E, RetriggerKind = 9, VariablesKind = 0x1B;
    const int SettingsAt = 8, SetCountAt = 5, SetRowsAt = 7, SetRowSize = 12;
    // A sound of kind 0xE plays all its sounds at once; the last three links of a retriggering one are its first sound, the one it repeats and its end.
    // The guns reach theirs from the gun layer's wrapper through a sound of variables and one of layers.
    const int RetriggerDepth = 4;
    // The name of the variable a retriggering sound waits by, in seconds.
    const int RetriggerIntervalAt = 0x18;
    // GTA V: a WeaponAudioItem (kind 0x32) is {fallback, count, {category, weapon settings}...}; settings (kind 0x11) hold
    // the fire sound at +8 and the auto sound at +16.
    const byte AudioItemKind = 0x32, WeaponKind = 0x11;
    /// <summary>The sound that plays nothing, in both games.</summary>
    const uint NullSound = 0xE38FCF16;
    static readonly uint PlayerCategory = GtaHash.Joaat("player");
    /// <summary>The shot's rate and its longest length, faded out at the end.</summary>
    const int Rate = 48000, MaxFrames = 3 * Rate, FadeFrames = Rate / 20;
    /// <summary>The headroom of GTA VI's own close gunshots (<c>gun_shot_pistol_service</c>), hundredths of a dB.</summary>
    const short GunHeadroom = -200;
    /// <summary>The level (dB) the loudest 50 ms of a GTA VI gun's own shot reach inside its gun layer: its wave's -6.3, its headroom and the layer's boost.</summary>
    const double GunLevel = 0;
    const int LevelFrames = Rate / 20, MaxBoost = 1800;
    // A wrapper with one field, the volume: kind, field flags, field mask, volume, the sound, two unused parameters.
    const byte WrapperFields = 3;
    const ushort VolumeField = 0x0400;

    /// <summary>
    /// The GTA V shot of the audio item <paramref name="audioItem"/>, from <paramref name="gtav"/> (with the mod's own metadata
    /// preferred), as a mono 48 kHz sound at -1 dB peak, trailing silence cut; null (said in <paramref name="log"/>) when it
    /// can't be found or plays nothing.
    /// </summary>
    public static Gta6Sound? RenderShot(GtavAudioFolder gtav, string audioItem, string weapon, List<string> log)
    {
        byte[]? Object(uint name, uint type) => gtav.Metadata.Where(rel => rel.Type == type).Select(rel => rel.Object(name)).FirstOrDefault(o => o != null)?.ToArray();
        if (Object(GtaHash.Joaat(audioItem), 151) is not { } item || item[0] != AudioItemKind || item.Length < 20)
        {
            log.Add($"{weapon}: GTA V has no audio item {audioItem}; it keeps its donor's gunshot.");
            return null;
        }
        int count = BinaryPrimitives.ReadInt32LittleEndian(item.AsSpan(8));
        var pairs = Enumerable.Range(0, Math.Min(count, (item.Length - 12) / 8))
            .Select(i => (Category: BinaryPrimitives.ReadUInt32LittleEndian(item.AsSpan(12 + 8 * i)), Settings: BinaryPrimitives.ReadUInt32LittleEndian(item.AsSpan(16 + 8 * i)))).ToList();
        var settings = pairs.Where(pair => pair.Category == PlayerCategory).Concat(pairs).Select(pair => Object(pair.Settings, 151))
            .FirstOrDefault(found => found is { Length: >= 20 } && found[0] == WeaponKind);
        if (settings == null)
        {
            log.Add($"{weapon}: {audioItem} has no weapon settings; it keeps its donor's gunshot.");
            return null;
        }
        uint fire = BinaryPrimitives.ReadUInt32LittleEndian(settings.AsSpan(8)), auto = BinaryPrimitives.ReadUInt32LittleEndian(settings.AsSpan(16));
        // GTA V's semi-automatic guns name an automatic sound too, one that plays nothing.
        var (renderer, mix) = Play(auto);
        if (mix.Length == 0 && renderer.Missing.Count == 0)
            (renderer, mix) = Play(fire);
        (GtavSoundRenderer Renderer, float[] Mix) Play(uint sound)
        {
            var player = new GtavSoundRenderer([.. gtav.Metadata.Where(rel => rel.Type == 54)], gtav.Wave, Rate);
            return (player, player.Render(sound));
        }
        if (renderer.Missing.Count > 0)
            log.Add($"{weapon}: {renderer.Missing.Count} wave(s) of its gunshot not found (" + string.Join(", ", renderer.Missing.Take(4)
                .Select(m => $"{gtav.ContainerName(m.Container) ?? $"0x{m.Container:X8}"} 0x{m.Wave:X8}")) + ").");
        if (Levelled(mix) is not { } shot)
        {
            log.Add($"{weapon}: its gunshot ({audioItem}) plays nothing OpenSix can render; it keeps its donor's.");
            return null;
        }
        log.Add($"{weapon}: its gunshot is {audioItem}'s, {shot.Frames / (double)Rate:0.00} s from {renderer.Waves} GTA V wave(s).");
        return shot;
    }

    /// <summary>The gunshot of the WAV file <paramref name="wave"/>, as <see cref="RenderShot"/> gives GTA V's.</summary>
    public static Gta6Sound OwnShot(byte[] wave) =>
        Levelled([.. Gta6Sound.ReadWave(wave).Convert(Rate, 1).Samples.Select(sample => sample / 32768f)]) ?? throw new InvalidDataException("The gunshot's WAV file is silent.");

    /// <summary><paramref name="shot"/> as a WAV file, which <see cref="OwnShot"/> reads.</summary>
    public static byte[] Wave(Gta6Sound shot)
    {
        using var file = new MemoryStream();
        AwcWaveWriter.Write(file, shot.Rate, [shot.Samples], AwcPlaybackMode.Mono);
        return file.ToArray();
    }

    // A mono sound at -1 dB peak, its trailing silence and what is over the longest length cut; null when it is silent.
    static Gta6Sound? Levelled(float[] mix)
    {
        float peak = mix.Length == 0 ? 0 : mix.Max(Math.Abs);
        if (peak < 1e-4f)
            return null;
        int end = Array.FindLastIndex(mix, sample => Math.Abs(sample) > peak / 1000) + 1;
        int frames = Math.Min(end, MaxFrames);
        float gain = 0.89f / peak;
        var samples = new short[frames];
        for (int i = 0; i < frames; i++)
        {
            float fade = end > MaxFrames && i > frames - FadeFrames ? (float)(frames - i) / FadeFrames : 1;
            samples[i] = (short)Math.Clamp(mix[i] * gain * fade * 32767, -32768, 32767);
        }
        return new Gta6Sound(samples, Rate, 1);
    }

    /// <summary>A new Core.Resident bank holding <paramref name="shot"/>: <paramref name="template"/> (<see cref="TemplateBank"/>) with its sound replaced.</summary>
    public static byte[] Bank(byte[] template, Gta6Sound shot) => Gta6AwcWriter.SingleSoundBank(template, shot, GunHeadroom);

    /// <summary>
    /// How much louder (hundredths of a dB) the shot <paramref name="bank"/> holds has to be played to be as loud as a GTA VI
    /// gun's own, which GTA V's sparser shots are not at the same peak: by the loudest 50 ms of each.
    /// </summary>
    internal static short Boost(byte[] bank)
    {
        var samples = Gta6Awc.Load(bank).Tracks[0].Decode();
        double loudest = 1e-9;
        for (int at = 0; at == 0 || at + LevelFrames <= samples.Length; at += LevelFrames)
            loudest = Math.Max(loudest, samples.Skip(at).Take(LevelFrames).Sum(s => (double)s * s) / LevelFrames);
        double level = 10 * Math.Log10(loudest / (32768.0 * 32768.0)) - GunHeadroom / 100.0;
        return (short)Math.Clamp(Math.Round((GunLevel - level) * 100), 0, MaxBoost);
    }

    /// <summary>The entry of <see cref="TemplateBank"/> in <see cref="ResidentArchive"/>.</summary>
    public static Rpf9Entry? FindTemplate(Rpf9Archive resident) => resident.Entries.FirstOrDefault(e => !e.IsArchive && e.NameHash == Rpf9Names.Hash(TemplateBank + ".awc"));

    /// <summary><see cref="TemplateBank"/> as the game's audio.rpf holds it.</summary>
    public static byte[] Template(string gameFolder, Rpf9Keys keys)
    {
        using var audio = Rpf9Archive.Open(Path.Combine(gameFolder, "audio.rpf"), keys, Rpf9Names.Shared());
        using var resident = audio.OpenNested(Nested(audio, ResidentArchive));
        return resident.Extract(FindTemplate(resident) ?? throw new InvalidDataException($"{ResidentArchive} has no {TemplateBank}.awc."));
    }

    /// <summary>
    /// The four audio modules of <c>audio.rpf/core.metadata</c> that make the weapons' gunshots heard, by their paths there:
    /// GameObjects and Sounds with the weapons' records (<see cref="AddWeapons"/>), the Sounds module's bank name table
    /// listing their banks, and the AudioConfig module and its name table registering the banks
    /// (<see cref="Gta6AudioConfig"/>). Made from the modules as <paramref name="lines"/> (the manifest lines loaded before
    /// the weapons') leave them in <paramref name="audioPath"/>, so other mods' sounds stay: the last redirect of an entry
    /// is the one the game reads. Each keeps the 64 KB chunk count of the module it is made from.
    /// </summary>
    internal static IReadOnlyList<(string Path, byte[] Data)> Edit(string gameFolder, string audioPath, IReadOnlyList<string> lines, Rpf9Keys keys,
        IReadOnlyList<Gta6WeaponSound> weapons, IReadOnlyList<(string Name, byte[] Data)> banks)
    {
        string executable = Path.Combine(gameFolder, Rpf9Keys.ExecutableName);
        var soundKeys = (File.Exists(executable) ? Gta6SoundKeys.FindInExecutable(executable) : null)
            ?? throw new InvalidDataException($"{executable} does not hold the keys of the Sounds module's bank names.");
        var original = new Dictionary<string, byte[]>();
        using (var audio = Rpf9Archive.Open(Path.Combine(gameFolder, "audio.rpf"), keys, Rpf9Names.Shared()))
        using (var metadata = audio.OpenNested(Nested(audio, MetadataArchive)))
            foreach (string path in new[] { GameObjectsFile, SoundsFile, AudioConfigFile, AudioConfigNames })
                original[path] = Gta6AddonParts.RedirectedNestedFile(audioPath, keys, MetadataArchive, path, lines)
                    ?? metadata.Extract(metadata.Entries.FirstOrDefault(e => !e.IsArchive && e.NameHash == Rpf9Names.Hash(path))
                    ?? throw new InvalidDataException($"{MetadataArchive} has no {path}."));
        var (game, sounds) = AddWeapons(original[GameObjectsFile], original[SoundsFile], weapons);
        var unused = new List<string>();
        sounds = Gta6SoundAddon.Complete(sounds, Path.GetFileNameWithoutExtension(SoundsFile), [.. banks.Select(b => $"{Pack}\\{b.Name}")], soundKeys, "frontend_game", unused);
        var (config, names) = Gta6AudioConfig.RegisterBanks(original[AudioConfigFile], original[AudioConfigNames], Pack, LikeBank,
            [.. banks.Select(b => new Gta6ResidentBank(b.Name, checked((uint)b.Data.Length), Gta6AudioConfig.AwcHeaderSize(b.Data)))]);
        var edited = new[] { (GameObjectsFile, game), (SoundsFile, sounds), (AudioConfigFile, config), (AudioConfigNames, names) };
        foreach (var (path, data) in edited)
            if (!Gta6WeaponMetadata.FitsChunks(original[path], data))
                throw new InvalidOperationException($"{path} has no room left for {weapons.Count} weapons' gunshots.");
        return edited;
    }

    static Rpf9Entry Nested(Rpf9Archive audio, string path) => audio.Entries.FirstOrDefault(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(path))
        ?? throw new InvalidDataException($"audio.rpf has no {path}.");

    /// <summary>The bank of an addon weapon's gunshot, in <see cref="Pack"/>.</summary>
    public static string BankName(string weapon) => "o6w_" + (weapon.StartsWith("WEAPON_", StringComparison.OrdinalIgnoreCase) ? weapon[7..] : weapon).ToLowerInvariant();

    /// <summary>
    /// The GameObjects module (<paramref name="game"/>) and Sounds module (<paramref name="sounds"/>) with each weapon's
    /// records: its audio object named as the weapon (the name its weapon info gives as its audio), copied from its donor's
    /// with copies of the weapon settings, fire record and sound sets, each set's gun layer the weapon's own shot.
    /// </summary>
    internal static (byte[] Game, byte[] Sounds) AddWeapons(byte[] game, byte[] sounds, IReadOnlyList<Gta6WeaponSound> weapons)
    {
        var objects = new Gta6AudioRel(game);
        var sets = new Gta6AudioRel(sounds);
        if (objects.Type != Gta6AudioRel.GameObjectsType || sets.Type != Gta6AudioRel.SoundsType)
            throw new InvalidDataException("Expected the GameObjects and Sounds modules.");
        foreach (var weapon in weapons)
        {
            string stem = weapon.Weapon.ToLowerInvariant();
            uint own = GtaHash.Joaat(weapon.Weapon);
            int audio = objects.At(weapon.DonorAudio);
            var settingsLink = objects.Link(objects.WordAt(audio + SettingsAt)) ?? throw new InvalidDataException($"0x{weapon.DonorAudio:X8} links no weapon settings.");
            int settings = objects.At(settingsLink.Name);
            int fireAt = objects.Relocations(Gta6AudioRel.LinkList, settings).FirstOrDefault(at => objects.Link(objects.WordAt(at)) is { Kind: Gta6AudioRel.GameObjectLink } link
                && objects.Has(link.Name) && objects.ByteAt(objects.At(link.Name)) == FireKind, -1);
            if (fireAt < 0)
                throw new InvalidDataException($"The weapon settings of 0x{weapon.DonorAudio:X8} link no fire record.");
            int fire = objects.At(objects.Link(objects.WordAt(fireAt))!.Value.Name);
            var setLinks = objects.Relocations(Gta6AudioRel.LinkList, fire)
                .Select(at => (At: at, Set: objects.Link(objects.WordAt(at)) is { Kind: Gta6AudioRel.SoundLink } link ? link.Name : 0))
                .Where(place => place.Set != 0 && sets.Has(place.Set) && GunRow(sets, place.Set) >= 0).ToList();
            if (setLinks.Count == 0)
                throw new InvalidDataException($"The fire record of 0x{weapon.DonorAudio:X8} has no sound set with a gun layer.");

            uint shot = GtaHash.Joaat(stem + "_o6_shot"), loud = GtaHash.Joaat(stem + "_o6_loud"), gun = GtaHash.Joaat(stem + "_o6_gun");
            uint bank = Gta6SoundAddon.BankHash($"{Pack}\\{weapon.Bank}");
            sets.Append(shot, stem + "_o6_shot", [SimpleKind, 0, .. BitConverter.GetBytes(bank), .. BitConverter.GetBytes(TemplateWave), 0, 0, 0],
                (Gta6AudioRel.BankList, 2));
            int donorGun = sets.At(sets.Link(sets.WordAt(GunRow(sets, setLinks[0].Set) + 4))!.Value.Name);
            if (sets.ByteAt(donorGun) != WrapperKind || sets.Relocations(Gta6AudioRel.LinkList, donorGun).Count() != 1)
                throw new NotSupportedException($"The gun layer of 0x{weapon.DonorAudio:X8} is not a wrapper of one sound.");
            // The donor's layer brings its own bank to a gun's level (an SMG's, 4 dB down): the shot is at that level already.
            short boost = (short)Math.Clamp(weapon.Boost - WrapperVolume(sets, donorGun), 0, MaxBoost);
            sets.Append(loud, stem + "_o6_loud", [WrapperKind, WrapperFields, .. BitConverter.GetBytes(VolumeField), .. BitConverter.GetBytes(boost),
                .. BitConverter.GetBytes(sets.LinkTo(shot, Gta6AudioRel.SoundLink)), .. BitConverter.GetBytes(ulong.MaxValue)], (Gta6AudioRel.LinkList, 6), (Gta6AudioRel.ReferenceList, 10));
            // The gun layer's wrapper, copied from the donor's (its category and volume), around the shot at its volume.
            int wrapper = sets.Copy(donorGun, gun, stem + "_o6_gun");
            sets.SetWord(sets.Relocations(Gta6AudioRel.LinkList, wrapper).Single(), sets.LinkTo(loud, Gta6AudioRel.SoundLink));
            var copies = new Dictionary<uint, uint>();
            foreach (uint set in setLinks.Select(place => place.Set).Distinct())
            {
                uint copy = GtaHash.Joaat($"{stem}_o6_set{copies.Count}");
                var way = WayToRetrigger(sets, sets.Link(sets.WordAt(GunRow(sets, set) + 4))!.Value.Name);
                uint layer = way.Count > 0 ? CopyRetrigger(sets, way, loud, $"{stem}_o6_auto{copies.Count}_", weapon.Interval, weapon.Once) : gun;
                sets.Copy(sets.At(set), copy, $"{stem}_o6_set{copies.Count}");
                sets.SetWord(GunRow(sets, copy) + 4, sets.LinkTo(layer, Gta6AudioRel.SoundLink));
                copies[set] = copy;
            }

            uint fireCopy = GtaHash.Joaat(stem + "_o6_fire"), settingsCopy = GtaHash.Joaat(stem + "_o6_settings");
            int newFire = objects.Copy(fire, fireCopy, stem + "_o6_fire");
            foreach (var (at, set) in setLinks)
                objects.SetWord(at - fire + newFire, objects.LinkTo(copies[set], Gta6AudioRel.SoundLink));
            int newSettings = objects.Copy(settings, settingsCopy, stem + "_o6_settings");
            objects.SetWord(fireAt - settings + newSettings, objects.LinkTo(fireCopy, Gta6AudioRel.GameObjectLink));
            int newAudio = objects.Copy(audio, own, stem);
            objects.SetWord(newAudio + SettingsAt, objects.LinkTo(settingsCopy, Gta6AudioRel.GameObjectLink));
        }
        return (objects.Write(), sets.Write());
    }

    // The sounds from `sound` down to the first retriggering one it reaches, both included; empty when it reaches none.
    static List<uint> WayToRetrigger(Gta6AudioRel sets, uint sound, int depth = 0)
    {
        if (depth == RetriggerDepth || !sets.Has(sound))
            return [];
        int at = sets.At(sound);
        if (sets.ByteAt(at) == RetriggerKind)
            return [sound];
        foreach (int link in sets.Relocations(Gta6AudioRel.LinkList, at))
            if (sets.Link(sets.WordAt(link)) is { Kind: Gta6AudioRel.SoundLink } child && WayToRetrigger(sets, child.Name, depth + 1) is { Count: > 0 } way)
                return [sound, .. way];
        return [];
    }

    // Copies of the sounds of `way`, named `stem` and their number, each linking the next one's copy: the layers beside it silent, and
    // the retriggering sound at the end playing `shot` first and each time again, every `interval` seconds, or nothing again when it
    // is heard `once` (the sound stays a retriggering one: a plain one would be cut off when the trigger is let go). Gives the first
    // copy's name.
    static uint CopyRetrigger(Gta6AudioRel sets, List<uint> way, uint shot, string stem, float? interval, bool once)
    {
        uint next = 0;
        uint variable = sets.WordAt(sets.At(way[^1]) + RetriggerIntervalAt);
        for (int i = way.Count - 1; i >= 0; i--)
        {
            uint name = GtaHash.Joaat(stem + i);
            int at = sets.Copy(sets.At(way[i]), name, stem + i);
            var links = sets.Relocations(Gta6AudioRel.LinkList, at).ToList();
            if (i == way.Count - 1)
            {
                // {first, repeated, end}: the end is the donor's own shot dying away.
                int repeated = at + sets.Length(at) - 11;
                if (!links.Contains(repeated))
                    throw new NotSupportedException($"The retriggering sound 0x{way[i]:X8} repeats no sound.");
                foreach (int link in links)
                    if (link == repeated || link == repeated - 4)
                        sets.SetWord(link, sets.LinkTo(once && link == repeated ? NullSound : shot, Gta6AudioRel.SoundLink));
                    else
                        sets.ClearLink(link);
            }
            else
                foreach (int link in links)
                    if (sets.Link(sets.WordAt(link))?.Name == way[i + 1])
                        sets.SetWord(link, sets.LinkTo(next, Gta6AudioRel.SoundLink));
                    else if (sets.ByteAt(at) == LayersKind)
                        sets.SetWord(link, sets.LinkTo(NullSound, Gta6AudioRel.SoundLink));
            if (interval is float seconds && VariableAt(sets, at, variable) is int value)
                sets.SetWord(value, BitConverter.SingleToUInt32Bits(seconds));
            next = name;
        }
        return next;
    }

    /// <summary>
    /// Where the sound of variables at <paramref name="at"/> has the value it gives <paramref name="variable"/>, the last of its
    /// lists ({name, value, a second value} each); null for another kind of sound or a variable it doesn't set.
    /// </summary>
    internal static int? VariableAt(Gta6AudioRel sets, int at, uint variable)
    {
        if (sets.ByteAt(at) != VariablesKind)
            return null;
        for (int name = at + sets.Length(at) - 12; name > at; name--)
            if (sets.WordAt(name) == variable)
                return name + 4;
        return null;
    }

    /// <summary>
    /// The volume (hundredths of a dB) the wrapper at <paramref name="at"/> plays its sound at: kind, flags, a mask byte per
    /// flag set (and one more when the first mask has bit 2), then the masks' fields, the volume (bit 2 of the second flag's
    /// mask) the first of them. 0 when it has none.
    /// </summary>
    internal static short WrapperVolume(Gta6AudioRel sets, int at)
    {
        int flags = sets.ByteAt(at + 1), masks = BitOperations.PopCount((uint)flags);
        bool first = (flags & 1) != 0;
        if ((flags & 2) == 0 || (sets.ByteAt(at + 2 + (first ? 1 : 0)) & 4) == 0)
            return 0;
        int volume = at + 2 + masks + (first && (sets.ByteAt(at + 2) & 4) != 0 ? 1 : 0);
        return (short)(sets.ByteAt(volume) | sets.ByteAt(volume + 1) << 8);
    }

    // The row of the gun layer in the SoundSet `set` (its file offset), or -1.
    static int GunRow(Gta6AudioRel sets, uint set)
    {
        int at = sets.At(set);
        if (sets.ByteAt(at) != SoundSetKind)
            return -1;
        int rows = sets.ByteAt(at + SetCountAt) | sets.ByteAt(at + SetCountAt + 1) << 8;
        for (int row = 0; row < rows; row++)
            if (sets.WordAt(at + SetRowsAt + row * SetRowSize) == GunLayerEvent)
                return at + SetRowsAt + row * SetRowSize;
        return -1;
    }
}
