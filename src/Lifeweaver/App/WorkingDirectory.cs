namespace Lifeweaver.App;

/// <summary>
/// Keeps the process's current directory on the exe folder. Native libraries search the current directory for files
/// (ImageMagick for its configuration, for example); a folder the user browsed to in a file dialog, or the one the
/// app was started from, must never become a place an elevated process reads such files from. When installed, the exe
/// folder is under Program Files, writable by administrators alone.
/// </summary>
public static class WorkingDirectory
{
    /// <summary>The folder of the running exe.</summary>
    public static string ExeDirectory { get; } = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;

    /// <summary>Sets the current directory back to <see cref="ExeDirectory"/> (call at startup and after file dialogs). Never throws.</summary>
    public static void Pin()
    {
        try
        {
            if (!string.Equals(Path.TrimEndingDirectorySeparator(Environment.CurrentDirectory), Path.TrimEndingDirectorySeparator(ExeDirectory), StringComparison.OrdinalIgnoreCase))
                Environment.CurrentDirectory = ExeDirectory;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Core.Log.Write($"setting the current directory to {ExeDirectory} failed: {ex.Message}");
        }
    }
}
