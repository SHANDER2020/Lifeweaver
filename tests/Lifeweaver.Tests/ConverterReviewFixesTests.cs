using Lifeweaver.Converter;
using Lifeweaver.Core;

namespace Lifeweaver.Tests;

public class OutputFolderRootingTests
{
    [Theory]
    [InlineData(@"D:\out", true)]
    [InlineData(@"\\server\share\out", true)]
    [InlineData(@"out", false)]
    [InlineData(@"..\out", false)]
    [InlineData(@"\out", false)]   // rooted on the current drive: still depends on the current directory
    [InlineData(@"D:out", false)]  // relative to D:'s current directory
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData(null, false)]
    public void IsUsableFolder_OnlyFullPaths(string? folder, bool usable) =>
        Assert.Equal(usable, OutputNaming.IsUsableFolder(folder));

    [Fact]
    public void RelativeFolder_FallsBackToNextToTheOriginal()
    {
        string source = Path.Combine(Path.GetTempPath(), "lw-rooting", "photo.heic");
        Assert.Equal(Path.ChangeExtension(source, ".png"), OutputNaming.Choose(source, TargetFormat.Png, @"relative\out", _ => false));
        Assert.Equal(Path.GetDirectoryName(source), OutputNaming.Folder(source, "out"));
        Assert.Equal(@"D:\out", OutputNaming.Folder(source, @" D:\out "));
    }

    [Fact]
    public void Settings_RelativeFolder_IsNotUsed()
    {
        string p = Path.Combine(Path.GetTempPath(), "Lifeweaver.Tests", Guid.NewGuid().ToString("N"), "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, """{ "Converter": { "UseOutputFolder": true, "OutputFolder": "converted" } }""");
        var c = AppSettings.Load(p).Converter;
        Assert.False(c.UseOutputFolder);
        Assert.Null(c.EffectiveOutputFolder);
        Assert.Equal("converted", c.OutputFolder); // kept for the text box, just not used

        c.UseOutputFolder = true;
        Assert.Null(c.EffectiveOutputFolder);
        c.OutputFolder = @"D:\Converted";
        Assert.Equal(@"D:\Converted", c.EffectiveOutputFolder);
    }
}

public sealed class TempJournalTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "Lifeweaver.Tests", "journal-" + Guid.NewGuid().ToString("N"));
    readonly TempJournal _journal;

    public TempJournalTests()
    {
        Directory.CreateDirectory(_dir);
        _journal = new TempJournal(Path.Combine(_dir, "state", "converter-temp.txt"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    string Temp(string name = "photo.png") => Path.Combine(_dir, $"{name}.{Guid.NewGuid():N}.lifeweaver-tmp");

    [Fact]
    public void CleanUp_DeletesListedLeftovers_ThenTheList()
    {
        string a = Temp(), b = Temp("b.jpg"), gone = Temp();
        File.WriteAllText(a, "half");
        File.WriteAllText(b, "half");
        foreach (var t in new[] { a, b, gone }) _journal.Add(t);

        Assert.Equal(2, _journal.CleanUp());
        Assert.False(File.Exists(a));
        Assert.False(File.Exists(b));
        Assert.False(File.Exists(_journal.FilePath));
        Assert.Equal(0, _journal.CleanUp()); // nothing listed: nothing to do
    }

    [Fact]
    public void CleanUp_KeepsFilesInUse_ForNextTime()
    {
        string busy = Temp();
        _journal.Add(busy);
        using (new FileStream(busy, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal(0, _journal.CleanUp());
            Assert.Equal([busy], File.ReadAllLines(_journal.FilePath));
        }
        Assert.Equal(1, _journal.CleanUp());
        Assert.False(File.Exists(busy));
    }

    [Fact]
    public void CleanUp_NeverDeletesAnythingButOurTempNames()
    {
        string victim = Path.Combine(_dir, "important.docx");
        string lookalike = Path.Combine(_dir, "notes.lifeweaver-tmp"); // no guid: not a name the job makes
        File.WriteAllText(victim, "keep");
        File.WriteAllText(lookalike, "keep");
        Directory.CreateDirectory(Path.GetDirectoryName(_journal.FilePath)!);
        File.WriteAllLines(_journal.FilePath, [victim, lookalike, "relative.0123456789abcdef0123456789abcdef.lifeweaver-tmp", ""]);

        Assert.Equal(0, _journal.CleanUp());
        Assert.True(File.Exists(victim));
        Assert.True(File.Exists(lookalike));
    }

    [Fact]
    public void ConvertJob_RecordsEachTempFileBeforeWriting_AndCleansUpAtTheEnd()
    {
        string src = Path.Combine(_dir, "in.webp");
        File.WriteAllText(src, "x");
        var seen = new List<string>();
        var engine = new RecordingEngine(dest => seen.Add(File.Exists(_journal.FilePath) ? File.ReadAllText(_journal.FilePath) : ""));

        var result = ConvertJob.Run([src], new ConvertRequest(TargetFormat.Png, 85, null, 1), engine, null, null, default, _journal);

        Assert.Equal(1, result.Converted);
        Assert.Contains(engine.Destination!, Assert.Single(seen)); // listed before the engine wrote it
        Assert.False(File.Exists(_journal.FilePath)); // the batch is over: nothing left to remember
    }

    sealed class RecordingEngine(Action<string> before) : IImageConverter
    {
        public string? Destination;
        public void Convert(string source, string destination, TargetFormat target, int quality, CancellationToken cancel)
        {
            Destination = destination;
            before(destination);
            File.WriteAllText(destination, "converted");
        }
    }
}
