using Lifeweaver.Converter;
using Lifeweaver.Core;

namespace Lifeweaver.Tests;

public class TargetFormatTests
{
    [Fact]
    public void All_IsTheSpecListWithoutHeic()
    {
        Assert.Equal(["PNG", "JPG", "WebP", "AVIF", "BMP", "TIFF", "GIF", "ICO"], TargetFormats.All.Select(TargetFormats.Name));
        Assert.DoesNotContain(TargetFormats.All, f => TargetFormats.Name(f).Contains("HEI", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("PNG", TargetFormat.Png)]
    [InlineData("jpg", TargetFormat.Jpg)]
    [InlineData("JPEG", TargetFormat.Jpg)]
    [InlineData(" webp ", TargetFormat.WebP)]
    [InlineData("tif", TargetFormat.Tiff)]
    [InlineData("ico", TargetFormat.Ico)]
    [InlineData("HEIC", TargetFormat.Png)]   // not writable: falls back to the default
    [InlineData("", TargetFormat.Png)]
    [InlineData(null, TargetFormat.Png)]
    [InlineData("bogus", TargetFormat.Png)]
    public void Parse(string? name, TargetFormat expected) => Assert.Equal(expected, TargetFormats.Parse(name));

    [Fact]
    public void Parse_RoundTripsEveryName()
    {
        foreach (var f in TargetFormats.All) Assert.Equal(f, TargetFormats.Parse(TargetFormats.Name(f)));
    }

    [Fact]
    public void Extensions_AreDistinctAndDotted()
    {
        var exts = TargetFormats.All.Select(TargetFormats.Extension).ToList();
        Assert.All(exts, e => Assert.StartsWith(".", e));
        Assert.Equal(exts.Count, exts.Distinct().Count());
        Assert.Equal(".jpg", TargetFormats.Extension(TargetFormat.Jpg));
    }

    [Fact]
    public void Lossy_AreJpgWebPAvif() =>
        Assert.Equal([TargetFormat.Jpg, TargetFormat.WebP, TargetFormat.Avif], TargetFormats.All.Where(TargetFormats.IsLossy));
}

public class OutputNamingTests
{
    static readonly string Dir = Path.Combine(Path.GetTempPath(), "lw-naming");

    [Fact]
    public void NextToOriginal_SwapsTheExtension() =>
        Assert.Equal(Path.Combine(Dir, "photo.png"), OutputNaming.Choose(Path.Combine(Dir, "photo.heic"), TargetFormat.Png, null, _ => false));

    [Fact]
    public void IntoFolder_KeepsTheName() =>
        Assert.Equal(@"D:\out\photo.jpg", OutputNaming.Choose(Path.Combine(Dir, "photo.webp"), TargetFormat.Jpg, @"D:\out", _ => false));

    [Fact]
    public void Collision_AddsUnderscoreNumbers()
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.Combine(Dir, "a.png"), Path.Combine(Dir, "a_2.png") };
        Assert.Equal(Path.Combine(Dir, "a_3.png"), OutputNaming.Choose(Path.Combine(Dir, "a.webp"), TargetFormat.Png, null, taken.Contains));
    }

    [Fact]
    public void SameFormatNextToOriginal_NeverTheSourceItself() =>
        // Even if the "taken" check missed the source, it is skipped: the original is never overwritten.
        Assert.Equal(Path.Combine(Dir, "pic_2.png"), OutputNaming.Choose(Path.Combine(Dir, "PIC.png").Replace("PIC", "pic"), TargetFormat.Png, null, _ => false));

    [Fact]
    public void CaseInsensitiveCollision()
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.Combine(Dir, "IMG.PNG") };
        Assert.Equal(Path.Combine(Dir, "img_2.png"), OutputNaming.Choose(Path.Combine(Dir, "img.gif"), TargetFormat.Png, null, taken.Contains));
    }

    [Fact]
    public void DottedNames_KeepAllButTheLastExtension() =>
        Assert.Equal(Path.Combine(Dir, "holiday.2024.01.webp"), OutputNaming.Choose(Path.Combine(Dir, "holiday.2024.01.jpg"), TargetFormat.WebP, null, _ => false));

    [Fact]
    public void Exhausted_Throws() =>
        Assert.Throws<IOException>(() => OutputNaming.Choose(Path.Combine(Dir, "x.jpg"), TargetFormat.Png, null, _ => true));
}

