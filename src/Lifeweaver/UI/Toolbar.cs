using System.Drawing.Drawing2D;
using System.Drawing.Text;
using Lifeweaver.Core;

namespace Lifeweaver.UI;

/// <summary>The active drawing tool. <see cref="Select"/> means no tool: the selection itself is moved and resized.</summary>
public enum Tool { Select, Arrow, Rect, Pen, Text, Marker, Number, Blur }

public enum ToolbarHitKind { None, Tool, Ocr, Color, Width, Undo, Copy, Save, Close, Swatch, TextCopy, TextAll, TextBack }

/// <summary>What a point on the toolbar hits: a tool button (<see cref="Tool"/>), a palette swatch (<see cref="Swatch"/>), or a command.</summary>
public readonly record struct ToolbarHit(ToolbarHitKind Kind, Tool Tool = Tool.Select, int Swatch = -1)
{
    public static readonly ToolbarHit None = new(ToolbarHitKind.None);
}

/// <summary>
/// The floating dark "pill" under the selection: tools · text recognition · colour, thickness · undo · copy, save,
/// close, plus its colour palette popup, own-drawn tooltips and the "recognizing text" status popup. In text mode
/// (picking recognized words) it shows copy · copy all · back instead. Pure layout/painting/hit-testing in virtual-relative pixels;
/// the overlay owns input and repaints <see cref="PaintBounds"/> before and after every change.
/// </summary>
public sealed class Toolbar : IDisposable
{
    // Sizes at 96 DPI, from the approved mockup (option B).
    const int ButtonPx = 28, GapPx = 2, PadXPx = 6, PadYPx = 5, BorderPx = 1;
    const int SeparatorPx = 7, SeparatorLinePx = 20, ButtonRadiusPx = 7;
    const int PillGapPx = 10, PopupGapPx = 6, ShadowPx = 10, ShadowOffsetPx = 4;
    const int SwatchDotPx = 18, ColorDotPx = 16, ThicknessLinePx = 14;
    const int TipFontPx = 12, TipPadXPx = 8, TipPadYPx = 4, TipRadiusPx = 6;
    const int SpinnerPx = 12, SpinnerGapPx = 7, SpinnerSteps = 12;

