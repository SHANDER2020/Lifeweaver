using System.ComponentModel;
using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Lifeweaver.Native;

public static class ScreenCapture
{
    /// <summary>
    /// Captures the whole virtual screen (all monitors) as an opaque 32bpp PArgb bitmap.
    /// <paramref name="virtualBounds"/> is the virtual screen in desktop coordinates (origin may be negative);
    /// bitmap pixel (0,0) corresponds to its top-left.
    /// </summary>
    /// <remarks>
    /// BitBlt goes into a plain GDI bitmap and the pixels are read with GetDIBits straight into the locked
    /// PArgb buffer, then alpha is forced to 0xFF. (Blitting into Graphics.GetHdc() of an alpha bitmap
    /// leaves transparent holes: GDI+ treats some screen colours as "not drawn" when restoring alpha.)
    /// </remarks>
    public static Bitmap CaptureVirtualScreen(out Rectangle virtualBounds)
    {
        virtualBounds = VirtualScreenBounds();
        return Capture(virtualBounds);
    }

    /// <summary>The virtual screen (all monitors) in desktop coordinates; the origin may be negative.</summary>
    public static Rectangle VirtualScreenBounds() => new(
        Win32.GetSystemMetrics(Win32.SM_XVIRTUALSCREEN),
        Win32.GetSystemMetrics(Win32.SM_YVIRTUALSCREEN),
        Win32.GetSystemMetrics(Win32.SM_CXVIRTUALSCREEN),
        Win32.GetSystemMetrics(Win32.SM_CYVIRTUALSCREEN));

    /// <summary>Captures <paramref name="bounds"/> (desktop coordinates) the same way as <see cref="CaptureVirtualScreen"/>.</summary>
    public static Bitmap Capture(Rectangle bounds)
    {
        int w = bounds.Width, h = bounds.Height;

        var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        IntPtr screenDc = IntPtr.Zero, memDc = IntPtr.Zero, hbm = IntPtr.Zero;
        try
        {
            screenDc = Win32.GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) throw new Win32Exception("GetDC failed");
            memDc = Win32.CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateCompatibleDC failed");
            hbm = Win32.CreateCompatibleBitmap(screenDc, w, h);
            if (hbm == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateCompatibleBitmap failed");

            IntPtr old = Win32.SelectObject(memDc, hbm);
            bool ok = Win32.BitBlt(memDc, 0, 0, w, h, screenDc, bounds.X, bounds.Y, Win32.SRCCOPY | Win32.CAPTUREBLT);
            int bltError = Marshal.GetLastWin32Error();
            Win32.SelectObject(memDc, old); // GetDIBits requires the bitmap not to be selected into a DC
            if (!ok) throw new Win32Exception(bltError, "BitBlt failed");

            var info = new Win32.BITMAPINFO
            {
                bmiHeader = new Win32.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<Win32.BITMAPINFOHEADER>(),
                    biWidth = w,
                    biHeight = -h, // top-down, matching the GDI+ buffer layout
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = Win32.BI_RGB,
                },
            };

            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                // 32bpp rows are always 4-byte aligned, so the DIB stride (w*4) equals data.Stride.
                if (Win32.GetDIBits(memDc, hbm, 0, (uint)h, data.Scan0, ref info, Win32.DIB_RGB_COLORS) != h)
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "GetDIBits failed");
                ForceOpaque(data.Scan0, w * h);
            }
            finally { bmp.UnlockBits(data); }
            return bmp;
        }
        catch
        {
            bmp.Dispose();
            throw;
        }
        finally
        {
            if (hbm != IntPtr.Zero) Win32.DeleteObject(hbm);
            if (memDc != IntPtr.Zero) Win32.DeleteDC(memDc);
            if (screenDc != IntPtr.Zero) Win32.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private static unsafe void ForceOpaque(IntPtr pixels, int count)
    {
        var span = new Span<uint>((void*)pixels, count);
        var vectors = MemoryMarshal.Cast<uint, Vector<uint>>(span);
        var alpha = new Vector<uint>(0xFF000000);
        for (int i = 0; i < vectors.Length; i++) vectors[i] |= alpha;
        for (int i = vectors.Length * Vector<uint>.Count; i < span.Length; i++) span[i] |= 0xFF000000;
    }
}