public class ConvertPolicyTests
{
    [Theory]
    [InlineData(TargetFormat.Gif, 5, true, true, true)]
    [InlineData(TargetFormat.WebP, 5, true, true, true)]
    [InlineData(TargetFormat.Tiff, 5, true, true, true)]
    [InlineData(TargetFormat.Tiff, 3, false, true, false)]   // multi-page TIFF → TIFF: pages kept as they are
    [InlineData(TargetFormat.Gif, 3, false, true, false)]
    [InlineData(TargetFormat.Png, 5, true, false, false)]    // first frame only
    [InlineData(TargetFormat.Jpg, 5, true, false, false)]
    [InlineData(TargetFormat.Avif, 5, true, false, false)]
    [InlineData(TargetFormat.Ico, 5, true, false, false)]
    [InlineData(TargetFormat.Bmp, 3, false, false, false)]
    [InlineData(TargetFormat.Gif, 1, false, false, false)]   // single frame: nothing to keep or coalesce
    public void Frames(TargetFormat target, int frames, bool animation, bool keepAll, bool coalesce) =>
        Assert.Equal(new FramePlan(keepAll, coalesce), ConvertPolicy.Frames(target, frames, animation));

    [Theory]
    [InlineData(TargetFormat.Jpg, 85, 85)]
    [InlineData(TargetFormat.WebP, 0, 1)]
    [InlineData(TargetFormat.Avif, 250, 100)]
    [InlineData(TargetFormat.Png, 10, ConvertPolicy.PngQuality)]
    public void Quality_MapsSliderOrFixedSetting(TargetFormat target, int slider, int expected) =>
        Assert.Equal(expected, ConvertPolicy.Quality(target, slider));

    [Theory]
    [InlineData(TargetFormat.Bmp)]
    [InlineData(TargetFormat.Tiff)]
    [InlineData(TargetFormat.Gif)]
    [InlineData(TargetFormat.Ico)]
    public void Quality_LosslessOthers_UseTheEncoderDefault(TargetFormat target) => Assert.Null(ConvertPolicy.Quality(target, 50));

    const long TwelveMp = 4000 * 3000;

    [Theory]
    [InlineData(16, TargetFormat.Png, TwelveMp, 4)]   // capped at 4 whatever the CPU
    [InlineData(4, TargetFormat.Png, TwelveMp, 2)]    // half the CPUs
    [InlineData(1, TargetFormat.Png, TwelveMp, 1)]
    [InlineData(16, TargetFormat.Avif, TwelveMp, 2)]  // AVIF's encoder is memory-hungry
    [InlineData(16, TargetFormat.Avif, 50_000_000, 1)]
    [InlineData(16, TargetFormat.Jpg, 50_000_000, 2)] // large photos: fewer at once
    [InlineData(16, TargetFormat.Jpg, 200_000_000, 1)]
    [InlineData(16, TargetFormat.WebP, 0, 4)]         // unknown size
    public void Parallelism(int cpus, TargetFormat target, long pixels, int expected) =>
        Assert.Equal(expected, ConvertPolicy.Parallelism(cpus, target, pixels));

    [Fact]
    public void Parallelism_TwelveMegapixelBatch_StaysWithinTheBudget()
    {
        foreach (var t in TargetFormats.All)
        {
            int n = ConvertPolicy.Parallelism(64, t, TwelveMp);
            Assert.True(n * TwelveMp * ConvertPolicy.EstimatedBytesPerPixel(t) <= ConvertPolicy.MemoryBudgetBytes, $"{t}: {n}");
        }
    }
}

public class ConvertTextsTests
{
    [Theory]
    [InlineData(1, "файл")]
    [InlineData(2, "файли")]
    [InlineData(4, "файли")]
    [InlineData(5, "файлів")]
    [InlineData(11, "файлів")]
    [InlineData(12, "файлів")]
    [InlineData(14, "файлів")]
    [InlineData(21, "файл")]
    [InlineData(22, "файли")]
    [InlineData(25, "файлів")]
    [InlineData(111, "файлів")]
    [InlineData(0, "файлів")]
    public void Files_UkrainianPlural(int n, string expected) => Assert.Equal(expected, ConvertTexts.Files(n));

