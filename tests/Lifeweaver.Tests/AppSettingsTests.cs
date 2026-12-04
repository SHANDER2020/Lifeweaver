using Lifeweaver.Core;

namespace Lifeweaver.Tests;

public class AppSettingsTests
{
    [Fact]
    public void Settings_MissingFile_Defaults()
    {
        var s = AppSettings.Load(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"));
        Assert.EndsWith(@"Pictures\Screenshots", s.SaveFolder);
    }

    [Fact]
    public void Settings_CorruptFile_Defaults()
    {
        var p = Path.GetTempFileName();
        File.WriteAllText(p, "{not json");
        Assert.Equal(AppSettings.DefaultSaveFolder, AppSettings.Load(p).SaveFolder);
    }

    [Fact]
    public void Settings_RoundTrip()
    {
        var p = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString(), "s.json");
        new AppSettings { SaveFolder = @"D:\x" }.Save(p);
        var s = AppSettings.Load(p);
        Assert.Equal(@"D:\x", s.SaveFolder);
    }

    [Fact]
    public void Settings_OldFileWithAutostartKey_StillLoads()
    {
        var p = Path.GetTempFileName();
        File.WriteAllText(p, """{ "SaveFolder": "D:\\old", "Autostart": false }""");
        Assert.Equal(@"D:\old", AppSettings.Load(p).SaveFolder);
    }

    [Fact]
    public void Settings_Save_DoesNotWriteAutostart()
    {
        var p = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString(), "s.json");
        new AppSettings().Save(p);
        Assert.DoesNotContain("Autostart", File.ReadAllText(p));
    }
}

public class AppSettingsInstallDeclinedTests
{
    [Fact]
    public void InstallDeclined_DefaultsToFalse() =>
        Assert.False(AppSettings.Load(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json")).InstallDeclined);

    [Fact]
    public void InstallDeclined_RoundTrips()
    {
        var p = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString(), "s.json");
        new AppSettings { InstallDeclined = true }.Save(p);
        Assert.True(AppSettings.Load(p).InstallDeclined);
    }
}
