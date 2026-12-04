using System.ComponentModel;
using System.Diagnostics;
using System.Security.Claims;
using System.Security.Principal;

namespace Lifeweaver.App;

/// <summary>Elevation state of this process and the <c>runas</c> relaunch for <c>--install</c>/<c>--uninstall</c>.</summary>
public static class Elevation
{
    const int ErrorCancelled = 1223; // the user declined the UAC prompt
    const string AdministratorsSid = "S-1-5-32-544";

    public static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>
    /// Whether the account is a member of Administrators, elevated or not: under UAC the filtered token still lists
    /// the group, as a deny-only SID.
    /// </summary>
    public static bool IsAdministratorsAccount()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return IsAdministratorsMember(identity.Claims);
    }

    /// <summary>Whether the token claims contain the Administrators group, enabled or deny-only.</summary>
    public static bool IsAdministratorsMember(IEnumerable<Claim> claims) =>
        claims.Any(c => (c.Type == ClaimTypes.GroupSid || c.Type == ClaimTypes.DenyOnlySid) && c.Value == AdministratorsSid);

    /// <summary>
    /// Relaunches this exe elevated with <paramref name="command"/> on behalf of the current account (one UAC
    /// prompt). Returns the started process (the caller disposes it), or null if the user declined the prompt or no
    /// process was started; throws on any other failure.
    /// </summary>
    public static Process? Relaunch(LaunchCommand command)
    {
        try
        {
            return Process.Start(new ProcessStartInfo(Environment.ProcessPath!, LaunchArgs.ElevatedArguments(command, Installer.CurrentAccount()))
            {
                UseShellExecute = true,
                Verb = "runas",
            });
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return null;
        }
    }

    /// <summary><see cref="Relaunch"/> without waiting: whether the elevated process started.</summary>
    public static bool TryRelaunch(LaunchCommand command)
    {
        using var process = Relaunch(command);
        return process is not null;
    }
}
