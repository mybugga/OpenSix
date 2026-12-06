using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;

namespace OpenSix.Core.Archives.Rpf9;

/// <summary>
/// Names the entries of one GTA VI archive as it is opened, in a second or two, instead of waiting for
/// <see cref="Rpf9NameBuilder"/> to go through the whole install. It tries the strings in the executable and loose
/// files of the install (read once) and in the archive's own text, meta and resource entries, then the name of every
/// file and folder the list already knows (models, bounds and clips are usually named after one another, across
/// archives) under the archive's folders and with the extensions its unnamed entries may have, then counts through the
/// numbers in the names found. Paths found go into the list, so the archive
/// and the next ones opened use them.
/// </summary>
public static class Rpf9ArchiveNamer
{
    /// <summary>Caps the stem, folder and extension combinations hashed for one archive.</summary>
    const long CombinationBudget = 60_000_000;
    const int MaxPrefixes = 24;
    const int Rounds = 4;

    /// <summary>The file and folder names (without extensions) in a list, kept up to date as paths are added.</summary>
    sealed class StemCache
    {
        readonly HashSet<string> seen = new(StringComparer.Ordinal);
        readonly List<byte[]> stems = [];
        int consumed;
        public InstallStrings? Install;

        public byte[][] Snapshot(Rpf9Names names)
        {
            lock (this)
            {
                var added = names.AddedSince(consumed);
                consumed += added.Count;
                foreach (string path in added)
                    foreach (string segment in path.Split('/'))
                        Add(Rpf9NameBuilder.StripExtension(segment));
                return [.. stems];
            }
        }

        public void Add(string stem)
        {
            if (stem.Length is > 0 and <= Rpf9NameBuilder.MaxSegmentLength && seen.Add(stem))
                stems.Add(Encoding.ASCII.GetBytes(stem));
        }
    }

    static readonly ConditionalWeakTable<Rpf9Names, StemCache> Caches = [];