    [Fact]
    public void Done_IsTheToastText()
    {
        Assert.Equal("✓ Конвертовано 20 файлів", ConvertTexts.Done(20));
        Assert.Equal("✓ Конвертовано 3 файли", ConvertTexts.Done(3));
        Assert.Equal("✓ Конвертовано 1 файл", ConvertTexts.Done(1));
    }

    [Theory]
    [InlineData(812, "812 Б")]
    [InlineData(4300, "4,2 КБ")]
    [InlineData(13_316_915, "12,7 МБ")]
    public void Size(long bytes, string expected) => Assert.Equal(expected, ConvertTexts.Size(bytes));

    [Fact]
    public void EveryError_HasAShortUkrainianReason()
    {
        foreach (ConvertError e in Enum.GetValues<ConvertError>())
        {
            string r = ConvertTexts.Reason(e);
            Assert.False(string.IsNullOrWhiteSpace(r));
            Assert.True(r.Length <= 40, r);
        }
        Assert.Equal("не зображення", ConvertTexts.Reason(ConvertError.NotAnImage));
    }
}

public sealed class FileCollectorTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "Lifeweaver.Tests", "collect-" + Guid.NewGuid().ToString("N"));

    public FileCollectorTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "sub", "deeper"));
        File.WriteAllText(Path.Combine(_root, "b.jpg"), "x");
        File.WriteAllText(Path.Combine(_root, "a.png"), "x");
        File.WriteAllText(Path.Combine(_root, "sub", "c.webp"), "x");
        File.WriteAllText(Path.Combine(_root, "sub", "deeper", "d.heic"), "x");
        var hidden = Path.Combine(_root, "hidden.gif");
        File.WriteAllText(hidden, "x");
        File.SetAttributes(hidden, FileAttributes.Hidden);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void Folder_IsRecursiveSortedAndSkipsHidden()
    {
        var files = FileCollector.Expand([_root]).Select(f => Path.GetRelativePath(_root, f)).ToList();
        Assert.Equal(["a.png", "b.jpg", Path.Combine("sub", "c.webp"), Path.Combine("sub", "deeper", "d.heic")], files);
    }

    [Fact]
    public void Duplicates_AndAlreadyListed_AreLeftOut()
    {
        string a = Path.Combine(_root, "a.png");
        var files = FileCollector.Expand([a, a.ToUpperInvariant(), _root], alreadyListed: [Path.Combine(_root, "b.jpg")]);
        Assert.Equal(3, files.Count);
        Assert.Equal(a, files[0], StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(files, f => f.EndsWith("b.jpg"));
    }

    [Fact]
    public void Missing_AndJunk_AreIgnored() =>
        Assert.Empty(FileCollector.Expand([Path.Combine(_root, "nope.png"), "", "  ", "\0bad"]));
}

