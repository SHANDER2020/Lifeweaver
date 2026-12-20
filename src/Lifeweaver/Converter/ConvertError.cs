namespace Lifeweaver.Converter;

/// <summary>Why one file was not converted.</summary>
public enum ConvertError
{
    /// <summary>ImageMagick does not recognise the content as a picture (or as one the converter accepts).</summary>
    NotAnImage,
    /// <summary>A picture, but its data is broken or truncated.</summary>
    Damaged,
    /// <summary>The source was moved, deleted or cannot be opened.</summary>
    SourceUnavailable,
    /// <summary>Writing to the output folder is not allowed.</summary>
    AccessDenied,
    DiskFull,
    /// <summary>Over the converter's size/memory limits.</summary>
    TooLarge,
    /// <summary>The target format cannot hold this picture (e.g. an encoder refused it).</summary>
    EncodeFailed,
    Cancelled,
    Unknown,
}

/// <summary>The window's Ukrainian texts that depend on data.</summary>
public static class ConvertTexts
{
    /// <summary>Short reason shown in the status column.</summary>
    public static string Reason(ConvertError e) => e switch
    {
        ConvertError.NotAnImage => "не зображення",
        ConvertError.Damaged => "файл пошкоджений",
        ConvertError.SourceUnavailable => "файл недоступний",
        ConvertError.AccessDenied => "немає доступу до папки",
        ConvertError.DiskFull => "немає місця на диску",
        ConvertError.TooLarge => "зображення завелике",
        ConvertError.EncodeFailed => "не вдалося записати в цей формат",
        ConvertError.Cancelled => "скасовано",
        _ => "помилка (див. log.txt)",
    };

    /// <summary>"файл" / "файли" / "файлів" for <paramref name="n"/> (Ukrainian plural rules).</summary>
    public static string Files(int n)
    {
        int mod100 = Math.Abs(n) % 100, mod10 = Math.Abs(n) % 10;
        if (mod100 is >= 11 and <= 14) return "файлів";
        return mod10 switch { 1 => "файл", >= 2 and <= 4 => "файли", _ => "файлів" };
    }

    /// <summary>The toast at the end of a batch: "✓ Конвертовано N файлів".</summary>
    public static string Done(int converted) => $"✓ Конвертовано {converted} {Files(converted)}";

    /// <summary>Human file size: "812 Б", "4,2 КБ", "12,7 МБ" (Ukrainian units, one decimal from KB up).</summary>
    public static string Size(long bytes)
    {
        var uk = System.Globalization.CultureInfo.GetCultureInfo("uk-UA");
        if (bytes < 1024) return $"{bytes} Б";
        double kb = bytes / 1024.0;
        if (kb < 1024) return kb.ToString("0.0", uk) + " КБ";
        double mb = kb / 1024.0;
        if (mb < 1024) return mb.ToString("0.0", uk) + " МБ";
        return (mb / 1024.0).ToString("0.0", uk) + " ГБ";
    }
}

/// <summary>A conversion failed for a known <see cref="Error"/>; the message is for the log.</summary>
public sealed class ConvertFailedException(ConvertError error, string message, Exception? inner = null) : Exception(message, inner)
{
    public ConvertError Error { get; } = error;
}
