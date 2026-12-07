namespace Lifeweaver.Ocr;

/// <summary>
/// The app's single OCR engine: created on the first request, used by one request at a time (requests queue), and
/// disposed after <see cref="IdleTimeout"/> without requests so the ~50 MB of models do not stay in memory.
/// Recognition runs on a thread-pool thread; <see cref="EngineReleased"/> is raised on the context the service was
/// created on (the UI thread), so the app can give the freed memory back to the OS.
/// </summary>
public sealed class OcrService : IDisposable
{
    public static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromSeconds(60);

    readonly Func<IOcrEngine> _createEngine;
    readonly SemaphoreSlim _gate = new(1, 1);
    readonly SynchronizationContext? _context;
    IOcrEngine? _engine;
    // Both guarded by the gate. Every (re)arm gets a new timer and stamp, so a callback of an earlier arm that is
    // already queued when a new request starts cannot dispose the engine that request is about to use.
    System.Threading.Timer? _idleTimer;
    long _idleStamp;
    volatile bool _disposed;

    /// <summary>Raised after the idle engine was disposed, on the creating thread's context (if it had one).</summary>
    public event Action? EngineReleased;

    public TimeSpan IdleTimeout { get; }

    public OcrService(Func<IOcrEngine> createEngine, TimeSpan? idleTimeout = null)
    {
        _createEngine = createEngine;
        IdleTimeout = idleTimeout ?? DefaultIdleTimeout;
        _context = SynchronizationContext.Current;
    }

    /// <summary>Whether an engine is currently loaded.</summary>
    public bool IsLoaded => Volatile.Read(ref _engine) is not null;

    /// <summary>
    /// Recognizes <paramref name="image"/> off the calling thread. Cancelling abandons the request (the result is
    /// discarded; a recognition already running stops at its next step). Engine load failures and recognition errors
    /// surface as the task's exception; the next request tries to load again.
    /// </summary>
    public Task<OcrResult> RecognizeAsync(BgrImage image, CancellationToken cancel = default) =>
        Task.Run(() => Recognize(image, cancel), cancel);

    OcrResult Recognize(BgrImage image, CancellationToken cancel)
    {
        _gate.Wait(cancel);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ArmIdleTimer(start: false);
            cancel.ThrowIfCancellationRequested();
            _engine ??= _createEngine();
            cancel.ThrowIfCancellationRequested();
            return _engine.Recognize(image, cancel);
        }
        finally
        {
            if (_disposed)
            {
                ArmIdleTimer(start: false);
                DisposeEngine();
            }
            else if (_engine is not null) ArmIdleTimer(start: true);
            _gate.Release();
        }
    }

    /// <summary>Stops the idle countdown and, if <paramref name="start"/>, starts a fresh one; caller holds the gate.</summary>
    void ArmIdleTimer(bool start)
    {
        long stamp = ++_idleStamp; // callbacks of earlier arms are stale from now on
        _idleTimer?.Dispose();
        _idleTimer = start ? new System.Threading.Timer(_ => ReleaseIfIdle(stamp), null, IdleTimeout, Timeout.InfiniteTimeSpan) : null;
    }

    /// <summary>Idle timer callback (thread pool): disposes the engine unless a request ran since this timer was armed.</summary>
    void ReleaseIfIdle(long stamp)
    {
        if (!_gate.Wait(0)) return; // a request is running; it re-arms the timer when it ends
        bool released;
        try
        {
            if (stamp != _idleStamp) return; // stale: a later request re-armed (or stopped) the countdown
            ArmIdleTimer(start: false);
            released = DisposeEngine();
        }
        finally { _gate.Release(); }
        if (released && !_disposed) RaiseEngineReleased();
    }

    /// <summary>Raises <see cref="EngineReleased"/> on the creating context; never throws on the pool thread
    /// (the UI context may already be gone at shutdown).</summary>
    void RaiseEngineReleased()
    {
        try
        {
            if (_context is null) EngineReleased?.Invoke();
            else _context.Post(_ => { if (!_disposed) EngineReleased?.Invoke(); }, null);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            Core.Log.Write($"OCR engine released, but the UI could not be notified: {ex.Message}");
        }
    }

    /// <summary>Disposes the engine if there is one (caller holds the gate); returns whether it did.</summary>
    bool DisposeEngine()
    {
        var engine = _engine;
        if (engine is null) return false;
        _engine = null;
        try { engine.Dispose(); }
        catch (Exception ex) { Core.Log.Error("disposing the OCR engine failed", ex); }
        return true;
    }

    /// <summary>Disposes the engine now, or when the running request ends.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // A running request disposes the engine in its finally; a timer it armed just before seeing the flag
        // disposes it when it fires (ReleaseIfIdle does not check the flag before disposing).
        if (!_gate.Wait(0)) return;
        try
        {
            ArmIdleTimer(start: false);
            DisposeEngine();
        }
        finally { _gate.Release(); }
    }
}
