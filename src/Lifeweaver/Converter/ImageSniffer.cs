using System.Buffers.Binary;
using System.Text;
using ImageMagick;

namespace Lifeweaver.Converter;

/// <summary>
/// Names a file's format from its first bytes, in managed code, before ImageMagick sees anything. Only the raster
/// formats the converter accepts are recognised; anything else (SVG, MVG, MSL, text, PDF, PostScript…) is null and
/// never reaches an ImageMagick coder, whatever its extension. ImageMagick is then told the format explicitly, so it
/// cannot pick a different coder from the content. TGA and WBMP have no signature: those come from the extension
/// (see <see cref="MagickConverter"/>).
/// </summary>
public static class ImageSniffer
{
    /// <summary>How many leading bytes <see cref="Sniff"/> looks at (more is ignored, less is fine).</summary>
    public const int HeaderLength = 64;

    static readonly string[] HeifBrands = ["heic", "heix", "hevc", "hevx", "heim", "heis", "hevm", "hevs"];
    static readonly string[] AvifBrands = ["avif", "avis"];

    public static MagickFormat? Sniff(ReadOnlySpan<byte> h)
    {
        if (h.Length < 2) return null;
        if (Starts(h, 0xFF, 0xD8, 0xFF)) return MagickFormat.Jpeg;
        if (Starts(h, 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A)) return MagickFormat.Png;
        if (Starts(h, 0x8A, (byte)'M', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A)) return MagickFormat.Mng;
        if (Starts(h, 0x8B, (byte)'J', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A)) return MagickFormat.Jng;
        if (Ascii(h, 0, "GIF87a") || Ascii(h, 0, "GIF89a")) return MagickFormat.Gif;
        if (Ascii(h, 0, "RIFF") && Ascii(h, 8, "WEBP")) return MagickFormat.WebP;
        if (Ascii(h, 4, "ftyp")) return IsoBrand(h);
        if (Starts(h, 0, 0, 0, 0x0C, (byte)'J', (byte)'X', (byte)'L', (byte)' ', 0x0D, 0x0A, 0x87, 0x0A) || Starts(h, 0xFF, 0x0A)) return MagickFormat.Jxl;
        if (Starts(h, 0, 0, 0, 0x0C, (byte)'j', (byte)'P', (byte)' ', (byte)' ', 0x0D, 0x0A, 0x87, 0x0A)) return MagickFormat.Jp2;
        if (Starts(h, 0xFF, 0x4F, 0xFF, 0x51)) return MagickFormat.J2k;

        // TIFF and the camera raw files built on it or on their own signatures.
        if (Ascii(h, 0, "IIRO") || Ascii(h, 0, "IIRS")) return MagickFormat.Orf;
        if (Starts(h, (byte)'I', (byte)'I', (byte)'U', 0)) return MagickFormat.Rw2;
        if (Starts(h, (byte)'I', (byte)'I', (byte)'*', 0) || Starts(h, (byte)'M', (byte)'M', 0, (byte)'*')) return MagickFormat.Tiff;
        if (Starts(h, (byte)'I', (byte)'I', (byte)'+', 0) || Starts(h, (byte)'M', (byte)'M', 0, (byte)'+')) return MagickFormat.Tiff;
        if (Ascii(h, 0, "FUJIFILMCCD-RAW")) return MagickFormat.Raf;
        if (Starts(h, 0, (byte)'M', (byte)'R', (byte)'M')) return MagickFormat.Mrw;
        if (Ascii(h, 6, "HEAPCCDR")) return MagickFormat.Crw;

        if (Ascii(h, 0, "BM")) return h.Length >= 14 ? MagickFormat.Bmp : null;
        if (h.Length >= 6 && h[0] == 0 && h[1] == 0 && (h[2] == 1 || h[2] == 2) && h[3] == 0 && (h[4] | h[5]) != 0)
            return h[2] == 1 ? MagickFormat.Ico : MagickFormat.Cur;
        if (Ascii(h, 0, "8BPS") && h.Length >= 6 && h[4] == 0 && (h[5] == 1 || h[5] == 2)) return h[5] == 1 ? MagickFormat.Psd : MagickFormat.Psb;
        if (Ascii(h, 0, "DDS ")) return MagickFormat.Dds;
        if (Ascii(h, 0, "#?RADIANCE") || Ascii(h, 0, "#?RGBE")) return MagickFormat.Hdr;
        if (Starts(h, 0x76, 0x2F, 0x31, 0x01)) return MagickFormat.Exr;
        if (Ascii(h, 0, "qoif")) return MagickFormat.Qoi;
        if (h.Length >= 3 && h[0] == 'P' && h[1] >= '1' && h[1] <= '7' && IsSpace(h[2])) return h[1] == '7' ? MagickFormat.Pam : MagickFormat.Pnm;
        if (Starts(h, 0x01, 0xDA) && h.Length >= 4 && h[2] <= 1) return MagickFormat.Sgi;
        if (h.Length >= 4 && h[0] == 0x0A && h[1] is 0 or 2 or 3 or 4 or 5 && h[2] == 1 && h[3] is 1 or 2 or 4 or 8) return MagickFormat.Pcx;
        return null;
    }

    /// <summary>An ISO base media file (HEIF, AVIF, Canon CR3): the format its brands name, if one of ours.</summary>
    static MagickFormat? IsoBrand(ReadOnlySpan<byte> h)
    {
        if (h.Length < 12) return null;
        string major = Encoding.ASCII.GetString(h.Slice(8, 4));
        if (AvifBrands.Contains(major)) return MagickFormat.Avif;
        if (HeifBrands.Contains(major)) return MagickFormat.Heic;
        if (major == "crx ") return MagickFormat.Cr3;
        if (major is not ("mif1" or "msf1")) return null;

        // A generic HEIF major brand: the compatible brands say whether the picture is HEVC or AV1.
        int boxSize = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(h), (uint)h.Length);
        bool heif = false;
        for (int at = 16; at + 4 <= boxSize; at += 4)
        {
            string brand = Encoding.ASCII.GetString(h.Slice(at, 4));
            if (AvifBrands.Contains(brand)) return MagickFormat.Avif;
            heif |= HeifBrands.Contains(brand);
        }
        return heif ? MagickFormat.Heic : MagickFormat.Heif;
    }

    static bool Starts(ReadOnlySpan<byte> h, params ReadOnlySpan<byte> prefix) => h.StartsWith(prefix);

    static bool Ascii(ReadOnlySpan<byte> h, int at, string text)
    {
        if (h.Length < at + text.Length) return false;
        for (int i = 0; i < text.Length; i++)
            if (h[at + i] != text[i]) return false;
        return true;
    }

    static bool IsSpace(byte b) => b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';
}
