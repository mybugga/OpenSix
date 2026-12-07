namespace OpenSix.Core.Archives.Rpf9;

/// <summary>
/// Reads a raw DEFLATE stream into what it was made of (literals, matches and where its blocks start) and codes data
/// again with those matches. The game's compressor finds better matches than .NET's zlib, so data that changed only in
/// places codes, with the original's matches wherever they still hold and fresh ones where they do not, to close to the
/// original's size, where compressing it afresh with .NET would not.
/// </summary>
internal static class Rpf9Deflate
{
    /// <summary>One literal (<see cref="Distance"/> 0, <see cref="Length"/> 1) or match, at <see cref="Position"/> in the output.</summary>
    internal readonly record struct Token(int Position, int Length, int Distance);

    /// <summary>
    /// A stream (<see cref="Source"/>), its output, its literals and matches in order, and for each of its blocks the
    /// output position and the bit of the stream it starts at.
    /// </summary>
    internal sealed record Parsed(byte[] Source, byte[] Output, IReadOnlyList<Token> Tokens, IReadOnlyList<int> BlockStarts, IReadOnlyList<long> BlockBits);

    /// <summary>Deflate blocks, none final, <see cref="Bits"/> long (the last of <see cref="Bytes"/> filled only as far as that goes).</summary>
    internal sealed record Coded(byte[] Bytes, long Bits);

    static readonly int[] LengthBase = [3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258];
    static readonly int[] LengthExtra = [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0];
    static readonly int[] DistanceBase = [1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577];
    static readonly int[] DistanceExtra = [0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13];
    static readonly int[] CodeLengthOrder = [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];

    /// <summary>Reads a raw DEFLATE stream up to its final block; null when it is not one.</summary>
    internal static Parsed? Parse(ReadOnlySpan<byte> deflate)
    {
        byte[] source = deflate.ToArray();
        var bits = new BitReader(source);
        var output = new List<byte>();
        var tokens = new List<Token>();
        var blocks = new List<int>();
        var blockBits = new List<long>();
        try
        {
            bool final;
            do
            {
                blocks.Add(output.Count);
                blockBits.Add(bits.Position);
                final = bits.Read(1) == 1;
                int type = bits.Read(2);
                if (type == 0)
                {
                    bits.Align();
                    int count = bits.Read(16);
                    if ((bits.Read(16) ^ 0xFFFF) != count)
                        return null;
                    for (int i = 0; i < count; i++)
                    {
                        tokens.Add(new Token(output.Count, 1, 0));
                        output.Add((byte)bits.Read(8));
                    }
                    continue;
                }
                if (type == 3)
                    return null;
                var (literals, distances) = type == 1 ? FixedCodes() : bits.ReadCodes();
                while (true)
                {
                    int symbol = bits.Decode(literals);
                    if (symbol < 0 || symbol > 285)
                        return null;
                    if (symbol == 256)
                        break;
                    if (symbol < 256)
                    {
                        tokens.Add(new Token(output.Count, 1, 0));
                        output.Add((byte)symbol);
                        continue;
                    }
                    int length = LengthBase[symbol - 257] + bits.Read(LengthExtra[symbol - 257]);
                    int code = bits.Decode(distances);
                    if (code is < 0 or >= 30)
                        return null;
                    int distance = DistanceBase[code] + bits.Read(DistanceExtra[code]);
                    if (distance > output.Count)
                        return null;
                    tokens.Add(new Token(output.Count, length, distance));
                    for (int i = 0; i < length; i++)
                        output.Add(output[^distance]);
                }
            }
            while (!final);
        }
        catch (IndexOutOfRangeException)
        {
            return null;
        }
        return new Parsed(source, [.. output], tokens, blocks, blockBits);
    }

