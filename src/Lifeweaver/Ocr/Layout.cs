namespace Lifeweaver.Ocr;

/// <summary>
/// Reading order of recognized boxes. A one-level-at-a-time XY-cut: split at the widest vertical gutter only when
/// the two sides are not row-aligned (so a menu's "Open      Ctrl+O" stays one line while a sidebar becomes its own
/// block), otherwise at the widest horizontal gap; what cannot be split is emitted as rows, left to right.
/// </summary>
public static class Layout
{
    const int MaxDepth = 30;

    /// <summary>The text lines of <paramref name="items"/> in reading order; blank texts are skipped, words joined by a space.</summary>
    public static List<string> BuildLines(IEnumerable<(Rectangle Box, string Text)> items)
    {
        var list = items.Where(i => !string.IsNullOrWhiteSpace(i.Text)).ToList();
        var lines = new List<string>();
        Split(list, lines, 0);
        return lines;
    }

    /// <summary>Groups items into visual rows (vertical overlap of at least half the smaller height), top to bottom.
    /// Items keep their input order inside a row.</summary>
    public static List<List<T>> GroupRows<T>(IEnumerable<T> items, Func<T, Rectangle> box)
    {
        var rows = new List<List<T>>();
        foreach (var item in items.OrderBy(i => CentreY(box(i))))
        {
            var b = box(item);
            var row = rows.LastOrDefault(r => r.Any(o => Overlap(box(o), b) >= 0.5f * Math.Min(box(o).Height, b.Height)));
            if (row is not null) row.Add(item);
            else rows.Add([item]);
        }
        return rows.OrderBy(r => r.Average(i => CentreY(box(i)))).ToList();
    }

    static int Overlap(Rectangle a, Rectangle b) => Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);

    static void Split(List<(Rectangle Box, string Text)> items, List<string> output, int depth)
    {
        if (items.Count == 0) return;
        if (items.Count == 1 || depth > MaxDepth)
        {
            EmitRows(items, output);
            return;
        }
        var heights = items.Select(i => i.Box.Height).Order().ToList();
        float median = heights[heights.Count / 2];

        var (gx, gw) = WidestGap(items.Select(i => (i.Box.Left, i.Box.Right)));
        if (gw >= 1.2f * median)
        {
            var left = items.Where(i => i.Box.Right <= gx).ToList();
            var right = items.Where(i => i.Box.Left >= gx).ToList();
            if (!RowAligned(left, right))
            {
                Split(left, output, depth + 1);
                Split(right, output, depth + 1);
                return;
            }
        }
        var (gy, gh) = WidestGap(items.Select(i => (i.Box.Top, i.Box.Bottom)));
        if (gh > 0.25f * median)
        {
            Split(items.Where(i => i.Box.Bottom <= gy).ToList(), output, depth + 1);
            Split(items.Where(i => i.Box.Top >= gy).ToList(), output, depth + 1);
            return;
        }
        EmitRows(items, output);
    }

    /// <summary>Whether most boxes of the smaller side have a box on the other side at the same height (table-like rows).</summary>
    static bool RowAligned(List<(Rectangle Box, string Text)> a, List<(Rectangle Box, string Text)> b)
    {
        var (small, big) = a.Count <= b.Count ? (a, b) : (b, a);
        int aligned = small.Count(s => big.Any(o => Math.Abs(CentreY(o.Box) - CentreY(s.Box)) < 0.35f * Math.Min(o.Box.Height, s.Box.Height)));
        return aligned >= 0.6f * small.Count && aligned >= 0.6f * Math.Min(big.Count, small.Count * 1.5f);
    }

    static float CentreY(Rectangle r) => r.Top + r.Height / 2f;

    /// <summary>(Middle, width) of the widest stretch not covered by any of the intervals; width 0 if there is none.</summary>
    static (int At, int Width) WidestGap(IEnumerable<(int Start, int End)> spans)
    {
        var sorted = spans.OrderBy(s => s.Start).ToList();
        int end = sorted[0].End, bestAt = 0, bestWidth = 0;
        foreach (var (start, stop) in sorted.Skip(1))
        {
            if (start - end > bestWidth)
            {
                bestWidth = start - end;
                bestAt = (start + end) / 2;
            }
            end = Math.Max(end, stop);
        }
        return (bestAt, bestWidth);
    }

    static void EmitRows(List<(Rectangle Box, string Text)> items, List<string> output)
    {
        foreach (var row in GroupRows(items, i => i.Box))
            output.Add(string.Join(" ", row.OrderBy(i => i.Box.Left).Select(i => i.Text)));
    }
}
