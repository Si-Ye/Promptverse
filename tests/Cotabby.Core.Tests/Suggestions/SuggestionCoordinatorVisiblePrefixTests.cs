using Cotabby.Core.Input;
using Cotabby.Core.Overlay;
using Cotabby.Core.Suggestions;

namespace Cotabby.Core.Tests.Suggestions;

public sealed class SuggestionCoordinatorVisiblePrefixTests : CoordinatorHarness
{
    [Theory]
    [InlineData(60, "Hello world\t")]
    [InlineData(120, "Hello world again")]
    public async Task FirstWordMayAdvanceDuringSecondPressWithoutExpandingItsOriginalLimit(int width, string expected)
    {
        Overlay.SingleRowWidth = width;
        Type("Hello");
        await Shown(" world again");
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Focus.InsertGate = gate;
        using var pause = HoldUiCallbacks();
        bool advanced = false;
        try
        {
            Assert.True(Hook.Hit(Keys.Tab()));
            Overlay.DuringPressCheck = () =>
            {
                Overlay.DuringPressCheck = null;
                pause.Dispose();
                advanced = SpinWait.SpinUntil(() => Focus.EditsInFlight == 1, TimeSpan.FromSeconds(2));
            };
            Assert.True(Hook.Hit(Keys.Tab(repeat: true)));
            Assert.True(advanced);
        }
        finally { gate.SetResult(); }
        await HoldEnded();
        await KeysHandled();
        Assert.Equal(expected, Focus.Current!.Text);
        Assert.Empty(UiFailures);
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(true, true, false, true)]
    [InlineData(false, false, true, false)]
    [InlineData(true, false, true, true)]
    public async Task HeldPressUsesOnlyTheOriginalVisibleRemainder(bool duringEdit, bool tab, bool clipped, bool popup)
    {
        if (popup) Coordinator.Settings = Coordinator.Settings with { DisplayMode = SuggestionDisplayMode.Popup };
        if (clipped) Overlay.SingleRowWidth = 60;
        Type("Hello");
        await Shown(" world again");
        Hook.HostKeys.Clear();
        var insert = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (duringEdit) Focus.InsertGate = insert;
        var pause = duringEdit ? null : HoldUiCallbacks();
        var second = tab ? Keys.Tab() : Backtick;
        try
        {
            Assert.True(Hook.Hit(Keys.Tab()));
            Hook.Hit(Keys.Tab() with { IsKeyDown = false });
            if (duringEdit) await Eventually(() => Focus.EditsInFlight == 1, "first insertion in flight");
            Overlay.IsObscured = !clipped;
            Assert.True(Hook.Hit(second));
            Hook.Hit(second with { IsKeyDown = false });
            Hook.Hit(Keys.Char('z'));
            Hook.Hit(Keys.Char('z') with { IsKeyDown = false });
            Overlay.IsObscured = false;
        }
        finally
        {
            pause?.Dispose();
            insert.SetResult();
        }
        await HoldEnded();
        await KeysHandled();
        bool accepted = clipped && duringEdit;
        Assert.Equal(accepted ? " world again" : " world", string.Concat(Focus.Insertions));
        int[] expected = accepted ? ['Z'] : [second.VirtualKey, 'Z'];
        Assert.Equal(expected, Hook.HostKeys.Where(k => k.IsKeyDown).Select(k => k.VirtualKey));
        Assert.Equal(expected, Hook.HostKeys.Where(k => !k.IsKeyDown).Select(k => k.VirtualKey));
        Assert.Empty(UiFailures);
    }

