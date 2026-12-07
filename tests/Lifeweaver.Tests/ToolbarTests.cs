using System.Drawing;
using Lifeweaver.UI;

namespace Lifeweaver.Tests;

public class ToolbarTests
{
    static readonly Rectangle Monitor = new(0, 0, 1920, 1080);
    static readonly Rectangle Sel = new(400, 300, 800, 400);

    static Toolbar Laid(int dpi = 96, Rectangle? sel = null)
    {
        var bar = new Toolbar();
        bar.Layout(sel ?? Sel, Monitor, dpi);
        return bar;
    }

    /// <summary>Hit kinds met when sweeping the pill's middle row left to right, consecutive duplicates collapsed.</summary>
    static List<ToolbarHit> Sweep(Toolbar bar)
    {
        var hits = new List<ToolbarHit>();
        int y = bar.Bounds.Y + bar.Bounds.Height / 2;
        for (int x = bar.Bounds.Left; x < bar.Bounds.Right; x++)
        {
            var hit = bar.HitTest(new Point(x, y));
            if (hit.Kind != ToolbarHitKind.None && (hits.Count == 0 || hits[^1] != hit)) hits.Add(hit);
        }
        return hits;
    }

    [Fact]
    public void Defaults_MatchSpec()
    {
        using var bar = new Toolbar();
        Assert.Equal(Tool.Arrow, bar.Active);
        Assert.Equal(Theme.DefaultAnnotation, bar.Color);
        Assert.Equal(4f, bar.Width);
        Assert.False(bar.Visible);
    }

    [Fact]
    public void Buttons_AreInSpecOrder()
    {
        using var bar = Laid();
        ToolbarHit T(Tool t) => new(ToolbarHitKind.Tool, t);
        ToolbarHit[] expected =
        [
            T(Tool.Arrow), T(Tool.Rect), T(Tool.Pen), T(Tool.Text), T(Tool.Marker), T(Tool.Number), T(Tool.Blur),
            new(ToolbarHitKind.Ocr),
            new(ToolbarHitKind.Color), new(ToolbarHitKind.Width),
            new(ToolbarHitKind.Undo),
            new(ToolbarHitKind.Copy), new(ToolbarHitKind.Save), new(ToolbarHitKind.Close),
        ];
        Assert.Equal(expected, Sweep(bar));
    }

    [Fact]
    public void Size_At96Dpi_Is28pxButtonsWith2pxGapsAndSeparators()
    {
        using var bar = Laid();
        // 14 buttons * 28 + 17 gaps * 2 + 4 separators * 7 + padding 2 * 6 + border 2 * 1
        Assert.Equal(new Size(14 * 28 + 17 * 2 + 4 * 7 + 12 + 2, 28 + 10 + 2), bar.Bounds.Size);
    }

    [Fact]
    public void OcrButton_HasTooltipWithShortcut()
    {
        using var bar = Laid();
        int y = bar.Bounds.Y + bar.Bounds.Height / 2;
        int x = Enumerable.Range(bar.Bounds.Left, bar.Bounds.Width).First(x => bar.HitTest(new Point(x, y)).Kind == ToolbarHitKind.Ocr);
        bar.SetHover(new Point(x + 2, y));
        Assert.Equal("Розпізнати текст (Ctrl+T)", bar.HoverTip);
    }

    [Fact]
    public void Status_IsPaintedAwayFromSelection_ReplacesPaletteAndTooltip_UntilHidden()
    {
        using var bar = Laid();
        bar.TogglePalette();
        Rectangle before = bar.PaintBounds;
        bar.ShowStatus("Розпізнаю текст…");
        Assert.Equal("Розпізнаю текст…", bar.Status);
        Assert.False(bar.PaletteOpen);
        Assert.False(bar.HasHoverTip);
        Assert.True(bar.PaintBounds.Bottom > bar.Bounds.Bottom + 10); // the popup sits below the pill (pill is under the selection)
        bar.AdvanceSpinner();
        bar.HideStatus();
        Assert.Null(bar.Status);
        Assert.True(bar.PaintBounds.Height < before.Height + 1);
    }

