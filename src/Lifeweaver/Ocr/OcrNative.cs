using Lifeweaver.Native;
using Microsoft.ML.OnnxRuntime;

namespace Lifeweaver.Ocr;

/// <summary>
/// The ONNX Runtime native library, embedded in the app and loaded through <see cref="EmbeddedNative"/>: extracted to
/// <c>ocr\</c>, SHA-256 verified before every load and loaded by absolute path. That matters here because Windows
/// ships an older System32\onnxruntime.dll that the default DLL search could pick instead.
/// </summary>
public static class OcrNative
{
    public const string FileName = "onnxruntime.dll";

    /// <summary>The Visual C++ 2015–2022 (x64) runtime DLLs onnxruntime.dll imports. Not redistributed with the app:
    /// they must be installed in System32 (Microsoft Visual C++ Redistributable).</summary>
    public static readonly string[] RuntimeDependencies = ["MSVCP140.dll", "MSVCP140_1.dll", "VCRUNTIME140.dll", "VCRUNTIME140_1.dll"];

    public static EmbeddedNative Library { get; } =
        new(FileName, "ocr", RuntimeDependencies, missing => new OcrRuntimeMissingException(missing));

    /// <inheritdoc cref="EmbeddedNative.ChooseDirectory"/>
    public static string? ChooseDirectory(bool elevated, string exeDirectory, string programFiles, string localAppData) =>
        Library.ChooseDirectory(elevated, exeDirectory, programFiles, localAppData);

    /// <inheritdoc cref="EmbeddedNative.IsUnder"/>
    public static bool IsUnder(string path, string folder) => EmbeddedNative.IsUnder(path, folder);

    /// <summary>Loads ONNX Runtime from <c><paramref name="directory"/>\onnxruntime.dll</c> (see <see cref="EmbeddedNative.EnsureLoaded"/>).</summary>
    public static void EnsureLoaded(string directory, Func<byte[]> embedded) =>
        Library.EnsureLoaded(directory, embedded, typeof(InferenceSession).Assembly);

    /// <inheritdoc cref="EmbeddedNative.MissingDependencies"/>
    public static IReadOnlyList<string> MissingDependencies(string systemDirectory, Func<string, bool> fileExists) =>
        Library.MissingDependencies(systemDirectory, fileExists);

    /// <inheritdoc cref="EmbeddedNative.OpenVerified"/>
    public static FileStream OpenVerified(string path, byte[] bytes) => EmbeddedNative.OpenVerified(path, bytes);
}
