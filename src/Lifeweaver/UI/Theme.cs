using System.Drawing.Drawing2D;

namespace Lifeweaver.UI;

/// <summary>Colours and sizes shared by the overlay, toolbar and toast. Sizes are in pixels at 96 DPI.</summary>
public static class Theme
{
    public static readonly Color Accent = Color.FromArgb(0x4D, 0xA3, 0xFF);
    public static readonly Color PillBackground = Color.FromArgb(242, 0x1F, 0x1F, 0x23); // ~95% alpha
    public static readonly Color PillBorder = Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF);
    public static readonly Color Dim = Color.FromArgb(140, 0, 0, 0);                    // black at 55%
    public static readonly Color DefaultAnnotation = Color.FromArgb(0xFF, 0x3B, 0x30);
    public static readonly Color Error = Color.FromArgb(0xFF, 0x6B, 0x60);

    public static readonly Color[] Palette =
    [
        Color.FromArgb(0xFF, 0x3B, 0x30), Color.FromArgb(0xFF, 0x95, 0x00), Color.FromArgb(0xFF, 0xCC, 0x00),
        Color.FromArgb(0x34, 0xC7, 0x59), Color.FromArgb(0x4D, 0xA3, 0xFF), Color.FromArgb(0xAF, 0x52, 0xDE),
        Color.FromArgb(0xFF, 0xFF, 0xFF), Color.FromArgb(0x00, 0x00, 0x00),
    ];

    public static readonly int[] Thicknesses = [2, 4, 8];
    public const int DefaultThickness = 4;

    public const int PillRadius = 14;
    public const float SelectionBorder = 1.5f;
    public const int HandleSize = 8;
    /// <summary>How far from an edge or corner the pointer still grabs it.</summary>
    public const int HandleTolerance = 6;
    public const int LabelFontPx = 12;
    public const int LabelGap = 6;

    /// <summary>Scales a 96-DPI size to <paramref name="dpi"/>, rounding half away from zero.</summary>
    public static int Scale(int px, int dpi) => (int)Math.Round(px * dpi / 96.0, MidpointRounding.AwayFromZero);

    public static float Scale(float px, int dpi) => px * dpi / 96f;

    /// <summary>
    /// Hit tolerance for <see cref="Core.SelectionMath.HitTest"/> on <paramref name="sel"/>: the scaled tolerance,
    /// shrunk on small selections so the edge zones never overlap and Move/E/S stay reachable.
    /// </summary>
    public static int EffectiveTolerance(Rectangle sel, int dpi) =>
        Math.Min(Scale(HandleTolerance, dpi), Math.Max(1, Math.Min(sel.Width, sel.Height) / 3));

    /// <summary>A rounded rectangle path (caller disposes); the radius is clamped to half the shorter side.</summary>
    public static GraphicsPath RoundedRect(Rectangle r, int radius)
    {
        int d = Math.Min(2 * radius, Math.Min(r.Width, r.Height));
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
