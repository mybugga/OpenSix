namespace OpenSix.Core.Formats.Gtav;

public static partial class AwcOpenFormats
{
    static Wave ReadWave(string path)
    {
        byte[] file = File.ReadAllBytes(path);
        if (file.Length < 12 || Word(file, 0) != 0x46464952 || Word(file, 8) != 0x45564157)
            throw new InvalidDataException($"'{Path.GetFileName(path)}' is missing a RIFF/WAVE header.");
        uint riffLength = Word(file, 4);
        if (riffLength < 4 || riffLength > file.Length - 8)
            throw new InvalidDataException("The OAC WAV has a truncated RIFF body.");

        int end = (int)riffLength + 8;
        uint rate = 0;
        ReadOnlyMemory<byte> samples = default;
        int cursor = 12;
        while (cursor <= end - 8)
        {
            uint type = Word(file, cursor);
            uint length = Word(file, cursor + 4);
            int start = cursor + 8;
            if (length > end - start || length + (length & 1) > end - start)
                throw new InvalidDataException("A WAV chunk extends beyond its RIFF body.");
            var block = file.AsMemory(start, (int)length);
            if (type == 0x20746D66)
            {
                var format = block.Span;
                if (rate != 0 || format.Length < 16 || Half(format, 0) != 1 || Half(format, 2) != 1 ||
                    Half(format, 12) != 2 || Half(format, 14) != 16)
                    throw new NotSupportedException("OAC requires a mono 16-bit PCM WAV with one format chunk.");
                rate = Word(format, 4);
                if (rate is 0 or > ushort.MaxValue || Word(format, 8) != rate * 2)
                    throw new InvalidDataException("The WAV sampling rate is invalid for the AWC wave header.");
            }
            else if (type == 0x61746164)
            {
                if (!samples.IsEmpty || block.IsEmpty || (block.Length & 1) != 0)
                    throw new InvalidDataException("The WAV must contain one nonempty PCM buffer with complete samples.");
                samples = block;
            }
            cursor = start + (int)(length + (length & 1));
        }
        if (cursor != end || rate == 0 || samples.IsEmpty)
            throw new InvalidDataException("The WAV does not contain complete PCM format and audio chunks.");
        return new Wave((ushort)rate, samples);
    }

    static void WriteWave(Stream output, Wave wave)
    {
        using var writer = new BinaryWriter(output, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write(0x46464952u);
        writer.Write(36 + wave.Samples.Length);
        writer.Write(0x45564157u);
        writer.Write(0x20746D66u);
        writer.Write(16);
        writer.Write((ushort)1);
        writer.Write((ushort)1);
        writer.Write((uint)wave.Rate);
        writer.Write(2u * wave.Rate);
        writer.Write((ushort)2);
        writer.Write((ushort)16);
        writer.Write(0x61746164u);
        writer.Write(wave.Samples.Length);
        writer.Write(wave.Samples.Span);
    }
}
