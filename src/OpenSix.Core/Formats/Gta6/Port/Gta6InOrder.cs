namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>Work done side by side whose results are taken in order, held to an amount of memory.</summary>
internal static class Gta6InOrder
{
    /// <summary>
    /// What <paramref name="make"/> gives for 0, 1, 2 ... in that order. The next ones are begun ahead, at most
    /// <paramref name="atOnce"/> and while the <paramref name="costs"/> of all begun and not yet done with stay within
    /// <paramref name="limit"/>; one that costs more runs alone. A result is done with when the next one is asked for. An
    /// error comes at its place in the order, and whatever still runs has ended when the enumeration has.
    /// </summary>
    public static IEnumerable<T> Run<T>(IReadOnlyList<long> costs, long limit, int atOnce, Func<int, T> make)
    {
        var begun = new Queue<(Task<T> Task, long Cost)>();
        long used = 0;
        int next = 0;
        try
        {
            while (next < costs.Count || begun.Count > 0)
            {
                while (next < costs.Count && begun.Count < atOnce && (begun.Count == 0 || used + costs[next] <= limit))
                {
                    int index = next++;
                    used += costs[index];
                    begun.Enqueue((Task.Run(() => make(index)), costs[index]));
                }
                var (task, cost) = begun.Dequeue();
                yield return task.GetAwaiter().GetResult();
                used -= cost;
            }
        }
        finally
        {
            // (Their errors are of no use any more: the enumeration ended before them.)
            foreach (var (task, _) in begun)
                ((IAsyncResult)task).AsyncWaitHandle.WaitOne();
        }
    }
}
