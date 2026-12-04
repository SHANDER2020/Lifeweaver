using Lifeweaver.Core;
using Lifeweaver.UI;

namespace Lifeweaver.Tests;

public class ThemeTests
{
    [Theory]
    [InlineData(8, 96, 8)]
    [InlineData(8, 144, 12)]
    [InlineData(14, 120, 18)] // 17.5 rounds away from zero
    [InlineData(6, 192, 12)]
    public void Scale_MultipliesByDpiOver96(int px, int dpi, int expected) =>
        Assert.Equal(expected, Theme.Scale(px, dpi));

    [Fact]
    public void EffectiveTolerance_LargeSelection_IsScaledTolerance() =>
        Assert.Equal(Theme.Scale(Theme.HandleTolerance, 144), Theme.EffectiveTolerance(new Rectangle(0, 0, 500, 300), 144));

    [Fact]
    public void EffectiveTolerance_SmallSelection_ShrinksToAThird() =>
        Assert.Equal(3, Theme.EffectiveTolerance(new Rectangle(0, 0, 9, 40), 96));

    [Fact]
    public void EffectiveTolerance_TinySelection_IsAtLeastOne() =>
        Assert.Equal(1, Theme.EffectiveTolerance(new Rectangle(0, 0, 2, 2), 96));

    [Fact]
    public void EffectiveTolerance_KeepsMoveEastAndSouthReachableOnSmallSelection()
    {
        var sel = new Rectangle(100, 100, 10, 10);
        int tol = Theme.EffectiveTolerance(sel, 192); // scaled tolerance alone (12) would swallow the whole rectangle

        Assert.Equal(Handle.Move, SelectionMath.HitTest(sel, new Point(105, 105), tol));
        Assert.Equal(Handle.E, SelectionMath.HitTest(sel, new Point(110, 105), tol));
        Assert.Equal(Handle.S, SelectionMath.HitTest(sel, new Point(105, 110), tol));
    }
}
