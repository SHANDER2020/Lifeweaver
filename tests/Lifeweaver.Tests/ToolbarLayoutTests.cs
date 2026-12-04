using System.Drawing;
using Lifeweaver.Core;

namespace Lifeweaver.Tests;

public class ToolbarLayoutTests
{
    [Fact] public void Place_BelowCentered() => Assert.Equal(new Point(150, 215), ToolbarLayout.Place(new(100, 100, 200, 100), new(100, 40), new(0, 0, 1920, 1080), 15));

    [Fact] public void Place_FlipsAboveWhenNoRoomBelow() => Assert.Equal(new Point(150, 945), ToolbarLayout.Place(new(100, 1000, 200, 70), new(100, 40), new(0, 0, 1920, 1080), 15));

    [Fact] public void Place_ClampsHorizontallyToMonitor() => Assert.Equal(1920 - 300, ToolbarLayout.Place(new(1880, 100, 40, 40), new(300, 40), new(0, 0, 1920, 1080), 15).X);

    [Fact]
    public void Place_InsideSelectionWhenFullscreen()
    {
        var p = ToolbarLayout.Place(new(0, 0, 1920, 1080), new(300, 40), new(0, 0, 1920, 1080), 15);
        Assert.InRange(p.Y, 0, 1080 - 40);
    }

    [Fact]
    public void Place_SecondMonitorNegativeOrigin()
    {
        var m = new Rectangle(-1920, 0, 1920, 1080);
        var p = ToolbarLayout.Place(new(-1900, 1050, 20, 20), new(300, 40), m, 15);
        Assert.InRange(p.X, -1920, -300);
        Assert.InRange(p.Y, 0, 1040);
    }
}
