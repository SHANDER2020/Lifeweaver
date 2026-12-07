namespace Lifeweaver.Ocr;

/// <summary>The Visual C++ runtime that ONNX Runtime needs is not installed (the user must install the redistributable).</summary>
public sealed class OcrRuntimeMissingException(IReadOnlyList<string> missing)
    : Exception($"Microsoft Visual C++ Redistributable (x64) is not installed; missing from System32: {string.Join(", ", missing)}.")
{
    public IReadOnlyList<string> Missing { get; } = missing;
}
