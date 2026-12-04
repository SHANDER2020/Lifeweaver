using System.Drawing;
using Lifeweaver.Core;
using Lifeweaver.UI;

namespace Lifeweaver.Tests;

public sealed class ToolControllerTests : IDisposable
{
    static readonly Rectangle Sel = new(100, 100, 400, 300);

    readonly Bitmap _source = new(800, 600);
    readonly AnnotationDocument _doc = new();
    readonly Toolbar _bar = new();
    readonly List<Rectangle> _dirty = [];
    readonly ToolController _tools;

    public ToolControllerTests()
    {
        _tools = new ToolController(_doc, _bar, _source, r => _dirty.Add(r));
    }

    public void Dispose()
    {
        _tools.Dispose();
        _doc.Dispose();
        _bar.Dispose();
        _source.Dispose();
    }

    void DragWith(Tool tool, Point from, params Point[] path)
    {
        _tools.Press(tool, from, Sel);
        foreach (var p in path) _tools.Drag(p);
        _tools.Release();
    }

    [Fact]
    public void Rect_DraggedUpLeft_IsNormalised()
    {
        DragWith(Tool.Rect, new Point(300, 300), new Point(250, 260), new Point(200, 220));
        var r = Assert.IsType<RectAnnotation>(Assert.Single(_doc.Items));
        Assert.Equal(new Rectangle(200, 220, 100, 80), r.R);
        Assert.Equal(_bar.Color, r.Color);
        Assert.Equal(_bar.Width, r.Width);
        Assert.False(_tools.IsDrawing);
    }

    [Theory]
    [InlineData(Tool.Rect)]
    [InlineData(Tool.Blur)]
    [InlineData(Tool.Arrow)]
    public void DegenerateDrags_AreIgnored(Tool tool)
    {
        DragWith(tool, new Point(200, 200), new Point(201, 201));
        DragWith(tool, new Point(200, 200));
        if (tool != Tool.Arrow) DragWith(tool, new Point(200, 200), new Point(260, 201)); // 1px tall
        Assert.Empty(_doc.Items);
    }

    [Fact]
    public void Arrow_KeepsDirection()
    {
        DragWith(Tool.Arrow, new Point(300, 300), new Point(200, 150));
        var a = Assert.IsType<ArrowAnnotation>(Assert.Single(_doc.Items));
        Assert.Equal(new Point(300, 300), a.From);
        Assert.Equal(new Point(200, 150), a.To);
    }

    [Fact]
    public void Blur_IsClampedToSelection()
    {
        DragWith(Tool.Blur, new Point(450, 350), new Point(700, 550));
        var b = Assert.IsType<BlurAnnotation>(Assert.Single(_doc.Items));
        Assert.Equal(Rectangle.FromLTRB(450, 350, Sel.Right, Sel.Bottom), b.R);
    }

    [Fact]
    public void Blur_EntirelyOutsideAfterClamp_IsIgnored()
    {
        DragWith(Tool.Blur, new Point(499, 200), new Point(700, 300)); // 1px wide once clamped
        Assert.Empty(_doc.Items);
    }

    [Fact]
    public void Pen_ClickMakesADot_AndDragCollectsPoints()
    {
        DragWith(Tool.Pen, new Point(200, 200));
        DragWith(Tool.Pen, new Point(200, 200), new Point(210, 205), new Point(210, 205), new Point(220, 230));
        Assert.Equal(2, _doc.Items.Count);
        Assert.Single(Assert.IsType<PenAnnotation>(_doc.Items[0]).Points);
        Assert.Equal(3, Assert.IsType<PenAnnotation>(_doc.Items[1]).Points.Count); // duplicate point skipped
    }

    [Fact]
    public void Marker_ClickWithoutMoving_AddsNothing()
    {
        DragWith(Tool.Marker, new Point(200, 200));
        Assert.Empty(_doc.Items);
        DragWith(Tool.Marker, new Point(200, 200), new Point(300, 200));
        Assert.IsType<MarkerAnnotation>(Assert.Single(_doc.Items));
    }

    [Fact]
    public void Pen_DragInvalidatesOnlyTheNewSegment()
    {
        _tools.Press(Tool.Pen, new Point(200, 200), Sel);
        _dirty.Clear();
        _tools.Drag(new Point(205, 203));
        var r = Assert.Single(_dirty);
        Assert.True(r.Width < 30 && r.Height < 30, r.ToString());
        Assert.True(r.Contains(200, 200) && r.Contains(205, 203));
        _tools.Release();
    }