    [Fact]
    public void Size_At192Dpi_IsDoubled()
    {
        using var small = Laid(96);
        using var big = Laid(192);
        Assert.Equal(small.Bounds.Width * 2, big.Bounds.Width);
        Assert.Equal(small.Bounds.Height * 2, big.Bounds.Height);
    }

    [Fact]
    public void Layout_CentresBelowSelectionWithScaledGap()
    {
        using var bar = Laid(144);
        Assert.True(bar.Visible);
        Assert.Equal(Sel.Bottom + 15, bar.Bounds.Top);
        Assert.InRange(bar.Bounds.X + bar.Bounds.Width / 2 - (Sel.X + Sel.Width / 2), -1, 1);
    }

    [Fact]
    public void Layout_FlipsAboveAtMonitorBottom()
    {
        var sel = new Rectangle(400, 700, 800, 370);
        using var bar = Laid(96, sel);
        Assert.Equal(sel.Top - 10 - bar.Bounds.Height, bar.Bounds.Top);
    }

    [Fact]
    public void Gaps_AreInsideThePillButHitNothing()
    {
        using var bar = Laid();
        var corner = new Point(bar.Bounds.X + 2, bar.Bounds.Y + 2); // padding, not a button
        Assert.True(bar.Contains(corner));
        Assert.Equal(ToolbarHitKind.None, bar.HitTest(corner).Kind);
        Assert.False(bar.Contains(new Point(bar.Bounds.X - 1, bar.Bounds.Y)));
    }

    [Fact]
    public void Hide_MakesItInvisibleAndUnhittable()
    {
        using var bar = Laid();
        var centre = new Point(bar.Bounds.X + bar.Bounds.Width / 2, bar.Bounds.Y + bar.Bounds.Height / 2);
        bar.Hide();
        Assert.False(bar.Visible);
        Assert.False(bar.Contains(centre));
        Assert.Equal(ToolbarHitKind.None, bar.HitTest(centre).Kind);
        Assert.Equal(Rectangle.Empty, bar.PaintBounds);
    }

    [Fact]
    public void Palette_OpensAwayFromSelection_AndHitsEightSwatches()
    {
        using var bar = Laid();
        bar.TogglePalette();
        Assert.True(bar.PaletteOpen);
        Assert.True(bar.PaletteBounds.Top >= bar.Bounds.Bottom); // pill is below the selection, so the palette goes further down

        var swatches = new List<int>();
        int y = bar.PaletteBounds.Y + bar.PaletteBounds.Height / 2;
        for (int x = bar.PaletteBounds.Left; x < bar.PaletteBounds.Right; x++)
        {
            var hit = bar.HitTest(new Point(x, y));
            if (hit.Kind == ToolbarHitKind.Swatch && (swatches.Count == 0 || swatches[^1] != hit.Swatch)) swatches.Add(hit.Swatch);
        }
        Assert.Equal(Enumerable.Range(0, 8), swatches);
        Assert.True(bar.Contains(new Point(bar.PaletteBounds.X + 1, y)));

        bar.TogglePalette();
        Assert.False(bar.PaletteOpen);
        Assert.Equal(ToolbarHitKind.None, bar.HitTest(new Point(bar.PaletteBounds.X + bar.PaletteBounds.Width / 2, y)).Kind);
    }

    [Fact]
    public void Palette_GoesAboveWhenPillIsAboveSelection()
    {
        using var bar = Laid(96, new Rectangle(400, 700, 800, 370));
        bar.TogglePalette();
        Assert.True(bar.PaletteBounds.Bottom <= bar.Bounds.Top);
    }

    [Fact]
    public void CycleWidth_Goes2To4To8()
    {
        using var bar = new Toolbar();
        bar.CycleWidth();
        Assert.Equal(8f, bar.Width);
        bar.CycleWidth();
        Assert.Equal(2f, bar.Width);
        bar.CycleWidth();
        Assert.Equal(4f, bar.Width);
    }

