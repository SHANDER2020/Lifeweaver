using Lifeweaver.UI;

namespace Lifeweaver.Tests;

public class LogoRendererTests
{
    static readonly Color Tile = Color.FromArgb(0x17, 0x17, 0x1A);
    static readonly Color Blue = Color.FromArgb(0x4D, 0xA3, 0xFF);
    static readonly Color White = Color.FromArgb(0xF2, 0xF2, 0xF2);

    /// <summary>Pixel at SVG unit coordinates (x, y) of a logo rendered at <paramref name="size"/>.</summary>
    static Color At(Bitmap bmp, float x, float y) => bmp.GetPixel((int)(x * bmp.Width / 64f), (int)(y * bmp.Height / 64f));

    static void AssertColor(Color expected, Color actual) =>
        Assert.True(expected.ToArgb() == actual.ToArgb(), $"expected {expected}, got {actual}");

    [Theory]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(256)]
    public void Render_IsSquareOfRequestedSize(int size)
    {
        using var bmp = LogoRenderer.Render(size);
        Assert.Equal(new Size(size, size), bmp.Size);
    }

    [Fact]
    public void Render_CornersAreTransparent_CentreIsTile()
    {
        using var bmp = LogoRenderer.Render(256);
        Assert.Equal(0, bmp.GetPixel(0, 0).A);
        Assert.Equal(0, bmp.GetPixel(255, 255).A);
        AssertColor(Tile, At(bmp, 32, 32));
    }

    [Fact]
    public void Render_Large_WeavesBlueOverTopRightAndWhiteOverBottomLeft()
    {
        using var bmp = LogoRenderer.Render(256);
        AssertColor(Blue, At(bmp, 18, 32));   // blue vertical stroke
        AssertColor(White, At(bmp, 46, 32));  // white vertical stroke
        AssertColor(Blue, At(bmp, 46, 18));   // top-right crossing: blue on top
        AssertColor(White, At(bmp, 18, 46));  // bottom-left crossing: white on top
        AssertColor(Tile, At(bmp, 46, 22.5f)); // gap cut into the white strand beside the blue one
    }

    [Fact]
    public void Render_Small_UsesSimplifiedVariantWithBlueOnTop()
    {
        using var bmp = LogoRenderer.Render(64); // 1 px per unit, but full variant
        AssertColor(White, At(bmp, 18, 46));
        using var small = LogoRenderer.Render(24);
        AssertColor(Blue, At(small, 18, 46)); // simplified: blue drawn last, also at bottom-left
    }
}
