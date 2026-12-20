using System.Reflection;
using System.Runtime.CompilerServices;
using ImageMagick;
using Lifeweaver.App;
using Lifeweaver.Core;
using Lifeweaver.Native;

namespace Lifeweaver.Converter;

/// <summary>What a quick look at a file found: its format for the list, its size in pixels, or why it is skipped.</summary>
public sealed record ProbeResult(string? Format, long Pixels, ConvertError? Error)
{
    public bool IsImage => Error is null;
}

/// <summary>
/// The converter's ImageMagick side, the only code that touches Magick.NET. The native library is embedded in
/// Lifeweaver.MagickData and loaded through <see cref="EmbeddedNative"/> on first use (folder <c>magick\</c>); it needs
/// nothing beyond System32 (static CRT, no VC++ runtime). It runs sandboxed (<see cref="MagickSandbox"/>: its own
/// configuration folder only, a policy that allows nothing but the accepted raster coders). Files are always read
/// from a stream, so ImageMagick sees bytes and never a file name it could interpret (<c>msl:</c>, <c>@list</c>…);
/// the format is named by <see cref="ImageSniffer"/> from the first bytes before ImageMagick sees any, and then forced
/// for every ImageMagick call, so content never reaches a coder chosen by ImageMagick's own detection.
/// </summary>
public sealed class MagickConverter : IImageConverter
{
    public const string NativeFileName = "Magick.Native-Q8-x64.dll";
    /// <summary>The resource-only assembly holding the native library (see its csproj).</summary>
    const string PayloadAssembly = "Lifeweaver.MagickData";

    /// <summary>Pixel cache that may stay in RAM for all conversions together; beyond it ImageMagick pages to its disk cache.</summary>
    public const long MemoryLimitBytes = 512L * 1024 * 1024;
    /// <summary>A single image larger than this many pixels is cached on disk instead of in RAM.</summary>
    public const long AreaLimitPixels = 128L * 1024 * 1024;
    /// <summary>Refuse absurd dimensions and frame counts (decompression bombs) instead of trying.</summary>
    public const uint MaxSide = 65_000, MaxFrames = 2_000;
    /// <summary>Disk pixel cache cap, so a huge image fails instead of filling the disk.</summary>
    public const long DiskLimitBytes = 8L * 1024 * 1024 * 1024;

    public static EmbeddedNative Library { get; } = new(NativeFileName, "magick", []);

    static readonly object LoadGate = new();
    static bool _configured;

    /// <summary>Formats accepted as input, by ImageMagick's name (names a build lacks are skipped).</summary>
    static readonly HashSet<MagickFormat> Accepted = ParseFormats(
        "Jpeg", "Jpg", "Pjpeg", "Jpe", "Png", "Png00", "Png8", "Png24", "Png32", "Png48", "Png64", "APng", "Mng", "Jng",
        "Gif", "Gif87", "WebP", "Heic", "Heif", "Avif", "Bmp", "Bmp2", "Bmp3", "Tiff", "Tif", "Tiff64", "Ptif",
        "Ico", "Icon", "Cur", "Jxl", "Jp2", "J2k", "Jpc", "Psd", "Psb", "Tga", "Dds", "Hdr", "Exr", "Qoi",
        "Pnm", "Ppm", "Pgm", "Pbm", "Pam", "Sgi", "Pcx", "Wbmp",
        "Dng", "Cr2", "Cr3", "Crw", "Nef", "Nrw", "Arw", "Sr2", "Srf", "Orf", "Rw2", "Raf", "Pef", "Srw", "Dcr", "Kdc", "Mrw", "Erf", "3fr");

    /// <summary>Formats the first bytes cannot tell (TGA and WBMP have no signature; camera raw files are TIFF
    /// containers): taken from the extension when sniffing finds nothing (or a TIFF).</summary>
    static readonly Dictionary<string, MagickFormat> ByExtension = BuildByExtension(
        ("tga", "Tga"), ("wbmp", "Wbmp"), ("dng", "Dng"), ("cr2", "Cr2"), ("cr3", "Cr3"), ("crw", "Crw"), ("nef", "Nef"), ("nrw", "Nrw"),
        ("arw", "Arw"), ("sr2", "Sr2"), ("srf", "Srf"), ("orf", "Orf"), ("rw2", "Rw2"), ("raf", "Raf"), ("pef", "Pef"),
        ("srw", "Srw"), ("dcr", "Dcr"), ("kdc", "Kdc"), ("mrw", "Mrw"), ("erf", "Erf"), ("3fr", "3fr"));

