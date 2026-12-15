using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Cotabby.Core.Focus;
using Cotabby.Core.Overlay;

namespace Cotabby.Inference.Tests;

public sealed class GhostCardMeasurementTests
{
    [Theory]
    [InlineData(1, 14)]
    [InlineData(1.25, 14)]
    [InlineData(1.5, 14)]
    [InlineData(1.5, 24)]
    public void ActualWpfCardMeasurementCannotEscapeTheWorkArea(double scale, double fontSize)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                string[] samples = [
                    "Measure internationalization compatibility across accessibility implementations using deterministic application configuration management recommendations before distribution engineering documentation reaches independent verification environments",
                    string.Concat(Enumerable.Repeat("春风穿过竹林吹向远处山坡", 20)),
                ];
                foreach (string text in samples)
                {
                    var label = new TextBlock { Text = text, FontFamily = new FontFamily("Segoe UI"), FontSize = fontSize };
                    var card = new Border { Padding = new Thickness(10, 6, 10, 6), BorderThickness = new Thickness(1), Child = label };
                    card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    Assert.True(card.DesiredSize.Width * scale > 1280);
                    Assert.Null(GhostCardPlacement.Confined(new(1200, 700, card.DesiredSize.Width * scale,
                        card.DesiredSize.Height * scale), new ScreenRect(0, 0, 1280, 720), 680));
                }
                foreach (var lineBreak in new[] { "\r", "\n", "\r\n" })
                {
                    string prefix = "春风  吹过" + lineBreak + "  明天见";
                    var label = new TextBlock { Text = "春风  吹过", FontSize = fontSize };
                    var size = new Size(double.PositiveInfinity, double.PositiveInfinity);
                    label.Measure(size);
                    double height = label.DesiredSize.Height;
                    label.Text = GhostCardPlacement.CardText(prefix + lineBreak + "  ");
                    label.Measure(size);
                    Assert.Equal(prefix, label.Text);
                    Assert.True(label.DesiredSize.Height * scale > height * scale * 1.5);
                }
            }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }
}
