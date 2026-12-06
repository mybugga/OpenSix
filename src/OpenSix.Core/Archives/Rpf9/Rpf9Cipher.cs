using System.Buffers.Binary;

namespace OpenSix.Core.Archives.Rpf9;

/// <summary>
/// One key schedule of the RPF9 table cipher: a 13-round T-table block cipher (16 input S-boxes and 16 T-tables shared
/// by every key, 60 round keys and 16 output S-boxes per key) used in CBC mode with a fixed IV. Ported from forge9's
/// <c>crypto.rs</c> by nineforge0 (MIT, see THIRD-PARTY-NOTICES.md). Only decryption is needed to read archives.
/// </summary>
internal sealed class Rpf9Cipher
{
    internal static ReadOnlySpan<byte> Iv => [0xC1, 0x7A, 0xAD, 0x4C, 0x53, 0xD6, 0x0E, 0xFA, 0xD6, 0x01, 0xD6, 0xAE, 0xBA, 0x5F, 0xC6, 0x0E];

    readonly byte[] inputSboxes;
    readonly uint[] tables;
    readonly uint[] roundKeys = new uint[60];
    readonly byte[] outputSboxes;

    /// <param name="sharedTables">The 20 KB table blob: 16 input S-boxes, then 16 T-tables of 256 little-endian words.</param>
    /// <param name="schedule">One 0x10F4-byte key: a 4-byte magic, 60 little-endian round keys, then 16 output S-boxes.</param>
    internal Rpf9Cipher(ReadOnlySpan<byte> sharedTables, ReadOnlySpan<byte> schedule)
    {
        if (sharedTables.Length != Rpf9Keys.TablesLength || schedule.Length != Rpf9Keys.ScheduleLength)
            throw new ArgumentException("Invalid RPF9 cipher data sizes.");
        inputSboxes = sharedTables[..0x1000].ToArray();
        tables = new uint[16 * 256];
        for (int i = 0; i < tables.Length; i++)
            tables[i] = BinaryPrimitives.ReadUInt32LittleEndian(sharedTables[(0x1000 + i * 4)..]);
        for (int i = 0; i < roundKeys.Length; i++)
            roundKeys[i] = BinaryPrimitives.ReadUInt32LittleEndian(schedule[(4 + i * 4)..]);
        outputSboxes = schedule[(4 + 0xF0)..].ToArray();
    }

    uint T(int table, uint value) => tables[(table << 8) | (int)(value & 0xFF)];

    uint InputWord(ReadOnlySpan<byte> input, int at) =>
        (uint)inputSboxes[(at << 8) | input[at]] << 24 | (uint)inputSboxes[((at + 1) << 8) | input[at + 1]] << 16 |
        (uint)inputSboxes[((at + 2) << 8) | input[at + 2]] << 8 | inputSboxes[((at + 3) << 8) | input[at + 3]];

    internal void DecryptBlock(ReadOnlySpan<byte> input, Span<byte> output)
    {
        var rk = roundKeys;
        uint w5 = InputWord(input, 0) ^ rk[0];
        uint w6 = InputWord(input, 4) ^ rk[1];
        uint w13 = InputWord(input, 8) ^ rk[2];
        uint w4 = InputWord(input, 12) ^ rk[3];

        int at = 5;
        uint w7, w9, w8, w10, b1, b2, b3;
        // Two rounds per pass; the 13th round ends half way through the last pass.
        for (int round = 0; ; round += 2)
        {
            w7 = T(10, w13 >> 8) ^ T(13, w4 >> 16) ^ T(0, w5 >> 24) ^ T(7, w6) ^ rk[at - 1];
            w9 = T(1, w5 >> 16) ^ T(14, w4 >> 8) ^ T(4, w6 >> 24) ^ T(11, w13) ^ rk[at];
            w8 = T(5, w6 >> 16) ^ T(2, w5 >> 8) ^ T(8, w13 >> 24) ^ T(15, w4) ^ rk[at + 1];
            w10 = T(9, w13 >> 16) ^ T(6, w6 >> 8) ^ T(12, w4 >> 24) ^ T(3, w5) ^ rk[at + 2];
            b1 = (w7 >> 16) & 0xFF;
            b2 = (w10 >> 8) & 0xFF;
            b3 = (w9 >> 16) & 0xFF;
            if (round == 12)
                break;
            w5 = T(10, w8 >> 8) ^ T(13, w10 >> 16) ^ T(0, w7 >> 24) ^ T(7, w9) ^ rk[at + 3];
            w6 = T(1, b1) ^ T(14, b2) ^ T(4, w9 >> 24) ^ T(11, w8) ^ rk[at + 4];
            w13 = T(2, w7 >> 8) ^ T(5, b3) ^ T(8, w8 >> 24) ^ T(15, w10) ^ rk[at + 5];
            w4 = T(6, w9 >> 8) ^ T(9, w8 >> 16) ^ T(12, w10 >> 24) ^ T(3, w7) ^ rk[at + 6];
            at += 8;
        }

        Span<uint> indexes =
        [
            w7 >> 24, (w10 >> 16) & 0xFF, (w8 >> 8) & 0xFF, w9 & 0xFF,
            w9 >> 24, b1, b2, w8 & 0xFF,
            w8 >> 24, b3, (w7 >> 8) & 0xFF, w10 & 0xFF,
            w10 >> 24, (w8 >> 16) & 0xFF, (w9 >> 8) & 0xFF, w7 & 0xFF,
        ];
        for (int i = 0; i < 16; i++)
            output[i] = outputSboxes[(i << 8) | (int)indexes[i]];
    }

    /// <summary>Decrypts whole 16-byte blocks in place; a trailing partial block is left as it is.</summary>
    internal void DecryptCbc(Span<byte> data) => DecryptCbc(data, Iv);

    // Tables at least this long are decrypted in parallel, in runs of this many bytes.
    const int ParallelRunLength = 64 * 1024;

    /// <summary>
    /// Decrypts as <see cref="DecryptCbc(Span{byte})"/> does. CBC decryption needs only each block's ciphertext and the
    /// one before it, so long tables (big archives list tens of thousands of entries) are decrypted in parallel runs.
    /// </summary>
    internal void DecryptCbc(byte[] data)
    {
        int runs = (data.Length / 16 * 16 + ParallelRunLength - 1) / ParallelRunLength;
        if (runs < 4)
        {
            DecryptCbc(data.AsSpan(), Iv);
            return;
        }
        // Each run chains from the ciphertext of the block before it, kept before any run decrypts in place.
        var chains = new byte[runs * 16];
        Iv.CopyTo(chains);
        for (int run = 1; run < runs; run++)
            data.AsSpan(run * ParallelRunLength - 16, 16).CopyTo(chains.AsSpan(run * 16));
        int whole = data.Length / 16 * 16;
        Parallel.For(0, runs, run =>
        {
            int start = run * ParallelRunLength;
            DecryptCbc(data.AsSpan(start, Math.Min(ParallelRunLength, whole - start)), chains.AsSpan(run * 16, 16));
        });
    }

    void DecryptCbc(Span<byte> data, ReadOnlySpan<byte> iv)
    {
        Span<byte> previous = stackalloc byte[16];
        Span<byte> cipher = stackalloc byte[16];
        iv.CopyTo(previous);
        for (int pos = 0; pos <= data.Length - 16; pos += 16)
        {
            var block = data.Slice(pos, 16);
            block.CopyTo(cipher);
            DecryptBlock(cipher, block);
            for (int i = 0; i < 16; i++)
                block[i] ^= previous[i];
            cipher.CopyTo(previous);
        }
    }
}