    /// <summary>
    /// <paramref name="data"/> (as long as the original's output) as non-final deflate blocks: the original's own bits for
    /// its leading blocks whose output is unchanged, then dynamic-Huffman blocks with the original's matches where they
    /// still copy the right bytes (cut short where they stop doing so) and the longest match found otherwise, or a parse
    /// for the fewest bits, whichever codes smaller; split into blocks where that codes smallest (starting from the
    /// original's blocks).
    /// </summary>
    internal static Coded Recode(Parsed original, byte[] data)
    {
        if (original.Output.Length != data.Length)
            throw new ArgumentException("The data must be as long as the original stream's output.", nameof(data));
        var matcher = new Matcher(data);
        var seed = Retokenize(original, data, matcher);

        // The leading blocks that give the same output, kept bit for bit (a final one only when everything is the same).
        int kept = 0;
        while (kept + 1 < original.BlockStarts.Count && data.AsSpan(original.BlockStarts[kept], original.BlockStarts[kept + 1] - original.BlockStarts[kept])
                   .SequenceEqual(original.Output.AsSpan(original.BlockStarts[kept], original.BlockStarts[kept + 1] - original.BlockStarts[kept])))
            kept++;

        // The original's matches as they hold, and a parse for the fewest bits (after the kept blocks, and of everything).
        var hints = original.Tokens.Where(token => token.Distance > 0).ToDictionary(token => token.Position, token => token.Distance);
        Coded best = Encode(original, data, seed, kept);
        foreach (int keep in kept > 0 ? new[] { kept, 0 } : [0])
        {
            int start = original.BlockStarts[keep];
            var parsed = OptimalParse(data, start, seed, hints, matcher);
            var coded = Encode(original, data, [.. seed.TakeWhile(token => token.Position < start), .. parsed], keep);
            if (coded.Bits < best.Bits)
                best = coded;
        }
        return best;
    }

    // The tokens from the start of block `kept` on, after the original's bits for the blocks before it, in the original's
    // blocks merged and split while that saves bits.
    static Coded Encode(Parsed original, byte[] data, List<Token> tokens, int kept)
    {
        var writer = new BitWriter(original.Source, original.BlockBits[kept]);
        int first = tokens.FindIndex(token => token.Position >= original.BlockStarts[kept]);
        if (first < 0)
            return new Coded(writer.ToArray(), writer.BitCount);
        var bounds = new List<int> { first };
        foreach (int start in original.BlockStarts.Skip(kept + 1))
        {
            int at = tokens.FindIndex(bounds[^1], token => token.Position >= start);
            if (at > bounds[^1])
                bounds.Add(at);
        }
        bounds.Add(tokens.Count);
        var costs = new Dictionary<(int, int), long>();
        long Cost(int from, int to)
        {
            if (!costs.TryGetValue((from, to), out long bits))
            {
                var counter = new BitWriter();
                WriteBlock(counter, data, tokens, from, to);
                costs[(from, to)] = bits = counter.BitCount;
            }
            return bits;
        }
        for (bool changed = true; changed;)
        {
            changed = false;
            for (int i = 1; i + 1 < bounds.Count && !changed; i++)
                if (Cost(bounds[i - 1], bounds[i + 1]) < Cost(bounds[i - 1], bounds[i]) + Cost(bounds[i], bounds[i + 1]))
                {
                    bounds.RemoveAt(i);
                    changed = true;
                }
            for (int i = 0; i + 1 < bounds.Count && !changed && bounds.Count < 64; i++)
            {
                int from = bounds[i], to = bounds[i + 1];
                if (to - from < 64)
                    continue;
                long best = Cost(from, to);
                int split = -1;
                for (int part = 1; part < 8; part++)
                {
                    int at = from + (to - from) * part / 8;
                    long cost = Cost(from, at) + Cost(at, to);
                    if (cost < best)
                        (best, split) = (cost, at);
                }
                if (split > 0)
                {
                    bounds.Insert(i + 1, split);
                    changed = true;
                }
            }
        }
        for (int i = 0; i + 1 < bounds.Count; i++)
            WriteBlock(writer, data, tokens, bounds[i], bounds[i + 1]);
        return new Coded(writer.ToArray(), writer.BitCount);
    }

