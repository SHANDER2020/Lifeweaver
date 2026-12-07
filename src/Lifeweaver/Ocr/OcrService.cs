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
    readonly System.Threading.Timer _idleTimer;
    readonly SynchronizationContext? _context;
    IOcrEngine? _engine;
    volatile bool _disposed;

    /// <summary>Raised after the idle engine was disposed, on the creating thread's context (if it had one).</summary>
    public event Action? EngineReleased;

    public TimeSpan IdleTimeout { get; }

    public OcrService(Func<IOcrEngine> createEngine, TimeSpan? idleTimeout = null)
    {
        _createEngine = createEngine;
        IdleTimeout = idleTimeout ?? DefaultIdleTimeout;
        _context = SynchronizationContext.Current;
        _idleTimer = new System.Threading.Timer(_ => ReleaseIfIdle());
    }

    /// <summary>Whether an engine is currently loaded.</summary>
    public bool IsLoaded => Volatile.Read(ref _engine) is not null;

    /// <summary>
    /// Recognizes <paramref name="image"/> off the calling thread. Cancelling abandons the request (the result is
    /// discarded; a recognition already running stops at its next step). Engine load failures and recognition errors
    /// surface as the task's exception; the next request tries to load again.
    /// </summary>
    public Task<string> RecognizeAsync(BgrImage image, CancellationToken cancel = default) =>
        Task.Run(() => Recognize(image, cancel), cancel);

    string Recognize(BgrImage image, CancellationToken cancel)
    {
        _gate.Wait(cancel);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ArmIdleTimer(Timeout.InfiniteTimeSpan);
            cancel.ThrowIfCancellationRequested();
            _engine ??= _createEngine();
            cancel.ThrowIfCancellationRequested();
            return _engine.Recognize(image, cancel);
        }
        finally
        {
            if (_disposed) DisposeEngine();
            else if (_engine is not null) ArmIdleTimer(IdleTimeout);
            _gate.Release();
        }
    }

    /// <summary>(Re)starts or stops the idle countdown; caller holds the gate.</summary>
    void ArmIdleTimer(TimeSpan due)
    {
        try { _idleTimer.Change(due, Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { DisposeEngine(); } // Dispose ran meanwhile and left the engine to us
    }

    void ReleaseIfIdle()
    {
        if (!_gate.Wait(0)) return; // a request is running; it re-arms the timer when it ends
        bool released;
        try { released = DisposeEngine(); }
        finally { _gate.Release(); }
        if (!released || _disposed) return;
        if (_context is null) EngineReleased?.Invoke();
        else _context.Post(_ => { if (!_disposed) EngineReleased?.Invoke(); }, null);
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
        _idleTimer.Dispose();
        if (!_gate.Wait(0)) return; // the running request disposes the engine in its finally
        try { DisposeEngine(); }
        finally { _gate.Release(); }
    }
}
