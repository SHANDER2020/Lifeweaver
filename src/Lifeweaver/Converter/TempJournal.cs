using System.Text.RegularExpressions;
using Lifeweaver.Core;

namespace Lifeweaver.Converter;

/// <summary>
/// The temporary files of running conversions (<c>name.ext.&lt;guid&gt;.lifeweaver-tmp</c>, next to the outputs), listed
/// in a small text file before each is created. A batch deletes its own as it goes; the list is for when it cannot:
/// the app exiting mid-batch (Windows shutting down, "Вийти" from the tray) cleans what it can at once, and the next
/// start removes the rest. Only names the job itself makes are ever deleted, whatever the list says. Thread-safe.
/// </summary>
public sealed partial class TempJournal(string path)
{
    /// <summary><c>%APPDATA%\Lifeweaver\converter-temp.txt</c>, next to the settings.</summary>
    public static TempJournal Default { get; } =
        new(Path.Combine(Path.GetDirectoryName(AppSettings.DefaultPath)!, "converter-temp.txt"));

    readonly object _gate = new();

    public string FilePath => path;

    /// <summary>Records <paramref name="tempFile"/> before it is created. Best effort: a failure is logged, not thrown.</summary>
    public void Add(string tempFile)
    {
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.AppendAllText(path, tempFile + Environment.NewLine);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Write($"recording the converter's temporary file failed: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Deletes every listed temporary file that still exists and is not in use, then keeps in the list only those it
    /// could not delete (none: the list file goes too). Returns how many it deleted. Never throws.
    /// </summary>
    public int CleanUp()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(path)) return 0;
                int deleted = 0;
                var kept = new List<string>();
                foreach (var line in File.ReadAllLines(path).Select(l => l.Trim()).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!IsOurTempFile(line) || !File.Exists(line)) continue;
                    try { File.Delete(line); deleted++; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { kept.Add(line); }
                }
                if (kept.Count == 0) File.Delete(path);
                else File.WriteAllLines(path, kept);
                if (deleted > 0) Log.Write($"removed {deleted} leftover converter temporary file(s)");
                return deleted;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Write($"cleaning up the converter's temporary files failed: {ex.Message}");
                return 0;
            }
        }
    }

    /// <summary>Whether <paramref name="file"/> is a full path to a name <see cref="ConvertJob"/> makes for its temporary files.</summary>
    public static bool IsOurTempFile(string file) =>
        Path.IsPathFullyQualified(file) && TempName().IsMatch(Path.GetFileName(file));

    [GeneratedRegex(@"^.+\.[0-9a-f]{32}\.lifeweaver-tmp$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TempName();
}