    [Fact]
    public async Task KeyDownIsCheckedBeforeTheHoldAndLaterTypingStaysInOrder()
    {
        Engine.Completion = request => request.Prefix == "hello" ? " tomorrow" : "";
        Type("hello");
        await Shown(" tomorrow");
        Hook.HostKeys.Clear();
        Hook.BeforeBeginHold = () => Overlay.IsObscured = false;
        using (HoldUiCallbacks())
        {
            Overlay.IsObscured = true;
            Assert.True(Hook.Hit(Keys.Tab()));
            Hook.Hit(Keys.Char('z'));
        }
        await HoldEnded();
        await KeysHandled();
        Assert.Empty(Focus.Insertions);
        Assert.Equal([KeyKind.Tab, KeyKind.Character], Hook.HostKeys.Where(k => k.IsKeyDown).Select(k => k.Kind));
        Assert.Equal("hello\tz", Focus.Current!.Text);
        Assert.Empty(UiFailures);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    public async Task ObstructionAtKeyDownCannotBeForgottenBeforeDispatch(bool tab, bool popup, bool clipped)
    {
        Coordinator.Settings = Coordinator.Settings with
        {
            DisplayMode = popup ? SuggestionDisplayMode.Popup : SuggestionDisplayMode.Auto,
        };
        if (clipped) Overlay.SingleRowWidth = 20;
        Engine.Completion = _ => "春天公园";
        Type("今天准备前往");
        await Shown("春天公园");
        var key = tab ? Keys.Tab() : Backtick;
        Hook.HostKeys.Clear();
        using (HoldUiCallbacks())
        {
            Overlay.IsObscured = true;
            Assert.True(Hook.Hit(key));
            Overlay.IsObscured = false;
        }
        await HoldEnded();
        await KeysHandled();
        Assert.Empty(Focus.Insertions);
        Assert.Equal(key.VirtualKey, Assert.Single(Hook.HostKeys, k => k.IsKeyDown).VirtualKey);
        Assert.Empty(Overlay.Text);
        Assert.Empty(UiFailures);
    }

    [Fact]
    public async Task ObstructionWithoutAnyFocusOrTextChangeWithdrawsTheOffer()
    {
        Engine.Completion = _ => " tomorrow";
        Type("hello");
        await Shown(" tomorrow");
        Overlay.IsObscured = true;
        await Eventually(() => Overlay.Text == "", "the unchanged caret is now covered");
        Assert.False(Hook.Hit(Keys.Tab()));
        Assert.Empty(Focus.Insertions);
    }

    [Fact]
    public async Task CoveringTheOfferBeforeDispatchReturnsTheKeyWithoutAccepting()
    {
        Engine.Completion = _ => " tomorrow";
        Type("hello");
        await Shown(" tomorrow");
        Hook.HostKeys.Clear();
        using (HoldUiCallbacks())
        {
            Assert.True(Hook.Hit(Keys.Tab()));
            Overlay.IsObscured = true;
        }
        await HoldEnded();
        await KeysHandled();
        Assert.Empty(Focus.Insertions);
        Assert.Equal([KeyKind.Tab], Hook.HostKeys.Where(e => e.IsKeyDown).Select(e => e.Kind));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AQueuedWiderLayoutCannotExpandAPress(bool stream, bool phrase)
    {
        const string text = "明天去公园散步。";
        Coordinator.Settings = Coordinator.Settings with
        {
            StreamWhileGenerating = stream, Granularity = AcceptanceGranularity.Phrase,
        };
        if (stream) Engine.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Engine.Completion = _ => text;
        Overlay.SingleRowWidth = 20;
        Type("天气");
        await Shown(text);
        await PressBeforeReflow(phrase ? Keys.Tab() : Backtick);
        Assert.Equal("明天", Assert.Single(Focus.Insertions));
        await Shown("去公园散步。");
        Assert.True(Hook.Hit(Backtick));
        await HoldEnded();
        Assert.Equal(text, string.Concat(Focus.Insertions));
    }

    private async Task PressBeforeReflow(KeyboardEvent key)
    {
        using (HoldUiCallbacks())
        {
            long before = PostedCallbacks;
            Overlay.SingleRowWidth = 200;
            Focus.Move(Focus.Current!.CaretRect with { X = 72 });
            await Eventually(() => PostedCallbacks > before, "a wider layout is queued behind the held dispatcher");
            Assert.Equal(2, Overlay.VisiblePrefixLength);
            Assert.True(Hook.Hit(key));
        }
        await HoldEnded();
        await KeysHandled();
        Assert.Empty(UiFailures);
    }

    [Fact]
    public async Task APressOnTheRemainderUsesItsOwnLastDrawnBoundary()
    {
        Overlay.SingleRowWidth = 20;
        Engine.Completion = _ => "明天去公园散步。";
        Type("天气");
        await Shown("明天去公园散步。");
        Assert.True(Hook.Hit(Backtick));
        await HoldEnded();
        await Shown("去公园散步。");
        await PressBeforeReflow(Keys.Tab());
        Assert.Equal(["明天", "去公"], Focus.Insertions);
    }

    [Fact]
    public async Task TypedProgressWhileUiWasBusyDoesNotMoveTheDrawnEnd()
    {
        Overlay.SingleRowWidth = 20;
        Engine.Completion = _ => "明天去公园散步。";
        Type("天气");
        await Shown("明天去公园散步。");
        using (HoldUiCallbacks())
        {
            Type("明");
            Assert.True(Hook.Hit(Backtick));
        }
        await HoldEnded();
        Assert.Equal("天", Assert.Single(Focus.Insertions));
        Assert.Equal("天气明天", Focus.Current!.Text);
    }

    [Theory]
    [InlineData("明天去公", "明天去公园。", "明天去")]
    [InlineData("明天𠀀公", "明天𠀀\uFE00公园。", "明天")]
    public async Task QueuedGrowthCannotSplitOrExtendTheLastDrawnElement(string partial, string final, string expected)
    {
        Coordinator.Settings = Coordinator.Settings with { StreamWhileGenerating = true };
        Engine.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Engine.Completion = _ => partial;
        Type("天气");
        await Shown(partial[..^1]);
        using (HoldUiCallbacks())
        {
            Engine.Completion = _ => final;
            Engine.Hold.SetResult();
            await Eventually(() => PredictionFinished, "the final callback was posted");
            Assert.True(Hook.Hit(Backtick));
        }
        await HoldEnded();
        Assert.Equal(expected, Assert.Single(Focus.Insertions));
        Assert.Equal(final[expected.Length..], Overlay.Text);
    }

    [Theory]
    [InlineData("\n", true)]
    [InlineData("\r\n", true)]
    [InlineData("\r", false)]
    [InlineData("  \n", false)]
    public async Task HiddenBreakStaysWithTheRemainderUntilItFits(string separator, bool all)
    {
        const string line = "春风吹过山谷带来兰花清香";
        Coordinator.Settings = Coordinator.Settings with { AllowMultiLine = true, Granularity = AcceptanceGranularity.Phrase };
        Overlay.MeasurePrefix = text => GhostRowLayout.Make(
            new(text, 32, 160, RowLimit: 2), row => row.Length * 16)?.VisibleLength ?? 0;
        Engine.Completion = _ => line + separator + "明天见";
        Type("天气：");
        await Shown(line + separator + "明天见");
        Assert.True(Hook.Press(all ? Backtick : Keys.Tab()));
        await HoldEnded();
        Assert.Equal(line, Assert.Single(Focus.Insertions));
        await Shown(separator + "明天见");
        Assert.True(Hook.Press(Backtick));
        await HoldEnded();
        Assert.Equal(line + separator + "明天见", string.Concat(Focus.Insertions));
    }

    [Fact]
    public async Task TrailingSpaceSettingCannotConsumeAnInvisibleRun()
    {
        Coordinator.Settings = Coordinator.Settings with { AddSpaceAfterAccept = true };
        Overlay.SingleRowWidth = 60;
        Engine.Completion = _ => " world   again";
        Type("hello");
        await Shown(" world   again");
        Assert.True(Hook.Press(Keys.Tab()));
        await HoldEnded();
        Assert.Equal(" world", Assert.Single(Focus.Insertions));
        await Shown("   again");
    }

    [Theory]
    [InlineData(false, "，我", "打算去公园")]
    [InlineData(true, "，我打算去公园", "")]
    public async Task DefaultWordAndWholeSuggestionHaveSeparateChineseBoundaries(bool all, string first, string rest)
    {
        Engine.Completion = request => request.Prefix == "明天" ? "，我打算去公园" : "";
        Type("明天");
        await Shown("，我打算去公园");
        Assert.True(Hook.Press(all ? Backtick : Keys.Tab()));
        await HoldEnded();
        Assert.Equal(first, Assert.Single(Focus.Insertions));
        await Shown(rest);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task PartialAndAllAcceptanceCannotInsertPastTheDrawnUnicodePrefix(bool all, bool phrase)
    {
        Coordinator.Settings = Coordinator.Settings with
        {
            AddSpaceAfterAccept = false,
            Granularity = phrase ? AcceptanceGranularity.Phrase : AcceptanceGranularity.Word,
        };
        // Two text elements fit; the supplementary Han plus variation selector remains intact.
        Overlay.SingleRowWidth = 20;
        Engine.Completion = _ => "中𠀀\uFE00文继续整理";
        Type("记录：");
        await Shown("中𠀀\uFE00文继续整理");
        Assert.Equal(4, Overlay.VisiblePrefixLength);
        Assert.True(Hook.Press(all ? Backtick : Keys.Tab()));
        await Eventually(() => Focus.Insertions.Count > 0, "the visible prefix is inserted");
        Assert.Equal("中𠀀\uFE00", Assert.Single(Focus.Insertions));
    }
}
