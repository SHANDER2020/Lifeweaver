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
    public void Render_CornersAreTransparent_TileBetweenRoots()
    {
        using var bmp = LogoRenderer.Render(256);
        Assert.Equal(0, bmp.GetPixel(0, 0).A);
        Assert.Equal(0, bmp.GetPixel(255, 0).A);
        Assert.Equal(0, bmp.GetPixel(255, 255).A);
        AssertColor(Tile, At(bmp, 32, 58));  // below the trunk
        AssertColor(Tile, At(bmp, 10, 40));  // left of the crown and roots
    }

    [Fact]
    public void Render_Large_DrawsCrownTrunkRootsAndBranches()
    {
        using var bmp = LogoRenderer.Render(256);
        AssertColor(Blue, At(bmp, 32, 13));   // centre-top of the crown
        AssertColor(Blue, At(bmp, 22, 28));   // left crown lobe
        AssertColor(Blue, At(bmp, 42, 28));   // right crown lobe
        AssertColor(White, At(bmp, 32, 48));  // trunk below the roots
        AssertColor(White, At(bmp, 16.5f, 50)); // end of the left root
        AssertColor(White, At(bmp, 47.5f, 50)); // end of the right root
        AssertColor(Tile, At(bmp, 32, 27));   // branch line cut into the crown
    }

    [Fact]
    public void Render_Small_UsesSimplifiedVariantWithoutBranches()
    {
        using var large = LogoRenderer.Render(64); // 1 px per unit, but full variant
        AssertColor(Tile, At(large, 32, 27));     // branch cut through the crown
        using var small = LogoRenderer.Render(24);
        AssertColor(Blue, At(small, 32, 27));     // simplified: solid crown, no branch lines
        AssertColor(White, At(small, 32, 48));    // thick trunk
        AssertColor(Tile, At(small, 10, 40));
    }

    [Fact]
    public void Render_16_KeepsCrownTrunkAndRootsDistinct()
    {
        using var bmp = LogoRenderer.Render(16);
        Assert.Equal(0, bmp.GetPixel(0, 0).A);
        AssertColor(Blue, At(bmp, 32, 16));
        AssertColor(White, At(bmp, 32, 48));
        AssertColor(Tile, At(bmp, 32, 60));
    }
}
