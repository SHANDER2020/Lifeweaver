namespace Lifeweaver.App;

public enum LaunchCommand { Run, Install, Uninstall }

/// <summary>
/// Command line: none → tray app; <c>--install</c> / <c>--uninstall</c>, optionally with <c>--for DOMAIN\user</c>
/// (added by the non-elevated launcher so the elevated side can tell whether UAC elevated another account),
/// and <c>--quiet</c> (no message boxes and no UAC prompt: errors go to the log and the exit code; the installed
/// app is not started). Unknown arguments are ignored.
/// </summary>
public sealed record LaunchArgs(LaunchCommand Command, string? ForUser, bool Quiet = false)
{
    public static LaunchArgs Parse(IReadOnlyList<string> args)
    {
        var command = LaunchCommand.Run;
        string? forUser = null;
        bool quiet = false;
        for (int i = 0; i < args.Count; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--install": command = LaunchCommand.Install; break;
                case "--uninstall": command = LaunchCommand.Uninstall; break;
                case "--quiet": quiet = true; break;
                case "--for" when i + 1 < args.Count: forUser = args[++i]; break;
            }
        }
        return new LaunchArgs(command, forUser, quiet);
    }

    /// <summary>The arguments for the elevated relaunch of <paramref name="command"/> on behalf of <paramref name="user"/>.</summary>
    public static string ElevatedArguments(LaunchCommand command, string user) =>
        $"{(command == LaunchCommand.Install ? "--install" : "--uninstall")} --for \"{user}\"";
}
