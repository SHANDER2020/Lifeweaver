using System.Runtime.ExceptionServices;
using Lifeweaver.Converter;
using Lifeweaver.Core;
using Lifeweaver.UI;

namespace Lifeweaver.Tests;

/// <summary>
/// The converter window, headless: it is created (handle included, so posted updates arrive) but never shown, and
/// nothing here starts a batch (its end toast would be a visible window). The engine is a fake.
/// </summary>
public class ConverterFormTests
{
    static void RunSta(Action body)
    {
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (Exception ex) { error = ExceptionDispatchInfo.Capture(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        error?.Throw();
    }

    static void PumpUntil(Func<bool> done, int timeoutMs = 5000)
    {
        var until = Environment.TickCount64 + timeoutMs;
        while (!done())
        {
            if (Environment.TickCount64 > until) throw new TimeoutException();
            Application.DoEvents();
            Thread.Sleep(5);
        }
    }

    sealed class NeverEngine : IImageConverter
    {
        public void Convert(string source, string destination, TargetFormat target, int quality, CancellationToken cancel) =>
            throw new InvalidOperationException("no batch in these tests");
    }

    static ConverterForm Create(AppSettings settings, Func<string, ProbeResult>? probe = null) =>
        new(settings, () => new NeverEngine(), () => { }, probe ?? (_ => new ProbeResult("PNG", 100, null)));

    [Fact]
    public void Opens_WithTheSavedChoices()
    {
        RunSta(() =>
        {
            var settings = new AppSettings();
            settings.Converter.TargetFormat = TargetFormat.WebP;
            settings.Converter.Quality = 42;
            using var form = Create(settings);

            Assert.True(form.QualityVisible); // WebP is lossy
            form.SelectFormat(TargetFormat.Png);
            Assert.False(form.QualityVisible);
            form.SelectFormat(TargetFormat.Avif);
            Assert.True(form.QualityVisible);
            Assert.False(form.Visible);
        });
    }

    [Fact]
    public void Keyboard_TabOrderStartsAtTheDropZone_AndReachesEveryControl()
    {
        RunSta(() =>
        {
            using var form = Create(new AppSettings());
            var order = form.TabOrder;
            Assert.StartsWith("Додати фото", order[0].AccessibleName);
            Assert.Contains(order, c => c is ListView { AccessibleName: "Файли для конвертації" });
            Assert.Contains(order, c => c is ComboBox);
            Assert.Contains(order, c => c is TrackBar);
            Assert.Contains(order, c => c is Button { Text: "&Конвертувати" });
            Assert.Equal("&Закрити", ((Button)order[^1]).Text);
            // Every button has a distinct Alt mnemonic.
            var mnemonics = form.Controls.Cast<Control>().Where(c => c is ButtonBase or Label)
                .Select(c => c.Text).Where(t => t.Contains('&')).Select(t => char.ToUpperInvariant(t[t.IndexOf('&') + 1])).ToList();
            Assert.Equal(mnemonics.Count, mnemonics.Distinct().Count());
        });
    }

    [Fact]
    public void AddPaths_ListsFilesRecursively_WithDetectedFormatSizeAndStatus()
    {
        string dir = Path.Combine(Path.GetTempPath(), "Lifeweaver.Tests", "form-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        File.WriteAllBytes(Path.Combine(dir, "a.heic"), new byte[2048]);
        File.WriteAllText(Path.Combine(dir, "sub", "notes.txt"), "text");
        try
        {
            RunSta(() =>
            {
                using var form = Create(new AppSettings(), p => p.EndsWith(".txt")
                    ? new ProbeResult(null, 0, ConvertError.NotAnImage)
                    : new ProbeResult("HEIC", 12_000_000, null));
                _ = form.Handle; // hidden window: posted updates can arrive
                form.AddPaths([dir]);
                PumpUntil(() => form.RowTexts.Count == 2 && form.RowTexts.All(r => r[1].Length > 0));

                var rows = form.RowTexts.OrderBy(r => r[0]).ToList();
                Assert.Equal(["a.heic", "HEIC", "2,0 КБ", "очікує"], rows[0]);
                Assert.Equal(["notes.txt", "—", "4 Б", "не зображення"], rows[1]);

                form.AddPaths([dir]); // the same files again: no duplicates
                Thread.Sleep(100);
                Application.DoEvents();
                Assert.Equal(2, form.RowTexts.Count);
                Assert.False(form.Visible);
            });
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}

public class ConvertItemTests
{
    [Fact]
    public void Lifecycle_StatusTexts()
    {
        var item = new ConvertItem(@"C:\photos\IMG_1.heic", 3_000_000);
        Assert.Equal("перевірка…", item.StatusText);
        Assert.False(item.IsConvertible);

        item.Checked(new ProbeResult("HEIC", 12_000_000, null));
        Assert.Equal(("HEIC", ItemState.Ready, "очікує"), (item.Format, item.State, item.StatusText));
        Assert.True(item.IsConvertible);

        item.Started();
        Assert.Equal("конвертується…", item.StatusText);
        Assert.False(item.IsConvertible);

        item.Finished(new ItemOutcome(0, @"C:\photos\IMG_1.png", null));
        Assert.Equal("✓ IMG_1.png", item.StatusText);
        Assert.True(item.IsConvertible); // can be converted again, e.g. to another format

        item.Queue();
        item.Finished(new ItemOutcome(0, null, ConvertError.DiskFull));
        Assert.Equal((ItemState.Failed, "✕ немає місця на диску"), (item.State, item.StatusText));

        item.Finished(new ItemOutcome(0, null, ConvertError.Cancelled));
        Assert.Equal((ItemState.Cancelled, "скасовано"), (item.State, item.StatusText));
    }

    [Fact]
    public void NotAnImage_IsNeverConverted()
    {
        var item = new ConvertItem(@"C:\x\readme.txt", 10);
        item.Checked(new ProbeResult(null, 0, ConvertError.NotAnImage));
        Assert.Equal((ItemState.NotImage, "не зображення", false), (item.State, item.StatusText, item.IsConvertible));
    }

    [Fact]
    public void Summary_Texts()
    {
        Assert.Equal("Готово 3 з 20", ConvertSummary.Progress(3, 20));
        var failed = new List<ItemOutcome> { new(1, null, ConvertError.Damaged), new(2, null, ConvertError.Cancelled) };
        Assert.Equal("Конвертовано 5 файлів, не вдалося 1 — причини у списку, скасовано.", ConvertSummary.AfterBatch(new BatchResult(5, failed, true)));
        Assert.Equal("Конвертовано 2 файли.", ConvertSummary.AfterBatch(new BatchResult(2, [], false)));

        var a = new ConvertItem(@"C:\a.png", 1);
        var b = new ConvertItem(@"C:\b.txt", 1);
        b.Checked(new ProbeResult(null, 0, ConvertError.NotAnImage));
        Assert.Equal("Список порожній", ConvertSummary.ListLine([]));
        Assert.Equal("2 файли, з них 1 — не зображення", ConvertSummary.ListLine([a, b]));
    }
}

/// <summary>The review fixes in the window: a throwing probe, clearing mid-add, closing mid-batch. Headless, no batch toast.</summary>
public class ConverterFormRobustnessTests
{
    static void RunSta(Action body)
    {
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (Exception ex) { error = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        error?.Throw();
    }

    static void PumpUntil(Func<bool> done, int timeoutMs = 5000)
    {
        var until = Environment.TickCount64 + timeoutMs;
        while (!done())
        {
            if (Environment.TickCount64 > until) throw new TimeoutException();
            Application.DoEvents();
            Thread.Sleep(5);
        }
    }

    static string MakeFolder(params string[] names)
    {
        string dir = Path.Combine(Path.GetTempPath(), "Lifeweaver.Tests", "form-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        foreach (var n in names) File.WriteAllBytes(Path.Combine(dir, n), new byte[16]);
        return dir;
    }

    sealed class NeverEngine : IImageConverter
    {
        public void Convert(string source, string destination, TargetFormat target, int quality, CancellationToken cancel) =>
            throw new InvalidOperationException("no batch in these tests");
    }

    [Fact]
    public void AThrowingProbe_FailsOnlyThatFile_AndTheRestAreChecked()
    {
        string dir = MakeFolder(Enumerable.Range(1, 40).Select(i => $"img{i:00}.png").Append("boom.png").ToArray());
        try
        {
            RunSta(() =>
            {
                using var form = new ConverterForm(new AppSettings(), () => new NeverEngine(), () => { },
                    p => Path.GetFileName(p) == "boom.png" ? throw new ArgumentException("empty stream") : new ProbeResult("PNG", 100, null));
                _ = form.Handle;
                form.AddPaths([dir]);
                PumpUntil(() => form.RowTexts.Count == 41 && form.RowTexts.All(r => r[3] != "перевірка…"));
                var boom = form.RowTexts.Single(r => r[0] == "boom.png");
                Assert.Equal(ConvertTexts.Reason(ConvertError.Unknown), boom[3]);
                Assert.Equal(40, form.RowTexts.Count(r => r[3] == "очікує"));
            });
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void ClearingWhileAdding_LeavesNoStuckRows_AndLaterAddsWork()
    {
        string slow = MakeFolder("a1.png", "a2.png", "a3.png");
        string next = MakeFolder("b1.png");
        using var gate = new ManualResetEventSlim();
        try
        {
            RunSta(() =>
            {
                using var form = new ConverterForm(new AppSettings(), () => new NeverEngine(), () => { }, p =>
                {
                    if (Path.GetFileName(p).StartsWith('a')) gate.Wait(5000); // the first add is still checking when the list is cleared
                    return new ProbeResult("PNG", 100, null);
                });
                _ = form.Handle;
                form.AddPaths([slow]);
                PumpUntil(() => form.RowTexts.Count == 3);
                form.ClearListForTest();
                Assert.Empty(form.RowTexts);

                form.AddPaths([next]);
                gate.Set(); // the old add finishes now: its results must not come back
                PumpUntil(() => form.RowTexts.Count == 1 && form.RowTexts[0][3] == "очікує");
                Thread.Sleep(150);
                Application.DoEvents();
                Assert.Equal([["b1.png", "PNG", "16 Б", "очікує"]], form.RowTexts);
                Assert.False(form.IsChecking);
            });
        }
        finally
        {
            Directory.Delete(slow, recursive: true);
            Directory.Delete(next, recursive: true);
        }
    }

    [Theory]
    [InlineData(CloseReason.WindowsShutDown, false)]
    [InlineData(CloseReason.TaskManagerClosing, false)]
    [InlineData(CloseReason.ApplicationExitCall, false)]
    [InlineData(CloseReason.UserClosing, true)]
    public void ClosingMidBatch_IsVetoedOnlyWhenTheUserClosed(CloseReason reason, bool vetoed)
    {
        RunSta(() =>
        {
            using var form = new ConverterForm(new AppSettings(), () => new NeverEngine(), () => { }, _ => new ProbeResult("PNG", 1, null));
            _ = form.Handle;
            form.SimulateBusyForTest();
            var e = new FormClosingEventArgs(reason, cancel: false);
            form.RaiseFormClosingForTest(e);
            Assert.Equal(vetoed, e.Cancel);
            Assert.True(form.BatchCancelRequested);
        });
    }
}