    [Fact]
    public void ToggleTool_SelectsOrFallsBackToSelect()
    {
        using var bar = new Toolbar();
        bar.ToggleTool(Tool.Rect);
        Assert.Equal(Tool.Rect, bar.Active);
        bar.ToggleTool(Tool.Rect);
        Assert.Equal(Tool.Select, bar.Active);
        bar.ToggleTool(Tool.Blur);
        Assert.Equal(Tool.Blur, bar.Active);
    }

    [Theory]
    [InlineData(Keys.A, Tool.Arrow)]
    [InlineData(Keys.R, Tool.Rect)]
    [InlineData(Keys.P, Tool.Pen)]
    [InlineData(Keys.T, Tool.Text)]
    [InlineData(Keys.M, Tool.Marker)]
    [InlineData(Keys.N, Tool.Number)]
    [InlineData(Keys.B, Tool.Blur)]
    public void ToolForKey_MapsShortcutLetters(Keys key, Tool tool) => Assert.Equal(tool, Toolbar.ToolForKey(key));

    [Fact]
    public void ToolForKey_OtherKeysAndModifiersAreNotShortcuts()
    {
        Assert.Null(Toolbar.ToolForKey(Keys.Q));
        Assert.Null(Toolbar.ToolForKey(Keys.Control | Keys.A));
    }

    [Fact]
    public void Hover_ShowsTooltipOnlyAfterShowTooltip_AndPaintBoundsGrow()
    {
        using var bar = Laid();
        var arrow = new Point(bar.Bounds.X + 7 + 14, bar.Bounds.Y + bar.Bounds.Height / 2);
        Assert.True(bar.SetHover(arrow));
        Assert.True(bar.HasHoverTip);
        Assert.False(bar.TooltipShown);
        var before = bar.PaintBounds;
        bar.ShowTooltip();
        Assert.True(bar.TooltipShown);
        Assert.True(bar.PaintBounds.Height > before.Height);
        Assert.Equal("Стрілка (A)", bar.HoverTip);

        Assert.True(bar.SetHover(new Point(-100, -100)));
        Assert.False(bar.TooltipShown);
    }

    [Fact]
    public void Paint_DoesNotThrow_AtSeveralDpis()
    {
        foreach (int dpi in new[] { 96, 120, 144, 192 })
        {
            using var bar = Laid(dpi);
            bar.TogglePalette();
            using var bmp = new Bitmap(1920, 1080);
            using var g = Graphics.FromImage(bmp);
            bar.Paint(g);
        }
    }

    [Fact]
    public void TextMode_CopyAllBack_WithUkrainianTips()
    {
        using var bar = new Toolbar { TextMode = true };
        bar.Layout(Sel, Monitor, 96);
        Assert.Equal([new(ToolbarHitKind.TextCopy), new(ToolbarHitKind.TextAll), new ToolbarHit(ToolbarHitKind.TextBack)], Sweep(bar));

        var tips = new List<string?>();
        int y = bar.Bounds.Y + bar.Bounds.Height / 2;
        for (int x = bar.Bounds.Left; x < bar.Bounds.Right; x++)
            if (bar.SetHover(new Point(x, y))) tips.Add(bar.HoverTip);
        Assert.Equal(["Копіювати (Ctrl+C)", "Копіювати весь текст", "Назад (Esc)"], tips.Where(t => t is not null));
    }

    [Fact]
    public void TextMode_SwitchingBack_RestoresTheFullPill_AndForgetsTheHover()
    {
        using var bar = Laid();
        var last = new Point(bar.Bounds.Right - 8, bar.Bounds.Y + bar.Bounds.Height / 2); // "Закрити"
        bar.SetHover(last);
        Assert.True(bar.HasHoverTip);

        bar.TextMode = true;
        bar.Layout(Sel, Monitor, 96);
        Assert.False(bar.HasHoverTip); // index 13 means nothing among three buttons
        Assert.True(bar.Bounds.Width < 200);

        bar.TextMode = false;
        bar.Layout(Sel, Monitor, 96);
        Assert.Equal(14, Sweep(bar).Count);
    }
}
