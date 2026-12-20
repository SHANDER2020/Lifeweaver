namespace Lifeweaver.Converter;

/// <summary>What happens to the frames of an input when it is written: keep them all, and whether to coalesce first.</summary>
/// <param name="KeepAll">Write every frame/page (otherwise only the first).</param>
/// <param name="Coalesce">Turn animation frames that only hold the changed part into full frames before writing.</param>
public readonly record struct FramePlan(bool KeepAll, bool Coalesce);

/// <summary>
/// The pure decisions of a conversion: frames, encoder quality, how many files at once. Numbers come from measured
/// runs of the bundled ImageMagick on 12 MP photos (see the converter report).
/// </summary>
public static class ConvertPolicy
{
    public const int MinQuality = 1, MaxQuality = 100, DefaultQuality = 85;

    /// <summary>
    /// ImageMagick's PNG "quality" is zlib level × 10 + filter: 65 = level 6 with adaptive filtering. Its default (75,
    /// level 7) took ~2.0 s per 12 MP photo; level 6 ~1.3 s for 1.4 % bigger files.
    /// </summary>
    public const int PngQuality = 65;

    /// <summary>AVIF encoder speed (0 slowest … 9 fastest): 8 encoded ~3× faster than the default at the same size.</summary>
    public const int AvifSpeed = 8;

    /// <summary>At most this many files at once, whatever the CPU: the app runs beside games.</summary>
    public const int MaxParallel = 4;

    /// <summary>Memory the conversions in flight may use together, by <see cref="EstimatedBytesPerPixel"/>.</summary>
    public const long MemoryBudgetBytes = 768L * 1024 * 1024;

    /// <summary>The frame policy: GIF, WebP and TIFF keep every frame/page; every other target writes the first one.
    /// Animations (not multi-page documents) are coalesced when their frames are kept.</summary>
    public static FramePlan Frames(TargetFormat target, int frameCount, bool sourceIsAnimation)
    {
        bool keepAll = frameCount > 1 && TargetFormats.KeepsAllFrames(target);
        return new FramePlan(keepAll, keepAll && sourceIsAnimation);
    }

    /// <summary>The encoder quality: the slider value (clamped to 1–100) for lossy targets, the fixed zlib setting for
    /// PNG, null (encoder default) for the rest.</summary>
    public static int? Quality(TargetFormat target, int sliderValue) => target switch
    {
        _ when TargetFormats.IsLossy(target) => ClampQuality(sliderValue),
        TargetFormat.Png => PngQuality,
        _ => null,
    };

    public static int ClampQuality(int value) => Math.Clamp(value, MinQuality, MaxQuality);

    /// <summary>
    /// Peak memory per pixel of one conversion in flight, measured on 12 MP photos (decode + auto-orient copy +
    /// encoder state): AVIF's encoder dominates at ~330 MB per 12 MP image.
    /// </summary>
    public static int EstimatedBytesPerPixel(TargetFormat target) => target switch
    {
        TargetFormat.Avif => 28,
        TargetFormat.WebP => 10,
        _ => 8,
    };

    /// <summary>
    /// How many files to convert at once: half the logical CPUs, at most <see cref="MaxParallel"/>, and no more than
    /// fit <see cref="MemoryBudgetBytes"/> for the largest image of the batch; at least 1.
    /// </summary>
    public static int Parallelism(int processorCount, TargetFormat target, long largestPixels)
    {
        int byCpu = Math.Clamp(processorCount / 2, 1, MaxParallel);
        long perFile = Math.Max(1, largestPixels) * EstimatedBytesPerPixel(target);
        long byMemory = Math.Max(1, MemoryBudgetBytes / perFile);
        return (int)Math.Min(byCpu, byMemory);
    }
}
