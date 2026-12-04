using System.Drawing.Drawing2D;
using System.Text;
using Lifeweaver.Core;

namespace Lifeweaver.UI;

/// <summary>
/// Turns pointer and keyboard input into annotations: drag tools with a live preview, click tools (number),
/// and the in-place text editor. Colour and thickness come from the <see cref="Toolbar"/>. Everything it
/// repaints is reported through <c>invalidate</c> as tight rectangles (virtual-relative pixels).
/// </summary>
public sealed class ToolController : IDisposable
{
    const int TextPad = 4;

    readonly AnnotationDocument _doc;
    readonly Toolbar _toolbar;
    readonly Bitmap _source;
    readonly Action<Rectangle> _invalidate;

    // Drag in progress (_dragTool != Select). The preview is exactly what will be committed, or null while degenerate.
    Tool _dragTool = Tool.Select;
    Point _start, _last;
    Rectangle _selection;
    Color _color;
    float _width;
    List<Point>? _points;
    Annotation? _preview;

    // Text being typed (_text != null).
    StringBuilder? _text;
    Point _textAt;
    Rectangle _textBox, _caret, _textDirty;
    bool _caretOn;

    public ToolController(AnnotationDocument doc, Toolbar toolbar, Bitmap source, Action<Rectangle> invalidate)
    {
        _doc = doc;
        _toolbar = toolbar;
        _source = source;
        _invalidate = invalidate;
    }

    /// <summary>Raised after an annotation was added to the document.</summary>
    public event Action? DocumentChanged;

    public bool IsDrawing => _dragTool != Tool.Select;
    public bool IsEditingText => _text is not null;

    /// <summary>The dashed box around the text being edited (Empty when not editing).</summary>
    public Rectangle TextBox => IsEditingText ? _textBox : Rectangle.Empty;

    public bool TextBoxContains(Point p) => IsEditingText && _textBox.Contains(p);

    // ---------------------------------------------------------------- pointer

    /// <summary>Mouse down inside <paramref name="selection"/> with <paramref name="tool"/>: places a number,
    /// starts a text, or starts a drag (finished by <see cref="Release"/>).</summary>
    public void Press(Tool tool, Point p, Rectangle selection)
    {
        if (IsDrawing) return;
        _color = _toolbar.Color;
        _width = _toolbar.Width;
        switch (tool)
        {
            case Tool.Select:
                return;
            case Tool.Number:
                Commit(new NumberAnnotation(_color, _width, p, _doc.NextNumber()));
                _invalidate(_doc.Items[^1].Bounds);
                return;
            case Tool.Text:
                BeginText(p);
                return;
        }

        _dragTool = tool;
        _start = _last = p;
        _selection = selection;
        if (tool is Tool.Pen or Tool.Marker)
        {
            _points = [p];
            _preview = tool == Tool.Pen ? new PenAnnotation(_color, _width, _points) : new MarkerAnnotation(_color, _width, _points);
            _invalidate(_preview.Bounds);
        }
        else
        {
            UpdateShapePreview();
        }
    }

    public void Drag(Point p)
    {
        if (!IsDrawing || p == _last) return;
        Point previous = _last;
        _last = p;
        if (_points is not null)
        {
            _points.Add(p);
            // Only the new segment changes on screen.
            Annotation segment = _dragTool == Tool.Pen
                ? new PenAnnotation(_color, _width, [previous, p])
                : new MarkerAnnotation(_color, _width, [previous, p]);
            _invalidate(segment.Bounds);
        }
        else
        {
            UpdateShapePreview();
        }
    }

    /// <summary>Ends the drag at the last <see cref="Drag"/> point and commits the preview unless it is degenerate.</summary>
    public void Release()
    {
        if (!IsDrawing) return;
        Annotation? result = _preview;
        if (result is MarkerAnnotation { Points.Count: < 2 }) result = null; // a click draws nothing with the marker
        _preview = null;
        _points = null;
        _dragTool = Tool.Select;
        if (result is not null) Commit(result); // looks exactly like the preview: nothing to repaint
    }

    void UpdateShapePreview()
    {
        Annotation? next = _dragTool switch
        {
            Tool.Arrow => Distance(_start, _last) >= SelectionMath.MinSize ? new ArrowAnnotation(_color, _width, _start, _last) : null,
            Tool.Rect => SelectionMath.Normalize(_start, _last) is { IsEmpty: false } r ? new RectAnnotation(_color, _width, r) : null,
            Tool.Blur => Rectangle.Intersect(SelectionMath.Normalize(_start, _last), _selection) is var b
                         && b.Width >= SelectionMath.MinSize && b.Height >= SelectionMath.MinSize ? new BlurAnnotation(b) : null,
            _ => null,
        };
        Rectangle dirty = Union(_preview?.Bounds ?? Rectangle.Empty, next?.Bounds ?? Rectangle.Empty);
        (_preview as IDisposable)?.Dispose();
        _preview = next;
        if (!dirty.IsEmpty) _invalidate(dirty);
    }

    static double Distance(Point a, Point b) => Math.Sqrt((double)(b.X - a.X) * (b.X - a.X) + (double)(b.Y - a.Y) * (b.Y - a.Y));

    void Commit(Annotation a)
    {
        _doc.Add(a);
        DocumentChanged?.Invoke();
    }