public sealed class ConvertJobTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "Lifeweaver.Tests", "job-" + Guid.NewGuid().ToString("N"));

    public ConvertJobTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    string Source(string name)
    {
        string p = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, "source:" + name);
        return p;
    }

    /// <summary>Writes "converted:&lt;source name&gt;"; fails for names containing "bad", waits on a gate if given.</summary>
    sealed class FakeEngine(Func<string, CancellationToken, bool>? before = null) : IImageConverter
    {
        public int Calls;
        public int MaxConcurrent;
        int _running;

        public void Convert(string source, string destination, TargetFormat target, int quality, CancellationToken cancel)
        {
            Interlocked.Increment(ref Calls);
            int now = Interlocked.Increment(ref _running);
            InterlockedMax(ref MaxConcurrent, now);
            try
            {
                if (before is not null && !before(source, cancel)) throw new OperationCanceledException(cancel);
                if (Path.GetFileName(source).Contains("bad")) throw new ConvertFailedException(ConvertError.NotAnImage, "not an image");
                File.WriteAllText(destination, "converted:" + Path.GetFileName(source));
            }
            finally { Interlocked.Decrement(ref _running); }
        }

        static void InterlockedMax(ref int target, int value)
        {
            int seen;
            while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen) { }
        }
    }

    [Fact]
    public void SameStemDifferentFormats_GetDistinctNames_AndOriginalsStay()
    {
        var sources = new[] { Source("pic.webp"), Source("pic.heic"), Source("pic.png") };
        var result = ConvertJob.Run(sources, new ConvertRequest(TargetFormat.Png, 85, null, 3), new FakeEngine(), null, null, default);

        Assert.Equal(3, result.Converted);
        Assert.Empty(result.Failed);
        var outputs = Directory.GetFiles(_dir, "pic*.png").Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["pic.png", "pic_2.png", "pic_3.png", "pic_4.png"], outputs); // pic.png is the original: taken
        Assert.Equal("source:pic.png", File.ReadAllText(Path.Combine(_dir, "pic.png"))); // the original PNG is untouched
        Assert.Equal("source:pic.webp", File.ReadAllText(sources[0]));
        Assert.DoesNotContain(Directory.GetFiles(_dir), ConvertJob.IsTempFile);
    }

    [Fact]
    public void IntoFolder_CreatesIt_AndCollidesWithExistingFiles()
    {
        string outDir = Path.Combine(_dir, "out", "nested");
        Directory.CreateDirectory(outDir);
        File.WriteAllText(Path.Combine(outDir, "a.jpg"), "existing");
        var result = ConvertJob.Run([Source(Path.Combine("in", "a.webp"))], new ConvertRequest(TargetFormat.Jpg, 85, outDir, 1), new FakeEngine(), null, null, default);

        Assert.Equal(1, result.Converted);
        Assert.Equal("existing", File.ReadAllText(Path.Combine(outDir, "a.jpg")));
        Assert.Equal("converted:a.webp", File.ReadAllText(Path.Combine(outDir, "a_2.jpg")));
    }

    [Fact]
    public void Failures_AreReportedPerFile_AndLeaveNoTempFiles()
    {
        var sources = new[] { Source("ok1.gif"), Source("bad.txt"), Source("ok2.gif") };
        File.Delete(Source("gone.jpg"));
        var all = sources.Append(Path.Combine(_dir, "gone.jpg")).ToList();
        var finished = new List<ItemOutcome>();

        var result = ConvertJob.Run(all, new ConvertRequest(TargetFormat.Png, 85, null, 2), new FakeEngine(), null, o => { lock (finished) finished.Add(o); }, default);

        Assert.Equal(2, result.Converted);
        Assert.Equal(4, finished.Count);
        Assert.Equal([(1, ConvertError.NotAnImage), (3, ConvertError.SourceUnavailable)],
            result.Failed.Select(f => (f.Index, f.Error!.Value)).OrderBy(x => x.Index));
        Assert.DoesNotContain(Directory.GetFiles(_dir), ConvertJob.IsTempFile);
        Assert.False(result.Cancelled);
    }

    [Fact]
    public void Parallelism_IsRespected()
    {
        var sources = Enumerable.Range(0, 12).Select(i => Source($"f{i}.bmp")).ToList();
        var engine = new FakeEngine((_, _) => { Thread.Sleep(30); return true; });
        ConvertJob.Run(sources, new ConvertRequest(TargetFormat.Png, 85, null, 3), engine, null, null, default);
        Assert.Equal(12, engine.Calls);
        Assert.InRange(engine.MaxConcurrent, 1, 3);
    }

    [Fact]
    public void Cancel_StopsTheRest_AndRemovesPartialOutput()
    {
        var sources = Enumerable.Range(0, 10).Select(i => Source($"c{i}.webp")).ToList();
        using var cts = new CancellationTokenSource();
        var engine = new FakeEngine((source, cancel) =>
        {
            if (source.EndsWith("c1.webp")) cts.Cancel(); // cancelled while the second file is being converted
            return !cancel.IsCancellationRequested;
        });

        var result = ConvertJob.Run(sources, new ConvertRequest(TargetFormat.Png, 85, null, 1), engine, null, null, cts.Token);

        Assert.True(result.Cancelled);
        Assert.Equal(1, result.Converted);
        Assert.Equal(9, result.Failed.Count);
        Assert.All(result.Failed, f => Assert.Equal(ConvertError.Cancelled, f.Error));
        Assert.Equal(2, engine.Calls); // nothing started after the cancel
        Assert.Equal(["c0.png"], Directory.GetFiles(_dir, "*.png").Select(Path.GetFileName));
        Assert.DoesNotContain(Directory.GetFiles(_dir), ConvertJob.IsTempFile);
    }

    [Fact]
    public void Started_IsRaisedBeforeFinished_ForEachFile()
    {
        var sources = new[] { Source("s1.png"), Source("s2.png") };
        var events = new List<string>();
        ConvertJob.Run(sources, new ConvertRequest(TargetFormat.Jpg, 85, null, 1), new FakeEngine(),
            i => { lock (events) events.Add($"start {i}"); }, o => { lock (events) events.Add($"done {o.Index}"); }, default);
        Assert.Equal(["start 0", "done 0", "start 1", "done 1"], events);
    }

    [Theory]
    [InlineData(typeof(UnauthorizedAccessException), ConvertError.AccessDenied)]
    [InlineData(typeof(FileNotFoundException), ConvertError.SourceUnavailable)]
    [InlineData(typeof(OperationCanceledException), ConvertError.Cancelled)]
    [InlineData(typeof(OutOfMemoryException), ConvertError.TooLarge)]
    [InlineData(typeof(InvalidOperationException), ConvertError.Unknown)]
    public void Classify(Type exception, ConvertError expected) =>
        Assert.Equal(expected, ConvertJob.Classify((Exception)Activator.CreateInstance(exception)!));

    [Fact]
    public void Classify_DiskFull() =>
        Assert.Equal(ConvertError.DiskFull, ConvertJob.Classify(new IOException("full", unchecked((int)0x80070070))));
}

