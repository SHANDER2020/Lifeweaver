using System.Globalization;

namespace Lifeweaver.Core;

/// <summary>
/// Diagnostics log at <see cref="DefaultPath"/>. Thread-safe and never throws: a failing write is dropped.
/// When the file reaches <see cref="MaxBytes"/> it is moved to <c>log.old.txt</c> (replacing the previous one).
/// </summary>
public static class Log
{
    public const long MaxBytes = 1024 * 1024;
    static readonly object Gate = new();

    /// <summary><c>%APPDATA%\Lifeweaver\log.txt</c>.</summary>
    public static string AppDataPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Lifeweaver", "log.txt");

    /// <summary>Where <see cref="Write"/> logs: <see cref="AppDataPath"/>; tests point it at a temporary file.</summary>
    public static string DefaultPath { get; internal set; } = AppDataPath;

    public static void Write(string message) => AppendTo(DefaultPath, message, MaxBytes);

    public static void Error(string context, Exception ex) => Write($"{context}: {ex}");

    /// <summary>Appends one timestamped line to <paramref name="path"/>, rolling the file over at <paramref name="maxBytes"/>.</summary>
    public static void AppendTo(string path, string message, long maxBytes)
    {
        try
        {
            string line = $"{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)} [{Environment.CurrentManagedThreadId}] {message}{Environment.NewLine}";
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var info = new FileInfo(path);
                if (info.Exists && info.Length >= maxBytes)
                    File.Move(path, Path.ChangeExtension(path, ".old.txt"), overwrite: true);
                File.AppendAllText(path, line);
            }
        }
        catch (Exception)
        {
            // Logging must never take the app down.
        }
    }
}