    // ---------------------------------------------------------------- text

    void BeginText(Point p)
    {
        CommitText();
        _text = new StringBuilder();
        _textAt = p;
        RefreshText();
    }

    /// <summary>A typed character (from WM_CHAR, so any keyboard layout works). Control characters are ignored.</summary>
    public void Type(char c)
    {
        if (_text is null || char.IsControl(c)) return;
        _text.Append(c);
        RefreshText();
    }

    public void NewLine()
    {
        if (_text is null) return;
        _text.Append('\n');
        RefreshText();
    }

    public void Backspace()
    {
        if (_text is null || _text.Length == 0) return;
        int n = _text.Length >= 2 && char.IsSurrogatePair(_text[^2], _text[^1]) ? 2 : 1;
        _text.Length -= n;
        RefreshText();
    }

    /// <summary>Ends editing; non-blank text becomes a <see cref="TextAnnotation"/> in the current colour and thickness.</summary>
    public void CommitText()
    {
        if (_text is null) return;
        string text = _text.ToString();
        _text = null;
        if (!string.IsNullOrWhiteSpace(text)) Commit(new TextAnnotation(_toolbar.Color, _toolbar.Width, _textAt, text));
        _invalidate(_textDirty); // the box and caret go away; the committed text paints the same pixels
        _textDirty = Rectangle.Empty;
    }

    /// <summary>Re-measures the text being edited (after typing, or a colour/thickness change) and repaints it with the caret shown.</summary>
    public void RefreshText()
    {
        if (_text is null) return;
        string text = _text.ToString();
        float width = _toolbar.Width;

        SizeF block = TextAnnotation.Measure(text, width);
        float lineHeight = TextAnnotation.Measure("", width).Height;
        int lastBreak = text.LastIndexOf('\n');
        int lines = text.Count(c => c == '\n') + 1;
        float caretX = _textAt.X + TextAnnotation.Measure(text[(lastBreak + 1)..], width).Width;
        float caretY = _textAt.Y + (lines - 1) * lineHeight;
        _caret = new Rectangle((int)MathF.Round(caretX), (int)MathF.Round(caretY), 1, (int)MathF.Ceiling(lineHeight));

        int minWidth = (int)MathF.Ceiling(lineHeight / 2);
        _textBox = new Rectangle(_textAt.X - TextPad, _textAt.Y - TextPad,
            Math.Max((int)MathF.Ceiling(block.Width), minWidth) + 2 * TextPad + _caret.Width + 1,
            (int)MathF.Ceiling(Math.Max(block.Height, lines * lineHeight)) + 2 * TextPad); // a trailing newline measures as nothing

        Rectangle glyphs = new TextAnnotation(_toolbar.Color, width, _textAt, text).Bounds;
        Rectangle dirty = Union(Union(Rectangle.Inflate(_textBox, 2, 2), Rectangle.Inflate(_caret, 2, 0)), glyphs);
        _invalidate(Union(_textDirty, dirty));
        _textDirty = dirty;
        _caretOn = true;
    }

    /// <summary>Caret blink tick.</summary>
    public void BlinkCaret()
    {
        if (_text is null) return;
        _caretOn = !_caretOn;
        _invalidate(Rectangle.Inflate(_caret, 2, 0));
    }

    // ---------------------------------------------------------------- painting

    /// <summary>Draws the drag preview and the text editor. Annotation pixels are clipped to <paramref name="selection"/>
    /// and use the document's quality settings, so they look exactly like the saved result.</summary>
    public void Paint(Graphics g, Rectangle selection)
    {
        if (_preview is null && _text is null) return;

        var state = g.Save();
        try
        {
            g.SetClip(selection, CombineMode.Intersect);
            AnnotationDocument.ApplyQuality(g);
            _preview?.Draw(g, _source);
            if (_text is not null) new TextAnnotation(_toolbar.Color, _toolbar.Width, _textAt, _text.ToString()).Draw(g, _source);
        }
        finally { g.Restore(state); }

        if (_text is not null) PaintTextChrome(g);
    }

    void PaintTextChrome(Graphics g)
    {
        var state = g.Save();
        try
        {
            g.SmoothingMode = SmoothingMode.None;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            var box = _textBox;
            // A dark hairline under a light dashed one stays visible on any background.
            using (var under = new Pen(Color.FromArgb(110, 0, 0, 0), 1))
                g.DrawRectangle(under, box.X, box.Y, box.Width - 1, box.Height - 1);
            using (var dashed = new Pen(Color.FromArgb(220, 255, 255, 255), 1) { DashPattern = [4, 3] })
                g.DrawRectangle(dashed, box.X, box.Y, box.Width - 1, box.Height - 1);

            if (_caretOn)
            {
                using var halo = new SolidBrush(Color.FromArgb(120, 0, 0, 0));
                g.FillRectangle(halo, Rectangle.Inflate(_caret, 1, 0));
                using var caret = new SolidBrush(Color.FromArgb(255, _toolbar.Color));
                g.FillRectangle(caret, _caret);
            }
        }
        finally { g.Restore(state); }
    }

    static Rectangle Union(Rectangle a, Rectangle b) => a.IsEmpty ? b : b.IsEmpty ? a : Rectangle.Union(a, b);

    public void Dispose()
    {
        (_preview as IDisposable)?.Dispose();
        _preview = null;
    }
}
