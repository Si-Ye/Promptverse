using Cotabby.Core.Overlay.Font;
using K = Cotabby.Core.Overlay.Font.HostZoomLadder.Kind;

namespace Cotabby.Core.Tests.Overlay.Font;

/// <summary>Each case is a size measured from a host's text against the size it reports.</summary>
public sealed class HostZoomLadderTests
{
    private static double? Snapped(double measured, double reported, K kind) =>
        HostZoomLadder.SnappedSize(measured, reported, kind);

    [Fact]
    public void AnElectronHalfLevelIsSnappedToExactly()
    {
        Assert.Equal(14 * 1.0954451150103321, Snapped(15.4, 14, K.Electron)!.Value, 4);
        Assert.Equal(15.336, Snapped(15.30, 14, K.Electron)!.Value, 3);
    }

    [Fact]
    public void AMeasurementNearTheReportedSizeIsTheReportedSize()
    {
        Assert.Equal(16, Snapped(16.096, 16, K.Electron));
        Assert.Equal(16, Snapped(15.992, 16, K.Electron));
        Assert.Equal(15, Snapped(14.91, 15, K.ChromeBrowser));
    }

    [Fact]
    public void ChromeZoomsThroughItsPresets()
    {
        Assert.Equal(15.4, Snapped(15.37, 14, K.ChromeBrowser)!.Value, 4);
        Assert.Equal(17.5, Snapped(17.4, 14, K.ChromeBrowser)!.Value, 4);
    }

    [Fact]
    public void AMeasurementBetweenStepsKeepsItsOwnSize()
    {
        Assert.Null(Snapped(15.0, 14, K.Electron));
        Assert.Null(Snapped(24, 16, K.Electron));
        Assert.Equal(24, Snapped(24, 16, K.ChromeBrowser));
        Assert.Null(Snapped(20.8, 16, K.Electron));
    }

    [Fact]
    public void DegenerateInputsSnapNothing()
    {
        Assert.Null(Snapped(0, 14, K.Electron));
        Assert.Null(Snapped(15, 0, K.ChromeBrowser));
        Assert.Null(Snapped(double.PositiveInfinity, 14, K.Electron));
        Assert.Null(Snapped(double.NaN, 14, K.Electron));
    }

    [Theory]
    [InlineData(1.25)]
    [InlineData(1.75)]
    [InlineData(1.2)]
    [InlineData(1.44)]
    public void MeasuredWebScaleRecognizesEitherFamilyWithoutNamingTheApp(double ratio) =>
        Assert.Equal(14 * ratio, Snapped(14 * ratio, 14, K.Measured)!.Value, 5);

    [Theory]
    [InlineData(0)]
    [InlineData(1.065)]
    [InlineData(1.38)]
    public void AnUnknownMeasuredScaleIsNotForcedOntoAPreset(double ratio) =>
        Assert.Null(Snapped(14 * ratio, 14, K.Measured));
}