public class ConverterSettingsTests
{
    static string TempFile() => Path.Combine(Path.GetTempPath(), "Lifeweaver.Tests", Guid.NewGuid().ToString("N"), "settings.json");

    [Fact]
    public void Defaults_PngQuality85NextToOriginals()
    {
        var c = AppSettings.Load(TempFile()).Converter;
        Assert.Equal(TargetFormat.Png, c.TargetFormat);
        Assert.Equal(85, c.Quality);
        Assert.False(c.UseOutputFolder);
        Assert.Null(c.EffectiveOutputFolder);
    }

    [Fact]
    public void RoundTrip()
    {
        string p = TempFile();
        var s = new AppSettings();
        s.Converter.TargetFormat = TargetFormat.WebP;
        s.Converter.Quality = 70;
        s.Converter.UseOutputFolder = true;
        s.Converter.OutputFolder = @"D:\Converted";
        s.Save(p);

        var c = AppSettings.Load(p).Converter;
        Assert.Equal(TargetFormat.WebP, c.TargetFormat);
        Assert.Equal(70, c.Quality);
        Assert.Equal(@"D:\Converted", c.EffectiveOutputFolder);
        Assert.Contains("\"Target\": \"WebP\"", File.ReadAllText(p));
    }

    [Fact]
    public void OldFileWithoutConverter_LoadsWithDefaults_AndKeepsOtherSettings()
    {
        string p = TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, """{ "SaveFolder": "D:\\shots", "InstallDeclined": true }""");
        var s = AppSettings.Load(p);
        Assert.Equal(@"D:\shots", s.SaveFolder);
        Assert.True(s.InstallDeclined);
        Assert.Equal(TargetFormat.Png, s.Converter.TargetFormat);
    }

    [Fact]
    public void BadValues_AreRepaired_NotFatal()
    {
        string p = TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, """{ "SaveFolder": "D:\\shots", "Converter": { "Target": "HEIC", "Quality": 900, "UseOutputFolder": true, "OutputFolder": "" } }""");
        var s = AppSettings.Load(p);
        Assert.Equal(@"D:\shots", s.SaveFolder);
        Assert.Equal(TargetFormat.Png, s.Converter.TargetFormat);
        Assert.Equal(100, s.Converter.Quality);
        Assert.False(s.Converter.UseOutputFolder); // no folder: back to "next to originals"
    }

    [Fact]
    public void NullConverter_IsDefaults()
    {
        string p = TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, """{ "Converter": null }""");
        Assert.Equal(85, AppSettings.Load(p).Converter.Quality);
    }
}
