using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Lifeweaver.Core;

/// <summary>A drawable mark. All geometry is in virtual-relative pixels (same space as the captured bitmap).</summary>
public abstract class Annotation
{
    protected Annotation(Color color, float width)
    {
        Color = color;
        Width = width;
    }

    public Color Color { get; }
    public float Width { get; }

    /// <summary>Covers every pixel <see cref="Draw"/> can touch (used for partial repaints).</summary>
    public abstract Rectangle Bounds { get; }

    /// <summary>The rectangle spanned by <paramref name="points"/>, grown by <paramref name="pad"/> on every side.</summary>
    protected static Rectangle Around(IReadOnlyList<Point> points, float pad)
    {
        if (points.Count == 0) return Rectangle.Empty;
        int l = int.MaxValue, t = int.MaxValue, r = int.MinValue, b = int.MinValue;
        foreach (var p in points)
        {
            l = Math.Min(l, p.X); t = Math.Min(t, p.Y);
            r = Math.Max(r, p.X); b = Math.Max(b, p.Y);
        }
        int n = (int)MathF.Ceiling(pad) + 2; // +2: antialiasing fringe
        return Rectangle.FromLTRB(l - n, t - n, r + n + 1, b + n + 1);
    }

    /// <param name="source">The unannotated capture; only effects that sample the screen (blur) read it.</param>
    public abstract void Draw(Graphics g, Bitmap source);
}

public sealed class ArrowAnnotation(Color color, float width, Point from, Point to) : Annotation(color, width)
{
    public Point From { get; } = from;
    public Point To { get; } = to;

    // The head is at most 3.5 widths long and 2.1 widths wide either side of the shaft.
    public override Rectangle Bounds => Around([From, To], Width * 2.2f);

    public override void Draw(Graphics g, Bitmap source)
    {
        float dx = To.X - From.X, dy = To.Y - From.Y;
        float len = MathF.Sqrt(dx * dx + dy * dy);
        if (len < 1) return;
        float ux = dx / len, uy = dy / len;
        float head = MathF.Min(Width * 3.5f, len);
        float half = head * 0.6f;
        var tip = new PointF(To.X, To.Y);
        var bas = new PointF(To.X - ux * head, To.Y - uy * head);

        if (len > head)
        {
            using var pen = new Pen(Color, Width) { StartCap = LineCap.Round, EndCap = LineCap.Flat };
            // Stop the shaft slightly inside the head so the joint has no gap.
            g.DrawLine(pen, From.X, From.Y, bas.X + ux * 1f, bas.Y + uy * 1f);
        }
        using var brush = new SolidBrush(Color);
        g.FillPolygon(brush, [tip, new PointF(bas.X - uy * half, bas.Y + ux * half), new PointF(bas.X + uy * half, bas.Y - ux * half)]);
    }
}

public sealed class RectAnnotation(Color color, float width, Rectangle r) : Annotation(color, width)
{
    public Rectangle R { get; } = r;

    public override Rectangle Bounds => Around([R.Location, new Point(R.Right, R.Bottom)], Width / 2);

    public override void Draw(Graphics g, Bitmap source)
    {
        using var pen = new Pen(Color, Width) { LineJoin = LineJoin.Miter };
        g.DrawRectangle(pen, R);
    }
}

public sealed class PenAnnotation(Color color, float width, List<Point> points) : Annotation(color, width)
{
    /// <summary>May still be growing while the user draws; drawn as-is.</summary>
    public List<Point> Points { get; } = points;

    public override Rectangle Bounds => Around(Points, Width / 2);

    public override void Draw(Graphics g, Bitmap source)
    {
        if (Points.Count == 0) return;
        if (Points.Count == 1)
        {
            using var dot = new SolidBrush(Color);
            g.FillEllipse(dot, Points[0].X - Width / 2, Points[0].Y - Width / 2, Width, Width);
            return;
        }
        using var pen = new Pen(Color, Width) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLines(pen, Points.ToArray());
    }
}

public sealed class MarkerAnnotation(Color color, float width, List<Point> points) : Annotation(color, width)
{
    /// <summary>May still be growing while the user draws; drawn as-is.</summary>
    public List<Point> Points { get; } = points;

    public override Rectangle Bounds => Around(Points, Width * 2);

    public override void Draw(Graphics g, Bitmap source)
    {
        if (Points.Count < 2) return;
        // One DrawLines call so overlapping segments don't stack their translucency.
        using var pen = new Pen(Color.FromArgb(0x66, Color), Width * 4)
        { StartCap = LineCap.Flat, EndCap = LineCap.Flat, LineJoin = LineJoin.Round };
        g.DrawLines(pen, Points.ToArray());
    }
}

public sealed class TextAnnotation(Color color, float width, Point at, string text) : Annotation(color, width)
{
    private const float OutlinePx = 2;

    public Point At { get; } = at;
    public string Text { get; } = text;

    /// <summary>The measured block plus the outline and glyph overhang (descenders, italics-like tails of j/f).</summary>
    public override Rectangle Bounds
    {
        get
        {
            var size = Measure(Text, Width);
            int pad = (int)MathF.Ceiling(OutlinePx + FontPx(Width) * 0.2f) + 2;
            return new Rectangle(At.X - pad, At.Y - pad, (int)MathF.Ceiling(size.Width) + 2 * pad, (int)MathF.Ceiling(size.Height) + 2 * pad);
        }
    }

    private static float FontPx(float width) => 12 + width * 2.5f;

