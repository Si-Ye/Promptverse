using Cotabby.Core.Focus;
using Cotabby.Core.Overlay;
using Cotabby.Core.Suggestions;

namespace Cotabby.Core.Tests.Focus;

public sealed class EditorCapabilityTests
{
    private static FocusedField Field => new()
    {
        ProcessId = 71, ProcessName = "Unlisted", FieldId = "element",
        Text = "hello ", CaretOffset = 6, IsSingleLine = true, IsSecure = false,
        ForegroundWindowHandle = 123, KeyboardFocusHandle = 125, NativeWindowHandle = 125,
        CaretRect = new(104, 15, 1, 20), CaretLineRect = new(16, 15, 88, 20),
        FieldRect = new(10, 10, 250, 33), CaretSource = CaretGeometrySource.UiaSelection,
        Capabilities = new(SelectionSource.AutomationRange),
    };

    [Theory]
    [InlineData("NewEditor")]
    [InlineData("Notepad")]
    [InlineData("chrome")]
    [InlineData("Code")]
    [InlineData("WINWORD")]
    [InlineData("")]
    public void EvidenceFollowsTheControlRatherThanItsExecutable(string name)
    {
        var f = Field with { ProcessName = name };
        Assert.False(f.HasBoundDocument);
        Assert.False(f.HasWebText);
        Assert.True((f with { ClassName = "RICHEDIT50W" }).HasBoundDocument);
        Assert.True((f with { Capabilities = new(SelectionSource.NativeEdit, NativeSelection: true) }).HasBoundDocument);
        Assert.False((f with { ClassName = "RichEditD2DPT", NativeWindowHandle = 0 }).HasBoundDocument);
        var web = f with { Capabilities = f.Capabilities with { WebText = true }, CaretOffset = 0, Label = "hello " };
        Assert.Equal("", FieldReads.WithoutEmptyWebHint(web, () => true).Text);
        Assert.Equal("hello ", FieldReads.WithoutEmptyWebHint(web, () => false).Text);
        Assert.True(web.HasWebText);
        Assert.False(f.IsSameField(web));
        Assert.False(f.IsSameField(f with { Capabilities = new(SelectionSource.NativeEdit) }));
    }

    [Fact]
    public void OverlappingHeightEvidenceOnlyAllowsACard()
    {
        var native = new ScreenRect(104, 15, 1, 15);
        var last = new ScreenRect(98, 15, 6, 20);
        var result = FieldReads.WithLineBand(Field, native, last);
        Assert.Equal(CaretGeometrySource.LineBand, result.CaretSource);
        Assert.Equal(OverlayStyle.Popup, OverlayStylePolicy.StyleFor(SuggestionDisplayMode.Auto, result, false));
        Assert.Null(OverlayStylePolicy.StyleFor(SuggestionDisplayMode.Inline, result, false));
        foreach (var invalid in new[] {
            FieldReads.WithLineBand(Field, native, default),
            FieldReads.WithLineBand(Field, native with { X = 115 }, last),
            FieldReads.WithLineBand(Field, native, last with { Y = 41 }),
            FieldReads.WithLineBand(Field with { FieldRect = new(18, 10, 250, 33) }, native, last) })
        {
            Assert.True(invalid.CaretIsEstimated);
            Assert.Null(OverlayStylePolicy.StyleFor(SuggestionDisplayMode.Auto, invalid, false));
        }
    }

    [Fact]
    public void ActiveProviderCompositionBlocksTheOfferAndAcceptance()
    {
        var composing = Field with { Capabilities = Field.Capabilities with { Composing = true } };
        Assert.NotNull(SuggestionAvailability.DisabledReason(new SuggestionSettings(), composing));
        Assert.Null(OverlayStylePolicy.StyleFor(SuggestionDisplayMode.Auto, composing, false));
        Assert.False(TypingPrediction.IsSameCaretPlace(Field, composing));
    }
}
