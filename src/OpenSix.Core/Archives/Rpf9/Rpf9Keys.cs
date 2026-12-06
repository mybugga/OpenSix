using System.Security.Cryptography;

namespace OpenSix.Core.Archives.Rpf9;

/// <summary>
/// The GTA VI (Xbox Series) RPF9 key material: the table cipher's shared tables and its nine key schedules, and the
/// payload cipher's own shared tables and eight key schedules (see <see cref="Rpf9PayloadCipher"/>). Nothing is shipped
/// with OpenSix: the material is found in the user's own game_scarlett_master.exe or the table cipher's is imported from
/// the user's tables.bin and keys.bin, and everything is checked against SHA-256 fingerprints, which do not reveal the
/// keys. Without the payload material, archives still open; their encrypted payloads are read as they are stored.
/// </summary>
public sealed class Rpf9Keys
{
    public const int TablesLength = 0x5000;
    public const int ScheduleLength = 0x10F4;
    public const int ScheduleCount = 9;
    public const int SchedulesLength = ScheduleCount * ScheduleLength;
    public const int PayloadScheduleCount = 8;
    public const int PayloadSchedulesLength = PayloadScheduleCount * ScheduleLength;
    public const string ExecutableName = "game_scarlett_master.exe";
    // Version 1 holds the table cipher's material; version 2 adds the payload cipher's.
    static ReadOnlySpan<byte> FileTag => "OSGTA6K1"u8;
    static ReadOnlySpan<byte> PayloadFileTag => "OSGTA6K2"u8;
    static ReadOnlySpan<byte> ScheduleMagic => [0x8E, 0x9B, 0x3B, 0x4E];
    static ReadOnlySpan<byte> PayloadScheduleMagic => [0x5D, 0xCE, 0x18, 0x27];

    // Game build 1.0.2.1.
    static readonly byte[] TablesSha256 = Convert.FromHexString("39DFF6172873BAC1B93B0AA26D2E31146404F3F40C2261492C9C45B313F1E38E");
    static readonly byte[] SchedulesSha256 = Convert.FromHexString("FF93C84E2E278E7869E31B8B610C8B5625C2BB98E48EC9BAA7080F8679A9D3C5");
    static readonly byte[][] ScheduleSha256 =
    [
        Convert.FromHexString("B13A847F9A9831ECAE68B4EA10F9E5AFB71261FCD5FA35A1FAA03F56C81F07AD"),
        Convert.FromHexString("F347C5F0A64AB86831BE42B635D2F5C6D4AB31D7F5D955BE0715A8F24BC01CE4"),
        Convert.FromHexString("F1697F026BACD7671225B28B42D5FB637D6C2FDABEFC806074DA7BFC5E26BE7C"),
        Convert.FromHexString("D2AF4DA01309575AD57F599F218F8164F7907FBAE741017C229C8F4FEA5AF254"),
        Convert.FromHexString("4682B1C9F0B9CA7D1B78DF6BD4CD266AC1F11ED3662B9669A34741D9320218A6"),
        Convert.FromHexString("E7F7C3F59902A69D053AC6E3DF94AE69154C7BD5A7C56D727A68C7CE22237110"),
        Convert.FromHexString("17F31E59CADE68631C2F48A106368BB47EC68D1514A0896E93DA10F2B3A7F842"),
        Convert.FromHexString("D7A6D8DDCBA95FC4E5CE32EAD7720435D80D8C4743F01CD50458DEFD38DD8DB5"),
        Convert.FromHexString("5A9D5A8E690281DE42F5E222872B8B525F672AEC264A852CB5AED6C346041C9B"),
    ];
    static readonly byte[] PayloadTablesSha256 = Convert.FromHexString("2EA06F878701CC3D9364F9820DA31C1030FAAA82805AA258910A69DFAC870EB1");
    static readonly byte[] PayloadSchedulesSha256 = Convert.FromHexString("411F74F67A9C832B976F257DEF992B457D96927EE7C96927B4F4F2FA3064A69C");
    // In key ID order: key ID 0x10000029 + i uses schedule i.
    static readonly byte[][] PayloadScheduleSha256 =
    [
        Convert.FromHexString("357060C1503827E82248D31E16A9EDFB50461BBE0DB4F9483DE144D6E309C650"),
        Convert.FromHexString("F489E861275845FDFD787B9B6A32C2EADF25F68C080BC5354497BFB16E31CCAC"),
        Convert.FromHexString("E4AEE77720F07142DEC9FFBD80B66A2FAFB0B16E32BEB98A7F750FFBDFF5B61B"),
        Convert.FromHexString("692B9097D9A5B9DE1D2D8F65356FD0B21CA93C4D2451A0FB150E2DECA9B77A9A"),
        Convert.FromHexString("61A089E08B2E3ABB3311E50E3F3D2DD1F5FE736B98627E6F8CB8867D4D1A5E1C"),
        Convert.FromHexString("3AB565DCF75F3110CD8E2C90E04FD80C370AFF8CDDB2F188882E7385618B4E4E"),
        Convert.FromHexString("C7CD901198177DB8EA16152F2EE295361581C7EF1EB09FFFC5FF333DA6C5D81C"),
        Convert.FromHexString("C9698B83F76B72C76115151B84E8C1E06867C40C9597024BB9237109ADD9DC9E"),
    ];

