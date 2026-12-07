using Lifeweaver.Core;

namespace Lifeweaver.Tests;

public class LogTests
{
    static string TempLog() => Path.Combine(Path.GetTempPath(), "LifeweaverLogTests", Guid.NewGuid().ToString(), "log.txt");

    [Fact]
    public void AppendTo_CreatesDirectoryAndAppendsLines()
    {
        var path = TempLog();
        Log.AppendTo(path, "first", maxBytes: 1024);
        Log.AppendTo(path, "second", maxBytes: 1024);
        var lines = File.ReadAllLines(path);
        Assert.Equal(2, lines.Length);
        Assert.EndsWith("first", lines[0]);
        Assert.EndsWith("second", lines[1]);
    }

    [Fact]
    public void AppendTo_RollsOverAtCap()
    {
        var path = TempLog();
        Log.AppendTo(path, new string('x', 200), maxBytes: 100);
        Log.AppendTo(path, "fresh", maxBytes: 100);
        string old = Path.ChangeExtension(path, ".old.txt");
        Assert.True(File.Exists(old));
        Assert.Contains(new string('x', 200), File.ReadAllText(old));
        Assert.Single(File.ReadAllLines(path));
        Assert.EndsWith("fresh", File.ReadAllText(path).TrimEnd());
    }

    [Fact]
    public void AppendTo_NeverThrows_OnInvalidPath() =>
        Log.AppendTo("Z:\\<>|?*\\log.txt", "x", maxBytes: 100); // invalid characters: must be swallowed

    [Fact]
    public void AppDataPath_IsUnderAppDataLifeweaver() =>
        Assert.Equal(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Lifeweaver", "log.txt"),
            Log.AppDataPath);

    [Fact]
    public void Tests_LogToATemporaryFile_NotTheRealLog()
    {
        Assert.NotEqual(Log.AppDataPath, Log.DefaultPath, StringComparer.OrdinalIgnoreCase);
        Assert.StartsWith(Path.GetTempPath(), Log.DefaultPath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AppendTo_IsSafeFromManyThreads()
    {
        var path = TempLog();
        Parallel.For(0, 50, i => Log.AppendTo(path, $"line {i}", maxBytes: 1 << 20));
        Assert.Equal(50, File.ReadAllLines(path).Length);
    }
}
