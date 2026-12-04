// Usage, from the repo root: dotnet run --project tools/IconGen -- src/Lifeweaver/Resources/app.ico [preview.png]
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Lifeweaver.UI;

// Writes a multi-frame .ico from LogoRenderer (small frames as 32bpp DIBs, 256 as PNG) and optionally a
// preview PNG: the 256 px logo, the 16 and 32 px frames at 1:1, and both magnified (nearest neighbour).
if (args.Length < 1)
{
    Console.Error.WriteLine("usage: IconGen <icoPath> [<previewPngPath>]");
    return 1;
}

int[] sizes = [16, 20, 24, 32, 48, 256];
var frames = sizes.Select(size => (size, data: size >= 256 ? Png(size) : Dib(size))).ToList();

using (var ico = new BinaryWriter(File.Create(args[0])))
{
    ico.Write((ushort)0);            // reserved
    ico.Write((ushort)1);            // type: icon
    ico.Write((ushort)frames.Count);
    int offset = 6 + 16 * frames.Count;
    foreach (var (size, data) in frames)
    {
        ico.Write((byte)(size >= 256 ? 0 : size)); // 0 means 256
        ico.Write((byte)(size >= 256 ? 0 : size));
        ico.Write((byte)0);           // palette colours
        ico.Write((byte)0);           // reserved
        ico.Write((ushort)1);         // planes
        ico.Write((ushort)32);        // bpp
        ico.Write(data.Length);
        ico.Write(offset);
        offset += data.Length;
    }
    foreach (var (_, data) in frames) ico.Write(data);
}
Console.WriteLine($"wrote {args[0]}");

if (args.Length > 1)
{
    using var preview = new Bitmap(256 + 16 + 32 + 128 + 128 + 6 * 16, 256 + 32, PixelFormat.Format32bppArgb);
    using (var g = Graphics.FromImage(preview))
    {
        g.Clear(Color.FromArgb(0x80, 0x80, 0x86)); // mid grey so the tile edge and corners are visible
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        using var big = LogoRenderer.Render(256);
        using var s16 = LogoRenderer.Render(16);
        using var s32 = LogoRenderer.Render(32);
        int x = 16, y = 16;
        g.DrawImage(big, x, y, 256, 256); x += 256 + 16;
        g.DrawImage(s16, x, y, 16, 16); g.DrawImage(s32, x, y + 32, 32, 32); x += 32 + 16;
        g.DrawImage(s16, new Rectangle(x, y, 128, 128)); x += 128 + 16;
        g.DrawImage(s32, new Rectangle(x, y, 128, 128));
    }
    preview.Save(args[1], ImageFormat.Png);
    Console.WriteLine($"wrote {args[1]}");
}
return 0;

static byte[] Png(int size)
{
    using var bmp = LogoRenderer.Render(size);
    using var ms = new MemoryStream();
    bmp.Save(ms, ImageFormat.Png);
    return ms.ToArray();
}

/// <summary>BITMAPINFOHEADER (double height), bottom-up straight-alpha BGRA pixels, then an all-zero AND mask.</summary>
static byte[] Dib(int size)
{
    using var bmp = LogoRenderer.Render(size);
    var data = bmp.LockBits(new Rectangle(0, 0, size, size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
    var pixels = new byte[size * size * 4];
    try
    {
        for (int row = 0; row < size; row++)
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + row * data.Stride, pixels, (size - 1 - row) * size * 4, size * 4);
    }
    finally { bmp.UnlockBits(data); }

    int maskStride = (size + 31) / 32 * 4;
    using var ms = new MemoryStream();
    using var w = new BinaryWriter(ms);
    w.Write(40);            // biSize
    w.Write(size);          // biWidth
    w.Write(size * 2);      // biHeight: XOR image + AND mask
    w.Write((ushort)1);     // biPlanes
    w.Write((ushort)32);    // biBitCount
    w.Write(0);             // BI_RGB
    w.Write(pixels.Length + maskStride * size);
    w.Write(0); w.Write(0); w.Write(0); w.Write(0);
    w.Write(pixels);
    w.Write(new byte[maskStride * size]); // alpha channel governs transparency
    w.Flush();
    return ms.ToArray();
}
