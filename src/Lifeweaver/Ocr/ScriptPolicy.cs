namespace Lifeweaver.Ocr;

/// <summary>
/// Which recognizer reads a visual row. The Eastern-Slavic model ("eslav") reads every row; the Latin and Chinese
/// models only run on the rows that need them, so Ukrainian/English text costs one model pass. The script is chosen
/// per row, not per box: confidences of single-word crops are too noisy.
/// </summary>
public static class ScriptPolicy
{
    public const string Eslav = "eslav", Latin = "latin", Chinese = "ch";

    // Letters that exist only in one script (look-alikes such as а/a, В/B, Н/H, п/n are not evidence).
    const string CyrillicLookAlikes = "аВсСеЕіІоОрРхХуКМНТАBп";
    const string LatinLookAlikes = "acdeiopxyABCEHIKMOPTX";

    /// <summary>
    /// The model for a row of boxes. <paramref name="results"/> returns a model's results for the row's boxes,
    /// running it on demand, or null if that model is not available.
    /// <list type="number">
    /// <item>eslav read (almost) nothing where text was detected: probably CJK, so ask ch and take it if it sees CJK
    /// and is more confident.</item>
    /// <item>eslav sees Cyrillic: eslav (it also reads the Latin words of mixed lines; <see cref="ScriptFix"/> fixes
    /// look-alikes afterwards).</item>
    /// <item>A Latin-script row with letters beyond ASCII, or eslav unsure: ask latin and take it unless it is clearly
    /// less confident (eslav lacks ą, ł, ß, ő…).</item>
    /// </list>
    /// </summary>
    public static string DecideRow(IReadOnlyList<Rectangle> row, Func<string, IReadOnlyList<LineResult>?> results)
    {
        var eslav = results(Eslav) ?? throw new InvalidOperationException("The eslav recognizer is required.");
        string eText = string.Concat(eslav.Select(r => r.Text));
        float eConf = WeightedConfidence(eslav);

        float expectedChars = row.Sum(b => (float)b.Width / Math.Max(1, b.Height)); // ~1 char per box height for Latin text
        if (eText.Count(char.IsLetterOrDigit) < 0.3f * expectedChars && results(Chinese) is { } ch)
        {
            string cText = string.Concat(ch.Select(r => r.Text));
            if (cText.Count(IsCjk) >= Math.Max(1, cText.Length / 4) && WeightedConfidence(ch) > eConf) return Chinese;
        }

        int cyrillic = StrongCyrillic(eText), latin = StrongLatin(eText);
        if (cyrillic > 0 && cyrillic * 10 > latin) return Eslav;

        bool beyondAscii = eText.Any(c => char.IsLetter(c) && c > '\u007F');
        if ((beyondAscii || eConf < 0.95f) && results(Latin) is { } lat && WeightedConfidence(lat) >= eConf - 0.05f)
            return Latin;
        return Eslav;
    }

    /// <summary>Kana, CJK ideographs or Hangul.</summary>
    public static bool IsCjk(char c) =>
        c is (>= '぀' and <= 'ヿ') or (>= '㐀' and <= '鿿') or (>= '가' and <= '힯');

    static int StrongCyrillic(string s) => s.Count(c => c is >= 'Ѐ' and <= 'ӿ' && !CyrillicLookAlikes.Contains(c));

    static int StrongLatin(string s) => s.Count(c => char.IsLetter(c) && c < 'ɐ' && !LatinLookAlikes.Contains(c));

    /// <summary>Confidence averaged over characters (a long box counts more than a one-letter one).</summary>
    static float WeightedConfidence(IReadOnlyList<LineResult> results)
    {
        float weights = results.Sum(r => Math.Max(1, r.Text.Length));
        return results.Sum(r => r.Confidence * Math.Max(1, r.Text.Length)) / Math.Max(1, weights);
    }
}
