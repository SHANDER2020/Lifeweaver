namespace Lifeweaver.Converter;

public enum ItemState { Checking, Ready, NotImage, Converting, Done, Failed, Cancelled }

/// <summary>One row of the converter list.</summary>
public sealed class ConvertItem(string path, long bytes)
{
    public string Path { get; } = path;
    public string Name => System.IO.Path.GetFileName(Path);
    public long Bytes { get; } = bytes;
    /// <summary>The detected format ("HEIC", "WebP"…), null until checked or when it is not a picture.</summary>
    public string? Format { get; private set; }
    public long Pixels { get; private set; }
    public ItemState State { get; private set; } = ItemState.Checking;
    public ConvertError? Error { get; private set; }
    public string? Output { get; private set; }

    /// <summary>Can go into a batch: a picture, not being worked on.</summary>
    public bool IsConvertible => State is ItemState.Ready or ItemState.Done or ItemState.Failed or ItemState.Cancelled;

    public void Checked(ProbeResult probe)
    {
        Format = probe.Format;
        Pixels = probe.Pixels;
        Error = probe.Error;
        State = probe.IsImage ? ItemState.Ready : ItemState.NotImage;
    }

    public void Queue() { State = ItemState.Ready; Error = null; Output = null; }

    public void Started() => State = ItemState.Converting;

    public void Finished(ItemOutcome outcome)
    {
        Output = outcome.Output;
        Error = outcome.Error;
        State = outcome.Succeeded ? ItemState.Done : outcome.Error == ConvertError.Cancelled ? ItemState.Cancelled : ItemState.Failed;
    }

    /// <summary>The status column.</summary>
    public string StatusText => State switch
    {
        ItemState.Checking => "перевірка…",
        ItemState.Ready => "очікує",
        ItemState.NotImage => Error is { } e && e != ConvertError.NotAnImage ? ConvertTexts.Reason(e) : ConvertTexts.Reason(ConvertError.NotAnImage),
        ItemState.Converting => "конвертується…",
        ItemState.Done => "✓ " + System.IO.Path.GetFileName(Output),
        ItemState.Failed => "✕ " + ConvertTexts.Reason(Error ?? ConvertError.Unknown),
        ItemState.Cancelled => ConvertTexts.Reason(ConvertError.Cancelled),
        _ => "",
    };
}

/// <summary>Texts of the window's summary line.</summary>
public static class ConvertSummary
{
    /// <summary>"Готово 3 з 20" while running / at the end.</summary>
    public static string Progress(int finished, int total) => $"Готово {finished} з {total}";

    /// <summary>The line after a batch: converted, failed (reasons are in the list), cancelled.</summary>
    public static string AfterBatch(BatchResult r)
    {
        int failed = r.Failed.Count(f => f.Error != ConvertError.Cancelled);
        var parts = new List<string> { $"Конвертовано {r.Converted} {ConvertTexts.Files(r.Converted)}" };
        if (failed > 0) parts.Add($"не вдалося {failed} — причини у списку");
        if (r.Cancelled) parts.Add("скасовано");
        return string.Join(", ", parts) + ".";
    }

    /// <summary>"12 файлів, 4 — не зображення" under the list, or the drop hint when it is empty.</summary>
    public static string ListLine(IReadOnlyCollection<ConvertItem> items)
    {
        if (items.Count == 0) return "Список порожній";
        int images = items.Count(i => i.State != ItemState.NotImage);
        int notImages = items.Count - images;
        string s = $"{items.Count} {ConvertTexts.Files(items.Count)}";
        return notImages > 0 ? $"{s}, з них {notImages} — не зображення" : s;
    }
}
