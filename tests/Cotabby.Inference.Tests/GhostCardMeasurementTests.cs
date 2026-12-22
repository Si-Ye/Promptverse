using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Cotabby.Core.Focus;
using Cotabby.Core.Overlay;
using Cotabby.App.Overlay;
using Cotabby.Win32.Focus;

namespace Cotabby.Inference.Tests;

public sealed class GhostCardMeasurementTests
{
    [Theory]
    [InlineData(0x171717, 0xffffff, false)]
    [InlineData(0xf5f5f5, 0x202020, true)]
    [InlineData(0, 0, null)]
    [InlineData(0, -1, null)]
    [InlineData(0x808080, 0x858585, null)]
    [InlineData(null, 0xffffff, null)]
    public void OnlyContrastingEditorColorsOverrideTheSystem(int? text, int? background, bool? dark) =>
        Assert.Equal(dark, UiaFocusTracker.DarkBackground(text, background));

    [Theory]
    [InlineData(1)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    [InlineData(2)]
    public void TallerHintMustNotPushTextBelowTheInsertionLine(double scale)
    {
        var caret = new ScreenRect(-120, -145, 1, 17);
        double top = GhostOverlayWindow.InlineTop(caret, scale, 18 / scale, 3 / scale, 0);
        double plain = GhostOverlayWindow.InlineTop(caret, scale, 18 / scale, 0, 0);
        Assert.Equal(-148, top);
        Assert.Equal(plain, top + 3);
        Assert.Equal(top + 2, GhostOverlayWindow.InlineTop(caret, scale, 18 / scale, 3 / scale, 2));
    }

    [Fact]
    public void NotepadWithNoSystemCaretNeedsCorroboratingLineAndFontMetrics()
    {
        var caret = new ScreenRect(292, 296, 1, 44);
        var note = new FocusedField
        {
            ProcessName = "Notepad", ClassName = "RichEditD2DPT", ProcessId = 1,
            NativeWindowHandle = 103, ForegroundWindowHandle = 101, KeyboardFocusHandle = 103,
            Text = "你好", CaretOffset = 2, IsSingleLine = false, IsSecure = false,
            CaretRect = caret, FieldRect = new(236, 296, 1505, 980),
            CaretLineRect = new(256, 296, 36, 44), HostFontSizePt = 11,
        };
        Assert.Equal(new ScreenRect(292, 316, 1, 24), GhostOverlayWindow.PaddedFirstLine(note, caret, 24.2));
        Assert.Equal(caret, GhostOverlayWindow.PaddedFirstLine(note, caret, 42));
        Assert.Equal(caret, GhostOverlayWindow.PaddedFirstLine(note, caret, double.NaN));
        Assert.Equal(new ScreenRect(292, 316, 1, 24), GhostOverlayWindow.PaddedFirstLine(note with { ProcessName = "other" }, caret, 24));
        foreach (var changed in new[] { note with { KeyboardFocusHandle = 203 }, note with { HostFontSizePt = null },
                     note with { CaretSource = CaretGeometrySource.Win32Editor }, note with { CaretLineRect = default },
                     note with { FieldRect = note.FieldRect with { Y = 250 } },
                     note with { CaretLineRect = note.CaretLineRect with { X = 284 } } })
            Assert.Equal(caret, GhostOverlayWindow.PaddedFirstLine(changed, caret, 24));
    }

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