    // The parse of data[start..] that costs the fewest bits under the symbol costs of a parse (the cheapest path through
    // the positions, each step a literal or a match of any length up to the longest found), the costs taken again from
    // the result a few times over (as zopfli does).
    static List<Token> OptimalParse(byte[] data, int start, List<Token> model, Dictionary<int, int> hints, Matcher matcher)
    {
        int count = data.Length - start;
        // The smallest distance for each match length at each position: (longest length, distance) steps.
        var matches = new (int Length, int Distance)[count][];
        var found = new List<(int Length, int Distance)>();
        for (int i = 0; i < count; i++)
        {
            matcher.Matches(start + i, found, hints.GetValueOrDefault(start + i));
            matches[i] = [.. found];
        }
        var tokens = model;
        for (int round = 0; round < 4; round++)
        {
            var (literalCost, distanceCost) = SymbolCosts(data, tokens);
            var cost = new float[count + 1];
            var step = new int[count + 1];
            var stepDistance = new int[count + 1];
            Array.Fill(cost, float.MaxValue);
            cost[0] = 0;
            for (int i = 0; i < count; i++)
            {
                float here = cost[i];
                float literal = here + literalCost[data[start + i]];
                if (literal < cost[i + 1])
                    (cost[i + 1], step[i + 1], stepDistance[i + 1]) = (literal, 1, 0);
                int shortest = 3;
                foreach (var (longest, distance) in matches[i])
                {
                    int distanceCode = DistanceCode(distance);
                    float distanceBits = distanceCost[distanceCode] + DistanceExtra[distanceCode];
                    for (int length = shortest; length <= longest; length++)
                    {
                        int code = LengthCode(length);
                        float match = here + literalCost[257 + code] + LengthExtra[code] + distanceBits;
                        if (match < cost[i + length])
                            (cost[i + length], step[i + length], stepDistance[i + length]) = (match, length, distance);
                    }
                    shortest = longest + 1;
                }
            }
            var parsed = new List<Token>();
            for (int at = count; at > 0; at -= step[at])
                parsed.Add(new Token(start + at - step[at], step[at], stepDistance[at]));
            parsed.Reverse();
            tokens = parsed;
        }
        return tokens;
    }

    // Each literal/length and distance symbol's cost in bits, from how often a parse uses it (entropy; unused symbols
    // as though used half a time).
    static (float[] Literals, float[] Distances) SymbolCosts(byte[] data, List<Token> tokens)
    {
        var literals = new float[286];
        var distances = new float[30];
        foreach (var token in tokens)
        {
            if (token.Distance == 0)
                literals[data[token.Position]]++;
            else
            {
                literals[257 + LengthCode(token.Length)]++;
                distances[DistanceCode(token.Distance)]++;
            }
        }
        literals[256]++;
        static float[] Bits(float[] counts)
        {
            float total = counts.Sum();
            return [.. counts.Select(count => MathF.Log2(total / Math.Max(count, 0.5f)))];
        }
        return (Bits(literals), Bits(distances));
    }

    static List<Token> Retokenize(Parsed original, byte[] data, Matcher matcher)
    {
        var tokens = new List<Token>(original.Tokens.Count);
        int at = 0;
        foreach (var token in original.Tokens)
        {
            int end = token.Position + token.Length;
            if (end <= at)
                continue;
            if (token.Distance == 0)
            {
                tokens.Add(new Token(at, 1, 0));
                at = end;
                continue;
            }
            int stop = at;
            while (stop < end && data[stop] == data[stop - token.Distance])
                stop++;
            if (stop - at >= 3)
            {
                tokens.Add(new Token(at, stop - at, token.Distance));
                at = stop;
            }
            while (at < end)
            {
                var (length, distance) = matcher.Longest(at);
                tokens.Add(length >= 3 ? new Token(at, length, distance) : new Token(at, 1, 0));
                at += length >= 3 ? length : 1;
            }
        }
        return tokens;
    }

