using System.Text;

namespace Lifeweaver.Ocr;

/// <summary>A recognized word: its text, its box in the recognized image's coordinates and the index of its line.</summary>
public sealed record OcrWord(string Text, Rectangle Bounds, int Line);

/// <summary>
/// Recognized words in reading order (blocks → lines → words; <see cref="OcrWord.Line"/> never decreases), with the
/// text of any range: single spaces between the words of a line, CRLF between lines.
/// </summary>
public sealed class OcrResult
{
    public static readonly OcrResult Empty = new([]);

    public IReadOnlyList<OcrWord> Words { get; }

    public OcrResult(IReadOnlyList<OcrWord> words)
    {
        for (int i = 1; i < words.Count; i++)
            if (words[i].Line < words[i - 1].Line) throw new ArgumentException("Words must be in reading order.", nameof(words));
        Words = words;
    }

    public bool IsEmpty => Words.Count == 0;

    /// <summary>All the text.</summary>
    public string Text => IsEmpty ? "" : TextOf(0, Words.Count - 1);

    /// <summary>The text of words <paramref name="first"/>…<paramref name="last"/> (inclusive, reading order).</summary>
    public string TextOf(int first, int last)
    {
        if (first < 0 || last >= Words.Count || first > last) throw new ArgumentOutOfRangeException(nameof(first));
        var sb = new StringBuilder();
        for (int i = first; i <= last; i++)
        {
            if (i > first) sb.Append(Words[i].Line != Words[i - 1].Line ? "\r\n" : " ");
            sb.Append(Words[i].Text);
        }
        return sb.ToString();
    }

    /// <summary>The word under <paramref name="p"/>, or −1.</summary>
    public int WordAt(Point p)
    {
        for (int i = 0; i < Words.Count; i++)
            if (Words[i].Bounds.Contains(p)) return i;
        return -1;
    }

    /// <summary>
    /// The word a drag at <paramref name="p"/> points to: the line whose vertical span holds <paramref name="p"/> (else
    /// the vertically nearest one), then the word on it under or horizontally nearest to the point; −1 if there are
    /// no words. Lines that share a height (columns) are told apart by horizontal distance.
    /// </summary>
    public int NearestWord(Point p)
    {
        int best = -1;
        (int Dy, int Dx) bestDistance = (int.MaxValue, int.MaxValue);
        foreach (var (first, last) in Lines())
        {
            var line = Bounds(first, last);
            int dy = Distance(p.Y, line.Top, line.Bottom);
            for (int i = first; i <= last; i++)
            {
                var d = (dy, Distance(p.X, Words[i].Bounds.Left, Words[i].Bounds.Right));
                if (d.CompareTo(bestDistance) < 0)
                {
                    bestDistance = d;
                    best = i;
                }
            }
        }
        return best;
    }

    /// <summary>Distance from <paramref name="v"/> to the interval [<paramref name="from"/>, <paramref name="to"/>), 0 inside.</summary>
    static int Distance(int v, int from, int to) => v < from ? from - v : v >= to ? v - to + 1 : 0;

    /// <summary>First and last word of the line holding word <paramref name="word"/>.</summary>
    public (int First, int Last) LineRange(int word)
    {
        int line = Words[word].Line, first = word, last = word;
        while (first > 0 && Words[first - 1].Line == line) first--;
        while (last < Words.Count - 1 && Words[last + 1].Line == line) last++;
        return (first, last);
    }

    /// <summary>(First, last) word of every line, top to bottom in reading order.</summary>
    public IEnumerable<(int First, int Last)> Lines()
    {
        for (int i = 0; i < Words.Count;)
        {
            var range = LineRange(i);
            yield return range;
            i = range.Last + 1;
        }
    }

    /// <summary>Union of the boxes of words <paramref name="first"/>…<paramref name="last"/>.</summary>
    public Rectangle Bounds(int first, int last)
    {
        var r = Words[first].Bounds;
        for (int i = first + 1; i <= last; i++) r = Rectangle.Union(r, Words[i].Bounds);
        return r;
    }

    /// <summary>The same words moved by (<paramref name="dx"/>, <paramref name="dy"/>), e.g. into overlay coordinates.</summary>
    public OcrResult Offset(int dx, int dy) =>
        new(Words.Select(w => w with { Bounds = new Rectangle(w.Bounds.X + dx, w.Bounds.Y + dy, w.Bounds.Width, w.Bounds.Height) }).ToList());
}

/// <summary>Splits a recognized line crop into word boxes from the CTC time steps of its characters.</summary>
public static class WordBoxes
{
    /// <summary>
    /// The words of <paramref name="line"/> (split at spaces) with their horizontal extent in source coordinates,
    /// for a crop at <paramref name="left"/> of <paramref name="width"/> px. A character at time step t sits around
    /// x = t × width / steps; each word gets one and a half steps of margin, never past the middle of the gap to its
    /// neighbour nor outside the crop. Without time steps the width is shared by character count.
    /// </summary>
    public static List<(string Text, int Left, int Right)> Split(LineResult line, int left, int width)
    {
        string text = line.Text;
        var runs = new List<(int First, int Last)>(); // character ranges of the words
        for (int i = 0; i < text.Length;)
        {
            if (text[i] == ' ') { i++; continue; }
            int start = i;
            while (i < text.Length && text[i] != ' ') i++;
            runs.Add((start, i - 1));
        }
        var result = new List<(string, int, int)>();
        if (runs.Count == 0) return result;

        bool timed = line.Spans is { } s && s.Count == text.Length && line.StepCount > 0;
        double unit = timed ? (double)width / line.StepCount : (double)width / text.Length;
        double margin = timed ? 1.5 * unit : 0;
        var extents = runs.Select(r => timed
            ? (L: line.Spans![r.First].Start * unit - margin, R: (line.Spans![r.Last].End + 1) * unit + margin)
            : (L: r.First * unit, R: (r.Last + 1) * unit)).ToArray();

        for (int k = 0; k < runs.Count; k++)
        {
            double l = k == 0 ? Math.Max(0, extents[k].L) : Math.Max(extents[k].L, (extents[k - 1].R + extents[k].L) / 2);
            double r = k == runs.Count - 1 ? Math.Min(width, extents[k].R) : Math.Min(extents[k].R, (extents[k].R + extents[k + 1].L) / 2);
            // Overlapping estimates (tight spacing): meet in the middle of the overlap.
            if (k > 0 && extents[k - 1].R > extents[k].L) l = (extents[k - 1].R + extents[k].L) / 2;
            if (k < runs.Count - 1 && extents[k].R > extents[k + 1].L) r = (extents[k].R + extents[k + 1].L) / 2;
            int li = left + (int)Math.Floor(Math.Clamp(l, 0, width)), ri = left + (int)Math.Ceiling(Math.Clamp(r, 0, width));
            if (ri <= li) ri = li + 1;
            var (first, last) = runs[k];
            result.Add((text[first..(last + 1)], li, ri));
        }
        return result;
    }
}
