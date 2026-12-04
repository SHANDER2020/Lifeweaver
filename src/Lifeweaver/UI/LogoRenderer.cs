using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Lifeweaver.UI;

/// <summary>
/// Draws the Lifeweaver logo (<c>assets/lifeweaver-logo.svg</c>) with GDI+ from the SVG's 64-unit geometry:
/// a dark rounded tile with a tree of life — white trunk and roots under a round blue crown.
/// </summary>
public static class LogoRenderer
{
    const float Units = 64f;
    const float TileRadius = 14f;
    /// <summary>At or below this size the inner branches are unreadable: thicker strokes, fewer crown circles.</summary>
    const int SimplifiedMaxSize = 24;

    static readonly Color Tile = Color.FromArgb(0x17, 0x17, 0x1A);
    static readonly Color Blue = Color.FromArgb(0x4D, 0xA3, 0xFF);
    static readonly Color White = Color.FromArgb(0xF2, 0xF2, 0xF2);

    // Crown circles (cx, cy, r) of the full and simplified variants.
    static readonly (float X, float Y, float R)[] Crown = [(32, 20, 9), (22, 26, 7), (42, 26, 7), (26, 15, 6), (38, 15, 6)];
    static readonly (float X, float Y, float R)[] SmallCrown = [(32, 20, 12), (20, 27, 8), (44, 27, 8)];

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
                // Trunk "M32 54V30" (8 wide: two whole pixel columns at 16 px), roots "M32 44L19 52" / "M32 44L45 52", three crown circles, no branches.
                using (var trunk = RoundPen(White, 8))
                    g.DrawLine(trunk, 32, 54, 32, 30);
                using (var roots = RoundPen(White, 6))
                {
                    g.DrawLine(roots, 32, 44, 19, 52);
                    g.DrawLine(roots, 32, 44, 45, 52);
                }
                FillCircles(g, SmallCrown);
            }
            else
            {
                // Trunk "M32 52V24", roots "M32 40C27 46 21 48 16 50" and its mirror.
                using (var trunk = RoundPen(White, 4))
                    g.DrawLine(trunk, 32, 52, 32, 24);
                using (var roots = RoundPen(White, 3.5f))
                {
                    g.DrawBezier(roots, 32, 40, 27, 46, 21, 48, 16, 50);
                    g.DrawBezier(roots, 32, 40, 37, 46, 43, 48, 48, 50);
                }
                FillCircles(g, Crown);
                // Branches cut into the crown: "M32 36V26 M32 30L26 24 M32 30L38 24".
                using var branches = RoundPen(Tile, 2.5f);
                g.DrawLine(branches, 32, 36, 32, 26);
                g.DrawLine(branches, 32, 30, 26, 24);
                g.DrawLine(branches, 32, 30, 38, 24);
            }
            return bmp;
        }
        catch
        {
            bmp.Dispose();
            throw;
        }
    }

    static Pen RoundPen(Color color, float width) =>
        new(color, width) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };

    static void FillCircles(Graphics g, (float X, float Y, float R)[] circles)
    {
        using var brush = new SolidBrush(Blue);
        foreach (var (x, y, r) in circles)
            g.FillEllipse(brush, x - r, y - r, 2 * r, 2 * r);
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