    /// <summary>The strings of an install's executable and loose text files, read in the background once it is set.</summary>
    sealed class InstallStrings(string gameFolder)
    {
        public string Folder { get; } = gameFolder;
        public Task<string[]> Strings { get; } = Task.Run(() =>
        {
            var strings = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                Rpf9NameBuilder.ReadInstallStrings(gameFolder, Rpf9NameBuilder.FindArchives(gameFolder), text => strings.Add(Rpf9NameBuilder.Lower(text)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
            return strings.ToArray();
        });

        /// <summary>The strings, waiting for them while the archive is still wanted.</summary>
        public string[] Get(CancellationToken cancellation)
        {
            Strings.Wait(cancellation);
            return Strings.Result;
        }
    }

    static InstallStrings? install;

    /// <summary>
    /// Sets the install the archives come from; the strings of its executable and loose text files are tried for every
    /// archive named after this (read once, by the first).
    /// </summary>
    public static void UseInstall(string? gameFolder)
    {
        if (gameFolder == null)
            install = null;
        else if (install == null || !string.Equals(install.Folder, gameFolder, StringComparison.OrdinalIgnoreCase))
            install = new InstallStrings(gameFolder);
    }

    /// <summary>
    /// Does the work every archive shares ahead of time: reads the install's strings and the names in the list, so the
    /// first archive opened is named as quickly as the others.
    /// </summary>
    public static void Prepare(Rpf9Names names)
    {
        var cache = Caches.GetValue(names, _ => new StemCache());
        if (install is { } source)
            AddInstallStems(cache, source, source.Get(CancellationToken.None));
        cache.Snapshot(names);
    }

    static void AddInstallStems(StemCache cache, InstallStrings source, string[] strings)
    {
        lock (cache)
            if (cache.Install != source)
            {
                cache.Install = source;
                foreach (string text in strings)
                    foreach (string segment in text.Split('/', ':', '(', ')', '$'))
                        cache.Add(Rpf9NameBuilder.StripExtension(segment));
            }
    }

    /// <summary>True while the install's strings are still being read (see <see cref="UseInstall"/>).</summary>
    public static bool IsReadingInstall => install is { Strings.IsCompleted: false };

    /// <summary>
    /// Finds paths for the archive's unnamed entries and adds them to <paramref name="names"/>; returns how many were
    /// found. The archive is only read, so this can run on a copy opened in the background. Unless
    /// <paramref name="waitForInstall"/> is set, the install's strings are left out while they are still being read, so
    /// the archive is named at once from what is known; naming it again later tries them too.
    /// </summary>
    public static int Name(Rpf9Archive archive, Rpf9Names names, CancellationToken cancellation = default, bool waitForInstall = true)
    {
        var types = new Dictionary<ulong, string>();
        foreach (var entry in archive.Entries)
            if (entry.NameHash is ulong hash && !names.Contains(hash))
                types[hash] = entry.DetectedExtension;
        if (types.Count == 0)
            return 0;

        int found = 0;
        var newPaths = new ConcurrentQueue<string>();
        bool Try(ReadOnlySpan<byte> path)
        {
            ulong hash = Rpf9Names.HashNormalized(path);
            if (!types.ContainsKey(hash) || !names.Add(hash, Encoding.ASCII.GetString(path)))
                return false;
            Interlocked.Increment(ref found);
            newPaths.Enqueue(Encoding.ASCII.GetString(path));
            return true;
        }

        var cache = Caches.GetValue(names, _ => new StemCache());
        if (install is { } source && (waitForInstall || source.Strings.IsCompleted))
        {
            string[] strings = source.Get(cancellation);
            Parallel.ForEach(strings, Options(cancellation), text => Rpf9NameBuilder.TryStringForms(text, Try));
            AddInstallStems(cache, source, strings);
        }
        bool Known(ReadOnlySpan<byte> path) => names.Contains(Rpf9Names.HashNormalized(path));
        if (types.Values.Any(type => type is "znv" or "zsp"))
            Rpf9NameBuilder.TryNavmeshGrid(Try);
        if (types.Values.Any(type => type is "zbn" or "zmap" or "ztyp"))
            Rpf9NameRules.TryArchiveSections(archive.Name, Try, Known);
        if (types.ContainsValue("zsm"))
        {
            // Secondary motion is named after the drawables it moves, which are in other archives.
            var whole = cache.Snapshot(names).Where(stem => stem.AsSpan().EndsWith("_full"u8)).Select(Encoding.ASCII.GetString).ToList();
            Parallel.ForEach(whole, Options(cancellation), stem => Rpf9NameRules.TrySecondaryMotionParts(stem, Try));
        }
        var localStems = ReadStrings(archive, Try, cancellation);
        lock (cache)
            foreach (string stem in localStems)
                cache.Add(stem);
        // Names found open more combinations (their folders and numbers), so the rounds repeat while they find more.
        var sweep = KnownPaths(archive, names).Select(pair => pair.Path).Distinct(StringComparer.Ordinal).ToList();
        var counted = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        for (int round = 0; round < Rounds && found < types.Count; round++)
        {
            int before = found;
            newPaths.Clear();
            Combine(archive, names, types, cache.Snapshot(names), Try, cancellation);
            // Numbered files (parts, LODs, tiles) come in runs: count through the numbers of the names found.
            Parallel.ForEach(sweep.Concat(newPaths.ToArray()), Options(cancellation), path =>
            {
                Rpf9NameBuilder.SweepNumbers(path, Try);
                Rpf9NameBuilder.ApplyNameRules(path, Try, Known, counted);
            });
            if (found == before)
                break;
            sweep = [.. newPaths];
        }
        return found;
    }

    /// <summary>The archive's entries the list has paths for, including those found since it was opened.</summary>
    static IEnumerable<(Rpf9Entry Entry, string Path)> KnownPaths(Rpf9Archive archive, Rpf9Names names) =>
        archive.Entries.Select(entry => (entry, path: entry.NameHash is ulong hash ? names.Find(hash) : null))
            .Where(pair => pair.path != null).Select(pair => (pair.entry, pair.path!));

    static ParallelOptions Options(CancellationToken cancellation) =>
        new() { CancellationToken = cancellation, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };

    /// <summary>
    /// Tries every string in the archive's text and meta entries and in the system section of its naming resources;
    /// returns the stems of those strings, for the combinations.
    /// </summary>
    static HashSet<string> ReadStrings(Rpf9Archive archive, Rpf9NameBuilder.PathCandidate tryPath, CancellationToken cancellation)
    {
        var stems = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        Parallel.ForEach(archive.Entries, Options(cancellation), entry =>
        {
            string type = entry.DetectedExtension;
            bool text = Rpf9NameBuilder.TextTypes.Contains(type);
            try
            {
                ReadOnlySpan<byte> data;
                if (entry.IsResource && Rpf9NameBuilder.NamingResourceKinds.Contains(entry.Flags))
                    data = archive.ReadResourceSystemData(entry, Rpf9NameBuilder.ResourceStringLimit);
                else if (!entry.IsResource && (text || Rpf9NameBuilder.StringTypes.Contains(type)) && entry.Compression != Rpf9Compression.Unknown
                    && entry.Size <= (text ? Rpf9Archive.MemoryDecodeLimit : Rpf9NameBuilder.StringSourceLimit))
                    data = archive.Extract(entry);
                else
                    return;
                var seen = new HashSet<string>(StringComparer.Ordinal);
                Rpf9NameBuilder.ForEachRun(data, run =>
                {
                    if (!seen.Add(run))
                        return;
                    string lower = Rpf9NameBuilder.Lower(run);
                    Rpf9NameBuilder.TryStringForms(lower, tryPath);
                    foreach (string segment in lower.Split('/', ':', '(', ')', '$'))
                        stems.TryAdd(Rpf9NameBuilder.StripExtension(segment), 0);
                });
            }
            catch (Exception e) when (e is IOException or InvalidDataException)
            {
            }
        });
        return [.. stems.Keys];
    }

    /// <summary>
    /// Tries each known stem at the archive's root and in the folders its named entries are in (the busiest first), with
    /// no extension and with those its unnamed entries may have.
    /// </summary>
    static void Combine(Rpf9Archive archive, Rpf9Names names, Dictionary<ulong, string> types, byte[][] stems,
        Rpf9NameBuilder.PathCandidate tryPath, CancellationToken cancellation)
    {
        var extensions = new HashSet<string> { "" };
        foreach (string type in types.Values.Distinct())
        {
            if (type != "rpf")
                extensions.Add("." + type);
            if (Rpf9NameBuilder.TypeExtensions.TryGetValue(type, out var known))
                extensions.UnionWith(known.Select(extension => "." + extension));
        }
        // Real extensions the named entries of the same types have.
        foreach (var (entry, path) in KnownPaths(archive, names))
            if (types.ContainsValue(entry.DetectedExtension))
            {
                int slash = path.LastIndexOf('/'), dot = path.LastIndexOf('.');
                if (dot > slash + 1)
                    extensions.Add(path[dot..]);
            }

        var folders = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (_, path) in KnownPaths(archive, names))
        {
            int slash = path.LastIndexOf('/');
            for (int start = 0; slash > 0 && start <= slash; start = path.IndexOf('/', start) + 1)
                folders[path[start..(slash + 1)]] = folders.GetValueOrDefault(path[start..(slash + 1)]) + 1;
        }
        var prefixes = folders.OrderByDescending(pair => pair.Value).Select(pair => pair.Key).Take(MaxPrefixes).Prepend("")
            .Select(Encoding.ASCII.GetBytes).ToList();
        var forms = extensions.Select(Encoding.ASCII.GetBytes).ToArray();
        long perPrefix = (long)stems.Length * forms.Length;
        int prefixCount = (int)Math.Clamp(CombinationBudget / Math.Max(1, perPrefix), 1, prefixes.Count);

        foreach (byte[] prefix in prefixes.Take(prefixCount))
            Parallel.For(0, (stems.Length + 4095) / 4096, Options(cancellation), block =>
            {
                Span<byte> buffer = stackalloc byte[Rpf9NameBuilder.MaxStringLength * 2 + 16];
                prefix.CopyTo(buffer);
                int end = Math.Min(stems.Length, (block + 1) * 4096);
                for (int s = block * 4096; s < end; s++)
                {
                    byte[] stem = stems[s];
                    int baseLength = prefix.Length + stem.Length;
                    if (baseLength + 16 > buffer.Length)
                        continue;
                    stem.CopyTo(buffer[prefix.Length..]);
                    foreach (byte[] extension in forms)
                    {
                        if (baseLength + extension.Length > buffer.Length)
                            continue;
                        extension.CopyTo(buffer[baseLength..]);
                        tryPath(buffer[..(baseLength + extension.Length)]);
                    }
                }
            });
    }
}
