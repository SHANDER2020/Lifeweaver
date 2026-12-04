using System.Drawing;
using Lifeweaver.Core;
using Lifeweaver.Native;

namespace Lifeweaver.Tests;

public class AnnotationDocumentTests
{
    private static Bitmap Solid(int w, int h, Color c)
    {
        var bmp = new Bitmap(w, h);
        using var g = Graphics.FromImage(bmp);
        g.Clear(c);
        return bmp;
    }

    private static NumberAnnotation Num(int n) => new(Color.Red, 4, new Point(10, 10), n);

    [Fact]
    public void Undo_RemovesLast_AndFalseWhenEmpty()
    {
        var doc = new AnnotationDocument();
        Assert.False(doc.Undo());
        var a = new RectAnnotation(Color.Red, 2, new Rectangle(0, 0, 5, 5));
        var b = new ArrowAnnotation(Color.Red, 2, new Point(0, 0), new Point(9, 9));
        doc.Add(a);
        doc.Add(b);
        Assert.True(doc.Undo());
        Assert.Same(a, Assert.Single(doc.Items));
        Assert.True(doc.Undo());
        Assert.Empty(doc.Items);
        Assert.False(doc.Undo());
    }

    private sealed class DisposableProbe() : Annotation(Color.Red, 1), IDisposable
    {
        public bool Disposed { get; private set; }
        public override Rectangle Bounds => Rectangle.Empty;
        public override void Draw(Graphics g, Bitmap source) { }
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void Undo_DisposesTheRemovedAnnotation()
    {
        var doc = new AnnotationDocument();
        var kept = new DisposableProbe();
        var undone = new DisposableProbe();
        doc.Add(kept);
        doc.Add(undone);
        doc.Undo();
        Assert.True(undone.Disposed);
        Assert.False(kept.Disposed);
    }

    [Fact]
    public void Dispose_DisposesAllAnnotations()
    {
        var doc = new AnnotationDocument();
        var a = new DisposableProbe();
        var b = new DisposableProbe();
        doc.Add(a);
        doc.Add(new RectAnnotation(Color.Red, 2, new Rectangle(0, 0, 5, 5)));
        doc.Add(b);
        doc.Dispose();
        Assert.True(a.Disposed && b.Disposed);
        Assert.Empty(doc.Items);
    }

    [Fact]
    public void Blur_StillDrawsAfterDispose()
    {
        using var src = Solid(40, 40, Color.Blue);
        var blur = new BlurAnnotation(new Rectangle(0, 0, 24, 24));
        var doc = new AnnotationDocument();
        doc.Add(blur);
        using (doc.Compose(src, new Rectangle(0, 0, 40, 40))) { }
        blur.Dispose();
        using var again = doc.Compose(src, new Rectangle(0, 0, 40, 40));
        Assert.Equal(Color.Blue.ToArgb(), again.GetPixel(5, 5).ToArgb());
    }

    [Fact]
    public void NextNumber_FollowsUndo()
    {
        var doc = new AnnotationDocument();
        Assert.Equal(1, doc.NextNumber());
        doc.Add(Num(1));
        doc.Add(new RectAnnotation(Color.Red, 2, new Rectangle(0, 0, 5, 5)));
        doc.Add(Num(2));
        Assert.Equal(3, doc.NextNumber());
        doc.Undo();
        Assert.Equal(2, doc.NextNumber());
    }

    [Fact]
    public void Compose_SizeEqualsSelection()
    {
        using var src = Solid(400, 300, Color.White);
        using var result = new AnnotationDocument().Compose(src, new Rectangle(50, 60, 100, 80));
        Assert.Equal(new Size(100, 80), result.Size);
    }

    [Fact]
    public void Compose_UsesVirtualCoordinates()
    {
        using var src = Solid(400, 300, Color.White);
        src.SetPixel(250, 40, Color.Red);
        using var result = new AnnotationDocument().Compose(src, new Rectangle(200, 0, 100, 100));
        Assert.Equal(Color.Red.ToArgb(), result.GetPixel(50, 40).ToArgb());
        Assert.Equal(Color.White.ToArgb(), result.GetPixel(49, 40).ToArgb());
    }

    [Fact]
    public void Compose_DrawsAnnotationTranslated()
    {
        using var src = Solid(400, 300, Color.White);
        var doc = new AnnotationDocument();
        doc.Add(new RectAnnotation(Color.Blue, 2, new Rectangle(210, 10, 20, 20)));
        using var result = doc.Compose(src, new Rectangle(200, 0, 100, 100));
        Assert.Equal(Color.Blue.ToArgb(), result.GetPixel(10, 10).ToArgb());
        Assert.Equal(Color.White.ToArgb(), result.GetPixel(20, 20).ToArgb()); // interior untouched
        Assert.Equal(Color.White.ToArgb(), src.GetPixel(210, 10).ToArgb());   // source untouched
    }

    [Fact]
    public void Blur_ChangesPixelsOnlyInsideRect()
    {
        using var src = new Bitmap(60, 60);
        for (int y = 0; y < 60; y++)
            for (int x = 0; x < 60; x++)
                src.SetPixel(x, y, ((x / 5) + (y / 5)) % 2 == 0 ? Color.Black : Color.White);

        var doc = new AnnotationDocument();
        doc.Add(new BlurAnnotation(new Rectangle(0, 0, 24, 24)));
        using var result = doc.Compose(src, new Rectangle(0, 0, 60, 60));

        Assert.Equal(src.GetPixel(30, 30).ToArgb(), result.GetPixel(30, 30).ToArgb());
        for (int y = 24; y < 60; y++)
            for (int x = 0; x < 60; x++)
                Assert.Equal(src.GetPixel(x, y).ToArgb(), result.GetPixel(x, y).ToArgb());

        for (int by = 0; by < 24; by += 12)
            for (int bx = 0; bx < 24; bx += 12)
            {
                int expected = result.GetPixel(bx, by).ToArgb();
                for (int y = by; y < by + 12; y++)
                    for (int x = bx; x < bx + 12; x++)
                        Assert.Equal(expected, result.GetPixel(x, y).ToArgb());
            }
        // Pixelation actually changed something (a 12px block over 5px cells is not pure black/white).
        Assert.NotEqual(src.GetPixel(0, 0).ToArgb(), result.GetPixel(0, 0).ToArgb());
    }

    [Fact]
    public void CaptureVirtualScreen_MatchesVirtualScreenSize()
    {
        using var bmp = ScreenCapture.CaptureVirtualScreen(out var bounds);
        Assert.Equal(SystemInformation.VirtualScreen, bounds);
        Assert.Equal(bounds.Size, bmp.Size);
        Assert.Equal(System.Drawing.Imaging.PixelFormat.Format32bppPArgb, bmp.PixelFormat);

        // Every pixel must be opaque: GDI leaves alpha undefined, and holes would reach the saved PNG.
        var data = bmp.LockBits(new Rectangle(Point.Empty, bmp.Size), System.Drawing.Imaging.ImageLockMode.ReadOnly, bmp.PixelFormat);
        int[] px = new int[data.Stride / 4 * bmp.Height];
        System.Runtime.InteropServices.Marshal.Copy(data.Scan0, px, 0, px.Length);
        bmp.UnlockBits(data);
        int transparent = px.Count(p => (uint)p >> 24 != 0xFF);
        Assert.Equal(0, transparent);
    }
}