    public static Font CreateFont(float width) =>
        new("Segoe UI Semibold", FontPx(width), FontStyle.Regular, GraphicsUnit.Pixel);

    private static StringFormat CreateFormat()
    {
        var sf = (StringFormat)StringFormat.GenericTypographic.Clone();
        sf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
        return sf;
    }

    /// <summary>Size of the rendered text block (without the outline), for the editor's text box.</summary>
    public static SizeF Measure(string text, float width)
    {
        using var font = CreateFont(width);
        using var sf = CreateFormat();
        using var bmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bmp);
        // An empty string measures as zero height; measure a space so the caret line still has a size.
        var size = g.MeasureString(text.Length == 0 ? " " : text, font, PointF.Empty, sf);
        return text.Length == 0 ? new SizeF(0, size.Height) : size;
    }

    public override void Draw(Graphics g, Bitmap source)
    {
        if (string.IsNullOrEmpty(Text)) return;
        using var font = CreateFont(Width);
        using var sf = CreateFormat();
        using var path = new GraphicsPath();
        path.AddString(Text, font.FontFamily, (int)font.Style, font.Size, new PointF(At.X, At.Y), sf);
        using (var outline = new Pen(Color.FromArgb(200, 0, 0, 0), OutlinePx * 2) { LineJoin = LineJoin.Round })
            g.DrawPath(outline, path);
        using var fill = new SolidBrush(Color);
        g.FillPath(fill, path);
    }
}

public sealed class NumberAnnotation(Color color, float width, Point center, int number) : Annotation(color, width)
{
    public Point Center { get; } = center;
    public int Number { get; } = number;
    public float Radius => 10 + Width * 2;

    public override Rectangle Bounds => Around([Center], Radius);

    public override void Draw(Graphics g, Bitmap source)
    {
        float r = Radius;
        var circle = new RectangleF(Center.X - r, Center.Y - r, r * 2, r * 2);
        using (var fill = new SolidBrush(Color))
            g.FillEllipse(fill, circle);

        using var font = new Font("Segoe UI", r * (Number >= 10 ? 0.9f : 1.1f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var sf = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var white = new SolidBrush(Color.White);
        g.DrawString(Number.ToString(), font, white, circle, sf);
    }
}

/// <summary>Pixelates the unannotated capture inside <see cref="R"/>. Color and width are ignored.</summary>
public sealed class BlurAnnotation(Rectangle r) : Annotation(Color.Empty, 0), IDisposable
{
    public const int BlockSize = 12;

    public Rectangle R { get; } = r;

    public override Rectangle Bounds => R;

    // One pixel per block, scaled up 12x on draw; cached per source because the overlay repaints often.
    private Bitmap? _blocks;
    private Bitmap? _blocksSource;
    private Rectangle _area;

    public override void Draw(Graphics g, Bitmap source)
    {
        if (!ReferenceEquals(_blocksSource, source))
        {
            _blocks?.Dispose();
            _area = Rectangle.Intersect(R, new Rectangle(Point.Empty, source.Size));
            _blocks = _area.Width > 0 && _area.Height > 0 ? Pixelate(source, _area) : null;
            _blocksSource = source;
        }
        if (_blocks is null) return;

        var state = g.Save();
        try
        {
            g.SetClip(_area, CombineMode.Intersect);
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.CompositingMode = CompositingMode.SourceCopy;
            var dest = new Rectangle(_area.X, _area.Y, _blocks.Width * BlockSize, _blocks.Height * BlockSize);
            using var attrs = new ImageAttributes();
            attrs.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(_blocks, dest, 0, 0, _blocks.Width, _blocks.Height, GraphicsUnit.Pixel, attrs);
        }
        finally { g.Restore(state); }
    }

    /// <summary>Frees the cached pixelation; a later <see cref="Draw"/> rebuilds it.</summary>
    public void Dispose()
    {
        _blocks?.Dispose();
        _blocks = null;
        _blocksSource = null;
    }

    private static Bitmap Pixelate(Bitmap source, Rectangle area)
    {
        int cols = (area.Width + BlockSize - 1) / BlockSize;
        int rows = (area.Height + BlockSize - 1) / BlockSize;

        var data = source.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        int[] px = new int[data.Stride / 4 * area.Height];
        try { Marshal.Copy(data.Scan0, px, 0, px.Length); }
        finally { source.UnlockBits(data); }
        int stride = data.Stride / 4;

        var blocks = new Bitmap(cols, rows, PixelFormat.Format32bppArgb);
        for (int by = 0; by < rows; by++)
        {
            for (int bx = 0; bx < cols; bx++)
            {
                long a = 0, rr = 0, gg = 0, bb = 0;
                int x0 = bx * BlockSize, y0 = by * BlockSize;
                int x1 = Math.Min(x0 + BlockSize, area.Width), y1 = Math.Min(y0 + BlockSize, area.Height);
                for (int y = y0; y < y1; y++)
                {
                    for (int x = x0; x < x1; x++)
                    {
                        int c = px[y * stride + x];
                        a += (c >> 24) & 0xFF; rr += (c >> 16) & 0xFF; gg += (c >> 8) & 0xFF; bb += c & 0xFF;
                    }
                }
                long n = (long)(x1 - x0) * (y1 - y0);
                blocks.SetPixel(bx, by, Color.FromArgb((int)(a / n), (int)(rr / n), (int)(gg / n), (int)(bb / n)));
            }
        }
        return blocks;
    }
}
