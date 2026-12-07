using System.Diagnostics;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Text.RegularExpressions;
using Lifeweaver.Ocr;
using Xunit.Abstractions;

namespace Lifeweaver.Tests;

/// <summary>
/// The real pipeline in the test host: models from the embedded payload, ONNX Runtime extracted, verified and loaded
/// by absolute path, text rendered headlessly with GDI+ (no window).
/// </summary>
public class OcrEndToEndTests(ITestOutputHelper output)
{
    /// <summary>A fixed folder, so repeated runs reuse (and re-verify) the extracted library instead of piling up copies.</summary>
    static readonly string NativeDirectory = Path.Combine(Path.GetTempPath(), "Lifeweaver.Tests", "ocr");

    static readonly string[] Lines =
    [
        "Відкрий файл settings.json у папці AppData",
        "The quick brown fox jumps over the lazy dog.",
        "Завантажено 3 з 12 файлів (45 MB) з GitHub",
    ];

    [Fact]
    public void Recognize_UkrainianAndEnglishScreenText()
    {
        using var bitmap = Render(Lines);
        var image = BgrImage.FromBitmap(bitmap);

        using var engine = OcrEngine.Load(NativeDirectory);
        OcrResult result = engine.Recognize(image);
        string text = result.Text;

        string expected = Normalize(string.Join("\n", Lines)), actual = Normalize(text);
        double cer = (double)Levenshtein(expected, actual) / expected.Length;
        output.WriteLine($"CER {cer:P2}\n{text}");
        Assert.True(cer <= 0.05, $"CER {cer:P1}; recognized:\n{text}");
        Assert.Equal(Lines.Length, text.Split("\r\n").Length);

        // Word boxes: inside the image, one per space-separated word, lines top to bottom, words left to right.
        var area = new Rectangle(0, 0, image.Width, image.Height);
        Assert.Equal(text.Split(["\r\n", " "], StringSplitOptions.None).Length, result.Words.Count);
        for (int i = 0; i < result.Words.Count; i++)
        {
            var w = result.Words[i];
            Assert.True(area.Contains(w.Bounds) && w.Bounds.Width > 0 && w.Bounds.Height > 0, $"{w}");
            if (i == 0) continue;
            var prev = result.Words[i - 1];
            if (prev.Line == w.Line) Assert.True(prev.Bounds.Right <= w.Bounds.Left + 2, $"{prev} / {w}");
            else Assert.True(prev.Bounds.Bottom <= w.Bounds.Top + 2, $"{prev} / {w}");
        }
        // The first word of the first line sits around where "Відкрий" was drawn.
        Assert.InRange(result.Words[0].Bounds.Left, 0, 24);

        // The only onnxruntime.dll in the process is the extracted one (never System32's older copy).
        using var self = Process.GetCurrentProcess();
        var loaded = self.Modules.Cast<ProcessModule>()
            .Where(m => string.Equals(m.ModuleName, OcrNative.FileName, StringComparison.OrdinalIgnoreCase))
            .Select(m => m.FileName).ToList();
        Assert.Equal([Path.Combine(NativeDirectory, OcrNative.FileName)], loaded, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Recognize_BlankImage_IsEmpty()
    {
        using var bitmap = new Bitmap(300, 100, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bitmap)) g.Clear(Color.White);

        using var engine = OcrEngine.Load(NativeDirectory);
        Assert.True(engine.Recognize(BgrImage.FromBitmap(bitmap)).IsEmpty);
    }

    /// <summary>Dark-on-light Segoe UI at 16 px with ClearType, like ordinary UI text.</summary>
    static Bitmap Render(string[] lines)
    {
        using var font = new Font("Segoe UI", 16, GraphicsUnit.Pixel);
        const int pad = 16, lineHeight = 26;
        int width;
        using (var probe = new Bitmap(1, 1))
        using (var g = Graphics.FromImage(probe))
            width = (int)lines.Max(l => g.MeasureString(l, font).Width) + 2 * pad;

        var bitmap = new Bitmap(width, lines.Length * lineHeight + 2 * pad, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.White);
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            for (int i = 0; i < lines.Length; i++) g.DrawString(lines[i], font, Brushes.Black, pad, pad + i * lineHeight);
        }
        return bitmap;
    }

    /// <summary>Line breaks to \n, whitespace runs collapsed, typographic look-alikes folded to ASCII.</summary>
    static string Normalize(string s)
    {
        s = s.Replace("\r\n", "\n").Replace('’', '\'').Replace('ʼ', '\'').Replace('—', '-').Replace('–', '-');
        return string.Join("\n", s.Split('\n').Select(l => Regex.Replace(l, @"\s+", " ").Trim()).Where(l => l.Length > 0));
    }

    static int Levenshtein(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) previous[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (int j = 1; j <= b.Length; j++)
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (previous, current) = (current, previous);
        }
        return previous[b.Length];
    }
}
