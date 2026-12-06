using System.Diagnostics;

namespace OpenSix.App.Viewers;

/// <summary>
/// Opt-in timing of the 3D previews' poses, off unless the environment sets <c>OPENSIX_VIEWER_PERF=1</c>: every 120 poses,
/// the average time spent sampling the clip and posing the skeleton, blending the vertices and handing them to WPF, and the
/// allocations and collections meanwhile, written to the trace output.
/// </summary>
static class ViewerTiming
{
    const int Window = 120;
    static readonly bool Enabled = Environment.GetEnvironmentVariable("OPENSIX_VIEWER_PERF") == "1";
    static long sampling, blending, uploading, vertices, allocated = -1;
    static int frames, collections;

    public static long Start() => Enabled ? Stopwatch.GetTimestamp() : 0;

    public static void Frame(long start, long sampled, long blended, int uploaded)
    {
        if (!Enabled)
            return;
        long end = Stopwatch.GetTimestamp();
        if (allocated < 0)
            (allocated, collections) = (GC.GetTotalAllocatedBytes(), GC.CollectionCount(0));
        sampling += sampled - start;
        blending += blended - sampled;
        uploading += end - blended;
        vertices += uploaded;
        if (++frames < Window)
            return;
        double scale = 1000.0 / Stopwatch.Frequency / frames;
        Trace.WriteLine($"OpenSix 3D pose: sample+skeleton {sampling * scale:F2} ms, blend {blending * scale:F2} ms, " +
            $"WPF upload {uploading * scale:F2} ms, {vertices / frames:N0} vertices, " +
            $"{(GC.GetTotalAllocatedBytes() - allocated) / 1024.0 / frames:F0} KB and {(GC.CollectionCount(0) - collections) / (double)frames:F2} GCs per pose");
        sampling = blending = uploading = vertices = frames = 0;
        allocated = -1;
    }
}
