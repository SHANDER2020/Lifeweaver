namespace Lifeweaver.App;

public enum StartupChoice { RunTray, OfferInstall }

public enum AutostartAction { Register, Remove, RunInstaller, RunUninstaller }

public enum PrivilegedStep { Run, RelaunchElevated, FailNotElevated, FailOtherAccount }

/// <summary>The pure decisions of the install flow (the side effects live in Program, Installer and Elevation).</summary>
public static class InstallFlow
{
    /// <summary>
    /// Started without arguments: a copy that is not the installed exe, on a PC where the autostart task does not
    /// exist yet (a fresh download), offers to install — once (<paramref name="declined"/> remembers "Ні") and only to
    /// a member of Administrators (a standard account would have to elevate as another user, which the installer
    /// refuses). Anything else just runs the tray app.
    /// </summary>
    public static StartupChoice OnStart(bool runningFromInstallPath, bool taskRegistered, bool isAdmin, bool declined) =>
        !runningFromInstallPath && !taskRegistered && isAdmin && !declined ? StartupChoice.OfferInstall : StartupChoice.RunTray;

    /// <summary>
    /// The settings autostart toggle. The task runs its exe elevated at every logon, so it may only ever point at
    /// the installed copy in Program Files: turning it on from any other copy runs the installer instead. Creating
    /// or deleting the task needs admin rights, so a non-elevated process goes through the elevated relaunch.
    /// </summary>
    public static AutostartAction OnAutostartToggled(bool turnOn, bool runningFromInstallPath, bool elevated) =>
        !turnOn ? (elevated ? AutostartAction.Remove : AutostartAction.RunUninstaller)
        : runningFromInstallPath && elevated ? AutostartAction.Register
        : AutostartAction.RunInstaller;

    /// <summary>The tray menu offers "Встановити…" in a portable copy, when the account can install.</summary>
    public static bool ShowInstallMenuItem(bool runningFromInstallPath, bool isAdmin) => !runningFromInstallPath && isAdmin;

    /// <summary>
    /// <c>--install</c>/<c>--uninstall</c>: run when elevated (for the current account if no <c>--for</c> was given,
    /// e.g. from an already elevated shell); otherwise relaunch with <c>runas</c>, except when quiet (no prompts)
    /// or when this already is the relaunch (no loop). Refuses if UAC elevated a different account than the requester.
    /// </summary>
    public static PrivilegedStep Privileged(bool elevated, string? forUser, string currentAccount, bool quiet)
    {
        if (!elevated)
            return quiet || forUser is not null ? PrivilegedStep.FailNotElevated : PrivilegedStep.RelaunchElevated;
        if (forUser is not null && !Installer.IsSameAccount(forUser, currentAccount))
            return PrivilegedStep.FailOtherAccount;
        return PrivilegedStep.Run;
    }
}