    static void WriteBlock(BitWriter writer, byte[] data, List<Token> tokens, int first, int end)
    {
        var literalCounts = new int[286];
        var distanceCounts = new int[30];
        for (int i = first; i < end; i++)
        {
            var token = tokens[i];
            if (token.Distance == 0)
                literalCounts[data[token.Position]]++;
            else
            {
                literalCounts[257 + LengthCode(token.Length)]++;
                distanceCounts[DistanceCode(token.Distance)]++;
            }
        }
        literalCounts[256] = 1;
        // At least two codes in each tree, so both are complete (some readers refuse a code of one symbol); a block has
        // a token besides its end, so the literal tree has two already.
        for (int i = 0; distanceCounts.Count(count => count > 0) < 2; i++)
            distanceCounts[i] |= 1;
        var literalLengths = HuffmanLengths(literalCounts, 15);
        var distanceLengths = HuffmanLengths(distanceCounts, 15);
        int literalCount = 257 + literalLengths.AsSpan(257).LastIndexOfAnyExcept(0) + 1;
        int distanceCount = Math.Max(1, distanceLengths.AsSpan().LastIndexOfAnyExcept(0) + 1);

        // The code lengths, run-length coded (16 repeats the last length 3-6 times, 17 and 18 give 3-10 and 11-138 zeros).
        int[] lengths = [.. literalLengths.AsSpan(0, literalCount), .. distanceLengths.AsSpan(0, distanceCount)];
        var runs = new List<(int Symbol, int Extra)>();
        for (int i = 0; i < lengths.Length;)
        {
            int value = lengths[i], count = 1;
            while (i + count < lengths.Length && lengths[i + count] == value)
                count++;
            i += count;
            if (value == 0)
            {
                while (count >= 11)
                {
                    int run = Math.Min(count, 138);
                    runs.Add((18, run - 11));
                    count -= run;
                }
                if (count >= 3)
                {
                    runs.Add((17, count - 3));
                    count = 0;
                }
            }
            else
            {
                runs.Add((value, 0));
                count--;
                while (count >= 3)
                {
                    int run = Math.Min(count, 6);
                    runs.Add((16, run - 3));
                    count -= run;
                }
            }
            for (; count > 0; count--)
                runs.Add((value, 0));
        }
        var lengthCounts = new int[19];
        foreach (var (symbol, _) in runs)
            lengthCounts[symbol]++;
        if (lengthCounts.Count(count => count > 0) < 2)
            lengthCounts[lengthCounts[0] > 0 ? 1 : 0] |= 1;
        var lengthLengths = HuffmanLengths(lengthCounts, 7);
        int codeLengthCount = 19;
        while (codeLengthCount > 4 && lengthLengths[CodeLengthOrder[codeLengthCount - 1]] == 0)
            codeLengthCount--;

        writer.Write(0, 1); // not final
        writer.Write(2, 2); // dynamic Huffman
        writer.Write((uint)(literalCount - 257), 5);
        writer.Write((uint)(distanceCount - 1), 5);
        writer.Write((uint)(codeLengthCount - 4), 4);
        for (int i = 0; i < codeLengthCount; i++)
            writer.Write((uint)lengthLengths[CodeLengthOrder[i]], 3);
        var lengthCodes = CanonicalCodes(lengthLengths);
        foreach (var (symbol, extra) in runs)
        {
            writer.WriteCode(lengthCodes[symbol], lengthLengths[symbol]);
            if (symbol >= 16)
                writer.Write((uint)extra, symbol == 16 ? 2 : symbol == 17 ? 3 : 7);
        }

        var literalCodes = CanonicalCodes(literalLengths);
        var distanceCodes = CanonicalCodes(distanceLengths);
        for (int i = first; i < end; i++)
        {
            var token = tokens[i];
            if (token.Distance == 0)
            {
                int literal = data[token.Position];
                writer.WriteCode(literalCodes[literal], literalLengths[literal]);
                continue;
            }
            int lengthCode = LengthCode(token.Length), distanceCode = DistanceCode(token.Distance);
            writer.WriteCode(literalCodes[257 + lengthCode], literalLengths[257 + lengthCode]);
            writer.Write((uint)(token.Length - LengthBase[lengthCode]), LengthExtra[lengthCode]);
            writer.WriteCode(distanceCodes[distanceCode], distanceLengths[distanceCode]);
            writer.Write((uint)(token.Distance - DistanceBase[distanceCode]), DistanceExtra[distanceCode]);
        }
        writer.WriteCode(literalCodes[256], literalLengths[256]);
    }

    static int LengthCode(int length)
    {
        int code = LengthBase.Length - 1;
        while (LengthBase[code] > length)
            code--;
        return code;
    }

    static int DistanceCode(int distance)
    {
        int code = DistanceBase.Length - 1;
        while (DistanceBase[code] > distance)
            code--;
        return code;
    }

