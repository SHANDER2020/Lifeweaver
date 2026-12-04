using Lifeweaver.App;

namespace Lifeweaver.Tests;

public class InstallerTests
{
    [Fact]
    public void InstallPath_IsUnderProgramFiles() =>
        Assert.Equal(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Lifeweaver\Lifeweaver.exe"),
            Installer.InstallPath);

    [Fact]
    public void InstallPath_IsOutsideTheUserProfile()
    {
        // The elevated logon task runs this exe: it must not live in a user-writable profile folder.
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.False(Installer.InstallPath.StartsWith(profile + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(@"C:\Apps\Lifeweaver.exe", @"c:\apps\LIFEWEAVER.EXE", true)]
    [InlineData(@"C:\Apps\..\Apps\Lifeweaver.exe", @"C:\Apps\Lifeweaver.exe", true)]
    [InlineData(@"C:\Build\Lifeweaver.exe", @"C:\Apps\Lifeweaver.exe", false)]
    public void IsSamePath_IgnoresCaseAndNormalises(string a, string b, bool expected) =>
        Assert.Equal(expected, Installer.IsSamePath(a, b));

    [Theory]
    [InlineData(@"PC\user", @"pc\USER", true)]
    [InlineData(@"PC\user", @"PC\admin", false)]
    public void IsSameAccount_IgnoresCase(string a, string b, bool expected) =>
        Assert.Equal(expected, Installer.IsSameAccount(a, b));

    [Fact]
    public void RemoveMarkOfTheWeb_DeletesZoneIdentifierAndKeepsTheFile()
    {
        string path = Path.Combine(Path.GetTempPath(), $"lw-motw-{Guid.NewGuid():N}.exe");
        try
        {
            File.WriteAllText(path, "exe");
            File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
            Assert.True(File.Exists(path + ":Zone.Identifier"));

            Installer.RemoveMarkOfTheWeb(path);

            Assert.False(File.Exists(path + ":Zone.Identifier"));
            Assert.Equal("exe", File.ReadAllText(path));
            Installer.RemoveMarkOfTheWeb(path); // no stream: still fine
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void OtherInstances_ExcludesOwnProcessAndOtherSessions() =>
        Assert.Equal([3, 9], Installer.OtherInstances([(3, 1), (7, 1), (9, 1), (11, 2), (13, -1)], ownPid: 7, ownSessionId: 1));
}

public class LaunchArgsTests
{
    [Fact]
    public void NoArgs_RunsTray() => Assert.Equal(new LaunchArgs(LaunchCommand.Run, null), LaunchArgs.Parse([]));

    [Fact]
    public void Install_WithFor() =>
        Assert.Equal(new LaunchArgs(LaunchCommand.Install, @"PC\user"), LaunchArgs.Parse(["--install", "--for", @"PC\user"]));

    [Fact]
    public void Uninstall_IsCaseInsensitive() =>
        Assert.Equal(new LaunchArgs(LaunchCommand.Uninstall, null), LaunchArgs.Parse(["--UNINSTALL"]));

    [Fact]
    public void ForWithoutValue_IsIgnored() =>
        Assert.Equal(new LaunchArgs(LaunchCommand.Install, null), LaunchArgs.Parse(["--install", "--for"]));

    [Theory]
    [InlineData(LaunchCommand.Install, @"--install --for ""PC\user""")]
    [InlineData(LaunchCommand.Uninstall, @"--uninstall --for ""PC\user""")]
    public void ElevatedArguments_QuoteTheUser(LaunchCommand command, string expected) =>
        Assert.Equal(expected, LaunchArgs.ElevatedArguments(command, @"PC\user"));
}

public class LaunchArgsQuietTests
{
    [Fact]
    public void Quiet_IsParsedWithInstall() =>
        Assert.Equal(new LaunchArgs(LaunchCommand.Install, null, Quiet: true), LaunchArgs.Parse(["--install", "--QUIET"]));

    [Fact]
    public void Quiet_DefaultsToFalse() => Assert.False(LaunchArgs.Parse(["--uninstall"]).Quiet);
}
