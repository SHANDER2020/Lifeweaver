using System.Drawing;
using Lifeweaver.Core;

namespace Lifeweaver.Tests;

public class SelectionMathTests
{
    [Fact] public void Normalize_OrdersCorners() => Assert.Equal(new Rectangle(10, 20, 30, 40), SelectionMath.Normalize(new(40, 60), new(10, 20)));

    [Fact]
    public void Normalize_ZeroSize_IsEmpty()
    {
        Assert.True(SelectionMath.Normalize(new(5, 5), new(5, 5)).IsEmpty);
        Assert.True(SelectionMath.Normalize(new(5, 5), new(6, 90)).IsEmpty);
    }

    [Fact] public void HitTest_CornerBeatsEdge() => Assert.Equal(Handle.SE, SelectionMath.HitTest(new(100, 100, 200, 100), new(300, 200), 6));

    [Fact]
    public void HitTest_InsideIsMove_OutsideIsNone()
    {
        var r = new Rectangle(100, 100, 200, 100);
        Assert.Equal(Handle.Move, SelectionMath.HitTest(r, new(200, 150), 6));
        Assert.Equal(Handle.None, SelectionMath.HitTest(r, new(10, 10), 6));
    }

    [Fact] public void Resize_PastOppositeEdge_Flips() => Assert.Equal(new Rectangle(50, 100, 50, 100), SelectionMath.Resize(new(100, 100, 200, 100), Handle.E, new(-250, 0), new(0, 0, 1000, 1000)));

    [Fact] public void Move_ClampsToBounds() => Assert.Equal(new Rectangle(800, 0, 200, 100), SelectionMath.Move(new(100, 100, 200, 100), new(5000, -500), new(0, 0, 1000, 1000)));
}
