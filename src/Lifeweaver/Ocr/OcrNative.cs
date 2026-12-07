using System.Reflection;
using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Security.Cryptography;
using Lifeweaver.Native;
using Microsoft.ML.OnnxRuntime;

namespace Lifeweaver.Ocr;

/// <summary>
/// Loads the ONNX Runtime native library that is embedded in the app (the publish output is the exe alone).
/// It is written to a folder on first use, its SHA-256 compared with the embedded bytes before every load (and the
/// file rewritten on a mismatch), and loaded by absolute path: Windows ships an older System32\onnxruntime.dll that
/// the default DLL search could pick instead.
/// </summary>
public static class OcrNative
{
    public const string FileName = "onnxruntime.dll";
    const string LibraryName = "onnxruntime";

    /// <summary>The Visual C++ 2015–2022 (x64) runtime DLLs onnxruntime.dll imports. Not redistributed with the app:
    /// they must be installed in System32 (Microsoft Visual C++ Redistributable).</summary>
    public static readonly string[] RuntimeDependencies = ["MSVCP140.dll", "MSVCP140_1.dll", "VCRUNTIME140.dll", "VCRUNTIME140_1.dll"];

    static readonly object Gate = new();
    static bool _resolverSet;
    static IntPtr _handle;
    static string? _loadedPath;

    /// <summary>
    /// Where the library goes. Elevated: only <c>&lt;exe dir&gt;\ocr</c>, and only when the exe lives under
    /// <paramref name="programFiles"/> (writable by administrators alone); anywhere else an elevated process would load
    /// code that any process of the user could have replaced, so the answer is null (no text recognition). Not
    /// elevated: <c>%LOCALAPPDATA%\Lifeweaver\ocr</c>.
    /// </summary>
    public static string? ChooseDirectory(bool elevated, string exeDirectory, string programFiles, string localAppData)
    {
        if (!elevated) return Path.Combine(localAppData, "Lifeweaver", "ocr");
        return IsUnder(exeDirectory, programFiles) ? Path.Combine(exeDirectory, "ocr") : null;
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
    /// Makes sure ONNX Runtime is loaded from <c><paramref name="directory"/>\onnxruntime.dll</c>, (re)writing that
    /// file from <paramref name="embedded"/> if it is missing or differs. Must run before any ONNX Runtime API is
    /// used. Once loaded, the library stays for the life of the process. Thread-safe.
    /// </summary>
    public static void EnsureLoaded(string directory, Func<byte[]> embedded)
    {
        lock (Gate)
        {
            string path = Path.GetFullPath(Path.Combine(directory, FileName));
            if (_handle != IntPtr.Zero)
            {
                if (!string.Equals(path, _loadedPath, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"ONNX Runtime is already loaded from {_loadedPath}.");
                return;
            }

            var missing = MissingDependencies(Environment.SystemDirectory, File.Exists);
            if (missing.Count > 0) throw new OcrRuntimeMissingException(missing);

            SetResolver();
            // The verified file stays open, denying writers, until it is loaded: nothing can swap it in between.
            // Its imports (the VC++ runtime) are searched only in its own folder and System32, never in the current
            // directory or PATH, where a user-writable folder could plant a DLL into this (maybe elevated) process.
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
    public static IReadOnlyList<string> MissingDependencies(string systemDirectory, Func<string, bool> fileExists) =>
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
            ?? throw new InvalidDataException($"{path} does not match the embedded ONNX Runtime after writing it.");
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
    /// Routes the ONNX Runtime assembly's P/Invokes to the library loaded by <see cref="EnsureLoaded"/>. Before that,
    /// a call fails instead of falling back to the default search (which could load System32\onnxruntime.dll).
    /// </summary>
    static void SetResolver()
    {
        if (_resolverSet) return;
        NativeLibrary.SetDllImportResolver(typeof(InferenceSession).Assembly, Resolve);
        _resolverSet = true;
    }

    static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(Path.GetFileNameWithoutExtension(name), LibraryName, StringComparison.OrdinalIgnoreCase)) return IntPtr.Zero;
        IntPtr handle = _handle;
        return handle != IntPtr.Zero ? handle : throw new DllNotFoundException("ONNX Runtime has not been extracted and verified yet.");
    }
}
