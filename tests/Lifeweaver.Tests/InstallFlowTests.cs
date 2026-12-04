using System.Security.Claims;
using Lifeweaver.App;

namespace Lifeweaver.Tests;

public class InstallFlowTests
{
    [Theory]
    //          fromInstallPath taskRegistered isAdmin declined
    [InlineData(false, false, true, false, StartupChoice.OfferInstall)] // downloaded exe, admin, never asked
    [InlineData(false, false, true, true, StartupChoice.RunTray)]       // answered "Ні" before: never ask again
    [InlineData(false, false, false, false, StartupChoice.RunTray)]     // standard account: runs portable
    [InlineData(false, true, true, false, StartupChoice.RunTray)]       // already installed: this copy just runs
    [InlineData(true, false, true, false, StartupChoice.RunTray)]       // the installed exe never asks
    [InlineData(true, true, true, false, StartupChoice.RunTray)]
    public void OnStart_OffersInstallOnlyToAnAdminWithANonInstalledCopy(
        bool fromInstallPath, bool taskRegistered, bool isAdmin, bool declined, StartupChoice expected) =>
        Assert.Equal(expected, InstallFlow.OnStart(fromInstallPath, taskRegistered, isAdmin, declined));

    [Theory]
    //          turnOn fromInstallPath elevated
    [InlineData(true, true, true, AutostartAction.Register)]       // elevated installed exe: register it directly
    [InlineData(true, true, false, AutostartAction.RunInstaller)]  // not elevated: schtasks needs admin → runas --install
    [InlineData(true, false, true, AutostartAction.RunInstaller)]  // never register a non-installed exe
    [InlineData(true, false, false, AutostartAction.RunInstaller)]
    [InlineData(false, true, true, AutostartAction.Remove)]
    [InlineData(false, false, true, AutostartAction.Remove)]
    [InlineData(false, true, false, AutostartAction.RunUninstaller)] // not elevated: runas --uninstall
    [InlineData(false, false, false, AutostartAction.RunUninstaller)]
    public void OnAutostartToggled_NeverRegistersANonInstalledExe_AndElevatesWhenNeeded(
        bool turnOn, bool fromInstallPath, bool elevated, AutostartAction expected) =>
        Assert.Equal(expected, InstallFlow.OnAutostartToggled(turnOn, fromInstallPath, elevated));

    [Theory]
    [InlineData(false, true, true)]   // portable copy, admin account: offer "Встановити…"
    [InlineData(false, false, false)] // standard account cannot install
    [InlineData(true, true, false)]   // already the installed copy
    public void ShowInstallMenuItem(bool fromInstallPath, bool isAdmin, bool expected) =>
        Assert.Equal(expected, InstallFlow.ShowInstallMenuItem(fromInstallPath, isAdmin));

    [Theory]
    [InlineData(false, null, false, PrivilegedStep.RelaunchElevated)]
    [InlineData(false, null, true, PrivilegedStep.FailNotElevated)]          // --quiet never prompts for UAC
    [InlineData(false, @"PC\user", false, PrivilegedStep.FailNotElevated)]   // the runas relaunch, yet not elevated: no loop
    [InlineData(true, null, false, PrivilegedStep.Run)]                      // already elevated, no --for: for the current user
    [InlineData(true, null, true, PrivilegedStep.Run)]                       // CI: elevated --install --quiet
    [InlineData(true, @"pc\USER", false, PrivilegedStep.Run)]
    [InlineData(true, @"PC\admin", false, PrivilegedStep.FailOtherAccount)]  // UAC elevated another account
    public void Privileged_Decides(bool elevated, string? forUser, bool quiet, PrivilegedStep expected) =>
        Assert.Equal(expected, InstallFlow.Privileged(elevated, forUser, @"PC\user", quiet));
}

public class ElevationTests
{
    const string Administrators = "S-1-5-32-544";

    [Fact]
    public void AdministratorsMember_WhenElevatedGroupClaim() =>
        Assert.True(Elevation.IsAdministratorsMember([new Claim(ClaimTypes.GroupSid, Administrators)]));

    [Fact]
    public void AdministratorsMember_WhenUacFilteredDenyOnlyClaim() =>
        Assert.True(Elevation.IsAdministratorsMember([new Claim(ClaimTypes.DenyOnlySid, Administrators)]));

    [Fact]
    public void NotAdministratorsMember_ForStandardUser() =>
        Assert.False(Elevation.IsAdministratorsMember([
            new Claim(ClaimTypes.GroupSid, "S-1-5-32-545"),      // Users
            new Claim(ClaimTypes.PrimarySid, Administrators),    // not a group claim type
        ]));
}
