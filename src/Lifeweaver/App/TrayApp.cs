using System.ComponentModel;
using System.Diagnostics;
using System.Runtime;
using Lifeweaver.Core;
using Lifeweaver.Native;
using Lifeweaver.Ocr;
using Lifeweaver.UI;
using Microsoft.Win32;

namespace Lifeweaver.App;

/// <summary>
/// The running app: tray icon and menu, the global Shift+Win+S hook, and the capture → overlay flow.
/// Lives on the UI thread; at most one overlay is open at a time.
/// </summary>
public sealed class TrayApp : ApplicationContext
{
    static readonly Color MenuBackground = Color.FromArgb(0x1F, 0x1F, 0x23);
    static readonly Color MenuText = Color.FromArgb(0xEE, 0xEE, 0xEE);
    static readonly Color MenuHover = Color.FromArgb(0x30, 0x30, 0x34); // #FFFFFF14 over the background
    static readonly Color MenuBorder = Color.FromArgb(0x3A, 0x3A, 0x40);
    /// <summary>Wait after the menu closes so its DWM fade-out and shadow are gone before the screen is captured.</summary>
    const int MenuFadeMs = 150;
    /// <summary>Re-adds the tray icon once this long after start, in case the taskbar did not exist yet at logon.</summary>
    const int IconReAddDelayMs = 15_000;
    const int HookRetryIntervalMs = 5_000;
    const int HookRetryAttempts = 5;
    /// <summary>Second try at bringing a new overlay to the foreground, after the first attempt lost to the foreground lock.</summary>
    const int ForegroundRetryDelayMs = 100;
    /// <summary>Minimum time between two "Помилка" toasts from <see cref="RecoverFromError"/>.</summary>
    public const int ErrorToastIntervalMs = 2_000;
    /// <summary>
    /// Wait after start-up and after an overlay closes before giving memory back (<see cref="TrimMemory"/>),
    /// so the trim runs once things are idle, not while the user may still be acting.
    /// </summary>
    const int TrimDelayMs = 2_000;
    /// <summary>Side of the screen corner <see cref="WarmUp"/> captures.</summary>
    const int WarmUpSizePx = 16;

    readonly AppSettings _settings;
    readonly NotifyIcon _notifyIcon;
    readonly ContextMenuStrip _menu;
    readonly Font _menuFont = new("Segoe UI", 9f);
    readonly KeyboardHook _hook;
    readonly System.Windows.Forms.Timer _menuCaptureTimer = new() { Interval = MenuFadeMs };
    readonly System.Windows.Forms.Timer _iconReAddTimer = new() { Interval = IconReAddDelayMs };
    readonly System.Windows.Forms.Timer _hookRetryTimer = new() { Interval = HookRetryIntervalMs };
    readonly System.Windows.Forms.Timer _trimTimer = new() { Interval = TrimDelayMs };
    /// <summary>Text recognition, shared by all overlays; its engine loads on first use and unloads when idle.</summary>
    readonly OcrService _ocr;
    int _hookRetriesLeft = HookRetryAttempts;
    bool _captureWhenMenuClosed;
    IntPtr _iconHandle;
    OverlayForm? _overlay;
    SettingsForm? _settingsForm;
    ConverterForm? _converterForm;
    bool _cleanedUp;
    bool _recovering;
    long? _lastErrorToastMs;

    public TrayApp()
    {
        // The hook posts its trigger to the context current at Start(): make sure it is the UI thread's.
        if (SynchronizationContext.Current is not WindowsFormsSynchronizationContext)
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());

        _settings = AppSettings.Load(AppSettings.DefaultPath);
        _ocr = new OcrService(() => OcrEngine.Load()); // created on the UI thread: EngineReleased comes back here
        _ocr.EngineReleased += TrimMemory;