    [Fact]
    public void Rect_DragInvalidatesOldAndNewPreviewOnly()
    {
        _tools.Press(Tool.Rect, new Point(200, 200), Sel);
        _tools.Drag(new Point(260, 240));
        _dirty.Clear();
        _tools.Drag(new Point(250, 250));
        var r = Assert.Single(_dirty);
        Assert.True(r.Contains(Rectangle.FromLTRB(200, 200, 260, 250)));
        Assert.True(r.Width < 80 && r.Height < 80, r.ToString());
        _tools.Release();
    }

    [Fact]
    public void Number_PressAddsSequentialNumbers()
    {
        _tools.Press(Tool.Number, new Point(150, 150), Sel);
        _tools.Press(Tool.Number, new Point(250, 150), Sel);
        Assert.False(_tools.IsDrawing);
        Assert.Equal([1, 2], _doc.Items.Cast<NumberAnnotation>().Select(n => n.Number));
        Assert.Equal(new Point(250, 150), ((NumberAnnotation)_doc.Items[1]).Center);
    }

    [Fact]
    public void Text_TypingCyrillicBackspaceAndNewline_Commits()
    {
        _tools.Press(Tool.Text, new Point(150, 160), Sel);
        Assert.True(_tools.IsEditingText);
        foreach (char c in "Привітт") _tools.Type(c);
        _tools.Backspace();
        _tools.NewLine();
        _tools.Type('!');
        _tools.Type('\t'); // control characters are not text
        Assert.Empty(_doc.Items);
        _tools.CommitText();
        Assert.False(_tools.IsEditingText);
        var t = Assert.IsType<TextAnnotation>(Assert.Single(_doc.Items));
        Assert.Equal("Привіт\n!", t.Text);
        Assert.Equal(new Point(150, 160), t.At);
    }

    [Fact]
    public void Text_UsesCurrentColourAndWidthAtCommit()
    {
        _tools.Press(Tool.Text, new Point(150, 160), Sel);
        _tools.Type('x');
        _bar.Color = Theme.Palette[3];
        _bar.CycleWidth();
        _tools.CommitText();
        var t = Assert.IsType<TextAnnotation>(Assert.Single(_doc.Items));
        Assert.Equal(Theme.Palette[3], t.Color);
        Assert.Equal(8f, t.Width);
    }

    [Fact]
    public void Text_EmptyOrWhitespace_CommitsNothing()
    {
        _tools.Press(Tool.Text, new Point(150, 160), Sel);
        _tools.CommitText();
        _tools.Press(Tool.Text, new Point(150, 160), Sel);
        _tools.Type(' ');
        _tools.NewLine();
        _tools.CommitText();
        Assert.Empty(_doc.Items);
    }

    [Fact]
    public void Text_BackspaceRemovesWholeSurrogatePair()
    {
        _tools.Press(Tool.Text, new Point(150, 160), Sel);
        _tools.Type('a');
        foreach (char c in "😀") _tools.Type(c);
        _tools.Backspace();
        _tools.Backspace();
        _tools.Backspace(); // on empty text: no-op
        _tools.Type('b');
        _tools.CommitText();
        Assert.Equal("b", Assert.IsType<TextAnnotation>(Assert.Single(_doc.Items)).Text);
    }

    [Fact]
    public void Text_BoxGrowsWithText_AndContainsItsOrigin()
    {
        _tools.Press(Tool.Text, new Point(150, 160), Sel);
        Rectangle empty = _tools.TextBox;
        Assert.True(_tools.TextBoxContains(new Point(151, 161)));
        foreach (char c in "Hello world") _tools.Type(c);
        Assert.True(_tools.TextBox.Width > empty.Width);
        _tools.NewLine();
        Assert.True(_tools.TextBox.Height > empty.Height);
        _tools.CommitText();
        Assert.False(_tools.TextBoxContains(new Point(151, 161)));
    }

    [Fact]
    public void DocumentChanged_RaisedOnEveryCommit()
    {
        int changes = 0;
        _tools.DocumentChanged += () => changes++;
        DragWith(Tool.Rect, new Point(200, 200), new Point(260, 260));
        DragWith(Tool.Rect, new Point(200, 200)); // ignored, no change
        _tools.Press(Tool.Number, new Point(150, 150), Sel);
        _tools.Press(Tool.Text, new Point(150, 160), Sel);
        _tools.Type('x');
        _tools.CommitText();
        Assert.Equal(3, changes);
    }

    [Fact]
    public void Paint_DrawsPreviewAndTextEditor()
    {
        using var canvas = new Bitmap(800, 600);
        using var g = Graphics.FromImage(canvas);
        _tools.Press(Tool.Rect, new Point(200, 200), Sel);
        _tools.Drag(new Point(260, 260));
        _tools.Paint(g, Sel);
        Assert.NotEqual(0, canvas.GetPixel(200, 230).A);
        _tools.Release();

        _tools.Press(Tool.Text, new Point(300, 300), Sel);
        _tools.Type('W');
        _tools.Paint(g, Sel);
    }
}
