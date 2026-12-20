using Lifeweaver.Native;

namespace Lifeweaver.Tests;

public class EmbeddedNativeTests
{
    const string ProgramFiles = @"C:\Program Files";
    const string LocalAppData = @"C:\Users\someone\AppData\Local";

    static readonly EmbeddedNative Sample = new("Some.Native-x64.dll", "things", []);

    [Fact]
    public void ChooseDirectory_UsesTheLibrarysOwnSubdirectory()
    {
        Assert.Equal(@"C:\Users\someone\AppData\Local\Lifeweaver\things",
            Sample.ChooseDirectory(false, @"C:\Users\someone\Downloads", ProgramFiles, LocalAppData));
        Assert.Equal(@"C:\Program Files\Lifeweaver\things",
            Sample.ChooseDirectory(true, @"C:\Program Files\Lifeweaver", ProgramFiles, LocalAppData));
        Assert.Null(Sample.ChooseDirectory(true, @"C:\Users\someone\Downloads", ProgramFiles, LocalAppData));
    }

    [Fact]
    public void MissingDependencies_NoneDeclared_IsAlwaysEmpty() =>
        Assert.Empty(Sample.MissingDependencies(@"C:\Windows\System32", _ => false));

    [Theory]
    [InlineData("Magick.Native-Q8-x64.dll", "Magick.Native-Q8-x64.dll", true)]
    [InlineData("Magick.Native-Q8-x64", "Magick.Native-Q8-x64.dll", true)]     // DllImport without the extension
    [InlineData("magick.native-q8-x64.DLL", "Magick.Native-Q8-x64.dll", true)]
    [InlineData("Magick", "Magick.Native-Q8-x64.dll", false)]                  // not what GetFileNameWithoutExtension would give
    [InlineData("kernel32.dll", "Magick.Native-Q8-x64.dll", false)]
    [InlineData("onnxruntime", "onnxruntime.dll", true)]
    public void Names_MatchesWithOrWithoutDll(string name, string fileName, bool expected) =>
        Assert.Equal(expected, EmbeddedNative.Names(name, fileName));

    [Fact]
    public void Ocr_KeepsItsFolderAndVcRuntimeCheck()
    {
        Assert.Equal("ocr", Lifeweaver.Ocr.OcrNative.Library.Subdirectory);
        Assert.Equal(Lifeweaver.Ocr.OcrNative.RuntimeDependencies, Lifeweaver.Ocr.OcrNative.Library.RuntimeDependencies);
    }
}
