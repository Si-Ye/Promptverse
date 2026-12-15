using Cotabby.Core.Input;
using Cotabby.Core.Overlay;
using Cotabby.Core.Suggestions;

namespace Cotabby.Core.Tests.Suggestions;

public sealed class SuggestionCoordinatorVisiblePrefixTests : CoordinatorHarness
{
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
