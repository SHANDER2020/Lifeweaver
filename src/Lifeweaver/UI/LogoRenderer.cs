using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Lifeweaver.UI;

/// <summary>
/// Draws the Lifeweaver logo (<c>assets/lifeweaver-logo.svg</c>) with GDI+ from the SVG's 64-unit geometry:
/// a dark rounded tile with a blue and a white crop-corner L woven over/under each other.
/// </summary>
public static class LogoRenderer
{
    const float Units = 64f;
    const float TileRadius = 14f;
    /// <summary>At or below this size the weave gaps are unreadable: thicker strokes, blue simply on top.</summary>
    const int SimplifiedMaxSize = 24;

    static readonly Color Tile = Color.FromArgb(0x17, 0x17, 0x1A);
    static readonly Color Blue = Color.FromArgb(0x4D, 0xA3, 0xFF);
    static readonly Color White = Color.FromArgb(0xF2, 0xF2, 0xF2);

    // SVG paths: blue "M18 54V18H54", white "M46 10V46H10".
    static readonly PointF[] BlueL = [new(18, 54), new(18, 18), new(54, 18)];
    static readonly PointF[] WhiteL = [new(46, 10), new(46, 46), new(10, 46)];

    /// <summary>A <paramref name="size"/>×<paramref name="size"/> 32bpp ARGB bitmap, transparent outside the tile. Caller disposes.</summary>
    public static Bitmap Render(int size)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        try
        {
            using var g = Graphics.FromImage(bmp);
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.ScaleTransform(size / Units, size / Units);

            using (var tile = RoundedSquare(Units, TileRadius))
            using (var brush = new SolidBrush(Tile))
                g.FillPath(brush, tile);

            if (size <= SimplifiedMaxSize)
            {
                Stroke(g, White, 9, WhiteL);
                Stroke(g, Blue, 9, BlueL);
            }
            else
            {
                Stroke(g, Blue, 7, BlueL);
                Stroke(g, White, 7, WhiteL);
                // Top-right crossing: blue passes over white.
                Underlay(g, new(39, 18), new(53, 18));
                Stroke(g, Blue, 7, [new(36, 18), new(54, 18)]);
                // Bottom-left crossing: white passes over blue.
                Underlay(g, new(11, 46), new(25, 46));
                Stroke(g, White, 7, [new(10, 46), new(28, 46)]);
            }
            return bmp;
        }
        catch
        {
            bmp.Dispose();
            throw;
        }
    }

    static void Stroke(Graphics g, Color color, float width, PointF[] points)
    {
        using var pen = new Pen(color, width) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLines(pen, points);
    }

    /// <summary>A tile-coloured band (width 13, butt caps) that cuts a gap into the strand passing underneath.</summary>
    static void Underlay(Graphics g, PointF from, PointF to)
    {
        using var pen = new Pen(Tile, 13) { StartCap = LineCap.Flat, EndCap = LineCap.Flat };
        g.DrawLine(pen, from, to);
    }

    static GraphicsPath RoundedSquare(float side, float radius)
    {
        float d = 2 * radius;
        var path = new GraphicsPath();
        path.AddArc(0, 0, d, d, 180, 90);
        path.AddArc(side - d, 0, d, d, 270, 90);
        path.AddArc(side - d, side - d, d, d, 0, 90);
        path.AddArc(0, side - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
