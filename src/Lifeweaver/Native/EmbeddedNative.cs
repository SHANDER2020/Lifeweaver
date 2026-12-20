using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Lifeweaver.Native;

/// <summary>
/// A native library that is embedded in the app (the publish output is the exe alone). It is written to a folder on
/// first use, its SHA-256 compared with the embedded bytes before every load (and the file rewritten on a mismatch),
/// loaded by absolute path with its imports searched only in its own folder and System32, and the P/Invokes of one
/// managed assembly are routed to that loaded copy (never to whatever the default DLL search would find).
/// One instance per library; the instances live for the whole process.
/// </summary>
public sealed class EmbeddedNative
{
    readonly object _gate = new();
    readonly Func<IReadOnlyList<string>, Exception> _runtimeMissing;
    Assembly? _resolverAssembly;
    IntPtr _handle;
    string? _loadedPath;

    /// <param name="fileName">The DLL's file name, e.g. <c>onnxruntime.dll</c>; P/Invokes naming it (with or without the extension) are routed to the loaded copy.</param>
    /// <param name="subdirectory">The folder it goes in, under the exe folder or <c>%LOCALAPPDATA%\Lifeweaver</c> (see <see cref="ChooseDirectory"/>).</param>
    /// <param name="runtimeDependencies">DLLs it imports that must already be in System32 (e.g. the VC++ runtime); empty if it needs none.</param>
    /// <param name="runtimeMissing">Builds the exception thrown when some of <paramref name="runtimeDependencies"/> are absent.</param>
    public EmbeddedNative(string fileName, string subdirectory, IReadOnlyList<string> runtimeDependencies,
        Func<IReadOnlyList<string>, Exception>? runtimeMissing = null)
    {
        FileName = fileName;
        Subdirectory = subdirectory;
        RuntimeDependencies = runtimeDependencies;
        _runtimeMissing = runtimeMissing ?? (missing => new DllNotFoundException($"Missing from System32: {string.Join(", ", missing)}."));
    }

    public string FileName { get; }
    public string Subdirectory { get; }
    public IReadOnlyList<string> RuntimeDependencies { get; }

    /// <summary>Whether <see cref="EnsureLoaded"/> has loaded the library in this process.</summary>
    public bool IsLoaded => _handle != IntPtr.Zero;

    /// <summary>The full path it was loaded from, or null before <see cref="EnsureLoaded"/>.</summary>
    public string? LoadedPath => _loadedPath;

    /// <summary>
    /// Where the library goes. Elevated: only <c>&lt;exe dir&gt;\&lt;subdirectory&gt;</c>, and only when the exe lives
    /// under <paramref name="programFiles"/> (writable by administrators alone); anywhere else an elevated process
    /// would load code that any process of the user could have replaced, so the answer is null (feature unavailable).
    /// Not elevated: <c>%LOCALAPPDATA%\Lifeweaver\&lt;subdirectory&gt;</c>.
    /// </summary>
    public string? ChooseDirectory(bool elevated, string exeDirectory, string programFiles, string localAppData)
    {
        if (!elevated) return Path.Combine(localAppData, "Lifeweaver", Subdirectory);
        return IsUnder(exeDirectory, programFiles) ? Path.Combine(exeDirectory, Subdirectory) : null;
    }

