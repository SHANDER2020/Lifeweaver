namespace Lifeweaver.Ocr;

/// <summary>
/// Which recognized words are selected, like text in a document: a contiguous range in reading order between an
/// anchor word (where the selection started) and an active word (where it ends now). Pure state, no UI.
/// </summary>
public sealed class WordSelection(OcrResult result)
{
    public OcrResult Result { get; } = result;
    public int? Anchor { get; private set; }
    public int? Active { get; private set; }

    public bool IsEmpty => Anchor is null;
    /// <summary>First selected word (reading order); −1 when empty.</summary>
    public int First => IsEmpty ? -1 : Math.Min(Anchor!.Value, Active!.Value);
    /// <summary>Last selected word (reading order); −1 when empty.</summary>
    public int Last => IsEmpty ? -1 : Math.Max(Anchor!.Value, Active!.Value);

    public bool Contains(int word) => !IsEmpty && word >= First && word <= Last;

    /// <summary>A click on a word: just that word.</summary>
    public void Click(int word)
    {
        Check(word);
        Anchor = Active = word;
    }

    /// <summary>Shift+click or a drag reaching <paramref name="word"/>: from the anchor (or that word, if nothing is selected) to it.</summary>
    public void ExtendTo(int word)
    {
        Check(word);
        Anchor ??= word;
        Active = word;
    }

    /// <summary>A double-click: the whole line of <paramref name="word"/>.</summary>
    public void SelectLine(int word)
    {
        Check(word);
        (Anchor, Active) = Result.LineRange(word);
    }

    /// <summary>Ctrl+A: every word (nothing if there are none).</summary>
    public void SelectAll()
    {
        if (Result.IsEmpty) return;
        Anchor = 0;
        Active = Result.Words.Count - 1;
    }

    public void Clear() => Anchor = Active = null;

    /// <summary>The selected text, or null when nothing is selected.</summary>
    public string? SelectedText => IsEmpty ? null : Result.TextOf(First, Last);

    /// <summary>What "Копіювати" copies: the selection, or all the text when nothing is selected.</summary>
    public string CopyText => SelectedText ?? Result.Text;

    void Check(int word)
    {
        if (word < 0 || word >= Result.Words.Count) throw new ArgumentOutOfRangeException(nameof(word));
    }
}