    static readonly Color IconColor = Color.FromArgb(0xDD, 0xDD, 0xDD);
    static readonly Color HoverFill = Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF);
    static readonly Color SeparatorColor = Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF);
    static readonly Color TipBackground = Color.FromArgb(250, 0x2A, 0x2A, 0x2F);

    sealed record Item(ToolbarHit Hit, string Tip, Glyph? Glyph);

    static Item T(Tool t, string tip, Glyph glyph) => new(new ToolbarHit(ToolbarHitKind.Tool, t), tip, glyph);
    static Item C(ToolbarHitKind kind, string tip, Glyph? glyph = null) => new(new ToolbarHit(kind), tip, glyph);

    /// <summary>The fixed order from the spec; null is a separator.</summary>
    static readonly Item?[] Items =
    [
        T(Tool.Arrow, "Стрілка (A)", Glyph.Arrow), T(Tool.Rect, "Прямокутник (R)", Glyph.Rect),
        T(Tool.Pen, "Олівець (P)", Glyph.Pen), T(Tool.Text, "Текст (T)", Glyph.Text),
        T(Tool.Marker, "Маркер (M)", Glyph.Marker), T(Tool.Number, "Номер (N)", Glyph.Number),
        T(Tool.Blur, "Розмиття (B)", Glyph.Blur),
        null,
        C(ToolbarHitKind.Ocr, "Розпізнати текст (Ctrl+T)", Glyph.Ocr),
        null,
        C(ToolbarHitKind.Color, "Колір"), C(ToolbarHitKind.Width, "Товщина"),
        null,
        C(ToolbarHitKind.Undo, "Скасувати (Ctrl+Z)", Glyph.Undo),
        null,
        C(ToolbarHitKind.Copy, "Копіювати (Ctrl+C)", Glyph.Copy), C(ToolbarHitKind.Save, "Зберегти (Ctrl+S)", Glyph.Save),
        C(ToolbarHitKind.Close, "Закрити (Esc)", Glyph.Close),
    ];

    /// <summary>The pill in text mode.</summary>
    static readonly Item?[] TextItems =
    [
        C(ToolbarHitKind.TextCopy, "Копіювати (Ctrl+C)", Glyph.Copy),
        C(ToolbarHitKind.TextAll, "Копіювати весь текст", Glyph.SelectAll),
        null,
        C(ToolbarHitKind.TextBack, "Назад (Esc)", Glyph.Back),
    ];

    readonly List<(Rectangle R, Item Item)> _buttons = [];
    readonly List<Rectangle> _separators = [];
    readonly Rectangle[] _swatches = new Rectangle[Theme.Palette.Length];
    Rectangle _selection, _monitor;
    int _dpi = 96;
    Font? _tipFont;
    int _tipFontDpi;
    int _hover = -1;        // index into _buttons
    int _hoverSwatch = -1;
    Item?[]? _laidOut;      // the item set _buttons was built from

    public Tool Active { get; set; } = Tool.Arrow;
    public Color Color { get; set; } = Theme.DefaultAnnotation;
    public float Width { get; set; } = Theme.DefaultThickness;
    /// <summary>Whether Undo has anything to undo (its icon is dimmed otherwise).</summary>
    public bool CanUndo { get; set; }

    public bool Visible { get; private set; }
    /// <summary>Whether the pill shows the text-mode buttons; takes effect at the next <see cref="Layout"/>.</summary>
    public bool TextMode { get; set; }
    Item?[] CurrentItems => TextMode ? TextItems : Items;
    /// <summary>The pill itself.</summary>
    public Rectangle Bounds { get; private set; }
    public bool PaletteOpen { get; private set; }
    /// <summary>Where the palette popup is (or would be) shown.</summary>
    public Rectangle PaletteBounds { get; private set; }
    public bool TooltipShown { get; private set; }
    public bool HasHoverTip => _hover >= 0 && !PaletteOpen;
    public string? HoverTip => _hover >= 0 ? _buttons[_hover].Item.Tip : null;
    /// <summary>Text of the status popup (with a spinner) shown while a long command runs; null when there is none.</summary>
    public string? Status { get; private set; }
    int _spinnerStep;

    /// <summary>Everything currently painted, shadows included; Empty while hidden.</summary>
    public Rectangle PaintBounds
    {
        get
        {
            if (!Visible) return Rectangle.Empty;
            int shadow = Scale(ShadowPx + ShadowOffsetPx);
            Rectangle r = Rectangle.Inflate(Bounds, shadow, shadow);
            if (PaletteOpen) r = Rectangle.Union(r, Rectangle.Inflate(PaletteBounds, shadow, shadow));
            if (TooltipShown && HasHoverTip) r = Rectangle.Union(r, Rectangle.Inflate(TooltipBounds(), shadow, shadow));
            if (Status is not null) r = Rectangle.Union(r, Rectangle.Inflate(StatusBounds(), shadow, shadow));
            return r;
        }
    }

    // ---------------------------------------------------------------- state changes

    /// <summary>Shows the pill centred under <paramref name="sel"/> (or above / inside, see <see cref="ToolbarLayout.Place"/>)
    /// on <paramref name="monitor"/>, sized for <paramref name="dpi"/>.</summary>
    public void Layout(Rectangle sel, Rectangle monitor, int dpi)
    {
        _selection = sel;
        _monitor = monitor;
        _dpi = dpi;
        Visible = true;

        int border = Scale(BorderPx), padX = Scale(PadXPx), padY = Scale(PadYPx);
        int button = Scale(ButtonPx), gap = Scale(GapPx), separator = Scale(SeparatorPx);
        var items = CurrentItems;
        int content = items.Sum(i => i is null ? separator : button) + (items.Length - 1) * gap;
        var size = new Size(content + 2 * (padX + border), button + 2 * (padY + border));
        Bounds = new Rectangle(ToolbarLayout.Place(sel, size, monitor, Scale(PillGapPx)), size);

        if (items != _laidOut) // another set of buttons: the hovered index means nothing any more
        {
            _laidOut = items;
            _hover = -1;
            TooltipShown = false;
        }
        _buttons.Clear();
        _separators.Clear();
        int x = Bounds.X + border + padX, y = Bounds.Y + border + padY;
        int lineH = Scale(SeparatorLinePx), lineW = Math.Max(1, Scale(1));
        foreach (var item in items)
        {
            if (item is null)
            {
                _separators.Add(new Rectangle(x + (separator - lineW) / 2, y + (button - lineH) / 2, lineW, lineH));
                x += separator + gap;
            }
            else
            {
                _buttons.Add((new Rectangle(x, y, button, button), item));
                x += button + gap;
            }
        }

        LayoutPalette(border, padX, padY, button, gap);
    }

    void LayoutPalette(int border, int padX, int padY, int button, int gap)
    {
        int n = Theme.Palette.Length;
        var size = new Size(n * button + (n - 1) * gap + 2 * (padX + border), button + 2 * (padY + border));
        // No colour button in text mode: the palette (never opened there) is anchored on the pill.
        Rectangle colorButton = _buttons.FirstOrDefault(b => b.Item.Hit.Kind == ToolbarHitKind.Color).R;
        if (colorButton.IsEmpty) colorButton = Bounds;
        int x = SelectionMath.Clamp(colorButton.X + colorButton.Width / 2 - size.Width / 2, _monitor.Left, _monitor.Right - size.Width);
        int y = AwayFromSelection(size.Height, Scale(PopupGapPx));
        PaletteBounds = new Rectangle(x, y, size.Width, size.Height);
        for (int i = 0; i < n; i++)
            _swatches[i] = new Rectangle(x + border + padX + i * (button + gap), y + border + padY, button, button);
    }

    /// <summary>Top of a popup of <paramref name="height"/> next to the pill, on the side away from the selection
    /// when it fits on the monitor, else on the other side.</summary>
    int AwayFromSelection(int height, int gap)
    {
        bool below = Bounds.Y + Bounds.Height / 2 >= _selection.Y + _selection.Height / 2;
        int under = Bounds.Bottom + gap, over = Bounds.Top - gap - height;
        if (below) return under + height <= _monitor.Bottom ? under : over;
        return over >= _monitor.Top ? over : under;
    }

    /// <summary>Shows the status popup (it replaces the palette and the tooltip until <see cref="HideStatus"/>).</summary>
    public void ShowStatus(string text)
    {
        Status = text;
        _spinnerStep = 0;
        ClosePalette();
        ClearHover();
    }

    public void HideStatus() => Status = null;

    /// <summary>Turns the status spinner one step.</summary>
    public void AdvanceSpinner() => _spinnerStep = (_spinnerStep + 1) % SpinnerSteps;

    public void Hide()
    {
        Visible = false;
        PaletteOpen = false;
        ClearHover();
    }

    public void TogglePalette()
    {
        PaletteOpen = !PaletteOpen && Visible;
        TooltipShown = false;
        _hoverSwatch = -1;
    }

    public void ClosePalette()
    {
        PaletteOpen = false;
        _hoverSwatch = -1;
    }

    /// <summary>Selects <paramref name="tool"/>, or goes back to <see cref="Tool.Select"/> if it is already active.</summary>
    public void ToggleTool(Tool tool) => Active = Active == tool ? Tool.Select : tool;

    /// <summary>2 → 4 → 8 → 2 …</summary>
    public void CycleWidth()
    {
        int i = Array.IndexOf(Theme.Thicknesses, (int)Width);
        Width = Theme.Thicknesses[(i + 1) % Theme.Thicknesses.Length];
    }

    /// <summary>The tool whose shortcut letter is <paramref name="key"/> (no modifiers), or null.</summary>
    public static Tool? ToolForKey(Keys key) => key switch
    {
        Keys.A => Tool.Arrow,
        Keys.R => Tool.Rect,
        Keys.P => Tool.Pen,
        Keys.T => Tool.Text,
        Keys.M => Tool.Marker,
        Keys.N => Tool.Number,
        Keys.B => Tool.Blur,
        _ => null,
    };

    /// <summary>Updates the hovered button/swatch; returns whether anything visible changed. Leaving the buttons hides the tooltip.</summary>
    public bool SetHover(Point p)
    {
        int hover = -1, swatch = -1;
        if (Visible)
        {
            if (PaletteOpen && PaletteBounds.Contains(p)) swatch = Array.FindIndex(_swatches, s => s.Contains(p));
            else if (Bounds.Contains(p)) hover = _buttons.FindIndex(b => b.R.Contains(p));
        }
        if (hover == _hover && swatch == _hoverSwatch) return false;
        _hover = hover;
        _hoverSwatch = swatch;
        if (hover < 0) TooltipShown = false;
        return true;
    }

    public void ClearHover() => SetHover(new Point(int.MinValue, int.MinValue));

    /// <summary>Shows the tooltip of the hovered button (called after the hover delay). Stays shown while moving between buttons.</summary>
    public void ShowTooltip() => TooltipShown = HasHoverTip;

    public void HideTooltip() => TooltipShown = false;

    // ---------------------------------------------------------------- hit testing

    /// <summary>Whether <paramref name="p"/> is on the pill or the open palette (clicks there never reach the selection).</summary>
    public bool Contains(Point p) => Visible && (Bounds.Contains(p) || PaletteOpen && PaletteBounds.Contains(p));

    public ToolbarHit HitTest(Point p)
    {
        if (!Visible) return ToolbarHit.None;
        if (PaletteOpen && PaletteBounds.Contains(p))
        {
            int i = Array.FindIndex(_swatches, s => s.Contains(p));
            return i < 0 ? ToolbarHit.None : new ToolbarHit(ToolbarHitKind.Swatch, Swatch: i);
        }
        if (!Bounds.Contains(p)) return ToolbarHit.None;
        foreach (var (r, item) in _buttons)
            if (r.Contains(p)) return item.Hit;
        return ToolbarHit.None;
    }

    // ---------------------------------------------------------------- painting

    public void Paint(Graphics g)
    {
        if (!Visible) return;
        var state = g.Save();
        try
        {
            g.CompositingMode = CompositingMode.SourceOver;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half; // integer coordinates are pixel edges: crisp rounded rects
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            PaintPanel(g, Bounds, Scale(Theme.PillRadius));
            using (var sep = new SolidBrush(SeparatorColor))
                foreach (var s in _separators) g.FillRectangle(sep, s);
            for (int i = 0; i < _buttons.Count; i++) PaintButton(g, _buttons[i].R, _buttons[i].Item, i == _hover);

            if (Status is not null) PaintStatus(g);
            else if (PaletteOpen) PaintPalette(g);
            else if (TooltipShown && HasHoverTip) PaintTooltip(g);
        }
        finally { g.Restore(state); }
    }

    /// <summary>Soft drop shadow, translucent dark fill and a hairline border.</summary>
    void PaintPanel(Graphics g, Rectangle r, int radius)
    {
        int layers = Scale(ShadowPx), offset = Scale(ShadowOffsetPx);
        using (var shadow = new SolidBrush(Color.FromArgb(9, 0, 0, 0)))
        {
            for (int i = layers; i >= 1; i--)
            {
                var layer = Rectangle.Inflate(r, i, i);
                layer.Offset(0, offset);
                using var path = Theme.RoundedRect(layer, radius + i);
                g.FillPath(shadow, path);
            }
        }

        using var outer = Theme.RoundedRect(r, radius);
        using (var fill = new SolidBrush(Theme.PillBackground)) g.FillPath(fill, outer);

        int b = Math.Max(1, Scale(BorderPx));
        using var ring = new GraphicsPath(FillMode.Alternate);
        ring.AddPath(outer, false);
        using (var inner = Theme.RoundedRect(Rectangle.Inflate(r, -b, -b), Math.Max(0, radius - b))) ring.AddPath(inner, false);
        using var border = new SolidBrush(Theme.PillBorder);
        g.FillPath(border, ring);
    }

    void PaintButton(Graphics g, Rectangle r, Item item, bool hovered)
    {
        var hit = item.Hit;
        bool active = hit.Kind == ToolbarHitKind.Tool && hit.Tool == Active;
        bool disabled = hit.Kind == ToolbarHitKind.Undo && !CanUndo;

        if (active || (hovered && !disabled))
        {
            using var path = Theme.RoundedRect(r, Scale(ButtonRadiusPx));
            using var back = new SolidBrush(active ? Theme.Accent : HoverFill);
            g.FillPath(back, path);
        }

        Color ink = active || hovered ? Color.White : disabled ? Color.FromArgb(90, IconColor) : IconColor;
        switch (hit.Kind)
        {
            case ToolbarHitKind.Color:
                PaintDot(g, Centre(r), Scale(ColorDotPx), Color, Color.FromArgb(0xF2, 0xF2, 0xF2), Theme.Scale(2f, _dpi));
                break;
            case ToolbarHitKind.Width:
            {
                float half = Scale(ThicknessLinePx) / 2f, w = Theme.Scale(Width, _dpi);
                var c = Centre(r);
                using var pen = new Pen(ink, w) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(pen, c.X - half + w / 2, c.Y, c.X + half - w / 2, c.Y);
                break;
            }
            default:
                Icons.Draw(g, item.Glyph!.Value, r, ink, _dpi);
                break;
        }
    }

    void PaintPalette(Graphics g)
    {
        PaintPanel(g, PaletteBounds, Scale(Theme.PillRadius));
        int dot = Scale(SwatchDotPx);
        for (int i = 0; i < _swatches.Length; i++)
        {
            var r = _swatches[i];
            if (i == _hoverSwatch)
            {
                using var path = Theme.RoundedRect(r, Scale(ButtonRadiusPx));
                using var back = new SolidBrush(HoverFill);
                g.FillPath(back, path);
            }
            var c = Centre(r);
            // A faint rim keeps black visible on the dark panel; the current colour gets a white halo with a gap.
            PaintDot(g, c, dot, Theme.Palette[i], Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF), Math.Max(1f, Theme.Scale(1f, _dpi)));
            if (Theme.Palette[i].ToArgb() == Color.ToArgb())
            {
                float w = Theme.Scale(2f, _dpi), d = dot + 2 * Theme.Scale(1.5f, _dpi) + w; // centreline diameter: 1.5 px gap, then the ring
                using var halo = new Pen(Color.White, w);
                g.DrawEllipse(halo, c.X - d / 2, c.Y - d / 2, d, d);
            }
        }
    }

    /// <summary>A filled dot of diameter <paramref name="d"/> with a rim of <paramref name="rimWidth"/> just inside its edge.</summary>
    static void PaintDot(Graphics g, PointF c, float d, Color color, Color rim, float rimWidth)
    {
        using (var fill = new SolidBrush(color)) g.FillEllipse(fill, c.X - d / 2, c.Y - d / 2, d, d);
        using var pen = new Pen(rim, rimWidth);
        float inner = d - rimWidth;
        g.DrawEllipse(pen, c.X - inner / 2, c.Y - inner / 2, inner, inner);
    }

    Rectangle TooltipBounds()
    {
        string tip = HoverTip ?? "";
        Size text = TextRenderer.MeasureText(tip, TipFont, Size.Empty, TextFormatFlags.NoPadding);
        var size = new Size(text.Width + 2 * Scale(TipPadXPx), text.Height + 2 * Scale(TipPadYPx));
        Rectangle button = _buttons[_hover].R;
        int x = SelectionMath.Clamp(button.X + button.Width / 2 - size.Width / 2, _monitor.Left, _monitor.Right - size.Width);
        return new Rectangle(x, AwayFromSelection(size.Height, Scale(PopupGapPx)), size.Width, size.Height);
    }

    void PaintTooltip(Graphics g)
    {
        Rectangle box = TooltipBounds();
        using (var path = Theme.RoundedRect(box, Scale(TipRadiusPx)))
        using (var back = new SolidBrush(TipBackground))
        using (var border = new Pen(Theme.PillBorder, 1))
        {
            g.FillPath(back, path);
            g.DrawPath(border, path);
        }
        using var text = new SolidBrush(Color.FromArgb(0xEE, 0xEE, 0xEE));
        using var format = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(HoverTip, TipFont, text, box, format);
    }

    /// <summary>Status popup: centred on the text-recognition button, on the side away from the selection.</summary>
    Rectangle StatusBounds()
    {
        Size text = TextRenderer.MeasureText(Status ?? "", TipFont, Size.Empty, TextFormatFlags.NoPadding);
        var size = new Size(text.Width + Scale(SpinnerPx) + Scale(SpinnerGapPx) + 2 * Scale(TipPadXPx),
            Math.Max(text.Height, Scale(SpinnerPx)) + 2 * Scale(TipPadYPx) + Scale(2));
        Rectangle anchor = _buttons.FirstOrDefault(b => b.Item.Hit.Kind == ToolbarHitKind.Ocr).R;
        if (anchor.IsEmpty) anchor = Bounds;
        int x = SelectionMath.Clamp(anchor.X + anchor.Width / 2 - size.Width / 2, _monitor.Left, _monitor.Right - size.Width);
        return new Rectangle(x, AwayFromSelection(size.Height, Scale(PopupGapPx)), size.Width, size.Height);
    }

    void PaintStatus(Graphics g)
    {
        Rectangle box = StatusBounds();
        PaintPanel(g, box, Scale(TipRadiusPx));

        // A 270° arc that turns one step per AdvanceSpinner.
        float d = Scale(SpinnerPx), w = Math.Max(1.5f, Theme.Scale(2f, _dpi));
        float sx = box.X + Scale(TipPadXPx) + w / 2, sy = box.Y + (box.Height - d) / 2f + w / 2;
        using (var track = new Pen(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF), w))
            g.DrawEllipse(track, sx, sy, d - w, d - w);
        using (var arc = new Pen(Theme.Accent, w) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(arc, sx, sy, d - w, d - w, _spinnerStep * 360f / SpinnerSteps, 270);

        var textBox = Rectangle.FromLTRB(box.X + Scale(TipPadXPx) + Scale(SpinnerPx) + Scale(SpinnerGapPx), box.Y, box.Right, box.Bottom); // the right padding is slack for GDI+ text
        using var text = new SolidBrush(Color.FromArgb(0xEE, 0xEE, 0xEE));
        using var format = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center };
        g.DrawString(Status, TipFont, text, textBox, format);
    }

    Font TipFont
    {
        get
        {
            if (_tipFont is null || _tipFontDpi != _dpi)
            {
                _tipFont?.Dispose();
                _tipFont = new Font("Segoe UI", Theme.Scale(TipFontPx, _dpi), FontStyle.Regular, GraphicsUnit.Pixel);
                _tipFontDpi = _dpi;
            }
            return _tipFont;
        }
    }

    int Scale(int px) => Theme.Scale(px, _dpi);

    static PointF Centre(Rectangle r) => new(r.X + r.Width / 2f, r.Y + r.Height / 2f);

    public void Dispose()
    {
        _tipFont?.Dispose();
        _tipFont = null;
    }
}