        _menu = new ContextMenuStrip
        {
            Renderer = new DarkMenuRenderer(),
            BackColor = MenuBackground,
            ForeColor = MenuText,
            ShowImageMargin = false,
            Font = _menuFont,
        };
        _menu.Items.Add("Зробити скрін", null, (_, _) => CaptureAfterMenuCloses());
        _menu.Items.Add("Відкрити папку зі скрінами", null, (_, _) => OpenSaveFolder());
        _menu.Items.Add("Конвертувати фото…", null, (_, _) => ShowConverter());
        _menu.Items.Add("Налаштування…", null, (_, _) => ShowSettings());
        if (InstallFlow.ShowInstallMenuItem(Installer.IsRunningFromInstallPath(), Elevation.IsAdministratorsAccount()))
            _menu.Items.Add("Встановити…", null, (_, _) => Install());
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("Вихід", null, (_, _) => ExitThread());
        _menu.Closed += (_, _) =>
        {
            if (!_captureWhenMenuClosed) return;
            _captureWhenMenuClosed = false;
            _menuCaptureTimer.Start();
        };
        _menuCaptureTimer.Tick += (_, _) =>
        {
            _menuCaptureTimer.Stop();
            Capture();
        };

        AllowTaskbarCreatedThroughUipi();
        _notifyIcon = new NotifyIcon
        {
            Text = "Lifeweaver — Shift+Win+S",
            ContextMenuStrip = _menu,
        };
        UpdateTrayIcon();
        _notifyIcon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Capture(); };
        _notifyIcon.Visible = true;
        _iconReAddTimer.Tick += (_, _) =>
        {
            _iconReAddTimer.Stop();
            ReAddTrayIcon();
        };
        _iconReAddTimer.Start();

        _hook = new KeyboardHook(OnHotkey, OnHookFailed);
        _hookRetryTimer.Tick += (_, _) => RetryHook();
        if (!TryStartHook())
        {
            Toast.Show("✕ Не вдалося перехопити Shift+Win+S", error: true);
            _hookRetryTimer.Start();
        }

        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        _trimTimer.Tick += (_, _) =>
        {
            _trimTimer.Stop();
            TrimMemory();
        };
        SynchronizationContext.Current!.Post(_ => WarmUp(), null);
    }

    // ---------------------------------------------------------------- capture

    /// <summary>
    /// With an overlay already open the hotkey does not open a second one; it pulls the open overlay to the
    /// foreground instead (recovers an overlay that lost, or never got, keyboard focus).
    /// </summary>
    void OnHotkey()
    {
        if (_overlay is { } open)
        {
            if (open.IsDisposed) return;
            // While Save As is open the overlay is disabled: focusing it would hide the dialog behind it.
            if (open.IsBlockedByModal) open.BringModalToFront();
            else open.ForceForeground();
            return;
        }
        Capture();
    }

    void Capture()
    {
        if (_overlay is not null || _cleanedUp) return;
        OverlayForm? overlay = null;
        try
        {
            var shot = ScreenCapture.CaptureVirtualScreen(out var virtualBounds);
            overlay = new OverlayForm(shot, virtualBounds, _settings, _ocr); // owns shot, also if it throws
            overlay.OverlayClosed += () =>
            {
                if (_overlay == overlay) _overlay = null;
                ScheduleTrim();
            };
            _overlay = overlay;
            overlay.Show();
            if (!overlay.ForceForeground()) RetryForegroundSoon(overlay);
        }
        catch (Exception ex)
        {
            Log.Write($"capture failed: {ex}");
            _overlay = null;
            overlay?.Dispose();
            ScheduleTrim(); // Dispose (unlike Close) raises no OverlayClosed, so release the capture's memory here
            Toast.Show("✕ Не вдалося зробити скрін", error: true);
        }
    }

    /// <summary>One more <see cref="OverlayForm.ForceForeground"/> shortly after the first one failed.</summary>
    void RetryForegroundSoon(OverlayForm overlay)
    {
        var timer = new System.Windows.Forms.Timer { Interval = ForegroundRetryDelayMs };
        timer.Tick += (_, _) =>
        {
            timer.Dispose();
            if (_overlay != overlay || overlay.IsDisposed) return;
            if (!overlay.ForceForeground()) Log.Write("overlay did not get the foreground (retry failed too).");
        };
        timer.Start();
    }

    /// <summary>
    /// Last-resort handling of an unhandled UI-thread exception (already logged by the caller): closes the
    /// overlay, which may be in a broken state, and tells the user where to look. Never throws.
    /// </summary>
    public void RecoverFromError()
    {
        if (_recovering) return; // an exception raised while recovering: don't recurse
        _recovering = true;
        try
        {
            var overlay = _overlay;
            _overlay = null;
            if (overlay is not null)
            {
                try { overlay.Close(); }
                catch (Exception ex)
                {
                    Log.Error("closing the overlay after an error failed", ex);
                    try { overlay.Dispose(); } catch (Exception) { /* nothing left to do */ }
                }
            }
            long now = Environment.TickCount64;
            if (!IsErrorToastDue(now, _lastErrorToastMs)) return; // a repeating exception must not stack toasts
            _lastErrorToastMs = now;
            try { Toast.Show("✕ Помилка — див. log.txt", error: true); }
            catch (Exception ex) { Log.Error("showing the error toast failed", ex); }
        }
        finally { _recovering = false; }
    }

    /// <summary>Whether the error toast may be shown at <paramref name="nowMs"/>: at most one per <see cref="ErrorToastIntervalMs"/>.</summary>
    public static bool IsErrorToastDue(long nowMs, long? lastShownMs) =>
        lastShownMs is not { } last || nowMs - last >= ErrorToastIntervalMs;

    /// <summary>
    /// The menu item's Click is raised while the menu is still on screen: close it first and capture only
    /// once it (and its fade-out) is gone.
    /// </summary>
    void CaptureAfterMenuCloses()
    {
        _captureWhenMenuClosed = true;
        _menu.Close(ToolStripDropDownCloseReason.ItemClicked); // raises Closed, which starts the timer
        if (_captureWhenMenuClosed) // the menu was already closed: Closed did not fire
        {
            _captureWhenMenuClosed = false;
            _menuCaptureTimer.Start();
        }
    }

    /// <summary>
    /// JITs the capture and overlay paths once so the first real hotkey opens fast. A tiny corner of the screen
    /// is enough for that: the code is the same, without allocating full-screen bitmaps.
    /// </summary>
    void WarmUp()
    {
        if (_cleanedUp || _overlay is not null) return;
        try
        {
            var corner = new Rectangle(ScreenCapture.VirtualScreenBounds().Location, new Size(WarmUpSizePx, WarmUpSizePx));
            new OverlayForm(ScreenCapture.Capture(corner), corner, _settings).Dispose();
        }
        catch (Exception ex)
        {
            Log.Write($"warm-up failed: {ex}");
        }
        ScheduleTrim();
    }

    // ---------------------------------------------------------------- memory

    /// <summary>(Re)starts the countdown to <see cref="TrimMemory"/>.</summary>
    void ScheduleTrim()
    {
        if (_cleanedUp) return;
        _trimTimer.Stop();
        _trimTimer.Start();
    }

    /// <summary>
    /// The app idles in the tray almost all the time: after a capture, the start-up warm-up or the unloading of the
    /// idle OCR engine, compact the managed heap, let finalizers release native leftovers, and drop the working set
    /// so idle pages go back to the OS. Pages the next hotkey needs fault back in, normally from RAM (the standby
    /// list), which is cheap.
    /// </summary>
    void TrimMemory()
    {
        if (_cleanedUp || _overlay is not null) return; // an open overlay schedules another trim when it closes
        if (_converterForm is not null) return;          // nor while the converter is open: it schedules one when it is released
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        Win32.SetProcessWorkingSetSize(Win32.GetCurrentProcess(), -1, -1);
    }

    // ---------------------------------------------------------------- keyboard hook

    bool TryStartHook()
    {
        try
        {
            _hook.Start();
            return true;
        }
        catch (Win32Exception ex)
        {
            Log.Error("installing the keyboard hook failed", ex);
            return false;
        }
    }

    /// <summary>The hook thread gave up (its message queue kept failing): restart it with a fresh round of retries.</summary>
    void OnHookFailed()
    {
        if (_cleanedUp) return;
        _hookRetriesLeft = HookRetryAttempts;
        _hookRetryTimer.Start();
    }

    void RetryHook()
    {
        if (_cleanedUp) return;
        _hookRetriesLeft--;
        if (TryStartHook())
        {
            _hookRetryTimer.Stop();
            Log.Write("keyboard hook installed on retry.");
        }
        else if (_hookRetriesLeft <= 0)
        {
            _hookRetryTimer.Stop();
            Log.Write($"giving up on the keyboard hook after {HookRetryAttempts} retries.");
        }
    }

    // ---------------------------------------------------------------- menu actions

    void OpenSaveFolder()
    {
        try
        {
            Directory.CreateDirectory(_settings.SaveFolder);
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            Process.Start(new ProcessStartInfo(explorer, $"\"{_settings.SaveFolder}\"") { UseShellExecute = false })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Write($"opening the save folder failed: {ex}");
            Toast.Show("✕ Не вдалося відкрити папку", error: true);
        }
    }

    /// <summary>
    /// Portable copy: install it (one UAC prompt). The elevated installer stops this instance and starts the
    /// installed copy; if UAC is declined or the relaunch fails, this instance keeps running.
    /// </summary>
    void Install()
    {
        try
        {
            Elevation.TryRelaunch(LaunchCommand.Install);
        }
        catch (Exception ex)
        {
            Log.Write($"starting the installer failed: {ex}");
            Toast.Show("✕ Не вдалося встановити", error: true);
        }
    }

    void ShowSettings()
    {
        if (_settingsForm is null)
        {
            _settingsForm = new SettingsForm(_settings);
            _settingsForm.FormClosed += (_, _) => _settingsForm = null;
            _settingsForm.Show();
        }
        _settingsForm.Activate();
    }

    /// <summary>
    /// Opens the photo converter, or brings the open one to the front (restored if minimised): one window at a time.
    /// When it is released (closed, batch over) ImageMagick's images are long disposed: collect and trim the rest.
    /// The native library itself stays loaded (it cannot be unloaded safely); its pages are file-backed and leave
    /// the working set with the trim.
    /// </summary>
    void ShowConverter()
    {
        if (_cleanedUp) return;
        try
        {
            if (_converterForm is { IsDisposed: false } open)
            {
                if (open.WindowState == FormWindowState.Minimized) open.WindowState = FormWindowState.Normal;
                open.Activate();
                Win32.SetForegroundWindow(open.Handle);
                return;
            }
            var form = new ConverterForm(_settings);
            form.Released += () =>
            {
                if (_converterForm == form) _converterForm = null;
                ScheduleTrim();
            };
            _converterForm = form;
            form.Show();
            form.Activate();
        }
        catch (Exception ex)
        {
            Log.Write($"opening the converter failed: {ex}");
            _converterForm = null;
            Toast.Show("✕ Не вдалося відкрити конвертер", error: true);
        }
    }

    // ---------------------------------------------------------------- system events

    void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionUnlock) _hook.Reinstall(reset: true);
    }

    void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) _hook.Reinstall(reset: true);
    }

    void OnDisplaySettingsChanged(object? sender, EventArgs e) => UpdateTrayIcon();

    /// <summary>
    /// The task runs elevated, and UIPI drops the "TaskbarCreated" broadcast Explorer sends to lower-integrity
    /// processes when the taskbar (re)appears; NotifyIcon re-adds its icon on that message, so let it through.
    /// ChangeWindowMessageFilter is process-wide: NotifyIcon's hidden window is not reachable for the Ex variant.
    /// </summary>
    static void AllowTaskbarCreatedThroughUipi()
    {
        uint taskbarCreated = Win32.RegisterWindowMessageW("TaskbarCreated");
        if (taskbarCreated == 0 || !Win32.ChangeWindowMessageFilter(taskbarCreated, Win32.MSGFLT_ADD))
            Log.Write($"allowing TaskbarCreated through UIPI failed (error {System.Runtime.InteropServices.Marshal.GetLastPInvokeError()}).");
    }

    /// <summary>Hides and shows the icon, which deletes and re-adds it in the notification area.</summary>
    void ReAddTrayIcon()
    {
        if (_cleanedUp) return;
        _notifyIcon.Visible = false;
        _notifyIcon.Visible = true;
    }

    /// <summary>Renders the logo at the small-icon size of the primary monitor's DPI and swaps it in.</summary>
    void UpdateTrayIcon()
    {
        if (_cleanedUp) return;
        int size = Theme.Scale(16, PrimaryMonitorDpi());
        IntPtr fresh;
        using (var bmp = LogoRenderer.Render(size))
            fresh = bmp.GetHicon();

        var oldIcon = _notifyIcon.Icon;
        IntPtr oldHandle = _iconHandle;
        _notifyIcon.Icon = Icon.FromHandle(fresh); // FromHandle does not own the HICON: we destroy it ourselves
        _iconHandle = fresh;
        oldIcon?.Dispose();
        if (oldHandle != IntPtr.Zero) Win32.DestroyIcon(oldHandle);
    }

    static int PrimaryMonitorDpi()
    {
        IntPtr monitor = Win32.MonitorFromPoint(new Win32.POINT(0, 0), Win32.MONITOR_DEFAULTTONEAREST);
        return Win32.GetDpiForMonitor(monitor, Win32.MDT_EFFECTIVE_DPI, out uint dpi, out _) == 0 ? (int)dpi : 96;
    }

    // ---------------------------------------------------------------- shutdown

    protected override void ExitThreadCore()
    {
        CleanUp();
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) CleanUp();
        base.Dispose(disposing);
    }

    void CleanUp()
    {
        if (_cleanedUp) return;
        _cleanedUp = true;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _hook.Dispose();
        _menuCaptureTimer.Dispose();
        _iconReAddTimer.Dispose();
        _hookRetryTimer.Dispose();
        _trimTimer.Dispose();
        _overlay?.Close();
        _ocr.Dispose();
        _settingsForm?.Close();
        _converterForm?.Dispose(); // exiting: no waiting for a batch (its threads are background threads)
        _notifyIcon.Visible = false;
        _notifyIcon.Icon?.Dispose();
        _notifyIcon.Dispose();
        if (_iconHandle != IntPtr.Zero) Win32.DestroyIcon(_iconHandle);
        _iconHandle = IntPtr.Zero;
        _menu.Dispose();
        _menuFont.Dispose();
    }

    // ---------------------------------------------------------------- dark menu

    sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkMenuColors()) => RoundedEdges = false;

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = MenuText;
            base.OnRenderItemText(e);
        }
    }

    sealed class DarkMenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => MenuBackground;
        public override Color ImageMarginGradientBegin => MenuBackground;
        public override Color ImageMarginGradientMiddle => MenuBackground;
        public override Color ImageMarginGradientEnd => MenuBackground;
        public override Color MenuBorder => TrayApp.MenuBorder;
        public override Color MenuItemBorder => MenuHover;
        public override Color MenuItemSelected => MenuHover;
        public override Color MenuItemSelectedGradientBegin => MenuHover;
        public override Color MenuItemSelectedGradientEnd => MenuHover;
        public override Color MenuItemPressedGradientBegin => MenuHover;
        public override Color MenuItemPressedGradientEnd => MenuHover;
        public override Color SeparatorDark => TrayApp.MenuBorder;
        public override Color SeparatorLight => MenuBackground;
    }
}
