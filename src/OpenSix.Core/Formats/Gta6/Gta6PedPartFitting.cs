using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Converting a part to fit the slot of the entry it replaces: the same page flags (so the archive's table and trailer
/// stay as they are) and a compressed size no larger than the slot. What does not fit is reduced: the mesh simplified,
/// the texture made smaller.
/// </summary>
public static partial class Gta6PedPartConverter
{
    // Cheapest reductions first, mesh and texture in turn: (mesh cell size index, largest texture side).
    static readonly float[] MeshCells = [0, 0.004f, 0.01f, 0.018f, 0.028f, 0.04f, 0.055f, 0.075f, 0.1f];
    static readonly (int Mesh, int Texture)[] Ladder =
    [
        (0, 1024), (0, 512), (1, 512), (1, 256), (2, 256), (2, 128), (3, 128), (3, 64), (4, 64), (5, 64), (5, 32), (6, 32), (7, 32), (8, 16),
    ];

    /// <summary>
    /// Converts a part (see <see cref="Convert"/>) into exactly the sections the page flags <paramref name="sections"/> give
    /// and so that each of its memory chunks compresses into the replaced entry's stream for it (<paramref name="streams"/>,
    /// from <see cref="Rpf9Archive.ResourceStreams"/>): the game reads each stream where, and as long as, its own records
    /// say, so the replacement must fit them exactly (<see cref="Rpf9Archive.EditInPlace"/>). Simplifies the mesh (lower
    /// levels of detail more) and shrinks <see cref="Gta6PedPartOptions.Diffuse"/> step by step until it does; the notes
    /// say what had to give.
    /// </summary>
    public static Gta6PedPartConversion ConvertToFit(byte[] templateData, ulong templateFlags, uint templateKind, Drawable source,
        Skeleton sourceSkeleton, Gta6Skeleton body, Gta6PedPartOptions options, ulong sections, IReadOnlyList<Rpf9Stream> streams)
    {
        long storedLimit = streams.Sum(stream => stream.Length);
        var diffuse = options.Diffuse;
        var textures = new Dictionary<int, Texture?>();
        string? lastFailure = null;
        foreach (var (mesh, side) in Ladder)
        {
            if (diffuse == null && side != Ladder[0].Texture && Ladder.Any(step => step.Mesh == mesh && step.Texture > side))
                continue;
            if (!textures.TryGetValue(side, out var texture))
                textures[side] = texture = diffuse == null ? null : ScaleTexture(diffuse, side);
            // Lower levels of detail take a coarser mesh.
            var cells = Enumerable.Range(0, 4).Select(lod => MeshCells[Math.Min(MeshCells.Length - 1, mesh + 4 * lod)]).ToArray();
            // At each step, the template's bone tables kept as they are (less to compress) before the next step's mesh;
            // last, without the replaced part's weights (whose bones may be more than the template's table can take).
            Gta6PedPartConversion? converted = null;
            foreach (var (keepBones, transfer) in new[] { (false, true), (true, true), (false, false), (true, false) })
            {
                try
                {
                    converted = Convert(templateData, templateFlags, templateKind, source, sourceSkeleton, body,
                        WithFit(options, texture, sections, cells, keepBones, transfer));
                }
                catch (Gta6PartDoesNotFitException error)
                {
                    // A system section the bone table overflows may fit with the template's own table.
                    lastFailure = error.Message;
                    converted = null;
                    continue;
                }
                if (Rpf9Archive.FitsStreams(converted.Data, streams))
                    break;
                lastFailure = $"a chunk does not compress into its stream ({string.Join(", ", streams.Select(stream => stream.Length.ToString("N0")))} bytes)";
                converted = null;
            }
            if (converted == null)
                continue;
            long stored = Rpf9Archive.ResourceChain(Rpf9Replacement.FromResource(converted.Data, converted.ResourceFlags, converted.Kind), sections).LongLength;
            var notes = converted.Notes.ToList();
            if (diffuse != null && texture != null && (texture.Width != diffuse.Width || texture.Height != diffuse.Height || texture.Levels != diffuse.Levels))
                notes.Add($"Texture reduced to fit: {diffuse.Width}x{diffuse.Height} ({diffuse.Levels} mips) to {texture.Width}x{texture.Height} ({texture.Levels} mips).");
            notes.Add($"Fits the slot: each of its {streams.Count} chunks compresses into the original stream ({stored:N0} bytes compressed, " +
                $"streams {storedLimit:N0}), filled to their exact lengths; sections as the replaced entry's (0x{sections:X}).");
            return converted with { Notes = notes };
        }
        throw new Gta6PartDoesNotFitException($"The part does not fit the slot even reduced as far as it goes ({lastFailure}).");
    }

    static Gta6PedPartOptions WithFit(Gta6PedPartOptions options, Texture? diffuse, ulong sections, float[] cells, bool keepBones,
        bool transferWeights) => new()
    {
        Retarget = options.Retarget,
        IncludeGeometry = options.IncludeGeometry,
        KeepToTemplateRegion = options.KeepToTemplateRegion,
        FitOverTemplate = options.FitOverTemplate,
        BodySurfaces = options.BodySurfaces,
        Replaced = options.Replaced,
        Name = options.Name,
        Diffuse = diffuse,
        Sections = sections,
        Simplify = cells,
        KeepTemplateBones = options.KeepTemplateBones || keepBones,
        TransferWeights = options.TransferWeights && transferWeights,
    };

    // Lays the graphics out in the memory chunks of a section of exactly `size` bytes (its largest multiple of 64 KB, then
    // the rest): textures first on 4 KB boundaries, then buffers largest first on 16-byte ones, each in the first chunk
    // with room; nothing crosses from one chunk into the next.
    static void PackGraphics(List<byte> output, List<(byte[] Bytes, Action<long> Placed)> pixels, List<(byte[] Bytes, Action<long> Placed)> buffers,
        long size)
    {
        var chunks = Rpf9Archive.ResourceChunks(size);
        var starts = new long[chunks.Count];
        var used = new long[chunks.Count];
        for (int c = 1; c < chunks.Count; c++)
            starts[c] = starts[c - 1] + chunks[c - 1];
        var data = new byte[size];
        foreach (var (bytes, placed, alignment) in pixels.Select(item => (item.Bytes, item.Placed, 0x1000L))
                     .Concat(buffers.OrderByDescending(item => item.Bytes.Length).Select(item => (item.Bytes, item.Placed, 16L))))
        {
            bool done = false;
            for (int c = 0; c < chunks.Count && !done; c++)
            {
                long at = (starts[c] + used[c] + alignment - 1) / alignment * alignment;
                if (at + bytes.Length > starts[c] + chunks[c])
                    continue;
                bytes.CopyTo(data, at);
                placed(at);
                used[c] = at + bytes.Length - starts[c];
                done = true;
            }
            if (!done)
                throw new Gta6PartDoesNotFitException($"The graphics ({buffers.Sum(item => item.Bytes.Length) + pixels.Sum(item => item.Bytes.Length):N0} bytes) " +
                    $"do not fit the slot's graphics section ({size:N0} bytes).");
        }
        output.AddRange(data);
    }

    // Simplifies a mesh by merging the vertices that share a cell of the given size, a cell of texture space (so texture
    // seams stay) and the main direction of their normal (so the two sides of a thin part stay apart). A merged vertex
    // takes the average place, normal and texture coordinates and the summed skin weights; triangles that collapse go.
    static SourceMesh Cluster(SourceMesh mesh, float cell)
    {
        float uvCell = cell * 2;
        var result = new SourceMesh();
        var clusterOf = new Dictionary<(int, int, int, int, int, int), int>();
        var map = new int[mesh.Positions.Count];
        var counts = new List<int>();
        var weights = new List<Dictionary<int, float>>();
        for (int v = 0; v < map.Length; v++)
        {
            var p = mesh.Positions[v];
            var n = mesh.Normals[v];
            var uv = mesh.TexCoords[v];
            var a = Vector3.Abs(n);
            int direction = a.X >= a.Y && a.X >= a.Z ? (n.X >= 0 ? 0 : 1) : a.Y >= a.Z ? (n.Y >= 0 ? 2 : 3) : (n.Z >= 0 ? 4 : 5);
            var key = ((int)MathF.Floor(p.X / cell), (int)MathF.Floor(p.Y / cell), (int)MathF.Floor(p.Z / cell),
                (int)MathF.Floor(uv.X / uvCell), (int)MathF.Floor(uv.Y / uvCell), direction);
            if (!clusterOf.TryGetValue(key, out int at))
            {
                clusterOf.Add(key, at = result.Positions.Count);
                result.Positions.Add(Vector3.Zero);
                result.Normals.Add(Vector3.Zero);
                result.TexCoords.Add(Vector2.Zero);
                counts.Add(0);
                weights.Add([]);
            }
            map[v] = at;
            result.Positions[at] += p;
            result.Normals[at] += n;
            result.TexCoords[at] += uv;
            counts[at]++;
            foreach (var (bone, weight) in mesh.Influences[v])
                weights[at][bone] = weights[at].GetValueOrDefault(bone) + weight;
        }
        for (int c = 0; c < counts.Count; c++)
        {
            result.Positions[c] /= counts[c];
            result.TexCoords[c] /= counts[c];
            result.Normals[c] = result.Normals[c].LengthSquared() > 1e-12f ? Vector3.Normalize(result.Normals[c]) : Vector3.UnitZ;
            result.Influences.Add([.. weights[c].Select(entry => (entry.Key, entry.Value / counts[c]))]);
        }
        var seen = new HashSet<(int, int, int)>();
        for (int t = 0; t < mesh.Triangles.Count; t += 3)
        {
            int a = map[mesh.Triangles[t]], b = map[mesh.Triangles[t + 1]], c = map[mesh.Triangles[t + 2]];
            if (a == b || b == c || a == c)
                continue;
            int low = Math.Min(a, Math.Min(b, c)), high = Math.Max(a, Math.Max(b, c));
            if (!seen.Add((low, a + b + c - low - high, high)))
                continue;
            result.Triangles.AddRange([a, b, c]);
        }
        result.Tangents = Tangents(result);
        return result;
    }

    /// <summary>
    /// A texture no larger than <paramref name="side"/> on its longer side: its own smaller mips when it has them, otherwise
    /// resampled to a power of two and encoded as BC1 with a full mip chain.
    /// </summary>
    internal static Texture ScaleTexture(Texture texture, int side)
    {
        int longest = Math.Max(texture.Width, texture.Height);
        bool powers = (texture.Width & (texture.Width - 1)) == 0 && (texture.Height & (texture.Height - 1)) == 0;
        if (powers && texture.SurfaceCount == 1 && !texture.IsCubeMap && !texture.IsVolume)
            for (int level = 0; level < texture.Levels; level++)
            {
                int width = Math.Max(1, texture.Width >> level), height = Math.Max(1, texture.Height >> level);
                if (Math.Max(width, height) > side)
                    continue;
                if (level == 0 && texture.Levels > 1)
                    return texture;
                if (texture.Levels - level > 1 || level == texture.Levels - 1 && longest <= side)
                {
                    int offset = texture.GetLevelOffset(level);
                    return texture with
                    {
                        Width = width,
                        Height = height,
                        Levels = texture.Levels - level,
                        Stride = Texture.ComputeStride(texture.Format, width),
                        Data = texture.Data[offset..],
                    };
                }
                break;
            }
        // Resample the full image to the largest power-of-two size within `side`, keeping the aspect.
        var bgra = BcDecoder.DecodeToBgra(texture, 0);
        float scale = Math.Min(1f, side / (float)longest);
        int targetWidth = PowerOfTwoBelow(Math.Max(4, (int)(texture.Width * scale)));
        int targetHeight = PowerOfTwoBelow(Math.Max(4, (int)(texture.Height * scale)));
        var level0 = Resample(bgra, texture.Width, texture.Height, targetWidth, targetHeight);
        var mips = new List<byte[]>();
        int w = targetWidth, h = targetHeight;
        var current = level0;
        while (true)
        {
            mips.Add(Bc1Encoder.Encode(current, w, h));
            if (w <= 4 || h <= 4)
                break;
            current = Resample(current, w, h, w / 2, h / 2);
            w /= 2;
            h /= 2;
        }
        return new Texture
        {
            Name = texture.Name,
            Width = targetWidth,
            Height = targetHeight,
            Levels = mips.Count,
            Stride = Texture.ComputeStride(TextureFormat.DXT1, targetWidth),
            Format = TextureFormat.DXT1,
            Data = [.. mips.SelectMany(mip => mip)],
        };
    }

    static int PowerOfTwoBelow(int value)
    {
        int result = 1;
        while (result * 2 <= value)
            result *= 2;
        return result;
    }

    // Box-filters (when shrinking) a BGRA image to another size.
    static byte[] Resample(byte[] source, int width, int height, int targetWidth, int targetHeight)
    {
        var output = new byte[targetWidth * targetHeight * 4];
        for (int y = 0; y < targetHeight; y++)
        {
            int y0 = y * height / targetHeight, y1 = Math.Max(y0 + 1, (y + 1) * height / targetHeight);
            for (int x = 0; x < targetWidth; x++)
            {
                int x0 = x * width / targetWidth, x1 = Math.Max(x0 + 1, (x + 1) * width / targetWidth);
                int b = 0, g = 0, r = 0, a = 0, n = 0;
                for (int sy = y0; sy < y1; sy++)
                    for (int sx = x0; sx < x1; sx++)
                    {
                        int at = (sy * width + sx) * 4;
                        b += source[at];
                        g += source[at + 1];
                        r += source[at + 2];
                        a += source[at + 3];
                        n++;
                    }
                int o = (y * targetWidth + x) * 4;
                output[o] = (byte)(b / n);
                output[o + 1] = (byte)(g / n);
                output[o + 2] = (byte)(r / n);
                output[o + 3] = (byte)(a / n);
            }
        }
        return output;
    }
}
