using System.Buffers.Binary;
using System.Runtime.InteropServices;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gtav;

internal static class AwcWaveWriter
{
    static readonly string[][] Suffixes =
    [
        ["_LEFT", "_L", ".L"],
        ["_RIGHT", "_R", ".R"],
        ["_CENTER", "_CENTRE", ".C"],
        ["_LS", ".LS"],
        ["_RS", ".RS"],
    ];

    static readonly Guid PcmSubtype = new("00000001-0000-0010-8000-00aa00389b71");

    internal static string? ResolveTrackName(string fileName, uint trackId)
    {
        string stem = Path.GetFileNameWithoutExtension(fileName);
        if (GtaHash.AwcStreamId(stem) == trackId)
            return stem;
        foreach (string[] position in Suffixes)
            foreach (string suffix in position)
            {
                string candidate = stem + suffix;
                if (GtaHash.AwcStreamId(candidate) == trackId)
                    return candidate;
            }
        return null;
    }

    internal static IReadOnlyList<AwcTrack> ResolveChannelOrder(string fileName, IReadOnlyList<AwcTrack> tracks,
        Func<uint, string?>? resolveName = null)
    {
        var name = Path.GetFileNameWithoutExtension(fileName);
        int[] positions = tracks.Count == 4 ? [0, 1, 3, 4] : Enumerable.Range(0, tracks.Count).ToArray();
        var remaining = tracks.ToList();
        var ordered = new AwcTrack?[tracks.Count];
        for (int i = 0; i < positions.Length; i++)
        {
            string[] suffixes = Suffixes[positions[i]];
            var hashes = resolveName == null ? suffixes.Select(suffix => GtaHash.AwcStreamId(name + suffix)).ToHashSet() : null;
            int match = resolveName == null
                ? remaining.FindIndex(track => hashes!.Contains(track.Id))
                : remaining.FindIndex(track => resolveName(track.Id) is { } trackName &&
                    suffixes.Any(suffix => trackName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)));
            if (match >= 0)
            {
                ordered[i] = remaining[match];
                remaining.RemoveAt(match);
            }
        }
        int next = 0;
        for (int i = 0; i < ordered.Length; i++)
            ordered[i] ??= remaining[next++];
        return ordered.Select(track => track!).ToArray();
    }

    internal static void Write(Stream destination, int sampleRate, IReadOnlyList<short[]> channels, AwcPlaybackMode mode)
    {
        int[] allChannels = Enumerable.Range(0, channels.Count).ToArray();
        int[][] groups = mode switch
        {
            AwcPlaybackMode.Mono => [allChannels],
            AwcPlaybackMode.Stereo => channels.Count switch
            {
                2 => [[0], [1]],
                3 => [[0, 2], [1, 2]],
                4 => [[0, 2], [1, 3]],
                5 => [[0, 2, 3], [1, 2, 4]],
                6 => [allChannels, allChannels], // A source-order stream mix without assigned speakers.
                _ => throw new NotSupportedException("Stereo mixing supports two to six input channels."),
            },
            AwcPlaybackMode.Multichannel => Enumerable.Range(0, channels.Count).Select(i => new[] { i }).ToArray(),
            _ => throw new ArgumentOutOfRangeException(nameof(mode)),
        };
        int outputChannels = groups.Length;
        int frames = channels.Max(channel => channel.Length);
        int alignment = outputChannels * sizeof(short);
        long dataSize = (long)frames * alignment;
        bool extensible = outputChannels > 1;
        int formatSize = extensible ? 40 : 16;
        long riffSize = 20 + formatSize + dataSize;
        if (riffSize > uint.MaxValue)
            throw new InvalidDataException("The decoded AWC audio is too large for a WAV file.");

        using var writer = new BinaryWriter(destination, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write(0x46464952u); // RIFF
        writer.Write((uint)riffSize);
        writer.Write(0x45564157u); // WAVE
        writer.Write(0x20746D66u); // fmt
        writer.Write(formatSize);
        writer.Write(extensible ? (ushort)0xFFFE : (ushort)1);
        writer.Write((ushort)outputChannels);
        writer.Write(sampleRate);
        writer.Write(sampleRate * alignment);
        writer.Write((ushort)alignment);
        writer.Write((ushort)16);
        if (extensible)
        {
            writer.Write((ushort)22);
            writer.Write((ushort)16);
            writer.Write(outputChannels switch
            {
                2 => 0x003u, // front left, right
                3 => 0x007u, // front left, right, center
                4 => 0x603u, // front left, right, side left, right
                5 => 0x607u, // front left, right, center, side left, right
                6 => 0u, // Unassigned channels in AWC stream order.
                _ => throw new InvalidOperationException("No channel layout is available for this WAV."),
            });
            writer.Write(PcmSubtype.ToByteArray());
        }
        writer.Write(0x61746164u); // data
        writer.Write((uint)dataSize);

        if (BitConverter.IsLittleEndian && groups.All(group => group.Length == 1))
        {
            WriteInterleaved(writer, groups.Select(group => channels[group[0]]).ToArray(), frames);
            return;
        }

        var buffer = new byte[32 * 1024];
        int output = 0;
        for (int frame = 0; frame < frames; frame++)
            foreach (int[] group in groups)
            {
                int sum = 0;
                foreach (int index in group)
                {
                    var channel = channels[index];
                    if (frame < channel.Length)
                        sum += channel[frame];
                }
                BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(output), (short)(sum / group.Length));
                output += sizeof(short);
                if (output == buffer.Length)
                {
                    writer.Write(buffer);
                    output = 0;
                }
            }
        writer.Write(buffer.AsSpan(0, output));
    }

    /// <summary>
    /// The samples when each output channel is one input channel (a single track, or a stream's channels as they are):
    /// interleaved as they are, silent past a shorter channel's end. A single full-length channel is written in one piece.
    /// </summary>
    static void WriteInterleaved(BinaryWriter writer, short[][] sources, int frames)
    {
        if (sources is [var only] && only.Length == frames)
        {
            writer.Write(MemoryMarshal.AsBytes(only.AsSpan()));
            return;
        }
        int count = sources.Length;
        var block = new short[16 * 1024 * count];
        int blockFrames = block.Length / count;
        for (int start = 0; start < frames; start += blockFrames)
        {
            int length = Math.Min(blockFrames, frames - start);
            for (int channel = 0; channel < count; channel++)
            {
                var source = sources[channel];
                int available = Math.Clamp(source.Length - start, 0, length);
                for (int frame = 0; frame < available; frame++)
                    block[frame * count + channel] = source[start + frame];
                for (int frame = available; frame < length; frame++)
                    block[frame * count + channel] = 0;
            }
            writer.Write(MemoryMarshal.AsBytes(block.AsSpan(0, length * count)));
        }
    }
}