    /// <summary>Whether <paramref name="path"/> is strictly inside <paramref name="folder"/> (case-insensitive, normalised).</summary>
    public static bool IsUnder(string path, string folder)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(folder)) return false;
        string p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string f = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        return p.StartsWith(f, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Makes sure the library is loaded from <c><paramref name="directory"/>\FileName</c>, (re)writing that file from
    /// <paramref name="embedded"/> if it is missing or differs, and routes the P/Invokes of
    /// <paramref name="bindTo"/> to it. Must run before any of those P/Invokes is called. Once loaded, the library
    /// stays for the life of the process. Thread-safe.
    /// </summary>
    public void EnsureLoaded(string directory, Func<byte[]> embedded, Assembly bindTo)
    {
        lock (_gate)
        {
            string path = Path.GetFullPath(Path.Combine(directory, FileName));
            if (_handle != IntPtr.Zero)
            {
                if (!string.Equals(path, _loadedPath, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"{FileName} is already loaded from {_loadedPath}.");
                return;
            }

            var missing = MissingDependencies(Environment.SystemDirectory, File.Exists);
            if (missing.Count > 0) throw _runtimeMissing(missing);

            SetResolver(bindTo);
            // The verified file stays open, denying writers, until it is loaded: nothing can swap it in between.
            // Its imports are searched only in its own folder and System32, never in the current directory or PATH,
            // where a user-writable folder could plant a DLL into this (maybe elevated) process.
            using (OpenVerified(path, embedded()))
            {
                IntPtr handle = Win32.LoadLibraryExW(path, IntPtr.Zero, Win32.LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | Win32.LOAD_LIBRARY_SEARCH_SYSTEM32);
                if (handle == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), $"Loading {path} failed.");
                _handle = handle;
            }
            _loadedPath = path;
        }
    }

    /// <summary>Which of <see cref="RuntimeDependencies"/> are not in <paramref name="systemDirectory"/>.</summary>
    public IReadOnlyList<string> MissingDependencies(string systemDirectory, Func<string, bool> fileExists) =>
        RuntimeDependencies.Where(d => !fileExists(Path.Combine(systemDirectory, d))).ToList();

    /// <summary>
    /// The file at <paramref name="path"/> opened read-only with writes denied, once its SHA-256 equals that of
    /// <paramref name="bytes"/>; (re)written from <paramref name="bytes"/> first if it is missing or differs.
    /// Throws if the file cannot be written or still differs afterwards.
    /// </summary>
    public static FileStream OpenVerified(string path, byte[] bytes)
    {
        byte[] hash = SHA256.HashData(bytes);
        if (TryOpenMatching(path, hash) is { } existing) return existing;

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        return TryOpenMatching(path, hash)
            ?? throw new InvalidDataException($"{path} does not match the embedded library after writing it.");
    }

    static FileStream? TryOpenMatching(string path, byte[] hash)
    {
        if (!File.Exists(path)) return null;
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (SHA256.HashData(stream).AsSpan().SequenceEqual(hash)) return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
        stream.Dispose();
        return null;
    }

    /// <summary>
    /// Routes <paramref name="assembly"/>'s P/Invokes for <see cref="FileName"/> to the library loaded by
    /// <see cref="EnsureLoaded"/>. Before that, a call fails instead of falling back to the default DLL search.
    /// </summary>
    void SetResolver(Assembly assembly)
    {
        if (_resolverAssembly == assembly) return;
        if (_resolverAssembly is not null) throw new InvalidOperationException($"{FileName} is already bound to {_resolverAssembly.GetName().Name}.");
        NativeLibrary.SetDllImportResolver(assembly, Resolve);
        _resolverAssembly = assembly;
    }

    IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!Names(name, FileName)) return IntPtr.Zero;
        IntPtr handle = _handle;
        return handle != IntPtr.Zero ? handle : throw new DllNotFoundException($"{FileName} has not been extracted and verified yet.");
    }

    /// <summary>
    /// Whether the P/Invoke library name <paramref name="name"/> means <paramref name="fileName"/>: equal once a trailing
    /// ".dll" is dropped from both (not <see cref="Path.GetFileNameWithoutExtension(string)"/>: "Magick.Native-Q8-x64"
    /// has dots that are not an extension).
    /// </summary>
    public static bool Names(string name, string fileName) =>
        string.Equals(StripDll(name), StripDll(fileName), StringComparison.OrdinalIgnoreCase);

    static string StripDll(string s) => s.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? s[..^4] : s;
}
