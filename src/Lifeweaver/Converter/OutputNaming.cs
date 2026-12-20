namespace Lifeweaver.Converter;

/// <summary>Where a converted file goes. Never the source itself, never over an existing file.</summary>
public static class OutputNaming
{
    /// <summary>Gives up after this many taken names (a folder with thousands of "photo_N.png" is not a real case).</summary>
    public const int MaxAttempts = 10_000;

    /// <summary>
    /// <c>&lt;folder&gt;\&lt;source name&gt;&lt;ext&gt;</c>, or <c>…_2</c>, <c>…_3</c>… when that is taken.
    /// <paramref name="outputFolder"/> null means next to the source. <paramref name="taken"/> says whether a path is
    /// in use (on disk or reserved by another conversion of the same batch); the source path always counts as taken,
    /// so converting photo.png to PNG next to it gives photo_2.png and leaves the original alone.
    /// </summary>
    public static string Choose(string source, TargetFormat target, string? outputFolder, Func<string, bool> taken)
    {
        string full = Path.GetFullPath(source);
        string folder = string.IsNullOrWhiteSpace(outputFolder) ? Path.GetDirectoryName(full)! : Path.GetFullPath(outputFolder);
        string stem = Path.GetFileNameWithoutExtension(full);
        if (stem.Length == 0) stem = "image";
        string ext = TargetFormats.Extension(target);

        for (int n = 1; n <= MaxAttempts; n++)
        {
            string candidate = Path.Combine(folder, n == 1 ? stem + ext : $"{stem}_{n}{ext}");
            if (string.Equals(candidate, full, StringComparison.OrdinalIgnoreCase)) continue;
            if (!taken(candidate)) return candidate;
        }
        throw new IOException($"No free output name for {full} in {folder}.");
    }
}
