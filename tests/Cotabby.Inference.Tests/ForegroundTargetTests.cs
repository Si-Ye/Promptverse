using Cotabby.Win32.Insertion;
using Cotabby.Win32.Focus;
using Cotabby.Core.Focus;

namespace Cotabby.Inference.Tests;

public class ForegroundTargetTests
{
    [Theory]
    [InlineData(374, 316, 72, 28, true)]
    [InlineData(378, 316, 29, 24, true)]
    [InlineData(371, 329, 72, 32, true)]
    [InlineData(399, 333, 1, 1, true)]
    [InlineData(369, 316, 1, 24, true)]
    [InlineData(485, 316, 1, 24, false)]
    [InlineData(371, 340, 72, 10, false)]
    [InlineData(371, 313, 0, 30, false)]
    public void ObstructionsAreNotLimitedToTheRowCenter(int x, int y, int w, int h, bool blocked)
    {
        Assert.Equal(blocked, OverlayOcclusion.Intersects(new(369, 316, 1, 24), new(371, 316, 114, 24), new(x, y, w, h)));
    }

    [Fact]
    public void PopupAndLastWrappedRowCanBeCoveredWhileTheCaretIsClear()
    {
        var caret = new ScreenRect(-900, 120, 1, 20);
        var rows = new ScreenRect(-898, 120, 240, 60);
        Assert.False(OverlayOcclusion.Intersects(caret, rows, ScreenRect.Empty));
        Assert.True(OverlayOcclusion.Intersects(caret, rows, new(-659, 179, 4, 4)));
        Assert.True(OverlayOcclusion.Intersects(new(210, 180, 1, 22), new(196, 206, 110, 43), new(193, 205, 128, 48)));
    }

    private static bool Never() => throw new InvalidOperationException("The window check should not run.");

    [Fact]
    public void ForegroundProcessOfTheField_Passes()
    {
        Assert.True(ForegroundTarget.Accepts(42, 42, Never));
    }

    [Fact]
    public void AnotherProcessInFront_PassesOnlyWhenItsWindowHoldsTheField()
    {
        Assert.True(ForegroundTarget.Accepts(42, 7, () => true));
        Assert.False(ForegroundTarget.Accepts(42, 7, () => false));
    }

    [Theory]
    [InlineData(0, 7)]
    [InlineData(0, 0)]
    [InlineData(-1, 7)]
    [InlineData(7, 0)]
    public void MissingProcessNeverFallsBackToGeometry(int target, int foreground)
    {
        Assert.False(ForegroundTarget.Accepts(target, (uint)foreground, Never));
    }
}
