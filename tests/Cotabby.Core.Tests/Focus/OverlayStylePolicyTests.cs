using Cotabby.Core.Focus;
using Cotabby.Core.Overlay;
using Cotabby.Core.Tests.Suggestions;

namespace Cotabby.Core.Tests.Focus;

public sealed class OverlayStylePolicyTests
{
    private static FocusedField Field(string text, int caret, bool estimated = false) =>
        Fields.Text(text) with { CaretOffset = caret, CaretIsEstimated = estimated };

    [Fact]
    public void Correction_AlwaysUsesItsOwnCard() =>
        Assert.Equal(
            OverlayStyle.Correction,
            OverlayStylePolicy.StyleFor(SuggestionDisplayMode.Inline, Field("teh ", 4), isCorrection: true));

    [Theory]
    [InlineData("hello", 5, OverlayStyle.InlineWithFallback)]
    [InlineData("hello   ", 5, OverlayStyle.InlineWithFallback)]
    [InlineData("hello\nworld", 5, OverlayStyle.InlineWithFallback)]
    [InlineData("hello world", 5, OverlayStyle.Popup)]
    public void Auto_UsesACardOnlyWhenTextFollowsTheCaretOnItsLine(string text, int caret, OverlayStyle expected) =>
        Assert.Equal(expected, OverlayStylePolicy.StyleFor(SuggestionDisplayMode.Auto, Field(text, caret), isCorrection: false));

    [Fact]
    public void Auto_UsesACardWhenTheCaretPositionIsAGuess() =>
        Assert.Equal(
            OverlayStyle.Popup,
            OverlayStylePolicy.StyleFor(SuggestionDisplayMode.Auto, Field("hello", 5, estimated: true), isCorrection: false));

    [Fact]
    public void PopupUsesACardEvenWhenTheCaretIsEstimated() =>
        Assert.Equal(OverlayStyle.Popup,
            OverlayStylePolicy.StyleFor(SuggestionDisplayMode.Popup, Field("hello", 5, estimated: true), isCorrection: false));

    [Theory]
    [InlineData("hello world", false)]
    [InlineData("hello", true)]
    public void InlineSkipsAnUnsafePosition(string text, bool estimated) =>
        Assert.Null(OverlayStylePolicy.StyleFor(SuggestionDisplayMode.Inline, Field(text, 5, estimated), isCorrection: false));
}
