using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace Lifeweaver.Core;

/// <summary>The ordered list of annotations on one capture, with undo and final composition.
/// Owns its annotations: undone ones and, on <see cref="Dispose"/>, all of them are disposed.</summary>
public sealed class AnnotationDocument : IDisposable
{
    private readonly List<Annotation> _items = [];

    public IReadOnlyList<Annotation> Items => _items;

    public void Add(Annotation a) => _items.Add(a);

    public bool Undo()
    {
        if (_items.Count == 0) return false;
        var last = _items[^1];
        _items.RemoveAt(_items.Count - 1);
        (last as IDisposable)?.Dispose();
        return true;
    }

    public void Dispose()
    {
        foreach (var a in _items) (a as IDisposable)?.Dispose();
        _items.Clear();
    }

    public int NextNumber() => _items.Count(a => a is NumberAnnotation) + 1;

    /// <summary>Draws every annotation in virtual-relative coordinates (apply any transform beforehand).</summary>
    public void DrawAll(Graphics g, Bitmap source)
    {
        var state = g.Save();
        try
        {
            ApplyQuality(g);
            foreach (var a in _items) a.Draw(g, source);
        }
        finally { g.Restore(state); }
    }

    /// <summary>The rendering settings every annotation is drawn with; live previews use them too so they match the result.</summary>
    public static void ApplyQuality(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.CompositingQuality = CompositingQuality.HighQuality;
    }

    /// <summary>Crops <paramref name="source"/> to <paramref name="sel"/> (virtual-relative) and burns in all annotations.</summary>
    public Bitmap Compose(Bitmap source, Rectangle sel)
    {
        var result = new Bitmap(sel.Width, sel.Height, PixelFormat.Format32bppArgb);
        try
        {
            using var g = Graphics.FromImage(result);
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(source, new Rectangle(0, 0, sel.Width, sel.Height), sel, GraphicsUnit.Pixel);

            g.CompositingMode = CompositingMode.SourceOver;
            g.PixelOffsetMode = PixelOffsetMode.Default;
            g.TranslateTransform(-sel.X, -sel.Y);
            DrawAll(g, source);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }
}
