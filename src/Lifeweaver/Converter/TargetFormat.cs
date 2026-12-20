namespace Lifeweaver.Converter;

/// <summary>
/// What the converter can write. Only formats the bundled ImageMagick build can encode: HEIC is readable but has no
/// encoder in it (no HEVC encoder is bundled), so it is an input format only.
/// </summary>
public enum TargetFormat { Png, Jpg, WebP, Avif, Bmp, Tiff, Gif, Ico }

public static class TargetFormats
{
    public const TargetFormat Default = TargetFormat.Png;

    /// <summary>In the order the dropdown lists them.</summary>
    public static IReadOnlyList<TargetFormat> All { get; } =
        [TargetFormat.Png, TargetFormat.Jpg, TargetFormat.WebP, TargetFormat.Avif, TargetFormat.Bmp, TargetFormat.Tiff, TargetFormat.Gif, TargetFormat.Ico];

    /// <summary>The label in the dropdown and in settings.json.</summary>
    public static string Name(TargetFormat f) => f switch
    {
        TargetFormat.Png => "PNG",
        TargetFormat.Jpg => "JPG",
        TargetFormat.WebP => "WebP",
        TargetFormat.Avif => "AVIF",
        TargetFormat.Bmp => "BMP",
        TargetFormat.Tiff => "TIFF",
        TargetFormat.Gif => "GIF",
        TargetFormat.Ico => "ICO",
        _ => throw new ArgumentOutOfRangeException(nameof(f)),
    };

    /// <summary>The output file extension, with the dot.</summary>
    public static string Extension(TargetFormat f) => f switch
    {
        TargetFormat.Png => ".png",
        TargetFormat.Jpg => ".jpg",
        TargetFormat.WebP => ".webp",
        TargetFormat.Avif => ".avif",
        TargetFormat.Bmp => ".bmp",
        TargetFormat.Tiff => ".tiff",
        TargetFormat.Gif => ".gif",
        TargetFormat.Ico => ".ico",
        _ => throw new ArgumentOutOfRangeException(nameof(f)),
    };

    /// <summary>Lossy targets get the quality slider.</summary>
    public static bool IsLossy(TargetFormat f) => f is TargetFormat.Jpg or TargetFormat.WebP or TargetFormat.Avif;

    /// <summary>Targets that keep every frame of an animation or every page of a multi-page file.</summary>
    public static bool KeepsAllFrames(TargetFormat f) => f is TargetFormat.Gif or TargetFormat.WebP or TargetFormat.Tiff;

    /// <summary>
    /// The format named <paramref name="name"/> (case-insensitive, as <see cref="Name"/> writes it; "jpeg" and "tif"
    /// too), or <see cref="Default"/> for anything else, e.g. a value from a newer or hand-edited settings file.
    /// </summary>
    public static TargetFormat Parse(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return Default;
        string n = name.Trim();
        if (n.Equals("jpeg", StringComparison.OrdinalIgnoreCase)) return TargetFormat.Jpg;
        if (n.Equals("tif", StringComparison.OrdinalIgnoreCase)) return TargetFormat.Tiff;
        foreach (var f in All)
            if (Name(f).Equals(n, StringComparison.OrdinalIgnoreCase)) return f;
        return Default;
    }
}