    readonly byte[] tables;
    readonly byte[] schedules;
    readonly byte[]? payloadTables;
    readonly byte[]? payloadSchedules;
    readonly Rpf9Cipher[] ciphers;
    readonly Rpf9PayloadCipher[] payloadCiphers = [];
    // The schedule that opened the last archive. Archives of one game mostly share a few schedules, so it is tried first.
    volatile int preferred;

    Rpf9Keys(byte[] tables, byte[] schedules, byte[]? payloadTables, byte[]? payloadSchedules, bool verify)
    {
        if (tables.Length != TablesLength || schedules.Length != SchedulesLength)
            throw new InvalidDataException("Invalid GTA VI key data sizes.");
        if ((payloadTables == null) != (payloadSchedules == null) ||
            payloadTables != null && (payloadTables.Length != TablesLength || payloadSchedules!.Length != PayloadSchedulesLength))
            throw new InvalidDataException("Invalid GTA VI payload key data sizes.");
        if (verify)
        {
            Check(tables, TablesSha256, "cipher tables");
            Check(schedules, SchedulesSha256, "key schedules");
            if (payloadTables != null)
            {
                Check(payloadTables, PayloadTablesSha256, "payload cipher tables");
                Check(payloadSchedules!, PayloadSchedulesSha256, "payload key schedules");
            }
        }
        this.tables = tables;
        this.schedules = schedules;
        this.payloadTables = payloadTables;
        this.payloadSchedules = payloadSchedules;
        ciphers = new Rpf9Cipher[ScheduleCount];
        for (int i = 0; i < ScheduleCount; i++)
        {
            var schedule = schedules.AsSpan(i * ScheduleLength, ScheduleLength);
            if (!schedule.StartsWith(ScheduleMagic))
                throw new InvalidDataException($"GTA VI key schedule {i} is invalid.");
            ciphers[i] = new Rpf9Cipher(tables, schedule);
        }
        if (payloadTables != null)
        {
            payloadCiphers = new Rpf9PayloadCipher[PayloadScheduleCount];
            for (int i = 0; i < PayloadScheduleCount; i++)
            {
                var schedule = payloadSchedules.AsSpan(i * ScheduleLength, ScheduleLength);
                if (!schedule.StartsWith(PayloadScheduleMagic))
                    throw new InvalidDataException($"GTA VI payload key schedule {i} is invalid.");
                payloadCiphers[i] = new Rpf9PayloadCipher(payloadTables, schedule);
            }
        }
    }

