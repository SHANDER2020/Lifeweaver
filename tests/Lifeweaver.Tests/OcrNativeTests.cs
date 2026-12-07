using Lifeweaver.Ocr;

namespace Lifeweaver.Tests;

public class OcrNativeTests : IDisposable
{
    const string ProgramFiles = @"C:\Program Files";
    const string LocalAppData = @"C:\Users\someone\AppData\Local";

    readonly string _dir = Path.Combine(Path.GetTempPath(), "Lifeweaver.Tests", "native-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void ChooseDirectory_NotElevated_IsLocalAppData()
    {
        Assert.Equal(@"C:\Users\someone\AppData\Local\Lifeweaver\ocr",
            OcrNative.ChooseDirectory(false, @"C:\Users\someone\Downloads", ProgramFiles, LocalAppData));
        Assert.Equal(@"C:\Users\someone\AppData\Local\Lifeweaver\ocr",
            OcrNative.ChooseDirectory(false, @"C:\Program Files\Lifeweaver", ProgramFiles, LocalAppData));
    }

    [Fact]
    public void ChooseDirectory_ElevatedFromProgramFiles_IsNextToTheExe() =>
        Assert.Equal(@"C:\Program Files\Lifeweaver\ocr",
            OcrNative.ChooseDirectory(true, @"C:\Program Files\Lifeweaver", ProgramFiles, LocalAppData));

    [Theory]
    [InlineData(@"C:\Users\someone\Downloads")]
    [InlineData(@"C:\Program Files Evil\Lifeweaver")] // a name that merely starts like Program Files
    [InlineData(@"C:\Program Files")]                 // the folder itself, not inside it
    [InlineData(@"D:\Program Files\Lifeweaver")]
    public void ChooseDirectory_ElevatedElsewhere_RefusesUserWritableFolders(string exeDir) =>
        Assert.Null(OcrNative.ChooseDirectory(true, exeDir, ProgramFiles, LocalAppData));

    [Theory]
    [InlineData(@"C:\Program Files\Lifeweaver", @"C:\Program Files\", true)]
    [InlineData(@"c:\program files\lifeweaver\", @"C:\Program Files", true)]
    [InlineData(@"C:\Program Files\..\Users\x", @"C:\Program Files", false)]
    [InlineData("", @"C:\Program Files", false)]
    public void IsUnder(string path, string folder, bool expected) => Assert.Equal(expected, OcrNative.IsUnder(path, folder));

    [Fact]
    public void MissingDependencies_ListsOnlyAbsentVcRuntimeDlls()
    {
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\Windows\System32\MSVCP140.dll", @"C:\Windows\System32\VCRUNTIME140.dll" };
        Assert.Equal(["MSVCP140_1.dll", "VCRUNTIME140_1.dll"], OcrNative.MissingDependencies(@"C:\Windows\System32", present.Contains));
        Assert.Empty(OcrNative.MissingDependencies(@"C:\Windows\System32", _ => true));
        Assert.Equal(OcrNative.RuntimeDependencies, OcrNative.MissingDependencies(@"C:\Windows\System32", _ => false));
    }

    [Fact]
    public void MissingDependencies_ThisMachine_HasTheRuntime() => // the end-to-end test relies on it
        Assert.Empty(OcrNative.MissingDependencies(Environment.SystemDirectory, File.Exists));

    [Fact]
    public void OpenVerified_Missing_WritesTheFile()
    {
        string path = Path.Combine(_dir, "lib.dll");
        byte[] bytes = [1, 2, 3, 4];
        using (var stream = OcrNative.OpenVerified(path, bytes))
            Assert.False(stream.CanWrite);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void OpenVerified_Tampered_IsRewritten()
    {
        string path = Path.Combine(_dir, "lib.dll");
        Directory.CreateDirectory(_dir);
        File.WriteAllBytes(path, [9, 9, 9]);
        using (OcrNative.OpenVerified(path, [1, 2, 3])) { }
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(path));
    }

    [Fact]
    public void OpenVerified_Matching_IsKeptAndLockedAgainstWriters()
    {
        string path = Path.Combine(_dir, "lib.dll");
        Directory.CreateDirectory(_dir);
        File.WriteAllBytes(path, [1, 2, 3]);
        var written = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, written);

        using (OcrNative.OpenVerified(path, [1, 2, 3]))
        {
            Assert.Throws<IOException>(() => File.OpenWrite(path).Dispose());
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(path)); // readers are fine
        }
        Assert.Equal(written, File.GetLastWriteTimeUtc(path));
    }
}
