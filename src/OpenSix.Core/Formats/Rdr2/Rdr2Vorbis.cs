using System.Buffers.Binary;
using NVorbis;
using NVorbis.Contracts;

namespace OpenSix.Core.Formats.Rdr2;

static class Rdr2Vorbis
{
    const int UnitSize = 2048;

    internal static short[] Decode(ReadOnlyMemory<byte> headers, IEnumerable<ReadOnlyMemory<byte>> blocks, int sampleRate, int sampleCount)
    {
        var packets = new List<ReadOnlyMemory<byte>>();
        foreach (byte kind in new byte[] { 1, 3, 5 })
        {
            int length = headers.Length >= 4 ? BinaryPrimitives.ReadInt32LittleEndian(headers.Span) : 0;
            if (length < 7 || length > headers.Length - 4)
                throw new InvalidDataException("An RDR2 AWC Vorbis header packet is truncated.");
            var header = headers.Slice(4, length);
            if (header.Span[0] != kind || !header.Span.Slice(1, 6).SequenceEqual("vorbis"u8))
                throw new InvalidDataException("An RDR2 AWC Vorbis header packet has an invalid type.");
            packets.Add(header);
            headers = headers[(4 + length)..];
        }

        foreach (var block in blocks)
        {
            var data = block;
            while (!data.IsEmpty)
            {
                int unitSize = Math.Min(UnitSize, data.Length);
                var unit = data[..unitSize];
                for (int offset = 0; offset <= unit.Length - 2;)
                {
                    int length = BinaryPrimitives.ReadUInt16LittleEndian(unit.Span[offset..]);
                    offset += 2;
                    if (length == 0 || length == ushort.MaxValue)
                        break;
                    if (length > unit.Length - offset)
                        throw new InvalidDataException("An RDR2 AWC Vorbis packet extends beyond its storage block.");
                    packets.Add(unit.Slice(offset, length));
                    offset += length;
                }
                data = data[unitSize..];
            }
        }
        if (packets.Count == 3)
            return [];

        try
        {
            using var decoder = new StreamDecoder(new PacketProvider(packets));
            if (decoder.Channels != 1 || decoder.SampleRate != sampleRate)
                throw new InvalidDataException("RDR2 AWC Vorbis metadata does not match its mono audio stream.");
            var samples = new List<short>();
            var buffer = new float[8192];
            int read;
            while ((read = decoder.Read(buffer, 0, Math.Min(buffer.Length, sampleCount - samples.Count))) > 0)
            {
                for (int i = 0; i < read; i++)
                    samples.Add((short)Math.Clamp(MathF.Floor(buffer[i] * 32768f + 0.5f), short.MinValue, short.MaxValue));
            }
            return samples.ToArray();
        }
        catch (Exception error) when (error is ArgumentException or IndexOutOfRangeException)
        {
            throw new InvalidDataException("The RDR2 AWC Vorbis stream could not be decoded.", error);
        }
    }

    sealed class Packet(ReadOnlyMemory<byte> data) : DataPacket
    {
        int offset;

        protected override int TotalBits => data.Length * 8;
        protected override int ReadNextByte() => offset < data.Length ? data.Span[offset++] : -1;

        public override void Reset()
        {
            offset = 0;
            base.Reset();
        }
    }

    sealed class PacketProvider(IReadOnlyList<ReadOnlyMemory<byte>> packets) : NVorbis.Contracts.IPacketProvider
    {
        int index;
        Packet? next;

        public bool CanSeek => false;
        public int StreamSerial => 0;

        public IPacket PeekNextPacket() => index < packets.Count
            ? next ??= new Packet(packets[index])
            : null!; // NVorbis 0.10 uses null to signal EOF in this unannotated interface.

        public IPacket GetNextPacket()
        {
            var packet = PeekNextPacket();
            if (packet != null)
            {
                index++;
                next = null;
            }
            return packet!;
        }

        public long SeekTo(long granulePos, int preRoll, GetPacketGranuleCount getPacketGranuleCount) => throw new NotSupportedException();
        public long GetGranuleCount() => throw new NotSupportedException();
    }
}
