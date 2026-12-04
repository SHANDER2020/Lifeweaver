namespace Lifeweaver.Core;

/// <summary>Positions the toolbar pill relative to the selection on its monitor.</summary>
public static class ToolbarLayout
{
    /// <summary>Top-left of the toolbar: centred below the selection, else above it, else inside its
    /// bottom edge; always clamped into <paramref name="monitor"/>.</summary>
    public static Point Place(Rectangle sel, Size bar, Rectangle monitor, int gap)
    {
        int x = sel.X + (sel.Width - bar.Width) / 2;

        int below = sel.Bottom + gap;
        int above = sel.Top - gap - bar.Height;
        int y;
        if (below + bar.Height <= monitor.Bottom) y = below;
        else if (above >= monitor.Top) y = above;
        else y = sel.Bottom - gap - bar.Height;

        x = SelectionMath.Clamp(x, monitor.Left, monitor.Right - bar.Width);
        y = SelectionMath.Clamp(y, monitor.Top, monitor.Bottom - bar.Height);
        return new Point(x, y);
    }
}
