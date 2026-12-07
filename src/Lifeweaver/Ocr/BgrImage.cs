using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Lifeweaver.Ocr;

/// <summary>
/// Packed 8-bit BGR image, row stride = 3 × <see cref="Width"/>: the channel order of <c>cv2.imread</c>, which the
/// PaddleOCR models were trained with. Plain managed memory, so recognition can run off the UI thread while the
/// overlay keeps (and may dispose) its bitmap.
/// </summary>
public sealed class BgrImage
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Data { get; }

    public BgrImage(int width, int height, byte[]? data = null)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "The image must not be empty.");
        if (data is not null && data.Length != width * height * 3) throw new ArgumentException("Wrong buffer size.", nameof(data));
        Width = width;
        Height = height;
        Data = data ?? new byte[width * height * 3];
    }

    /// <summary>Copies <paramref name="region"/> (default: all) of <paramref name="bitmap"/>; alpha is dropped.</summary>
    public static BgrImage FromBitmap(Bitmap bitmap, Rectangle? region = null)
    {
        var r = region ?? new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var image = new BgrImage(r.Width, r.Height);
        // GDI+ "24bppRgb" is B, G, R in memory.
        var data = bitmap.LockBits(r, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            for (int y = 0; y < r.Height; y++)
                Marshal.Copy(data.Scan0 + y * data.Stride, image.Data, y * r.Width * 3, r.Width * 3);
        }
        finally { bitmap.UnlockBits(data); }
        return image;
    }

    public BgrImage Crop(Rectangle r)
    {
        r = Rectangle.Intersect(r, new Rectangle(0, 0, Width, Height));
        if (r.Width <= 0 || r.Height <= 0) throw new ArgumentOutOfRangeException(nameof(r), "The crop is outside the image.");
        if (r.Width == Width && r.Height == Height) return this;
        var o = new BgrImage(r.Width, r.Height);
        for (int y = 0; y < r.Height; y++)
            Buffer.BlockCopy(Data, ((r.Y + y) * Width + r.X) * 3, o.Data, y * r.Width * 3, r.Width * 3);
        return o;
    }

    /// <summary>Resize to <paramref name="w"/> × <paramref name="h"/>, first halving with a 2×2 box filter while
    /// shrinking by 2× or more (plain bilinear would alias small text away).</summary>
    public BgrImage Shrink(int w, int h)
    {
        var src = this;
        while (src.Width >= w * 2 && src.Height >= h * 2 && src.Width > 1 && src.Height > 1) src = src.Half();
        return src.Resize(w, h);
    }

    BgrImage Half()
    {
        int nw = Width / 2, nh = Height / 2;
        var o = new BgrImage(nw, nh);
        int stride = Width * 3;
        for (int y = 0; y < nh; y++)
            for (int x = 0; x < nw; x++)
                for (int c = 0; c < 3; c++)
                {
                    int a = (2 * y * Width + 2 * x) * 3 + c, b = a + stride;
                    o.Data[(y * nw + x) * 3 + c] = (byte)((Data[a] + Data[a + 3] + Data[b] + Data[b + 3] + 2) >> 2);
                }
        return o;
    }

    /// <summary>Bilinear resize with half-pixel centres (matches <c>cv2.INTER_LINEAR</c>).</summary>
    public BgrImage Resize(int w, int h)
    {
        if (w == Width && h == Height) return this;
        var o = new BgrImage(w, h);
        float sx = (float)Width / w, sy = (float)Height / h;
        var xi = new int[w];
        var xf = new float[w];
        for (int x = 0; x < w; x++)
        {
            float fx = Math.Max(0, (x + 0.5f) * sx - 0.5f);
            int ix = (int)fx;
            if (ix >= Width - 1) { ix = Width - 1; fx = ix; }
            xi[x] = ix;
            xf[x] = fx - ix;
        }
        for (int y = 0; y < h; y++)
        {
            float fy = Math.Max(0, (y + 0.5f) * sy - 0.5f);
            int iy = (int)fy;
            if (iy >= Height - 1) { iy = Height - 1; fy = iy; }
            float wy = fy - iy;
            int r1 = iy * Width * 3, r2 = Math.Min(iy + 1, Height - 1) * Width * 3, ro = y * w * 3;
            for (int x = 0; x < w; x++)
            {
                int ix = xi[x], ix2 = Math.Min(ix + 1, Width - 1);
                float wx = xf[x];
                for (int c = 0; c < 3; c++)
                {
                    float a = Data[r1 + ix * 3 + c] * (1 - wx) + Data[r1 + ix2 * 3 + c] * wx;
                    float b = Data[r2 + ix * 3 + c] * (1 - wx) + Data[r2 + ix2 * 3 + c] * wx;
                    o.Data[ro + x * 3 + c] = (byte)(a * (1 - wy) + b * wy + 0.5f);
                }
            }
        }
        return o;
    }
}