    /// <summary>Material that is not GTA VI's (for tests): same shapes, no fingerprint check.</summary>
    internal static Rpf9Keys CreateUnverified(byte[] tables, byte[] schedules, byte[]? payloadTables = null, byte[]? payloadSchedules = null) =>
        new(tables, schedules, payloadTables, payloadSchedules, verify: false);

    static void Check(ReadOnlySpan<byte> data, byte[] expected, string what)
    {
        if (!SHA256.HashData(data).AsSpan().SequenceEqual(expected))
            throw new InvalidDataException($"The {what} do not match GTA VI's.");
    }

    public static string DefaultFile => Path.Combine(AppDataFolder.Path, "Keys", "gta6-keys.bin");

    /// <summary>True when the payload cipher's material is present, so encrypted payloads can be read.</summary>
    public bool HasPayloadKeys => payloadCiphers.Length > 0;

    internal int PreferredSchedule
    {
        get => preferred;
        set => preferred = value;
    }

    internal Rpf9Cipher Cipher(int schedule) => ciphers[schedule];

    /// <summary>The payload cipher for a crypt row's key ID, or null when it is unknown or the material is missing.</summary>
    internal Rpf9PayloadCipher? PayloadCipher(uint keyId)
    {
        long index = (long)keyId - Rpf9PayloadEncryption.FirstKeyId;
        return index >= 0 && index < payloadCiphers.Length ? payloadCiphers[index] : null;
    }

    /// <summary>Loads a key file written by <see cref="Save"/>, checking it against the fingerprints.</summary>
    public static Rpf9Keys Load(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        int tag = FileTag.Length;
        if (data.Length == tag + TablesLength + SchedulesLength && data.AsSpan().StartsWith(FileTag))
            return new Rpf9Keys(data.AsSpan(tag, TablesLength).ToArray(), data.AsSpan(tag + TablesLength).ToArray(), null, null, verify: true);
        if (data.Length == tag + 2 * TablesLength + SchedulesLength + PayloadSchedulesLength && data.AsSpan().StartsWith(PayloadFileTag))
        {
            int payload = tag + TablesLength + SchedulesLength;
            return new Rpf9Keys(data.AsSpan(tag, TablesLength).ToArray(), data.AsSpan(tag + TablesLength, SchedulesLength).ToArray(),
                data.AsSpan(payload, TablesLength).ToArray(), data.AsSpan(payload + TablesLength).ToArray(), verify: true);
        }
        throw new InvalidDataException("This is not an OpenSix GTA VI key file.");
    }

    public static bool TryLoad(string path, out Rpf9Keys? keys)
    {
        keys = null;
        try
        {
            keys = Load(path);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return false;
        }
    }

