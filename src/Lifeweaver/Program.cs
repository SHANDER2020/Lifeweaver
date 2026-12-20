using Lifeweaver.App;
using Lifeweaver.Core;

namespace Lifeweaver;

static class Program
{
    const string MutexName = @"Local\Lifeweaver.SingleInstance";
    const string InstallPrompt =
        "Встановити Lifeweaver? Програма скопіюється в Program Files і запускатиметься разом з Windows " +
        "(потрібен один запит адміністратора).";

    static TrayApp? _app;

    [STAThread]
    static void Main(string[] args)
    {
        // Never the stock WinForms crash dialog: UI-thread exceptions are logged and the app keeps running.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += OnThreadException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;

        // Started from a user-writable folder (or by the logon task with some other working directory): native code
        // that reads files from the current directory must only ever see the exe folder.
        WorkingDirectory.Pin();

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        var launch = LaunchArgs.Parse(args);
        switch (launch.Command)
        {
            case LaunchCommand.Install:
                RunPrivileged(launch, () => Installer.Install(startNow: !launch.Quiet), "Не вдалося встановити Lifeweaver");
                return;
            case LaunchCommand.Uninstall:
                RunPrivileged(launch, Installer.Uninstall, "Не вдалося видалити автозапуск Lifeweaver");
                return;
        }

        if (!TryAcquireSingleInstance(out var mutex)) return;
        if (Installer.IsRunningFromInstallPath()) Installer.CleanUpLeftovers(); // the exe an update replaced
        Converter.TempJournal.Default.CleanUp(); // temporary files of a conversion the last run could not finish

        var settings = AppSettings.Load(AppSettings.DefaultPath);
        if (InstallFlow.OnStart(Installer.IsRunningFromInstallPath(), IsTaskRegisteredSafe(),
                Elevation.IsAdministratorsAccount(), settings.InstallDeclined) == StartupChoice.OfferInstall)
        {
            if (MessageBox.Show(InstallPrompt, "Lifeweaver", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                mutex.Dispose(); // the installer stops this instance and starts the installed copy, which needs the mutex
                if (InstallFromFirstRun()) return;
                if (!TryAcquireSingleInstance(out mutex)) return; // install did not happen: run the tray app from here
            }
            else
            {
                settings.InstallDeclined = true;
                try { settings.Save(AppSettings.DefaultPath); }
                catch (Exception ex) { Log.Write($"saving the declined install prompt failed: {ex}"); }
            }
        }

        using (mutex)
        using (var app = new TrayApp())
        {
            _app = app;
            Application.Run(app);
            _app = null;
        }
    }

    /// <summary>Takes the per-session single-instance mutex; false if another instance (maybe elevated) holds it.</summary>
    static bool TryAcquireSingleInstance(out Mutex mutex)
    {
        mutex = null!;
        try
        {
            var m = new Mutex(initiallyOwned: false, MutexName, out bool createdNew);
            if (!createdNew)
            {
                m.Dispose();
                return false; // another instance is running
            }
            mutex = m;
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false; // an elevated instance owns the mutex
        }
    }

    static void OnThreadException(object sender, ThreadExceptionEventArgs e)
    {
        Log.Error("unhandled exception on the UI thread", e.Exception);
        _app?.RecoverFromError();
    }

    /// <summary>An exception on another thread ends the process (CLR policy): all we can do is record it.</summary>
    static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e) =>
        Log.Write($"unhandled exception (terminating: {e.IsTerminating}): {e.ExceptionObject}");

    /// <summary>
    /// "Так" in the first-run prompt: installs in-process if already elevated, else through the <c>runas</c>
    /// relaunch, waiting for it (on success the elevated installer stops this process). Returns whether the install
    /// succeeded; false (UAC declined, relaunch failed, installer failed) lets the caller run the tray app from here.
    /// </summary>
    static bool InstallFromFirstRun()
    {
        const string failure = "Не вдалося встановити Lifeweaver";
        var install = new LaunchArgs(LaunchCommand.Install, null);
        if (Elevation.IsElevated()) return RunPrivileged(install, () => Installer.Install(), failure);
        try
        {
            using var elevated = Elevation.Relaunch(LaunchCommand.Install);
            if (elevated is null) return false; // UAC declined
            elevated.WaitForExit();
            return elevated.ExitCode == 0;
        }
        catch (Exception ex)
        {
            Log.Write($"{failure}: {ex}");
            MessageBox.Show($"{failure}:\n{ex.Message}", "Lifeweaver", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    static bool IsTaskRegisteredSafe()
    {
        try { return Installer.IsTaskRegistered(); }
        catch (Exception ex)
        {
            Log.Write($"querying the autostart task failed: {ex}");
            return false;
        }
    }

    /// <summary>
    /// Runs <paramref name="action"/> elevated: relaunches itself with <c>runas</c> if needed (passing the
    /// current account), and refuses to act for a different account than the one that asked. With
    /// <c>--quiet</c> errors are logged and set exit code 1 instead of showing a message box. Returns whether
    /// <paramref name="action"/> ran here and succeeded (false also after a relaunch).
    /// </summary>
    static bool RunPrivileged(LaunchArgs launch, Action action, string failure)
    {
        string me = Installer.CurrentAccount();
        switch (InstallFlow.Privileged(Elevation.IsElevated(), launch.ForUser, me, launch.Quiet))
        {
            case PrivilegedStep.RelaunchElevated:
                try { Elevation.TryRelaunch(launch.Command); }
                catch (Exception ex) { Fail(launch, $"{failure}:\n{ex.Message}"); }
                return false;
            case PrivilegedStep.FailNotElevated:
                // Quiet (no UAC prompt), or this already is the runas relaunch yet not elevated (e.g. UAC disabled
                // for a standard user): don't loop.
                Fail(launch, $"{failure}:\nПотрібні права адміністратора");
                return false;
            case PrivilegedStep.FailOtherAccount:
                // A standard account elevated with another admin's credentials: the task would belong to the wrong user.
                Fail(launch, "Потрібен обліковий запис адміністратора");
                return false;
        }

        try
        {
            action();
            return true;
        }
        catch (Exception ex)
        {
            Fail(launch, $"{failure}:\n{ex.Message}");
            return false;
        }
    }

    static void Fail(LaunchArgs launch, string text)
    {
        Environment.ExitCode = 1;
        Log.Write(text.Replace('\n', ' '));
        if (!launch.Quiet) MessageBox.Show(text, "Lifeweaver", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}
