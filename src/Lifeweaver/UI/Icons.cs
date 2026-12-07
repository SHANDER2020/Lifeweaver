using System.Drawing.Drawing2D;

namespace Lifeweaver.UI;

public enum Glyph { Arrow, Rect, Pen, Text, Marker, Number, Blur, Ocr, Undo, Copy, Save, Close, SelectAll, Back }

/// <summary>
/// Toolbar icons as vector paths on a 24-unit grid (the same grid as the approved SVG mockup), scaled to an
/// 18 px (at 96 DPI) square and stroked with round caps. Some glyphs also have a translucent fill part.
/// </summary>
public static class Icons
{
    const float Grid = 24f;
    const float IconPx = 18f;
    const float StrokePx = 1.8f;
    const int FillAlpha = 90;

    /// <summary>Draws <paramref name="glyph"/> centred in <paramref name="box"/>. Expects an antialiased Graphics.</summary>
    public static void Draw(Graphics g, Glyph glyph, Rectangle box, Color color, int dpi)
    {
        float size = Theme.Scale(IconPx, dpi);
        float scale = size / Grid;
        float x = box.X + (box.Width - size) / 2f, y = box.Y + (box.Height - size) / 2f;

        using var stroke = new GraphicsPath();
        using var fill = new GraphicsPath();
        Build(glyph, stroke, fill);
        using (var m = new Matrix(scale, 0, 0, scale, x, y))
        {
            stroke.Transform(m);
            fill.Transform(m);
        }

        if (fill.PointCount > 0)
        {
            using var brush = new SolidBrush(Color.FromArgb(FillAlpha * color.A / 255, color));
            g.FillPath(brush, fill);
        }
        using var pen = new Pen(color, Theme.Scale(StrokePx, dpi))
        { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawPath(pen, stroke);
    }

    static void Build(Glyph glyph, GraphicsPath s, GraphicsPath f)
    {
        switch (glyph)
        {
            case Glyph.Arrow:
                Line(s, (5, 19), (19, 5));
                Line(s, (11, 5), (19, 5), (19, 13));
                break;
            case Glyph.Rect:
                RoundRect(s, 4, 5, 16, 14, 2);
                break;
            case Glyph.Pen: // pencil: body with a sharpened tip, plus the ferrule line
                Polygon(s, (17, 3), (21, 7), (8, 20), (3, 21), (4, 16));
                Line(s, (14.5f, 5.5f), (18.5f, 9.5f));
                break;
            case Glyph.Text:
                Line(s, (5, 7.5f), (5, 4.5f), (19, 4.5f), (19, 7.5f));
                Line(s, (12, 4.5f), (12, 19.5f));
                Line(s, (9, 19.5f), (15, 19.5f));
                break;
            case Glyph.Marker: // highlighter: chisel tip with translucent ink, slanted body
                Line(s, (9, 11), (3, 17), (3, 20), (12, 20), (15, 17));
                Line(s, (22, 12), (17.4f, 16.6f), (16, 17.2f), (14.6f, 16.6f), (9.4f, 11.4f), (8.8f, 10), (9.4f, 8.6f), (14, 4));
                Polygon(f, (9, 11), (3, 17), (3, 20), (12, 20), (15, 17));
                break;
            case Glyph.Number:
                s.StartFigure();
                s.AddEllipse(3.5f, 3.5f, 17, 17);
                Line(s, (10, 9.5f), (12.5f, 7.8f), (12.5f, 16.2f));
                break;
            case Glyph.Blur: // pixelation: a checkered square
                RoundRect(s, 3.5f, 3.5f, 17, 17, 3);
                const float cell = 17f / 3;
                for (int i = 0; i < 3; i++)
                    for (int j = 0; j < 3; j++)
                        if ((i + j) % 2 == 0) f.AddRectangle(new RectangleF(3.5f + i * cell, 3.5f + j * cell, cell, cell));
                break;
            case Glyph.Ocr: // text recognition: a "T" inside the four corners of a scan frame
                Line(s, (3, 8), (3, 3), (8, 3));
                Line(s, (16, 3), (21, 3), (21, 8));
                Line(s, (21, 16), (21, 21), (16, 21));
                Line(s, (8, 21), (3, 21), (3, 16));
                Line(s, (8, 8.5f), (16, 8.5f));
                Line(s, (12, 8.5f), (12, 16));
                break;
            case Glyph.Undo:
                Line(s, (9, 14), (4, 9), (9, 4));
                s.StartFigure();
                s.AddLine(4, 9, 14.5f, 9);
                s.AddArc(9.5f, 9, 10, 10, 270, 180);
                s.AddLine(14.5f, 19, 11, 19);
                break;
            case Glyph.Copy:
                RoundRect(s, 8, 8, 13, 13, 2);
                Line(s, (16, 8), (16, 5), (14, 3), (5, 3), (3, 5), (3, 14), (5, 16), (8, 16));
                break;
            case Glyph.Save: // floppy disk
                Polygon(s, (3, 3), (16, 3), (21, 8), (21, 21), (3, 21));
                Line(s, (7, 3), (7, 8), (15, 8));
                Line(s, (7, 21), (7, 14), (17, 14), (17, 21));
                break;
            case Glyph.SelectAll: // a filled frame around lines of text
                RoundRect(s, 3.5f, 3.5f, 17, 17, 3);
                RoundRect(f, 3.5f, 3.5f, 17, 17, 3);
                Line(s, (8, 9), (16, 9));
                Line(s, (8, 12.5f), (16, 12.5f));
                Line(s, (8, 16), (13, 16));
                break;
            case Glyph.Back: // arrow to the left
                Line(s, (10, 6), (4, 12), (10, 18));
                Line(s, (4, 12), (20, 12));
                break;
            case Glyph.Close:
                Line(s, (6, 6), (18, 18));
                Line(s, (18, 6), (6, 18));
                break;
        }
    }

    static void Line(GraphicsPath p, params (float X, float Y)[] pts)
    {
        p.StartFigure();
        p.AddLines(Array.ConvertAll(pts, q => new PointF(q.X, q.Y)));
    }

    static void Polygon(GraphicsPath p, params (float X, float Y)[] pts)
    {
        p.StartFigure();
        p.AddPolygon(Array.ConvertAll(pts, q => new PointF(q.X, q.Y)));
    }

    static void RoundRect(GraphicsPath p, float x, float y, float w, float h, float r)
    {
        float d = 2 * r;
        p.StartFigure();
        p.AddArc(x, y, d, d, 180, 90);
        p.AddArc(x + w - d, y, d, d, 270, 90);
        p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        p.AddArc(x, y + h - d, d, d, 90, 90);
        p.CloseFigure();
    }
}
