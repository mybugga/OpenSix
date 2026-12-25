using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>The game's particle dictionaries, each read once when it is asked for.</summary>
public sealed class Gta6ParticleLibrary(string gameFolder, Rpf9Keys keys)
{
    readonly Dictionary<string, Gta6ParticleEffects> read = new(StringComparer.OrdinalIgnoreCase);
    bool all;

    public Gta6ParticleEffects Read(string dictionary)
    {
        lock (read)
        {
            if (read.TryGetValue(dictionary, out var effects))
                return effects;
            var (data, flags) = Gta6ParticleInstaller.Extract(gameFolder, keys, dictionary);
            return read[dictionary] = Gta6ParticleEffects.Load(data, flags);
        }
    }

    /// <summary>Every dictionary that reads.</summary>
    public IReadOnlyCollection<Gta6ParticleEffects> ReadAll(CancellationToken cancellation = default)
    {
        lock (read)
        {
            if (!all)
                foreach (var effects in Gta6ParticleInstaller.ReadAll(gameFolder, keys))
                {
                    cancellation.ThrowIfCancellationRequested();
                    read.TryAdd(effects.Name, effects);
                }
            all = true;
            return [.. read.Values];
        }
    }
}