    // Huffman code lengths for the counts, none longer than `limit` (the counts halved until the tree is shallow enough).
    static int[] HuffmanLengths(int[] counts, int limit)
    {
        var weights = counts.Select(count => (long)count).ToArray();
        while (true)
        {
            var lengths = new int[counts.Length];
            var used = Enumerable.Range(0, counts.Length).Where(i => weights[i] > 0).ToList();
            if (used.Count == 1)
            {
                lengths[used[0]] = 1;
                return lengths;
            }
            var parents = new List<int>();
            var queue = new PriorityQueue<int, (long Weight, int Order)>();
            var nodeWeights = new List<long>();
            foreach (int symbol in used)
            {
                queue.Enqueue(nodeWeights.Count, (weights[symbol], nodeWeights.Count));
                nodeWeights.Add(weights[symbol]);
                parents.Add(-1);
            }
            while (queue.Count > 1)
            {
                int a = queue.Dequeue(), b = queue.Dequeue();
                int node = nodeWeights.Count;
                nodeWeights.Add(nodeWeights[a] + nodeWeights[b]);
                parents.Add(-1);
                parents[a] = parents[b] = node;
                queue.Enqueue(node, (nodeWeights[node], node));
            }
            int deepest = 0;
            for (int i = 0; i < used.Count; i++)
            {
                int depth = 0;
                for (int node = i; parents[node] >= 0; node = parents[node])
                    depth++;
                lengths[used[i]] = depth;
                deepest = Math.Max(deepest, depth);
            }
            if (deepest <= limit)
                return lengths;
            for (int i = 0; i < weights.Length; i++)
                if (weights[i] > 0)
                    weights[i] = (weights[i] + 1) / 2;
        }
    }

    static int[] CanonicalCodes(int[] lengths)
    {
        var counts = new int[16];
        foreach (int length in lengths)
            counts[length]++;
        counts[0] = 0;
        var next = new int[16];
        for (int length = 1, code = 0; length < 16; length++)
        {
            code = (code + counts[length - 1]) << 1;
            next[length] = code;
        }
        var codes = new int[lengths.Length];
        for (int symbol = 0; symbol < lengths.Length; symbol++)
            if (lengths[symbol] != 0)
                codes[symbol] = next[lengths[symbol]]++;
        return codes;
    }

    static (Huffman Literals, Huffman Distances) FixedCodes()
    {
        var lengths = new int[288];
        Array.Fill(lengths, 8, 0, 144);
        Array.Fill(lengths, 9, 144, 112);
        Array.Fill(lengths, 7, 256, 24);
        Array.Fill(lengths, 8, 280, 8);
        var distances = new int[30];
        Array.Fill(distances, 5);
        return (new Huffman(lengths), new Huffman(distances));
    }

    // The longest earlier match for a position (3-byte hash chains over the whole data, 32 KB back).
    sealed class Matcher
    {
        const int MaxChain = 4096;
        readonly byte[] data;
        readonly int[] previous;

        public Matcher(byte[] data)
        {
            this.data = data;
            previous = new int[data.Length];
            var heads = new int[1 << 16];
            Array.Fill(heads, -1);
            for (int i = 0; i < data.Length; i++)
            {
                if (i + 2 >= data.Length)
                {
                    previous[i] = -1;
                    continue;
                }
                int hash = Hash(i);
                previous[i] = heads[hash];
                heads[hash] = i;
            }
        }

        int Hash(int at) => ((data[at] << 8) ^ (data[at + 1] << 4) ^ data[at + 2]) & 0xFFFF;

        public (int Length, int Distance) Longest(int at)
        {
            int best = 0, bestDistance = 0, limit = Math.Min(258, data.Length - at);
            if (limit < 3)
                return (0, 0);
            int steps = 0;
            for (int candidate = previous[at]; candidate >= 0 && at - candidate <= 32768 && steps < MaxChain; candidate = previous[candidate], steps++)
            {
                if (data[candidate + best] != data[at + best])
                    continue;
                int length = 0;
                while (length < limit && data[candidate + length] == data[at + length])
                    length++;
                if (length > best)
                {
                    best = length;
                    bestDistance = at - candidate;
                    if (length == limit)
                        break;
                }
            }
            return best >= 3 ? (best, bestDistance) : (0, 0);
        }

        // The matches at a position as steps (each the longest length that the smallest distance so far reaches), nearest
        // first, with `hint` (a distance to try as well, 0 for none) last.
        public void Matches(int at, List<(int Length, int Distance)> found, int hint)
        {
            found.Clear();
            int best = 2, limit = Math.Min(258, data.Length - at);
            if (limit < 3)
                return;
            int steps = 0;
            for (int candidate = previous[at]; candidate >= 0 && at - candidate <= 32768 && steps < MaxChain && best < limit;
                 candidate = previous[candidate], steps++)
                Try(at - candidate);
            if (hint > 0 && hint <= at && hint <= 32768 && best < limit)
                Try(hint);

            void Try(int distance)
            {
                if (data[at - distance + best] != data[at + best])
                    return;
                int length = 0;
                while (length < limit && data[at - distance + length] == data[at + length])
                    length++;
                if (length > best)
                {
                    best = length;
                    found.Add((length, distance));
                }
            }
        }
    }

