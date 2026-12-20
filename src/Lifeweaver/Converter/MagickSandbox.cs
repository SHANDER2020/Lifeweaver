using Lifeweaver.App;
using Lifeweaver.Native;

namespace Lifeweaver.Converter;

/// <summary>
/// What ImageMagick may read besides the pictures. ImageMagick looks for policy.xml, log.xml, delegates.xml and its
/// other configuration files in many places: MAGICK_CONFIGURE_PATH, MAGICK_HOME, XDG_CONFIG_HOME (else %LOCALAPPDATA%,
/// %APPDATA%, %USERPROFILE%)\ImageMagick, HOME\.config\ImageMagick, its own and the exe's folder, and the current
/// directory. Most of those are writable by the user, and the app runs elevated: a planted log.xml could make it write
/// files anywhere, a planted delegates.xml run programs. So before the DLL loads (its C runtime copies the environment
/// at that moment) every one of those variables is pointed at <c>magick\config\</c> next to the DLL or removed, the
/// current directory is pinned to the exe folder, and the embedded <see cref="PolicyFileName"/> is written there.
/// Elevated, that folder is under Program Files (administrators only); not elevated, under %LOCALAPPDATA%, which only
/// the same user can change anyway.
/// </summary>
public static class MagickSandbox
{
    public const string ConfigSubdirectory = "config", TempSubdirectory = "tmp", PolicyFileName = "policy.xml";
    const string PolicyResource = "Lifeweaver.magick-policy.xml";

    /// <summary>Variables set to the config folder: every place ImageMagick takes a configuration folder from.</summary>
    static readonly string[] PointedAtConfig = ["MAGICK_CONFIGURE_PATH", "XDG_CONFIG_HOME"];

    /// <summary>Variables removed besides every other MAGICK_* one: HOME adds HOME\.config\ImageMagick and HOME\.magick.</summary>
    static readonly string[] Removed = ["HOME"];

    /// <summary>
    /// The environment changes for a DLL in <paramref name="nativeDirectory"/>: name → new value, null to remove.
    /// <paramref name="currentNames"/> are the variables now set (all MAGICK_* among them are removed unless set here).
    /// </summary>
    public static IReadOnlyDictionary<string, string?> EnvironmentFor(string nativeDirectory, IEnumerable<string> currentNames)
    {
        var changes = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in currentNames)
            if (name.StartsWith("MAGICK_", StringComparison.OrdinalIgnoreCase)) changes[name] = null;
        foreach (var name in Removed) changes[name] = null;
        string config = Path.Combine(nativeDirectory, ConfigSubdirectory);
        foreach (var name in PointedAtConfig) changes[name] = config;
        changes["MAGICK_TEMPORARY_PATH"] = Path.Combine(nativeDirectory, TempSubdirectory);
        return changes;
    }

    /// <summary>
    /// Prepares <paramref name="nativeDirectory"/> and this process for loading ImageMagick from it (see the class
    /// summary) and returns the verified policy file, opened with writes denied: keep it open until ImageMagick has
    /// read it (<see cref="MagickConverter.EnsureLoaded(string)"/> does).
    /// </summary>
    public static FileStream Prepare(string nativeDirectory)
    {
        string config = Path.Combine(nativeDirectory, ConfigSubdirectory);
        string temp = Path.Combine(nativeDirectory, TempSubdirectory);
        Directory.CreateDirectory(config);
        Directory.CreateDirectory(temp);
        RemoveLeftovers(config, temp);

        var names = Environment.GetEnvironmentVariables().Keys.Cast<object>().Select(k => k.ToString()!).ToList();
        foreach (var (name, value) in EnvironmentFor(nativeDirectory, names))
            Environment.SetEnvironmentVariable(name, value);
        WorkingDirectory.Pin();

        return EmbeddedNative.OpenVerified(Path.Combine(config, PolicyFileName), ReadPolicy());
    }

    /// <summary>The embedded policy, as written to the config folder.</summary>
    public static byte[] ReadPolicy()
    {
        using var stream = typeof(MagickSandbox).Assembly.GetManifestResourceStream(PolicyResource)
            ?? throw new FileNotFoundException($"Resource {PolicyResource} is missing.");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>
    /// Anything but our policy in the config folder (only an administrator could have put it there when elevated, but
    /// it is not ours), and the pixel-cache files a previous run left in the temp folder. Best effort.
    /// </summary>
    static void RemoveLeftovers(string config, string temp)
    {
        foreach (var path in SafeFiles(config))
            if (!string.Equals(Path.GetFileName(path), PolicyFileName, StringComparison.OrdinalIgnoreCase)) TryDelete(path);
        foreach (var path in SafeFiles(temp)) TryDelete(path);
    }

    static IEnumerable<string> SafeFiles(string folder)
    {
        try { return Directory.GetFiles(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
