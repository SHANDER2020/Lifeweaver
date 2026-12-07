using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;
using System.Text;
using Lifeweaver.Core;

namespace Lifeweaver.App;

/// <summary>
/// Self-installation: copies the exe to a durable location and registers the elevated logon task
/// "Lifeweaver" with <c>schtasks.exe</c>. Creating/deleting the task needs an elevated process.
/// </summary>
public static class Installer
{
    public const string TaskName = "Lifeweaver";
    const string ProcessName = "Lifeweaver";
    const int SchtasksTimeoutMs = 30_000;
    const int KillTimeoutMs = 5_000;
    static readonly TimeSpan ReplaceTimeout = TimeSpan.FromSeconds(10);
    static readonly TimeSpan ReplaceRetryDelay = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// <c>%ProgramFiles%\Lifeweaver\Lifeweaver.exe</c>. The logon task runs this exe elevated, so it must live
    /// where only administrators can write: in a user-writable folder any process of the user could replace it
    /// and get silent elevation. The installer already runs elevated, so copying there needs no extra prompt.
    /// </summary>
    public static string InstallPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Lifeweaver", "Lifeweaver.exe");

    /// <summary>
    /// Elevated: ends the logon task's instance and stops the other Lifeweaver instances of this session (so the
    /// installed file is not locked and the task's fresh instance does not exit on the single-instance mutex),
    /// puts the running (single-file) exe at <see cref="InstallPath"/> unless it already runs from there (see
    /// <see cref="ReplaceFile"/>), registers the task for the current account and, if <paramref name="startNow"/>,
    /// starts it. If replacing the exe fails, the previously installed app is started again before rethrowing.
    /// </summary>
    public static void Install(bool startNow = true)
    {
        string source = Environment.ProcessPath ?? throw new InvalidOperationException("The path of the running exe is unknown.");
        bool taskRegistered = IsTaskRegistered();
        if (taskRegistered) Schtasks($"/End /TN {TaskName}"); // best effort: not running is fine
        StopOtherInstances();
        if (!IsSamePath(source, InstallPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(InstallPath)!);
            try
            {
                ReplaceFile(source, InstallPath, RealFiles.Instance, StopOtherInstances, ReplaceTimeout, ReplaceRetryDelay, Thread.Sleep);
            }
            catch (Exception ex)
            {
                Log.Error("installing the exe failed", ex);
                RestartPrevious(taskRegistered);
                throw;
            }
            RemoveMarkOfTheWeb(InstallPath);
        }
        Register(InstallPath, CurrentAccount());
        if (startNow) RunSchtasks($"/Run /TN {TaskName}");
    }

    /// <summary>Starts the installed app again after a failed update, so the user is not left without it. Best effort.</summary>
    static void RestartPrevious(bool taskRegistered)
    {
        try
        {
            if (!File.Exists(InstallPath)) return;
            if (taskRegistered && Schtasks($"/Run /TN {TaskName}").ExitCode == 0) return;
            using var _ = Process.Start(new ProcessStartInfo(InstallPath) { UseShellExecute = false });
        }
        catch (Exception ex) { Log.Error("restarting the installed Lifeweaver failed", ex); }
    }

    /// <summary>The file operations <see cref="ReplaceFile"/> needs (a seam for tests).</summary>
    public interface IFileOps
    {
        bool Exists(string path);
        void Copy(string source, string destination);
        void Move(string source, string destination);
        void Delete(string path);
    }

    sealed class RealFiles : IFileOps
    {
        public static readonly RealFiles Instance = new();
        public bool Exists(string path) => File.Exists(path);
        public void Copy(string source, string destination) => File.Copy(source, destination, overwrite: true);
        public void Move(string source, string destination) => File.Move(source, destination, overwrite: false);
        public void Delete(string path) => File.Delete(path);
    }

    /// <summary>Where the new exe is staged next to <paramref name="target"/>: <c>Lifeweaver.exe.new</c>.</summary>
    public static string StagingPath(string target) => target + ".new";

