using Lifeweaver.Core;

namespace Lifeweaver.Converter;

/// <summary>Converts one picture. Implementations are thread-safe: a batch calls them from several threads.</summary>
public interface IImageConverter
{
    /// <summary>
    /// Writes <paramref name="source"/> as <paramref name="target"/> into <paramref name="destination"/>, a new file
    /// (the caller moves it into place). Throws <see cref="ConvertFailedException"/> for known failures and
    /// <see cref="OperationCanceledException"/> when <paramref name="cancel"/> fires mid-file.
    /// </summary>
    void Convert(string source, string destination, TargetFormat target, int quality, CancellationToken cancel);
}

/// <summary>A batch: target, slider quality, output folder (null: next to the originals), files at once.</summary>
public sealed record ConvertRequest(TargetFormat Target, int Quality, string? OutputFolder, int Parallelism);

/// <summary>What became of the file at <see cref="Index"/> of the batch: written to <see cref="Output"/>, or <see cref="Error"/>.</summary>
public readonly record struct ItemOutcome(int Index, string? Output, ConvertError? Error)
{
    public bool Succeeded => Output is not null;
}

public sealed record BatchResult(int Converted, IReadOnlyList<ItemOutcome> Failed, bool Cancelled);

/// <summary>
/// Runs a batch on its own below-normal-priority threads (a game in the foreground keeps the CPU it needs). Each file
/// is written to a temporary name in the output folder and moved to its final, collision-free name only when it is
/// complete, so a cancelled or failed conversion leaves nothing half-written. Originals are only read.
/// </summary>
public static class ConvertJob
{
    const string TempSuffix = ".lifeweaver-tmp";
    const int MoveAttempts = 5;

    /// <summary>
    /// Converts <paramref name="sources"/>; blocks until all are done or cancelled. <paramref name="started"/> and
    /// <paramref name="finished"/> are raised on the worker threads, once per file (cancelled files that never started
    /// are only "finished", with <see cref="ConvertError.Cancelled"/>). Each temporary file is recorded in
    /// <paramref name="journal"/> before it is created, and the journal is cleaned up when the batch is over.
    /// </summary>
    public static BatchResult Run(IReadOnlyList<string> sources, ConvertRequest request, IImageConverter engine,
        Action<int>? started, Action<ItemOutcome>? finished, CancellationToken cancel, TempJournal? journal = null)
    {
        var naming = new object();
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var outcomes = new ItemOutcome[sources.Count];
        int next = -1;

        void Work()
        {
            while (true)
            {
                int i = Interlocked.Increment(ref next);
                if (i >= sources.Count) return;
                ItemOutcome outcome;
                if (cancel.IsCancellationRequested) outcome = new(i, null, ConvertError.Cancelled);
                else
                {
                    started?.Invoke(i);
                    outcome = ConvertOne(i, sources[i], request, engine, naming, reserved, journal, cancel);
                }
                outcomes[i] = outcome;
                finished?.Invoke(outcome);
            }
        }

        int threads = Math.Clamp(request.Parallelism, 1, Math.Max(1, sources.Count));
        var workers = Enumerable.Range(0, threads).Select(n => new Thread(Work)
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = $"Lifeweaver converter {n + 1}",
        }).ToList();
        foreach (var w in workers) w.Start();
        foreach (var w in workers) w.Join();
        journal?.CleanUp();

        var failed = outcomes.Where(o => !o.Succeeded).ToList();
        return new BatchResult(outcomes.Count(o => o.Succeeded), failed, cancel.IsCancellationRequested);
    }

    static ItemOutcome ConvertOne(int index, string source, ConvertRequest request, IImageConverter engine,
        object naming, HashSet<string> reserved, TempJournal? journal, CancellationToken cancel)
    {
        string? temp = null;
        try
        {
            if (!File.Exists(source)) throw new ConvertFailedException(ConvertError.SourceUnavailable, $"{source} is gone.");
            string folder = OutputNaming.Folder(source, request.OutputFolder);
            Directory.CreateDirectory(folder);

            string destination = Reserve(source, request, naming, reserved);
            string written = Path.Combine(folder, $"{Path.GetFileName(destination)}.{Guid.NewGuid():N}{TempSuffix}");
            journal?.Add(written);
            temp = written;
            engine.Convert(source, written, request.Target, request.Quality, cancel);
            cancel.ThrowIfCancellationRequested();

            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(written, destination, overwrite: false);
                    temp = null;
                    return new ItemOutcome(index, destination, null);
                }
                catch (IOException) when (attempt < MoveAttempts && File.Exists(destination))
                {
                    // Something else created that name meanwhile: take the next free one.
                    destination = Reserve(source, request, naming, reserved);
                }
            }
        }
        catch (Exception ex)
        {
            var error = Classify(ex);
            if (error != ConvertError.Cancelled) Log.Write($"converting {source} failed ({error}): {ex.GetType().Name}: {ex.Message}");
            return new ItemOutcome(index, null, error);
        }
        finally
        {
            if (temp is not null)
                try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    static string Reserve(string source, ConvertRequest request, object naming, HashSet<string> reserved)
    {
        lock (naming)
        {
            string name = OutputNaming.Choose(source, request.Target, request.OutputFolder, p => reserved.Contains(p) || File.Exists(p) || Directory.Exists(p));
            reserved.Add(name);
            return name;
        }
    }

    const int ErrorDiskFull = unchecked((int)0x80070070), ErrorHandleDiskFull = unchecked((int)0x80070027);

    /// <summary>The reason shown for <paramref name="ex"/>.</summary>
    public static ConvertError Classify(Exception ex) => ex switch
    {
        ConvertFailedException c => c.Error,
        OperationCanceledException => ConvertError.Cancelled,
        UnauthorizedAccessException => ConvertError.AccessDenied,
        FileNotFoundException or DirectoryNotFoundException => ConvertError.SourceUnavailable,
        IOException io when io.HResult is ErrorDiskFull or ErrorHandleDiskFull => ConvertError.DiskFull,
        OutOfMemoryException or InsufficientExecutionStackException => ConvertError.TooLarge,
        _ => ConvertError.Unknown,
    };

    /// <summary>Whether <paramref name="path"/> is one of the job's temporary files (left over only after a crash).</summary>
    public static bool IsTempFile(string path) => path.EndsWith(TempSuffix, StringComparison.OrdinalIgnoreCase);
}
