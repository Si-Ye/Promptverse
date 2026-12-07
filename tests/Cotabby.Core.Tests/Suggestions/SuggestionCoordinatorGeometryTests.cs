using Cotabby.Core.Focus;
using Cotabby.Core.Input;
using Cotabby.Core.Suggestions;

namespace Cotabby.Core.Tests.Suggestions;

public sealed class SuggestionCoordinatorGeometryTests : CoordinatorHarness
{
    private async Task<string> OfferAndAcceptPart(double scale, bool chinese)
    {
        var field = Fields.Text("") with
        {
            FieldRect = new(43 * scale, 163 * scale, 426 * scale, 33 * scale),
            CaretRect = new(169 * scale, 167 * scale, scale, 23 * scale),
        };
        Focus.Focus(field);
        // Core's default script-run breaker differs from the app's ICU word breaker.
        // Limit the drawn prefix to one glyph to force a partial Han accept without global mutation.
        if (chinese) Overlay.SingleRowWidth = 10;
        Engine.Completion = _ => chinese ? "春风穿过竹林吹向远处山坡上的" : " world again";
        Type(chinese ? "今天天气很好" : "hello");
        await Shown(chinese ? "春风穿过竹林吹向远处山坡上的" : " world again");
        Assert.True(Hook.Press(Keys.Tab()));
        string remaining = chinese ? "风穿过竹林吹向远处山坡上的" : " again";
        await Shown(remaining);
        await HoldEnded();
        Overlay.SingleRowWidth = null;
        return remaining;
    }

    [Theory]
    [InlineData(1.0, false)]
    [InlineData(1.0, true)]
    [InlineData(1.25, false)]
    [InlineData(1.25, true)]
    [InlineData(1.5, false)]
    [InlineData(1.5, true)]
    public async Task ScrollAfterPartialAccept_ReanchorsWithoutAKeyOrFocusEvent(double scale, bool chinese)
    {
        string remaining = await OfferAndAcceptPart(scale, chinese);
        var before = Focus.Current!;
        var moved = before with
        {
            FieldRect = before.FieldRect with { Y = before.FieldRect.Y + 30 * scale },
            CaretRect = before.CaretRect with { Y = before.CaretRect.Y + 30 * scale },
        };
        Focus.Replace(moved);
        await Eventually(() => Overlay.Anchor == moved.CaretRect, "scrolling moves the remaining suggestion to the fresh physical caret");
        Assert.Equal(remaining, Overlay.Text);
    }

    [Theory]
    [InlineData(1.0, false)]
    [InlineData(1.0, true)]
    [InlineData(1.25, false)]
    [InlineData(1.25, true)]
    [InlineData(1.5, false)]
    [InlineData(1.5, true)]
    public async Task ScrollOut_HidesReturnsTabAndScrollBackTypingStartsANewOffer(double scale, bool chinese)
    {
        await OfferAndAcceptPart(scale, chinese);
        var visible = Focus.Current!;
        Focus.Replace(visible with
        {
            FieldRect = visible.FieldRect with { Y = visible.FieldRect.Y - 600 * scale },
            CaretRect = visible.CaretRect with { Y = visible.CaretRect.Y - 600 * scale },
            CaretIsEstimated = true,
            IsOffscreen = true,
        });
        await Shown("");
        Assert.False(Hook.Press(Keys.Tab()));
        Assert.Equal(visible.Text, Focus.Current!.Text);
        int requests = Engine.Requests.Count;
        Focus.Replace(visible);
        Type(chinese ? "新" : "x");
        await Eventually(() => Engine.Requests.Count > requests && Overlay.Text.Length > 0, "scrolling back and typing produces a fresh suggestion");
    }

    [Fact]
    public async Task AcceptBeforeNextGeometryPoll_ReturnsTabAheadOfFollowingKeysWithoutAnInsertion()
    {
        Type("hello");
        await Shown(" world again");
        Focus.Replace(Focus.Current! with { CaretIsEstimated = true });
        Hook.Press(Keys.Tab());
        Hook.Hit(Keys.Char('x'));
        await HoldEnded();
        Assert.Empty(Focus.Insertions);
        Assert.Equal("hello\tx", Focus.Current!.Text);
    }

    [Fact]
    public async Task AnOffscreenFlagWithOtherwiseUnchangedGeometryHidesTheOffer()
    {
        Type("hello");
        await Shown(" world again");
        Focus.Replace(Focus.Current! with { IsOffscreen = true });
        await Shown("");
        Assert.False(Hook.Press(Keys.Tab()));
    }

    [Fact]
    public async Task FailureToReadFreshDrawingGeometryHidesTheOffer()
    {
        Type("hello");
        await Shown(" world again");
        Focus.HostTextReadFailure = new InvalidOperationException("synthetic geometry provider stopped answering");
        await Shown("");
        Assert.False(Hook.Press(Keys.Tab()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AModelAnswerCannotAppearAfterTheFieldScrollsOut(bool stream)
    {
        Coordinator.Settings = SuggestionSettings.Default with { StreamWhileGenerating = stream, PredictAheadWhileTyping = false };
        Engine.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Type("hello");
        await Eventually(() => Engine.Parked > 0, "the model is waiting");
        Focus.Replace(Focus.Current! with { IsOffscreen = true });
        Engine.Hold.TrySetResult();
        await StaysHidden();
        Assert.False(Hook.Press(Keys.Tab()));
        Assert.Empty(Focus.Insertions);
    }

    [Fact]
    public async Task StreamGrowthUsesFreshGeometryAndStopsWhenTheVisibleAnchorIsLost()
    {
        Coordinator.Settings = SuggestionSettings.Default with { StreamWhileGenerating = true, PredictAheadWhileTyping = false };
        Engine.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Engine.Completion = _ => " world again";
        Type("hello");
        await Eventually(() => Overlay.Text.TrimEnd() == " world", "the first partial shows");
        var live = Focus.Current! with { CaretRect = new(35, 40, 1, 20) };
        Focus.Replace(live);
        Engine.Partial!(" world again today");
        await Eventually(() => Overlay.Anchor == live.CaretRect && Overlay.Text.Contains("again"), "a growing partial follows the new visible caret");
        Focus.Replace(live with { IsOffscreen = true });
        Engine.Partial!(" world again today and tomorrow");
        await Shown("");
        Assert.False(Hook.Press(Keys.Tab()));
    }

    [Fact]
    public async Task AFieldReadWhileOffscreenIsNotCachedClosedAfterScrollingBack()
    {
        Focus.Replace(Fields.Text("hello") with { IsOffscreen = true });
        Type("x");
        await Settled();
        Assert.Empty(Engine.Requests);
        Focus.Replace(Focus.Current! with { IsOffscreen = false });
        Type("y");
        await Shown(" world again");
        Assert.Equal("helloxy", Engine.Requests.Last().Prefix);
    }
}