    /// <summary>Where the replaced exe goes: <c>Lifeweaver.old.exe</c> (renaming a running exe is allowed).</summary>
    public static string OldPath(string target) =>
        Path.Combine(Path.GetDirectoryName(target)!, Path.GetFileNameWithoutExtension(target) + ".old" + Path.GetExtension(target));

    /// <summary>
    /// Replaces <paramref name="target"/> with a copy of <paramref name="source"/> without ever leaving it missing:
    /// copy to <see cref="StagingPath"/>, rename the existing file to <see cref="OldPath"/>, move the staged copy in,
    /// then delete the old one (best effort; a still-running old exe is removed by <see cref="CleanUpLeftovers"/>).
    /// A failed step puts the old file back. Sharing violations (a process still exiting) are retried until
    /// <paramref name="timeout"/>, calling <paramref name="beforeEachTry"/> (stop the instances again) before every try.
    /// </summary>
    public static void ReplaceFile(string source, string target, IFileOps files, Action beforeEachTry,
        TimeSpan timeout, TimeSpan retryDelay, Action<TimeSpan> sleep)
    {
        string staged = StagingPath(target), old = OldPath(target);
        var clock = Stopwatch.StartNew();
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                if (attempt > 1) beforeEachTry();
                TryReplace(source, target, staged, old, files);
                TryDelete(files, old);
                return;
            }
            catch (Exception ex) when (IsTransient(ex) && clock.Elapsed < timeout)
            {
                Log.Write($"replacing {target} failed (try {attempt}), retrying: {ex.Message}");
                sleep(retryDelay);
            }
            catch
            {
                TryDelete(files, staged);
                throw;
            }
        }
    }

    static void TryReplace(string source, string target, string staged, string old, IFileOps files)
    {
        files.Copy(source, staged);
        bool hadTarget = files.Exists(target);
        if (hadTarget)
        {
            if (files.Exists(old)) files.Delete(old); // a locked leftover fails here and is retried
            files.Move(target, old);
        }
        try { files.Move(staged, target); }
        catch
        {
            if (hadTarget && !files.Exists(target))
            {
                try { files.Move(old, target); }
                catch (Exception ex) { Log.Error($"putting {old} back failed", ex); }
            }
            throw;
        }
    }

    /// <summary>Sharing / lock violations and access denied (a file of an exiting process): worth another try.</summary>
    public static bool IsTransient(Exception ex) =>
        ex is UnauthorizedAccessException || ex is IOException io && (io.HResult & 0xFFFF) is 32 or 33; // ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION

    static void TryDelete(IFileOps files, string path)
    {
        try { if (files.Exists(path)) files.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"could not delete {path} (removed at the next start): {ex.Message}");
        }
    }

    /// <summary>Deletes the <c>.old</c> / <c>.new</c> files a previous install could not remove. Best effort.</summary>
    public static void CleanUpLeftovers() => CleanUpLeftovers(InstallPath, RealFiles.Instance);

    public static void CleanUpLeftovers(string target, IFileOps files)
    {
        TryDelete(files, OldPath(target));
        TryDelete(files, StagingPath(target));
    }

    /// <summary>
    /// Deletes the Zone.Identifier stream ("downloaded from the internet") that CopyFile carries over from a
    /// downloaded exe, so the installed copy does not trigger SmartScreen at every logon. Best effort.
    /// </summary>
    public static void RemoveMarkOfTheWeb(string path)
    {
        try { File.Delete(path + ":Zone.Identifier"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            Log.Write($"could not remove Zone.Identifier from {path}: {ex.Message}");
        }
    }

    /// <summary>Elevated: removes the task if present. Files are left in place.</summary>
    public static void Uninstall()
    {
        if (IsTaskRegistered()) RunSchtasks($"/Delete /TN {TaskName} /F");
    }

    /// <summary>The DOMAIN\user name of the account this process runs as.</summary>
    public static string CurrentAccount()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.Name;
    }

    public static bool IsTaskRegistered() => Schtasks($"/Query /TN {TaskName}").ExitCode == 0;

    /// <summary>
    /// Creates the task pointing at <see cref="InstallPath"/> (only ever the installed exe: see
    /// <see cref="InstallFlow.OnAutostartToggled"/>) or deletes it. Throws if schtasks fails.
    /// </summary>
    public static void SetAutostart(bool on)
    {
        if (on) Register(InstallPath, CurrentAccount());
        else Uninstall();
    }

    /// <summary>Whether this process runs the installed exe.</summary>
    public static bool IsRunningFromInstallPath() =>
        Environment.ProcessPath is { } self && IsSamePath(self, InstallPath);

    /// <summary>Whether two paths name the same file (full path, case-insensitive, as on NTFS).</summary>
    public static bool IsSamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether two DOMAIN\user account names are the same (Windows account names are case-insensitive).</summary>
    public static bool IsSameAccount(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>The process ids to stop before installing: every Lifeweaver process in our session but our own.</summary>
    public static IEnumerable<int> OtherInstances(IEnumerable<(int Pid, int SessionId)> lifeweaverProcesses, int ownPid, int ownSessionId) =>
        lifeweaverProcesses.Where(p => p.Pid != ownPid && p.SessionId == ownSessionId).Select(p => p.Pid);

    static void Register(string exePath, string userId)
    {
        string xmlPath = Path.Combine(Path.GetTempPath(), $"Lifeweaver-task-{Guid.NewGuid():N}.xml");
        try
        {
            // The XML declares UTF-16, so the file must be UTF-16 (with BOM) or schtasks rejects it.
            File.WriteAllText(xmlPath, TaskXml.Build(exePath, userId), Encoding.Unicode);
            RunSchtasks($"/Create /TN {TaskName} /XML \"{xmlPath}\" /F");
        }
        finally
        {
            try { File.Delete(xmlPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    static void StopOtherInstances()
    {
        var processes = Process.GetProcessesByName(ProcessName);
        try
        {
            int ownSession;
            using (var self = Process.GetCurrentProcess()) ownSession = self.SessionId;
            var others = OtherInstances(processes.Select(p => (p.Id, SessionIdOrMinusOne(p))), Environment.ProcessId, ownSession).ToHashSet();
            foreach (var p in processes.Where(p => others.Contains(p.Id)))
            {
                try { p.Kill(); }
                catch (InvalidOperationException) { continue; } // already exited
                catch (System.ComponentModel.Win32Exception ex) { Log.Write($"could not stop process {p.Id}: {ex.Message}"); }
                if (!p.WaitForExit(KillTimeoutMs))
                    throw new InvalidOperationException($"Не вдалося закрити запущений Lifeweaver (PID {p.Id}). Закрийте його та спробуйте ще раз.");
            }
        }
        finally
        {
            foreach (var p in processes) p.Dispose();
        }
    }

    static int SessionIdOrMinusOne(Process p)
    {
        try { return p.SessionId; }
        catch (InvalidOperationException) { return -1; } // exited meanwhile
    }

    static void RunSchtasks(string arguments)
    {
        var (exitCode, output) = Schtasks(arguments);
        if (exitCode != 0)
            throw new InvalidOperationException($"schtasks {arguments.Split(' ')[0]} failed ({exitCode}): {output.Trim()}");
    }

    static (int ExitCode, string Output) Schtasks(string arguments)
    {
        // schtasks writes its messages in the OEM code page when redirected.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var oem = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = oem,
            StandardErrorEncoding = oem,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("schtasks.exe did not start.");
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(SchtasksTimeoutMs))
        {
            try { p.Kill(); } catch (InvalidOperationException) { }
            throw new TimeoutException($"schtasks {arguments.Split(' ')[0]} did not finish in {SchtasksTimeoutMs / 1000} s.");
        }
        return (p.ExitCode, stderr.Result + stdout.Result);
    }
}
