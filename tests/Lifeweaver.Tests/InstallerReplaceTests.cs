using Lifeweaver.App;

namespace Lifeweaver.Tests;

public class InstallerReplaceTests
{
    const string Source = @"D:\Downloads\Lifeweaver.exe";
    const string Target = @"C:\Program Files\Lifeweaver\Lifeweaver.exe";
    const string Staged = @"C:\Program Files\Lifeweaver\Lifeweaver.exe.new";
    const string Old = @"C:\Program Files\Lifeweaver\Lifeweaver.old.exe";

    /// <summary>An in-memory folder: path → content. Paths in <see cref="Locked"/> fail like a file held by another process.</summary>
    sealed class FakeFiles : Installer.IFileOps
    {
        public readonly Dictionary<string, string> Files = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Locked = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Paths that can be renamed although locked (a running exe can be renamed, not overwritten or deleted).</summary>
        public readonly HashSet<string> Renamable = new(StringComparer.OrdinalIgnoreCase);
        public Func<string, string, Exception?>? FailMove;
        public readonly List<string> Log = [];

        static IOException Sharing(string path) => new($"sharing violation: {path}", unchecked((int)0x80070020));

        public bool Exists(string path) => Files.ContainsKey(path);

        public void Copy(string source, string destination)
        {
            Log.Add($"copy {Path.GetFileName(destination)}");
            if (Locked.Contains(destination)) throw Sharing(destination);
            Files[destination] = Files[source];
        }

        public void Move(string source, string destination)
        {
            Log.Add($"move {Path.GetFileName(source)} {Path.GetFileName(destination)}");
            if (FailMove?.Invoke(source, destination) is { } error) throw error;
            if (Locked.Contains(source) && !Renamable.Contains(source)) throw Sharing(source);
            if (Files.ContainsKey(destination)) throw new IOException("exists");
            Files[destination] = Files[source];
            Files.Remove(source);
            if (Locked.Remove(source)) Locked.Add(destination);
        }

        public void Delete(string path)
        {
            Log.Add($"delete {Path.GetFileName(path)}");
            if (Locked.Contains(path)) throw Sharing(path);
            Files.Remove(path);
        }
    }

    static void Replace(FakeFiles files, Action? beforeEachTry = null, double timeoutSeconds = 10)
    {
        Installer.ReplaceFile(Source, Target, files, beforeEachTry ?? (() => { }),
            TimeSpan.FromSeconds(timeoutSeconds), TimeSpan.FromMilliseconds(250), _ => Thread.Sleep(1));
    }

    static FakeFiles Installed()
    {
        var f = new FakeFiles();
        f.Files[Source] = "new";
        f.Files[Target] = "old";
        return f;
    }

    [Fact]
    public void FreshInstall_MovesTheStagedCopyIn()
    {
        var f = new FakeFiles();
        f.Files[Source] = "new";
        Replace(f);
        Assert.Equal("new", f.Files[Target]);
        Assert.Equal(2, f.Files.Count); // source and target: nothing staged or old left behind
    }

    [Fact]
    public void Update_StagesRenamesOldMovesInAndDeletesTheOld()
    {
        var f = Installed();
        Replace(f);
        Assert.Equal("new", f.Files[Target]);
        Assert.False(f.Exists(Old));
        Assert.False(f.Exists(Staged));
        Assert.Equal(["copy Lifeweaver.exe.new", "move Lifeweaver.exe Lifeweaver.old.exe", "move Lifeweaver.exe.new Lifeweaver.exe", "delete Lifeweaver.old.exe"], f.Log);
    }

    [Fact]
    public void Update_WhileTheOldExeStillRuns_RenamesIt_AndLeavesItForTheNextStart()
    {
        var f = Installed();
        f.Locked.Add(Target);    // still mapped by an exiting process: no overwrite, no delete…
        f.Renamable.Add(Target); // …but a rename is fine
        Replace(f);
        Assert.Equal("new", f.Files[Target]);
        Assert.Equal("old", f.Files[Old]); // could not be deleted yet

        f.Locked.Clear(); // the process has exited; the installed app starts and cleans up
        Installer.CleanUpLeftovers(Target, f);
        Assert.False(f.Exists(Old));
    }

    [Fact]
    public void SharingViolation_IsRetried_StoppingTheInstancesAgainEachTime()
    {
        var f = Installed();
        f.Locked.Add(Target); // not even renamable until the process is really gone
        int stops = 0;
        Replace(f, () =>
        {
            if (++stops == 3) f.Locked.Clear();
        });
        Assert.Equal(3, stops);
        Assert.Equal("new", f.Files[Target]);
        Assert.False(f.Exists(Staged));
    }

    [Fact]
    public void StillLockedAfterTheTimeout_Throws_AndKeepsTheOldExeInPlace()
    {
        var f = Installed();
        f.Locked.Add(Target);
        var ex = Assert.Throws<IOException>(() => Replace(f, timeoutSeconds: 0.05));
        Assert.True(Installer.IsTransient(ex));
        Assert.Equal("old", f.Files[Target]);
        Assert.False(f.Exists(Staged));
    }

    [Fact]
    public void FailingFinalMove_PutsTheOldExeBack()
    {
        var f = Installed();
        f.FailMove = (from, to) => from == Staged ? new IOException("disk full", unchecked((int)0x80070070)) : null;
        Assert.Throws<IOException>(() => Replace(f));
        Assert.Equal("old", f.Files[Target]);
        Assert.False(f.Exists(Old));
        Assert.False(f.Exists(Staged));
    }

    [Fact]
    public void ALockedLeftoverOldExe_IsRetried()
    {
        var f = Installed();
        f.Files[Old] = "older";
        f.Locked.Add(Old);
        Replace(f, () => f.Locked.Clear());
        Assert.Equal("new", f.Files[Target]);
        Assert.False(f.Exists(Old));
    }

    [Theory]
    [InlineData(unchecked((int)0x80070020), true)]  // sharing violation
    [InlineData(unchecked((int)0x80070021), true)]  // lock violation
    [InlineData(unchecked((int)0x80070070), false)] // disk full
    public void IsTransient(int hresult, bool expected) =>
        Assert.Equal(expected, Installer.IsTransient(new IOException("x", hresult)));

    [Fact]
    public void Paths()
    {
        Assert.Equal(Staged, Installer.StagingPath(Target));
        Assert.Equal(Old, Installer.OldPath(Target));
        Assert.True(Installer.IsTransient(new UnauthorizedAccessException()));
    }
}