    // A canonical Huffman code as counts per length and symbols in code order (as zlib's puff decodes them).
    sealed class Huffman
    {
        public readonly int[] Counts = new int[16];
        public readonly int[] Symbols;

        public Huffman(ReadOnlySpan<int> lengths)
        {
            Symbols = new int[lengths.Length];
            foreach (int length in lengths)
                Counts[length]++;
            var offsets = new int[16];
            for (int length = 1; length < 15; length++)
                offsets[length + 1] = offsets[length] + Counts[length];
            for (int symbol = 0; symbol < lengths.Length; symbol++)
                if (lengths[symbol] != 0)
                    Symbols[offsets[lengths[symbol]]++] = symbol;
        }
    }

    sealed class BitReader(byte[] data)
    {
        long position;

        public long Position => position;

        public int Read(int count)
        {
            int value = 0;
            for (int i = 0; i < count; i++, position++)
                value |= ((data[position >> 3] >> (int)(position & 7)) & 1) << i;
            return value;
        }

        public void Align() => position = (position + 7) & ~7L;

        public int Decode(Huffman code)
        {
            int value = 0, first = 0, index = 0;
            for (int length = 1; length <= 15; length++)
            {
                value |= Read(1);
                int count = code.Counts[length];
                if (value - count < first)
                    return code.Symbols[index + value - first];
                index += count;
                first = (first + count) << 1;
                value <<= 1;
            }
            return -1;
        }

        public (Huffman Literals, Huffman Distances) ReadCodes()
        {
            int literalCount = Read(5) + 257, distanceCount = Read(5) + 1, lengthCount = Read(4) + 4;
            var codeLengths = new int[19];
            for (int i = 0; i < lengthCount; i++)
                codeLengths[CodeLengthOrder[i]] = Read(3);
            var lengthCode = new Huffman(codeLengths);
            var lengths = new int[literalCount + distanceCount];
            for (int i = 0; i < lengths.Length;)
            {
                int symbol = Decode(lengthCode);
                if (symbol < 0)
                    throw new IndexOutOfRangeException();
                if (symbol < 16)
                {
                    lengths[i++] = symbol;
                    continue;
                }
                int repeat, value = 0;
                if (symbol == 16)
                {
                    if (i == 0)
                        throw new IndexOutOfRangeException();
                    value = lengths[i - 1];
                    repeat = 3 + Read(2);
                }
                else
                    repeat = symbol == 17 ? 3 + Read(3) : 11 + Read(7);
                if (i + repeat > lengths.Length)
                    throw new IndexOutOfRangeException();
                while (repeat-- > 0)
                    lengths[i++] = value;
            }
            return (new Huffman(lengths.AsSpan(0, literalCount)), new Huffman(lengths.AsSpan(literalCount)));
        }
    }

    sealed class BitWriter
    {
        readonly List<byte> bytes = [];
        ulong buffer;
        int count;

        public BitWriter()
        {
        }

        // Starts with the first `bits` bits of `source`.
        public BitWriter(byte[] source, long bits)
        {
            bytes.AddRange(source.AsSpan(0, (int)(bits / 8)));
            if (bits % 8 != 0)
                Write((uint)(source[bits / 8] & ((1 << (int)(bits % 8)) - 1)), (int)(bits % 8));
        }

        public long BitCount => bytes.Count * 8L + count;

        public void Write(uint value, int bits)
        {
            buffer |= (ulong)value << count;
            count += bits;
            while (count >= 8)
            {
                bytes.Add((byte)buffer);
                buffer >>= 8;
                count -= 8;
            }
        }

        // Huffman codes go most significant bit first.
        public void WriteCode(int code, int length)
        {
            int reversed = 0;
            for (int i = 0; i < length; i++)
                reversed |= ((code >> i) & 1) << (length - 1 - i);
            Write((uint)reversed, length);
        }

        public void Align()
        {
            if (count > 0)
                Write(0, 8 - count);
        }

        // The bytes written, the last one partly when the bits do not fill it.
        public byte[] ToArray() => count > 0 ? [.. bytes, (byte)buffer] : [.. bytes];
    }
}
