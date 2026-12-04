using Lifeweaver.App;

namespace Lifeweaver.Tests;

public class TrayAppTests
{
    [Theory]
    [InlineData(10_000L, null, true)]                                   // never shown
    [InlineData(10_000L, 9_000L, false)]                                // 1 s ago
    [InlineData(10_000L, 10_000L - TrayApp.ErrorToastIntervalMs, true)] // exactly the interval ago
    [InlineData(10_000L, 7_000L, true)]                                 // 3 s ago
    public void ErrorToast_AtMostOncePerInterval(long now, long? last, bool expected) =>
        Assert.Equal(expected, TrayApp.IsErrorToastDue(now, last));
}
