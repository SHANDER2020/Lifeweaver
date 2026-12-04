namespace Lifeweaver.Core;

public enum Handle { None, Move, N, S, E, W, NE, NW, SE, SW }

/// <summary>Pure geometry for the capture selection rectangle (exclusive right/bottom).</summary>
public static class SelectionMath
{
    public const int MinSize = 2;

    /// <summary>Rectangle spanned by two drag points; smaller than 2×2 yields <see cref="Rectangle.Empty"/>.</summary>
    public static Rectangle Normalize(Point a, Point b)
    {
        int w = Math.Abs(b.X - a.X);
        int h = Math.Abs(b.Y - a.Y);
        if (w < MinSize || h < MinSize) return Rectangle.Empty;
        return new Rectangle(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), w, h);
    }

    /// <summary>Which handle is under <paramref name="p"/>. Corners beat edges, edges beat Move.</summary>
    public static Handle HitTest(Rectangle sel, Point p, int tolerance)
    {
        if (sel.IsEmpty) return Handle.None;
        var outer = Rectangle.Inflate(sel, tolerance, tolerance);
        if (p.X < outer.Left || p.X > outer.Right || p.Y < outer.Top || p.Y > outer.Bottom) return Handle.None;

        bool w = Math.Abs(p.X - sel.Left) <= tolerance;
        bool e = Math.Abs(p.X - sel.Right) <= tolerance;
        bool n = Math.Abs(p.Y - sel.Top) <= tolerance;
        bool s = Math.Abs(p.Y - sel.Bottom) <= tolerance;

        if (n && w) return Handle.NW;
        if (n && e) return Handle.NE;
        if (s && w) return Handle.SW;
        if (s && e) return Handle.SE;
        if (n) return Handle.N;
        if (s) return Handle.S;
        if (w) return Handle.W;
        if (e) return Handle.E;
        return sel.Contains(p) ? Handle.Move : Handle.None;
    }

    /// <summary>Drags the edges named by <paramref name="h"/> by <paramref name="delta"/>; flips past the
    /// opposite edge, clamps to <paramref name="bounds"/>, and keeps at least 2×2.</summary>
    public static Rectangle Resize(Rectangle start, Handle h, Point delta, Rectangle bounds)
    {
        if (h == Handle.Move) return Move(start, delta, bounds);

        int l = start.Left, t = start.Top, r = start.Right, b = start.Bottom;
        if (h is Handle.W or Handle.NW or Handle.SW) l += delta.X;
        if (h is Handle.E or Handle.NE or Handle.SE) r += delta.X;
        if (h is Handle.N or Handle.NW or Handle.NE) t += delta.Y;
        if (h is Handle.S or Handle.SW or Handle.SE) b += delta.Y;

        l = Clamp(l, bounds.Left, bounds.Right);
        r = Clamp(r, bounds.Left, bounds.Right);
        t = Clamp(t, bounds.Top, bounds.Bottom);
        b = Clamp(b, bounds.Top, bounds.Bottom);

        var (x, w) = Span(l, r, bounds.Left, bounds.Right);
        var (y, hgt) = Span(t, b, bounds.Top, bounds.Bottom);
        return new Rectangle(x, y, w, hgt);
    }

    /// <summary>Translates <paramref name="start"/> by <paramref name="delta"/>, keeping its size and staying inside <paramref name="bounds"/>.</summary>
    public static Rectangle Move(Rectangle start, Point delta, Rectangle bounds)
    {
        int x = Clamp(start.X + delta.X, bounds.Left, bounds.Right - start.Width);
        int y = Clamp(start.Y + delta.Y, bounds.Top, bounds.Bottom - start.Height);
        return new Rectangle(x, y, start.Width, start.Height);
    }

    // Normalised 1-D span of [a,b] with a minimum length, kept inside [min,max].
    private static (int Start, int Length) Span(int a, int b, int min, int max)
    {
        int lo = Math.Min(a, b), len = Math.Abs(b - a);
        if (len < MinSize)
        {
            len = MinSize;
            lo = Clamp(lo, min, max - MinSize);
        }
        return (lo, len);
    }

    // Like Math.Clamp but never throws when max < min (prefers min).
    internal static int Clamp(int v, int min, int max) => Math.Max(min, Math.Min(v, max));
}
