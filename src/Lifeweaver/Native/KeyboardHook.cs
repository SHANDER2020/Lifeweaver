using System.ComponentModel;
using System.Runtime.InteropServices;
using Lifeweaver.Core;

namespace Lifeweaver.Native;

/// <summary>
/// Global Shift+Win+S hook: a <c>WH_KEYBOARD_LL</c> hook on a dedicated high-priority thread with its own
/// message loop. Swallows the S of the combo so Explorer/Snipping Tool never see it, keeps the Win-up from
/// opening Start, and reinstalls itself every 60 s because Windows can silently drop LL hooks.
/// </summary>
public sealed class KeyboardHook : IDisposable
{
    const uint ReinstallIntervalMs = 60_000;
    const int GetMessageErrorBackoffMs = 100;
    /// <summary>After this many GetMessage failures in a row the queue is considered broken and the thread gives up.</summary>
    public const int MaxConsecutiveGetMessageErrors = 50;
    const uint WmReinstall = Win32.WM_APP + 1; // wParam: 1 = also Reset() the state machine

    readonly Action _onTrigger;
    readonly HotkeyStateMachine _state = new(vk => (Win32.GetAsyncKeyState(vk) & 0x8000) != 0);
    readonly Win32.LowLevelKeyboardProc _proc; // held in a field so the GC never collects the native callback
    readonly ManualResetEventSlim _ready = new();

    SynchronizationContext? _context;
    Thread? _thread;
    uint _threadId;
    IntPtr _hook;            // touched only on the hook thread (after start-up)
    int _installError;
    bool _disposed;

    readonly Action? _onFailed;

    /// <param name="onFailed">
    /// Posted like <paramref name="onTrigger"/> when the hook thread gave up after repeated GetMessage failures
    /// (the hook is then removed); <see cref="Start"/> may be called again to restart it.
    /// </param>
    public KeyboardHook(Action onTrigger, Action? onFailed = null)
    {
        _onTrigger = onTrigger;
        _onFailed = onFailed;
        _proc = HookProc;
    }

    /// <summary>
    /// Starts the hook thread and waits until the hook is installed. <c>onTrigger</c> is posted to the
    /// <see cref="SynchronizationContext"/> current at this call, or to the thread pool if there is none.
    /// </summary>
    /// <exception cref="Win32Exception">SetWindowsHookEx failed.</exception>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_thread is { IsAlive: false } dead) // the loop gave up earlier: allow a restart
        {
            dead.Join();
            _thread = null;
        }
        if (_thread is not null) throw new InvalidOperationException("Already started.");
        _ready.Reset(); // Start() may be retried after a failed install
        _installError = 0;

