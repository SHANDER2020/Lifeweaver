using Lifeweaver.Core;

namespace Lifeweaver.Tests;

public class FileNamingTests
{
    [Fact] public void NextPath_Basic() => Assert.Equal(@"C:\s\2026-12-04_15-30-12.png", FileNaming.NextPath(@"C:\s", new(2026, 12, 4, 15, 30, 12), _ => false));

    [Fact]
    public void NextPath_Collision_AddsSuffix()
    {
        var taken = new HashSet<string> { @"C:\s\2026-12-04_15-30-12.png", @"C:\s\2026-12-04_15-30-12_2.png" };
        Assert.EndsWith("_3.png", FileNaming.NextPath(@"C:\s", new(2026, 12, 4, 15, 30, 12), taken.Contains));
    }

    [Fact] public void NextPath_CreatesNothing_ButHandlesMissingFolder() => Assert.StartsWith(@"Z:\nope\", FileNaming.NextPath(@"Z:\nope", DateTime.Now, File.Exists));
}
