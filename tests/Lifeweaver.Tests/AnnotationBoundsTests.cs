using System.Drawing;
using System.Drawing.Imaging;
using Lifeweaver.Core;

namespace Lifeweaver.Tests;

/// <summary>Bounds drive partial repaints, so every pixel an annotation paints must lie inside them.</summary>
public class AnnotationBoundsTests
{
    public static TheoryData<string> Kinds => new() { "arrow", "rect", "pen", "pen-dot", "marker", "text", "number", "blur" };

    static Annotation Make(string kind, float width) => kind switch
    {
        "arrow" => new ArrowAnnotation(Color.Red, width, new Point(60, 140), new Point(150, 60)),
        "rect" => new RectAnnotation(Color.Red, width, new Rectangle(50, 50, 100, 80)),
        "pen" => new PenAnnotation(Color.Red, width, [new(50, 50), new(120, 90), new(70, 150)]),
        "pen-dot" => new PenAnnotation(Color.Red, width, [new(100, 100)]),
        "marker" => new MarkerAnnotation(Color.Red, width, [new(50, 100), new(150, 110)]),
        "text" => new TextAnnotation(Color.Red, width, new Point(40, 60), "Привіт jf\nWy"),
        "number" => new NumberAnnotation(Color.Red, width, new Point(100, 100), 12),
        "blur" => new BlurAnnotation(new Rectangle(50, 50, 60, 40)),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Bounds_ContainEveryPaintedPixel(string kind)
    {
        foreach (float width in new[] { 2f, 4f, 8f })
        {
            using var source = new Bitmap(300, 300, PixelFormat.Format32bppArgb);
            using (var sg = Graphics.FromImage(source))
            {
                sg.Clear(Color.White);
                for (int i = 0; i < 300; i += 3) sg.DrawLine(Pens.Black, i, 0, i, 300); // stripes so blur changes pixels
            }
            var a = Make(kind, width);
            var doc = new AnnotationDocument();
            doc.Add(a);

            using var canvas = new Bitmap(300, 300, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(canvas)) doc.DrawAll(g, source);

            Rectangle b = a.Bounds;
            int painted = 0;
            for (int y = 0; y < 300; y++)
                for (int x = 0; x < 300; x++)
                {
                    if (canvas.GetPixel(x, y).A == 0) continue;
                    painted++;
                    Assert.True(b.Contains(x, y), $"{kind} w={width}: pixel ({x},{y}) outside bounds {b}");
                }
            Assert.True(painted > 0, $"{kind} painted nothing");
            doc.Dispose();
        }
    }
}
