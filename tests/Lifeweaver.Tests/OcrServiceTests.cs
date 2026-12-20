using Lifeweaver.Ocr;

namespace Lifeweaver.Tests;

public class OcrServiceTests
{
    static readonly BgrImage Image = new(8, 8);

    sealed class FakeEngine(Func<string>? result = null, int delayMs = 0) : IOcrEngine
    {
        static int _running;
        public static int MaxConcurrent;
        public int Calls;
        public bool Disposed;
        public readonly ManualResetEventSlim Started = new();

        public OcrResult Recognize(BgrImage image, CancellationToken cancel = default)
        {
            int now = Interlocked.Increment(ref _running);
            InterlockedMax(ref MaxConcurrent, now);
            try
            {
                Calls++;
                Started.Set();
                if (delayMs > 0) cancel.WaitHandle.WaitOne(delayMs); // returns early once cancelled
                cancel.ThrowIfCancellationRequested();
                return new OcrResult([new OcrWord(result?.Invoke() ?? "text", new Rectangle(0, 0, 4, 4), 0)]);
            }
            finally { Interlocked.Decrement(ref _running); }
        }

        public void Dispose() => Disposed = true;

        static void InterlockedMax(ref int target, int value)
        {
            int seen;
            while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen) { }
        }
    }

    [Fact]
    public async Task Engine_IsCreatedLazilyOnce_AndReused()
    {
        int created = 0;
        var engine = new FakeEngine();
        using var service = new OcrService(() => { created++; return engine; }, TimeSpan.FromMinutes(5));
        Assert.False(service.IsLoaded);
        Assert.Equal(0, created);

        Assert.Equal("text", (await service.RecognizeAsync(Image)).Text);
        Assert.Equal("text", (await service.RecognizeAsync(Image)).Text);
        Assert.Equal(1, created);
        Assert.Equal(2, engine.Calls);
        Assert.True(service.IsLoaded);
    }

    [Fact]
    public async Task OverlappingRequests_RunOneAtATime()
    {
        var engine = new FakeEngine(delayMs: 30);
        using var service = new OcrService(() => engine, TimeSpan.FromMinutes(5));
        FakeEngine.MaxConcurrent = 0;
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => service.RecognizeAsync(Image)));
        Assert.Equal(5, engine.Calls);
        Assert.Equal(1, FakeEngine.MaxConcurrent);
    }

    [Fact]
    public async Task IdleEngine_IsDisposed_ThenReleasedIsRaised_AndTheNextRequestLoadsAgain()
    {
        var engines = new List<FakeEngine>();
        using var service = new OcrService(() => { var e = new FakeEngine(); engines.Add(e); return e; }, TimeSpan.FromMilliseconds(100));
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.EngineReleased += () => released.TrySetResult();

        await service.RecognizeAsync(Image);
        await released.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(engines[0].Disposed);
        Assert.False(service.IsLoaded);

        await service.RecognizeAsync(Image);
        Assert.Equal(2, engines.Count);
        Assert.False(engines[1].Disposed);
    }

    [Fact]
    public async Task Requests_KeepTheEngineAlive()
    {
        var engine = new FakeEngine();
        using var service = new OcrService(() => engine, TimeSpan.FromSeconds(1.5));
        for (int i = 0; i < 6; i++)
        {
            await service.RecognizeAsync(Image);
            await Task.Delay(400); // 6 × 400 ms outlasts the 1.5 s idle limit; each gap stays far below it
        }
        Assert.False(engine.Disposed);
    }

    [Fact]
    public async Task CancelledRequest_Throws_AndTheServiceStaysUsable()
    {
        var engine = new FakeEngine(delayMs: 10_000);
        using var service = new OcrService(() => engine, TimeSpan.FromMinutes(5));
        using var cancel = new CancellationTokenSource();
        var task = service.RecognizeAsync(Image, cancel.Token);
        Assert.True(engine.Started.Wait(TimeSpan.FromSeconds(30)));
        cancel.Cancel(); // deterministic: the engine is running when the request is cancelled
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal("text", (await service.RecognizeAsync(Image)).Text);
    }

    [Fact]
    public async Task FailedLoad_Surfaces_AndIsRetriedNextTime()
    {
        int attempts = 0;
        using var service = new OcrService(() => ++attempts == 1 ? throw new DllNotFoundException("nope") : new FakeEngine(), TimeSpan.FromMinutes(5));
        await Assert.ThrowsAsync<DllNotFoundException>(() => service.RecognizeAsync(Image));
        Assert.Equal("text", (await service.RecognizeAsync(Image)).Text);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task RecognitionError_Surfaces_EngineStaysLoaded()
    {
        var engine = new FakeEngine(() => throw new InvalidOperationException("bad"));
        using var service = new OcrService(() => engine, TimeSpan.FromMinutes(5));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RecognizeAsync(Image));
        Assert.True(service.IsLoaded);
    }

    [Fact]
    public async Task Dispose_DisposesTheEngine_AndRefusesNewRequests()
    {
        var engine = new FakeEngine();
        var service = new OcrService(() => engine, TimeSpan.FromMinutes(5));
        await service.RecognizeAsync(Image);
        service.Dispose();
        Assert.True(engine.Disposed);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => service.RecognizeAsync(Image));
    }

    [Fact]
    public async Task Dispose_DuringARequest_DisposesTheEngineWhenItEnds()
    {
        var engine = new FakeEngine(delayMs: 200);
        var service = new OcrService(() => engine, TimeSpan.FromMinutes(5));
        var task = service.RecognizeAsync(Image);
        Assert.True(engine.Started.Wait(TimeSpan.FromSeconds(10)));
        service.Dispose();
        Assert.False(engine.Disposed);
        Assert.Equal("text", (await task).Text);
        Assert.True(engine.Disposed);
    }
}
