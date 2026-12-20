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

    /// <summary>The photo converter's last choices. Missing in files written before it existed: defaults then.</summary>
    public ConverterSettings Converter { get; set; } = new();

    /// <summary>Reads settings; returns defaults if the file is missing, unreadable or corrupt. Never throws.</summary>
    public static AppSettings Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new AppSettings();
            var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), JsonOptions);
            if (s is null) return new AppSettings();
            if (string.IsNullOrWhiteSpace(s.SaveFolder)) s.SaveFolder = DefaultSaveFolder;
            s.Converter = ConverterSettings.Sanitize(s.Converter);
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

/// <summary>
/// The converter window's choices, stored under "Converter" in settings.json. Plain strings and numbers so that an
/// unknown or hand-edited value falls back to its default instead of making the whole file unreadable.
/// </summary>
public sealed class ConverterSettings
{
    /// <summary>Target format by name ("PNG", "JPG", "WebP"…, see <see cref="Lifeweaver.Converter.TargetFormats.Name"/>).</summary>
    public string Target { get; set; } = Lifeweaver.Converter.TargetFormats.Name(Lifeweaver.Converter.TargetFormats.Default);

    /// <summary>Quality slider for lossy targets, 1–100.</summary>
    public int Quality { get; set; } = Lifeweaver.Converter.ConvertPolicy.DefaultQuality;

    /// <summary>True: write into <see cref="OutputFolder"/>; false (default): next to each original.</summary>
    public bool UseOutputFolder { get; set; }

    /// <summary>The chosen output folder; kept even while <see cref="UseOutputFolder"/> is off.</summary>
    public string OutputFolder { get; set; } = "";

    [System.Text.Json.Serialization.JsonIgnore]
    public Lifeweaver.Converter.TargetFormat TargetFormat
    {
        get => Lifeweaver.Converter.TargetFormats.Parse(Target);
        set => Target = Lifeweaver.Converter.TargetFormats.Name(value);
    }

    /// <summary>The folder to write into, or null for "next to the originals" (also when the folder is not set or not a full path).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? EffectiveOutputFolder => UseOutputFolder && Lifeweaver.Converter.OutputNaming.IsUsableFolder(OutputFolder) ? OutputFolder.Trim() : null;

    /// <summary>Valid settings from whatever was read: missing object → defaults; unknown target → PNG; quality clamped;
    /// an output folder that is not a full path is not used.</summary>
    public static ConverterSettings Sanitize(ConverterSettings? s)
    {
        s ??= new ConverterSettings();
        s.Target = Lifeweaver.Converter.TargetFormats.Name(Lifeweaver.Converter.TargetFormats.Parse(s.Target));
        s.Quality = Lifeweaver.Converter.ConvertPolicy.ClampQuality(s.Quality);
        s.OutputFolder ??= "";
        if (!Lifeweaver.Converter.OutputNaming.IsUsableFolder(s.OutputFolder)) s.UseOutputFolder = false;
        return s;
    }
}