    public void Save(string path)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(folder);
        string temp = Path.Combine(folder, $".gta6-keys-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(payloadTables != null ? PayloadFileTag : FileTag);
                output.Write(tables);
                output.Write(schedules);
                if (payloadTables != null)
                {
                    output.Write(payloadTables);
                    output.Write(payloadSchedules);
                }
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>
    /// Imports the tables.bin (20,480 bytes) and keys.bin (nine schedules) the user extracted from the game. These hold
    /// only the table cipher's material; the payload cipher's is found in the executable.
    /// </summary>
    public static Rpf9Keys Import(string tablesFile, string keysFile)
    {
        byte[] tables = ReadExact(tablesFile, TablesLength, "tables.bin");
        byte[] schedules = ReadExact(keysFile, SchedulesLength, "keys.bin");
        return new Rpf9Keys(tables, schedules, null, null, verify: true);
    }

    static byte[] ReadExact(string path, int length, string what)
    {
        using var input = File.OpenRead(path);
        if (input.Length != length)
            throw new InvalidDataException($"{what} must contain {length:N0} bytes.");
        var data = new byte[length];
        input.ReadExactly(data);
        return data;
    }

    /// <summary>
    /// Scans the user's game_scarlett_master.exe for both ciphers' tables and key schedules, recognizing each by its
    /// fingerprint. The file is read in chunks. Returns null when the table cipher's material is missing (another build
    /// of the game); the payload cipher's is included when all of it is found.
    /// </summary>
    public static Rpf9Keys? FindInExecutable(string executablePath, CancellationToken cancellation = default)
    {
        const int chunk = 8 * 1024 * 1024;
        const int overlap = TablesLength;
        byte[]? tables = null;
        byte[]? payloadTables = null;
        var schedules = new byte[ScheduleCount][];
        var payloadSchedules = new byte[PayloadScheduleCount][];
        int found = 0, payloadFound = 0;
        var buffer = new byte[chunk + overlap];
        Span<byte> hash = stackalloc byte[32];
        using var input = File.Open(executablePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        int filled = 0;
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            int read = input.ReadAtLeast(buffer.AsSpan(filled), buffer.Length - filled, throwOnEndOfStream: false);
            filled += read;
            bool end = filled < buffer.Length;
            // Every candidate that starts in this window is complete within it, except near the end of a full window,
            // where the overlap carries it into the next one.
            int limit = end ? filled : filled - overlap;
            for (int at = 0; at < limit; at += 4)
            {
                var rest = buffer.AsSpan(at, filled - at);
                if (rest.Length >= ScheduleLength && rest.StartsWith(ScheduleMagic))
                {
                    SHA256.HashData(rest[..ScheduleLength], hash);
                    int index = IndexOf(ScheduleSha256, hash);
                    if (index >= 0 && schedules[index] == null)
                    {
                        schedules[index] = rest[..ScheduleLength].ToArray();
                        found++;
                    }
                }
                else if (rest.Length >= ScheduleLength && rest.StartsWith(PayloadScheduleMagic))
                {
                    SHA256.HashData(rest[..ScheduleLength], hash);
                    int index = IndexOf(PayloadScheduleSha256, hash);
                    if (index >= 0 && payloadSchedules[index] == null)
                    {
                        payloadSchedules[index] = rest[..ScheduleLength].ToArray();
                        payloadFound++;
                    }
                }
                else if ((tables == null || payloadTables == null) && rest.Length >= TablesLength && StartsWithPermutations(rest))
                {
                    SHA256.HashData(rest[..TablesLength], hash);
                    if (hash.SequenceEqual(TablesSha256))
                        tables ??= rest[..TablesLength].ToArray();
                    else if (hash.SequenceEqual(PayloadTablesSha256))
                        payloadTables ??= rest[..TablesLength].ToArray();
                }
            }
            if ((tables != null && found == ScheduleCount && payloadTables != null && payloadFound == PayloadScheduleCount) || end)
                break;
            buffer.AsSpan(filled - overlap, overlap).CopyTo(buffer);
            filled = overlap;
        }
        if (tables == null || found != ScheduleCount)
            return null;
        bool payload = payloadTables != null && payloadFound == PayloadScheduleCount;
        return new Rpf9Keys(tables, schedules.SelectMany(schedule => schedule).ToArray(),
            payload ? payloadTables : null, payload ? payloadSchedules.SelectMany(schedule => schedule).ToArray() : null, verify: true);
    }

    static int IndexOf(byte[][] fingerprints, ReadOnlySpan<byte> hash)
    {
        for (int i = 0; i < fingerprints.Length; i++)
            if (hash.SequenceEqual(fingerprints[i]))
                return i;
        return -1;
    }

    // The tables begin with 16 input S-boxes, each a permutation of 0..255. Random data fails within a few bytes.
    static bool StartsWithPermutations(ReadOnlySpan<byte> data)
    {
        Span<ulong> seen = stackalloc ulong[4];
        for (int box = 0; box < 16; box++)
        {
            seen.Clear();
            foreach (byte value in data.Slice(box * 256, 256))
            {
                ulong bit = 1UL << (value & 63);
                if ((seen[value >> 6] & bit) != 0)
                    return false;
                seen[value >> 6] |= bit;
            }
        }
        return true;
    }
}