    /// <summary>Sources whose frames are an animation (coalesced when kept); other multi-frame sources are pages or layers.</summary>
    static readonly HashSet<MagickFormat> Animations = ParseFormats("Gif", "Gif87", "WebP", "APng", "Mng");

    /// <summary>Sources whose frames are alternative sizes of one picture: the largest is the picture.</summary>
    static readonly HashSet<MagickFormat> SizeSets = ParseFormats("Ico", "Icon", "Cur");

    /// <summary>Loads ImageMagick from the folder <see cref="EmbeddedNative.ChooseDirectory"/> picks for this process.</summary>
    public static void EnsureLoaded()
    {
        string exeDirectory = WorkingDirectory.ExeDirectory;
        string directory = Library.ChooseDirectory(Elevation.IsElevated(), exeDirectory,
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))
            ?? throw new InvalidOperationException($"Elevated, but not running from Program Files ({exeDirectory}): ImageMagick is not loaded from a user-writable folder.");
        EnsureLoaded(directory);
    }

    /// <summary>
    /// Loads ImageMagick from <paramref name="nativeDirectory"/> (extracting it there if needed) inside its sandbox
    /// (<see cref="MagickSandbox.Prepare"/>, before the DLL loads) and sets its limits.
    /// </summary>
    public static void EnsureLoaded(string nativeDirectory)
    {
        lock (LoadGate)
        {
            if (_configured)
            {
                Library.EnsureLoaded(nativeDirectory, ReadPayload, MagickAssembly()); // throws if loaded from elsewhere
                return;
            }
            // The verified policy stays open (writes denied) until ImageMagick has read it in Configure.
            using (MagickSandbox.Prepare(nativeDirectory))
            {
                Library.EnsureLoaded(nativeDirectory, ReadPayload, MagickAssembly());
                Configure();
            }
        }
    }

    // Kept apart so that nothing calls into ImageMagick before the native library is in place.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static Assembly MagickAssembly() => typeof(MagickImage).Assembly;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Configure()
    {
        // Both make ImageMagick read its log and policy configuration now, while the current directory is the pinned
        // exe folder (a later file dialog cannot change where they come from); and nothing is logged even if a log.xml
        // were found.
        MagickNET.SetLogEvents(LogEventTypes.None);
        ResourceLimits.Memory = MemoryLimitBytes;
        ResourceLimits.Area = AreaLimitPixels;
        ResourceLimits.Disk = DiskLimitBytes;
        ResourceLimits.Width = MaxSide;
        ResourceLimits.Height = MaxSide;
        ResourceLimits.ListLength = MaxFrames;
        ResourceLimits.Thread = 1; // parallelism comes from ConvertJob's below-normal threads, one file each
        _configured = true;
    }

    static byte[] ReadPayload()
    {
        var assembly = Assembly.Load(new AssemblyName(PayloadAssembly));
        using var stream = assembly.GetManifestResourceStream(NativeFileName)
            ?? throw new FileNotFoundException($"Resource {NativeFileName} is missing from {PayloadAssembly}.");
        var bytes = GC.AllocateUninitializedArray<byte>(checked((int)stream.Length));
        stream.ReadExactly(bytes);
        return bytes;
    }

    static FileStream OpenSource(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);

    /// <summary>
    /// The accepted raster format of <paramref name="path"/>: sniffed from its first bytes (or, for formats without a
    /// signature, named by its extension), then confirmed by ImageMagick reading just the header with that format
    /// forced. Null if it is none of them or the header does not parse. Throws only for I/O errors.
    /// </summary>
    static MagickFormat? Detect(string path, out uint width, out uint height)
    {
        width = height = 0;
        MagickFormat? hinted = ByExtension.TryGetValue(Path.GetExtension(path).TrimStart('.').ToLowerInvariant(), out var h) ? h : null;
        MagickFormat? sniffed;
        using (var stream = OpenSource(path))
        {
            Span<byte> header = stackalloc byte[ImageSniffer.HeaderLength];
            sniffed = ImageSniffer.Sniff(header[..stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false)]);
        }

        // A camera raw file is a TIFF container: its own format reads the photo, TIFF only the small preview.
        if (hinted is { } hint && (sniffed is null || sniffed == MagickFormat.Tiff) && Accepted.Contains(hint) && Ping(path, hint, out width, out height))
            return hint;
        if (sniffed is not { } format || !Accepted.Contains(format)) return null;
        return Ping(path, format, out width, out height) ? format : null;
    }

    /// <summary>Whether ImageMagick reads the header of <paramref name="path"/> as <paramref name="format"/> (no pixels decoded).</summary>
    static bool Ping(string path, MagickFormat format, out uint width, out uint height)
    {
        width = height = 0;
        using var stream = OpenSource(path);
        try
        {
            var info = new MagickImageInfo(stream, new MagickReadSettings { Format = format });
            (width, height) = (info.Width, info.Height);
            return true;
        }
        catch (Exception ex) when (ex is MagickException or ArgumentException)
        {
            return false; // not that format after all, or damaged (an empty stream is an ArgumentException)
        }
    }

    /// <summary>Looks at a file without decoding its pixels. Never throws; call <see cref="EnsureLoaded()"/> first.</summary>
    public static ProbeResult Probe(string path)
    {
        try
        {
            var format = Detect(path, out uint w, out uint h);
            return format is { } f ? new ProbeResult(DisplayName(f), (long)w * h, null) : new ProbeResult(null, 0, ConvertError.NotAnImage);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ProbeResult(null, 0, ConvertError.SourceUnavailable);
        }
        catch (Exception ex)
        {
            Log.Write($"checking {path} failed: {ex.GetType().Name}: {ex.Message}");
            return new ProbeResult(null, 0, ConvertError.NotAnImage);
        }
    }

    /// <summary>The short name shown in the list: JPG, PNG, HEIC, WebP…</summary>
    public static string DisplayName(MagickFormat f) => f switch
    {
        MagickFormat.Jpeg or MagickFormat.Jpg or MagickFormat.Pjpeg or MagickFormat.Jpe => "JPG",
        MagickFormat.Png or MagickFormat.Png00 or MagickFormat.Png8 or MagickFormat.Png24 or MagickFormat.Png32
            or MagickFormat.Png48 or MagickFormat.Png64 => "PNG",
        MagickFormat.APng => "APNG",
        MagickFormat.Gif or MagickFormat.Gif87 => "GIF",
        MagickFormat.WebP => "WebP",
        MagickFormat.Heic => "HEIC",
        MagickFormat.Heif => "HEIF",
        MagickFormat.Tiff or MagickFormat.Tif or MagickFormat.Tiff64 or MagickFormat.Ptif => "TIFF",
        MagickFormat.Ico or MagickFormat.Icon => "ICO",
        MagickFormat.Bmp or MagickFormat.Bmp2 or MagickFormat.Bmp3 => "BMP",
        _ => f.ToString().ToUpperInvariant(),
    };

    /// <summary>The ImageMagick encoder for <paramref name="target"/>.</summary>
    public static MagickFormat Encoder(TargetFormat target) => target switch
    {
        TargetFormat.Png => MagickFormat.Png,
        TargetFormat.Jpg => MagickFormat.Jpeg,
        TargetFormat.WebP => MagickFormat.WebP,
        TargetFormat.Avif => MagickFormat.Avif,
        TargetFormat.Bmp => MagickFormat.Bmp,
        TargetFormat.Tiff => MagickFormat.Tiff,
        TargetFormat.Gif => MagickFormat.Gif,
        TargetFormat.Ico => MagickFormat.Ico,
        _ => throw new ArgumentOutOfRangeException(nameof(target)),
    };

    public void Convert(string source, string destination, TargetFormat target, int quality, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var format = Detect(source, out _, out _)
            ?? throw new ConvertFailedException(ConvertError.NotAnImage, $"{source}: not an accepted image format.");

        bool sizeSet = SizeSets.Contains(format);
        // Only the first frame is needed unless the target keeps frames (or the source is a set of icon sizes).
        bool readAll = TargetFormats.KeepsAllFrames(target) || sizeSet;
        var settings = new MagickReadSettings { Format = format };
        if (!readAll) { settings.FrameIndex = 0; settings.FrameCount = 1; }

        using var frames = new MagickImageCollection();
        // No Progress handler for cancelling mid-encode: ImageMagick raises it per row/pixel (12 million calls for a
        // 12 MP GIF), which made encoding ~5× slower. Cancellation is checked between read, prepare and write instead.
        try
        {
            using var stream = OpenSource(source);
            frames.Read(stream, settings);
        }
        catch (MagickResourceLimitErrorException ex) { throw new ConvertFailedException(ConvertError.TooLarge, ex.Message, ex); }
        catch (Exception ex) when (ex is MagickMissingDelegateErrorException or MagickPolicyErrorException) { throw new ConvertFailedException(ConvertError.NotAnImage, ex.Message, ex); }
        catch (Exception ex) when (ex is MagickException or ArgumentException) { throw new ConvertFailedException(ConvertError.Damaged, ex.Message, ex); }
        if (frames.Count == 0) throw new ConvertFailedException(ConvertError.Damaged, $"{source}: no frames.");
        cancel.ThrowIfCancellationRequested();

        if (sizeSet) KeepLargest(frames);
        var plan = ConvertPolicy.Frames(target, frames.Count, Animations.Contains(format));
        if (!plan.KeepAll) while (frames.Count > 1) frames.RemoveAt(frames.Count - 1);
        if (plan.Coalesce) frames.Coalesce();

        int? encoderQuality = ConvertPolicy.Quality(target, quality);
        foreach (var image in frames) Prepare(image, target, encoderQuality);
        cancel.ThrowIfCancellationRequested();

        try
        {
            // ReadWrite: some encoders (libtiff for multi-page TIFF) read back what they wrote.
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            if (frames.Count == 1) frames[0].Write(output, Encoder(target));
            else frames.Write(output, Encoder(target));
        }
        catch (MagickResourceLimitErrorException ex) { throw new ConvertFailedException(ConvertError.TooLarge, ex.Message, ex); }
        catch (MagickException ex) when (!cancel.IsCancellationRequested) { throw new ConvertFailedException(ConvertError.EncodeFailed, ex.Message, ex); }
        cancel.ThrowIfCancellationRequested();
    }

    static void KeepLargest(MagickImageCollection frames)
    {
        int best = 0;
        for (int i = 1; i < frames.Count; i++)
            if ((long)frames[i].Width * frames[i].Height > (long)frames[best].Width * frames[best].Height) best = i;
        for (int i = frames.Count - 1; i >= 0; i--)
            if (i != best) frames.RemoveAt(i);
    }

    /// <summary>Orientation, colour and encoder settings for one frame about to be written as <paramref name="target"/>.</summary>
    static void Prepare(IMagickImage<byte> image, TargetFormat target, int? quality)
    {
        // Turn the pixels upright, then say so in the metadata too: otherwise the EXIF tag (still "rotate 90°")
        // makes viewers rotate the already upright picture again.
        image.AutoOrient();
        image.Orientation = ImageMagick.Orientation.TopLeft;
        if (image.GetExifProfile() is { } exif && exif.GetValue(ExifTag.Orientation) is { } tag && tag.Value != 1)
        {
            exif.SetValue(ExifTag.Orientation, (ushort)1);
            image.SetProfile(exif);
        }

        // Only JPEG and TIFF keep CMYK; everything else expects RGB.
        if (image.ColorSpace == ColorSpace.CMYK && target is not (TargetFormat.Jpg or TargetFormat.Tiff))
            image.ColorSpace = ColorSpace.sRGB;

        if (target == TargetFormat.Jpg && image.HasAlpha)
        {
            image.BackgroundColor = MagickColors.White;
            image.Alpha(AlphaAction.Remove);
        }

        if (quality is { } q) image.Quality = (uint)q;
        switch (target)
        {
            case TargetFormat.Avif:
                image.Settings.SetDefine(MagickFormat.Heic, "speed", ConvertPolicy.AvifSpeed.ToString(System.Globalization.CultureInfo.InvariantCulture));
                break;
            case TargetFormat.Ico:
                // ICO holds at most 256×256: write the usual icon sizes, scaled from the picture.
                image.Settings.SetDefine(MagickFormat.Icon, "auto-resize", "256,128,64,48,32,16");
                break;
        }
    }

    static HashSet<MagickFormat> ParseFormats(params string[] names)
    {
        var set = new HashSet<MagickFormat>();
        foreach (var n in names)
            if (Enum.TryParse<MagickFormat>(n, ignoreCase: true, out var f)) set.Add(f);
        return set;
    }

    static Dictionary<string, MagickFormat> BuildByExtension(params (string Ext, string Format)[] pairs)
    {
        var map = new Dictionary<string, MagickFormat>(StringComparer.OrdinalIgnoreCase);
        foreach (var (ext, name) in pairs)
            if (Enum.TryParse<MagickFormat>(name, ignoreCase: true, out var f)) map[ext] = f;
        return map;
    }
}
