using Cotabby.Core.Focus;
using Cotabby.Core.Overlay;

namespace Cotabby.Core.Tests.Overlay;

public sealed class GhostCardBoundsTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    public void OversizedCardsAreSuppressedInsteadOfClaimingHiddenTextIsVisible(double scale)
    {
        var area = new ScreenRect(0, 0, 1280, 720);
        Assert.Null(GhostCardPlacement.Confined(new(1200, 700, 1555.1067 * scale, 40 * scale), area, 680));
        Assert.Null(GhostCardPlacement.Confined(new(20, 20, 200, 721), area, 20));
    }

    [Fact]
    public void ACardThatFitsIsConfinedOnBothAxesAtTheScreenEdges()
    {
        var area = new ScreenRect(-1280, 100, 1280, 720);
        Assert.Equal(new ScreenRect(-302, 658, 300, 40),
            GhostCardPlacement.Confined(new(-30, 810, 300, 40), area, 700));
        Assert.Equal(new ScreenRect(-1278, 102, 300, 40),
            GhostCardPlacement.Confined(new(-1400, 90, 300, 40), area, 100));
    }
}
