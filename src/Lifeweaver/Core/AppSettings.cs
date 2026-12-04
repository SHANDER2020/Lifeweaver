using System.Text.Json;

namespace Lifeweaver.Core;

/// <summary>
/// User settings persisted as JSON at <see cref="DefaultPath"/>. Autostart is not stored here: the scheduled
/// task is the source of truth (an old "Autostart" key in the file is ignored).
/// </summary>
public sealed class AppSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary><c>%APPDATA%\Lifeweaver\settings.json</c>.</summary>
    public static string DefaultPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Lifeweaver", "settings.json");

    /// <summary><c>%USERPROFILE%\Pictures\Screenshots</c> (deliberately not MyPictures, which may be redirected to OneDrive).</summary>
    public static string DefaultSaveFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Pictures", "Screenshots");

    public string SaveFolder { get; set; } = DefaultSaveFolder;

    /// <summary>The user answered "Ні" to the first-run install prompt: don't ask again (the tray menu still offers it).</summary>
    public bool InstallDeclined { get; set; }

    /// <summary>Reads settings; returns defaults if the file is missing, unreadable or corrupt. Never throws.</summary>
    public static AppSettings Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new AppSettings();
            var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), JsonOptions);
            if (s is null) return new AppSettings();
            if (string.IsNullOrWhiteSpace(s.SaveFolder)) s.SaveFolder = DefaultSaveFolder;
            return s;
        }
        catch (Exception)
        {
            return new AppSettings();
        }
    }

    /// <summary>Writes settings as indented JSON, creating the parent directory if needed.</summary>
    public void Save(string path)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
    }
}