        _context = SynchronizationContext.Current;
        _thread = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "Lifeweaver keyboard hook" };
        _thread.Start();
        _ready.Wait();

        if (_installError != 0)
        {
            _thread.Join();
            _thread = null;
            throw new Win32Exception(_installError, "SetWindowsHookEx(WH_KEYBOARD_LL) failed.");
        }
    }

    /// <summary>Reinstalls the hook on the hook thread (new first, then the old one is removed); optionally forgets tracked key state.</summary>
    public void Reinstall(bool reset)
    {
        if (_disposed || _thread is null) return;
        Win32.PostThreadMessageW(_threadId, WmReinstall, reset ? 1u : 0u, IntPtr.Zero);
    }

    void Run()
    {
        _threadId = Win32.GetCurrentThreadId();
        // Force the thread's message queue to exist before anyone may PostThreadMessage to it.
        Win32.PeekMessageW(out _, IntPtr.Zero, 0, 0, Win32.PM_NOREMOVE);

        _hook = Install();
        if (_hook == IntPtr.Zero)
        {
            _installError = Marshal.GetLastPInvokeError();
            _ready.Set();
            return;
        }

        UIntPtr timer = Win32.SetTimer(IntPtr.Zero, UIntPtr.Zero, ReinstallIntervalMs, IntPtr.Zero);
        if (timer == UIntPtr.Zero) // keep running: the hook works, only the periodic self-heal is lost
            Log.Write($"SetTimer for hook reinstall failed (error {Marshal.GetLastPInvokeError()}).");
        _ready.Set();
        bool gaveUp = false;
        try
        {
            int result;
            int errorsInARow = 0;
            while ((result = Win32.GetMessageW(out var msg, IntPtr.Zero, 0, 0)) != 0)
            {
                if (result == -1)
                {
                    // Ride out transient failures (ending the loop removes the hook), but not a permanently broken queue.
                    Log.Write($"GetMessage on the hook thread failed (error {Marshal.GetLastPInvokeError()}).");
                    if (++errorsInARow >= MaxConsecutiveGetMessageErrors)
                    {
                        Log.Write($"giving up on the hook thread after {errorsInARow} GetMessage failures in a row.");
                        gaveUp = true;
                        break;
                    }
                    Thread.Sleep(GetMessageErrorBackoffMs);
                    continue;
                }
                errorsInARow = 0;
                if (msg.hwnd == IntPtr.Zero && msg.message == Win32.WM_TIMER && timer != UIntPtr.Zero && msg.wParam == timer)
                    ReinstallNow(reset: false); // never reset here: a mid-combo reset would let Win-up open Start
                else if (msg.hwnd == IntPtr.Zero && msg.message == WmReinstall)
                    ReinstallNow(reset: msg.wParam != UIntPtr.Zero);
                else
                {
                    Win32.TranslateMessage(msg);
                    Win32.DispatchMessageW(msg);
                }
            }
        }
        finally
        {
            if (timer != UIntPtr.Zero) Win32.KillTimer(IntPtr.Zero, timer);
            Win32.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
        if (gaveUp && _onFailed is { } onFailed) Post(onFailed);
    }

    IntPtr Install() => Win32.SetWindowsHookExW(Win32.WH_KEYBOARD_LL, _proc, Win32.GetModuleHandleW(null), 0);

    void ReinstallNow(bool reset)
    {
        if (reset) _state.Reset();
        IntPtr fresh = Install();
        if (fresh == IntPtr.Zero) return; // keep the old hook rather than end up with none
        Win32.UnhookWindowsHookEx(_hook);
        _hook = fresh;
    }

    IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        // Nothing may escape into native code: on any failure the key simply passes through.
        try
        {
            if (nCode >= 0)
            {
                // KBDLLHOOKSTRUCT: vkCode at offset 0, flags at offset 8. Read directly: no per-key allocation.
                int vk = Marshal.ReadInt32(lParam, 0);
                uint flags = (uint)Marshal.ReadInt32(lParam, 8);
                int message = (int)wParam;
                bool down = message is Win32.WM_KEYDOWN or Win32.WM_SYSKEYDOWN;
                bool injected = (flags & Win32.LLKHF_INJECTED) != 0;

                var decision = _state.OnKey(vk, down, injected);

                if (decision.Trigger) PostTrigger();
                if (decision.Action == HookAction.Swallow) return 1;
                if (decision.InjectDummyFirst) InjectDummyKey();
            }
        }
        catch (Exception ex)
        {
            Log.Write($"keyboard hook callback failed: {ex}");
        }
        return Win32.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    void PostTrigger() => Post(_onTrigger);

    void Post(Action callback)
    {
        if (_context is { } ctx) ctx.Post(_ => Invoke(callback), null);
        else ThreadPool.QueueUserWorkItem(_ => Invoke(callback));
    }

    static void Invoke(Action callback)
    {
        try { callback(); }
        catch (Exception ex) { Log.Write($"keyboard hook callback handler failed: {ex}"); }
    }

    static void InjectDummyKey()
    {
        if (!Win32.TapUnassignedKey()) // e.g. blocked by UIPI; the Win-up may then open Start
            Log.Write($"SendInput of dummy key failed (error {Marshal.GetLastPInvokeError()}).");
    }

    static readonly TimeSpan JoinTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Ends the message loop (the thread then kills the reinstall timer and unhooks) and joins the hook thread,
    /// waiting at most 2 s. The thread is a background thread, so a hung one cannot keep the process alive.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_thread is not null)
        {
            if (!Win32.PostThreadMessageW(_threadId, Win32.WM_QUIT, UIntPtr.Zero, IntPtr.Zero))
                Log.Write($"PostThreadMessage(WM_QUIT) to hook thread failed (error {Marshal.GetLastPInvokeError()}).");
            if (!_thread.Join(JoinTimeout))
                Log.Write("hook thread did not exit within 2 s.");
            _thread = null;
        }
        _ready.Dispose();
    }
}
