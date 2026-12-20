using System.Diagnostics;
using ImageMagick;
using Lifeweaver.Converter;
using Xunit.Abstractions;

namespace Lifeweaver.Tests;

/// <summary>
/// The real converter in the test host: ImageMagick extracted from the embedded payload, SHA-256 verified and loaded by
/// absolute path; inputs generated with ImageMagick itself (HEIC from a committed fixture: the bundled build cannot
/// encode HEIC). Headless: no window.
/// </summary>
public sealed class ConverterEndToEndTests : IDisposable
{
    /// <summary>A fixed folder, so repeated runs reuse (and re-verify) the extracted library instead of piling up copies.</summary>
    static readonly string NativeDirectory = Path.Combine(Path.GetTempPath(), "Lifeweaver.Tests", "magick");
    static readonly string HeicFixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "gradient-96x64.heic");

    readonly string _dir = Path.Combine(Path.GetTempPath(), "Lifeweaver.Tests", "convert-" + Guid.NewGuid().ToString("N"));
    readonly ITestOutputHelper _output;
    readonly MagickConverter _engine = new();

    public ConverterEndToEndTests(ITestOutputHelper output)
    {
        _output = output;
        MagickConverter.EnsureLoaded(NativeDirectory);
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    string Path_(string name) => Path.Combine(_dir, name);

    /// <summary>
    /// Red at the top to blue at the bottom; with <paramref name="alpha"/>, opaque at the top and transparent at the
    /// bottom. Built from raw pixels: the sandbox policy denies ImageMagick's pseudo formats (gradient:, xc:…).
    /// </summary>
    internal static MagickImage Gradient(uint w, uint h, bool alpha)
    {
        var pixels = new byte[w * h * 4];
        for (uint y = 0; y < h; y++)
        {
            byte t = (byte)(h > 1 ? 255 * y / (h - 1) : 0);
            for (uint x = 0; x < w; x++)
            {
                long at = (y * w + x) * 4;
                pixels[at] = (byte)(255 - t);
                pixels[at + 1] = 0;
                pixels[at + 2] = t;
                pixels[at + 3] = alpha ? (byte)(255 - t) : (byte)255;
            }
        }
        var img = new MagickImage(pixels, new PixelReadSettings(w, h, StorageType.Char, PixelMapping.RGBA));
        if (!alpha) img.Alpha(AlphaAction.Off);
        return img;
    }

    string MakeWebP(string name = "photo.webp")
    {
        using var img = Gradient(160, 100, alpha: true);
        img.Write(Path_(name), MagickFormat.WebP);
        return Path_(name);
    }

    string MakeAnimatedWebP()
    {
        using var frames = new MagickImageCollection();
        for (int k = 0; k < 4; k++)
        {
            var f = Gradient(80, 60, alpha: false);
            if (k % 2 == 1) f.Negate();
            f.AnimationDelay = 20;
            frames.Add(f);
        }
        frames.Write(Path_("anim.webp"), MagickFormat.WebP);
        return Path_("anim.webp");
    }

    string CopyHeic()
    {
        string p = Path_("phone.heic");
        File.Copy(HeicFixture, p);
        return p;
    }

    BatchResult Run(IReadOnlyList<string> sources, TargetFormat target, int parallel = 2, string? folder = null) =>
        ConvertJob.Run(sources, new ConvertRequest(target, 85, folder, parallel), _engine, null, null, default);

    static MagickFormat FormatOf(string path)
    {
        using var s = File.OpenRead(path);
        return new MagickImageInfo(s).Format;
    }

    [Theory]
    [InlineData(TargetFormat.Png, MagickFormat.Png)]
    [InlineData(TargetFormat.Jpg, MagickFormat.Jpeg)]
    public void WebPAndHeic_ToPngAndJpg(TargetFormat target, MagickFormat expected)
    {
        var result = Run([MakeWebP(), CopyHeic()], target);

        Assert.Equal(2, result.Converted);
        Assert.Empty(result.Failed);
        string ext = TargetFormats.Extension(target);
        foreach (var (name, w, h) in new[] { ("photo", 160u, 100u), ("phone", 96u, 64u) })
        {
            string output = Path_(name + ext);
            Assert.True(File.Exists(output), output);
            Assert.Equal(expected, FormatOf(output));
            using var img = new MagickImage(output);
            Assert.Equal((w, h), (img.Width, img.Height));
            if (target == TargetFormat.Jpg) Assert.False(img.HasAlpha);
        }
        // Originals are untouched.
        Assert.Equal(MagickFormat.WebP, FormatOf(Path_("photo.webp")));
        Assert.Equal(File.ReadAllBytes(HeicFixture), File.ReadAllBytes(Path_("phone.heic")));
    }

    [Fact]
    public void LoadsOnlyTheExtractedNativeLibrary()
    {
        Assert.True(MagickConverter.Library.IsLoaded);
        using var self = Process.GetCurrentProcess();
        var loaded = self.Modules.Cast<ProcessModule>()
            .Where(m => string.Equals(m.ModuleName, MagickConverter.NativeFileName, StringComparison.OrdinalIgnoreCase))
            .Select(m => m.FileName).ToList();
        Assert.Equal([Path.Combine(NativeDirectory, MagickConverter.NativeFileName)], loaded, StringComparer.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(AppContext.BaseDirectory, MagickConverter.NativeFileName))); // nothing next to the binaries
    }

    [Fact]
    public void EveryTarget_IsWritableByTheBundledBuild_AndHeicIsNot()
    {
        foreach (var t in TargetFormats.All)
            Assert.True(MagickFormatInfo.Create(MagickConverter.Encoder(t))?.SupportsWriting, $"{t}");
        Assert.False(MagickFormatInfo.Create(MagickFormat.Heic)?.SupportsWriting); // why HEIC is input-only
        Assert.True(MagickFormatInfo.Create(MagickFormat.Heic)?.SupportsReading);
    }

    [Fact]
    public void EveryTarget_ConvertsAStillPicture()
    {
        string src = MakeWebP();
        foreach (var t in TargetFormats.All)
        {
            var result = Run([src], t);
            Assert.True(result.Converted == 1, $"{t}: {string.Join(", ", result.Failed.Select(f => f.Error))}");
            // Read back the way the converter itself detects inputs (the output is a valid input of the same format).
            var probe = MagickConverter.Probe(Path_("photo" + TargetFormats.Extension(t)));
            Assert.Equal(TargetFormats.Name(t), probe.Format);
        }
    }

    [Fact]
    public void JpgFromAlpha_IsFlattenedOnWhite()
    {
        string src = Path_("alpha.png");
        using (var img = Gradient(64, 64, alpha: true)) img.Write(src, MagickFormat.Png);
        Assert.Equal(1, Run([src], TargetFormat.Jpg).Converted);

        using var jpg = new MagickImage(Path_("alpha.jpg"));
        var bottom = jpg.GetPixels().GetPixel(32, 63).ToColor()!; // fully transparent there
        Assert.True(bottom.R > 240 && bottom.G > 240 && bottom.B > 240, bottom.ToString());
    }

    [Fact]
    public void ExifOrientation_IsAppliedAndReset()
    {
        string src = Path_("rotated.jpg");
        using (var img = Gradient(300, 200, alpha: false))
        {
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.Orientation, (ushort)6); // "rotate 90° clockwise to view"
            img.SetProfile(exif);
            img.Orientation = ImageMagick.Orientation.RightTop;
            img.Write(src, MagickFormat.Jpeg);
        }

        foreach (var t in new[] { TargetFormat.Jpg, TargetFormat.Png, TargetFormat.WebP })
        {
            Assert.Equal(1, Run([src], t).Converted);
            using var output = new MagickImage(Path_("rotated" + (t == TargetFormat.Jpg ? "_2" : "") + TargetFormats.Extension(t)));
            Assert.Equal((200u, 300u), (output.Width, output.Height));
            Assert.True(output.Orientation is ImageMagick.Orientation.TopLeft or ImageMagick.Orientation.Undefined, $"{t}: {output.Orientation}");
            var tag = output.GetExifProfile()?.GetValue(ExifTag.Orientation);
            Assert.True(tag is null || tag.Value == 1, $"{t}: EXIF orientation {tag?.Value}");
        }
    }

    [Fact]
    public void AnimatedWebP_KeepsFramesForGifAndWebP_FirstFrameOtherwise()
    {
        string src = MakeAnimatedWebP();
        Assert.Equal(1, Run([src], TargetFormat.Gif).Converted);
        Assert.Equal(1, Run([src], TargetFormat.Png).Converted);
        Assert.Equal(1, Run([src], TargetFormat.WebP).Converted);

        using (var gif = new MagickImageCollection(Path_("anim.gif"))) Assert.Equal(4, gif.Count);
        using (var png = new MagickImageCollection(Path_("anim.png"))) Assert.Single(png);
        using (var webp = new MagickImageCollection(Path_("anim_2.webp"))) Assert.Equal(4, webp.Count);
    }

    [Fact]
    public void MultiPageTiff_KeepsPagesForTiff_FirstPageForJpg()
    {
        string src = Path_("scan.tiff");
        using (var pages = new MagickImageCollection())
        {
            for (int k = 0; k < 3; k++) pages.Add(Gradient(50, 40, alpha: false));
            pages.Write(src, MagickFormat.Tiff);
        }
        Assert.Equal(1, Run([src], TargetFormat.Tiff).Converted);
        Assert.Equal(1, Run([src], TargetFormat.Jpg).Converted);
        using (var tiff = new MagickImageCollection(Path_("scan_2.tiff"))) Assert.Equal(3, tiff.Count);
        using (var jpg = new MagickImageCollection(Path_("scan.jpg"))) Assert.Single(jpg);
    }

    [Fact]
    public void Ico_FromALargePicture_IsAtMost256()
    {
        string src = Path_("big.png");
        using (var img = Gradient(1000, 600, alpha: true)) img.Write(src, MagickFormat.Png);
        Assert.Equal(1, Run([src], TargetFormat.Ico).Converted);
        using var ico = new MagickImageCollection(Path_("big.ico"));
        Assert.True(ico.Count >= 1);
        Assert.All(ico, i => Assert.True(i.Width <= 256 && i.Height <= 256));
    }

    [Fact]
    public void Probe_DetectsByContent_AndRejectsNonImages()
    {
        string misnamed = MakeWebP("really-webp.png");
        File.WriteAllText(Path_("notes.txt"), "just some text, definitely not a picture");
        File.WriteAllText(Path_("fake.jpg"), "text pretending to be a JPEG");
        File.WriteAllText(Path_("vector.svg"), """<svg xmlns="http://www.w3.org/2000/svg" width="10" height="10"/>""");

        var webp = MagickConverter.Probe(misnamed);
        Assert.Equal("WebP", webp.Format);
        Assert.Equal(160 * 100, webp.Pixels);
        Assert.Equal("HEIC", MagickConverter.Probe(CopyHeic()).Format);
        foreach (var name in new[] { "notes.txt", "fake.jpg", "vector.svg" })
            Assert.Equal(ConvertError.NotAnImage, MagickConverter.Probe(Path_(name)).Error);
        Assert.Equal(ConvertError.SourceUnavailable, MagickConverter.Probe(Path_("missing.png")).Error);

        var result = Run([Path_("notes.txt"), misnamed], TargetFormat.Jpg);
        Assert.Equal(1, result.Converted);
        Assert.Equal(ConvertError.NotAnImage, Assert.Single(result.Failed).Error);
        Assert.True(File.Exists(Path_("really-webp.jpg")));
    }

    [Fact]
    public void Damaged_IsReportedAsSuch()
    {
        string src = MakeWebP("cut.webp");
        byte[] all = File.ReadAllBytes(src);
        File.WriteAllBytes(src, all[..(all.Length / 2)]);
        var result = Run([src], TargetFormat.Png);
        Assert.Equal(0, result.Converted);
        var error = Assert.Single(result.Failed).Error;
        _output.WriteLine($"truncated WebP: {error}");
        Assert.True(error is ConvertError.Damaged or ConvertError.NotAnImage, $"{error}");
        Assert.DoesNotContain(Directory.GetFiles(_dir), ConvertJob.IsTempFile);
    }

    [Fact]
    public void Cancel_MidBatch_LeavesNoPartialFiles()
    {
        var sources = Enumerable.Range(0, 6).Select(i => MakeWebP($"c{i}.webp")).ToList();
        using var cts = new CancellationTokenSource();
        int done = 0;
        var result = ConvertJob.Run(sources, new ConvertRequest(TargetFormat.Avif, 60, null, 1), _engine, null,
            _ => { if (Interlocked.Increment(ref done) == 2) cts.Cancel(); }, cts.Token);

        Assert.True(result.Cancelled);
        Assert.Equal(2, result.Converted);
        Assert.Equal(2, Directory.GetFiles(_dir, "*.avif").Length);
        Assert.DoesNotContain(Directory.GetFiles(_dir), ConvertJob.IsTempFile);
    }
}
