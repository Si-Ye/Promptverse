using Cotabby.Core.Input;
using Cotabby.Core.Suggestions;

namespace Cotabby.Core.Tests.Suggestions;

public sealed class SuggestionCoordinatorStreamSafetyTests : CoordinatorHarness
{
    private async Task Start(string partial)
    {
        Coordinator.Settings = Coordinator.Settings with
        {
            StreamWhileGenerating = true, Languages = ["Chinese", "English"],
            ScreenContext = false, ClipboardContext = false, SurfaceContext = false,
        };
        Engine.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Engine.Completion = _ => partial;
        Focus.Focus(Fields.Text("帮我把这段话改得更自然一"));
        Type("些");
        await Eventually(() => Engine.Parked == 1, "the partial reached the coordinator");
    }

    [Theory]
    [InlineData("。")]
    [InlineData("，")]
    [InlineData("")]
    [InlineData("重新整理一下。")]
    [InlineData("明天见。")]
    public async Task UnconfirmedStreamIsWithdrawnEvenWhenFinalIsAShorterPrefix(string final)
    {
        await Start("明天见。祝你顺利。");
        await Shown("明天见。祝你顺利。");
        var callback = Engine.Partial!;
        Engine.Completion = _ => final;
        Engine.Hold!.SetResult();
        await Settled();
        callback("明天见。祝你顺利。旧消息。");
        await Settled();
        Assert.Empty(Overlay.Text);
        Assert.False(Hook.Press(Backtick));
        Assert.Empty(Focus.Insertions);
    }

    [Theory]
    [InlineData("。The user usu")]
    [InlineData("。The user usually writes in Chinese")]
    [InlineData("，Match the lang")]
    [InlineData(" language of the text before the caret.")]
    [InlineData("。If that text is too short or")]
    [InlineData("。")]
    [InlineData("，我")]
    public async Task APartialInstructionOrUnformedPrefixNeverOwnsTab(string partial)
    {
        await Start(partial);
        await Task.Delay(150);
        await StaysHidden();
        Assert.False(Hook.Press(Keys.Tab()));
        Assert.Equal(0, Coordinator.Metrics.SuggestionsShown);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task AQueuedMatchingSpaceCannotFreezeARevokedAnswer(bool final, bool delayedAccept)
    {
        Coordinator.Settings = Coordinator.Settings with { StreamWhileGenerating = true };
        Engine.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Engine.Completion = _ => " world again.";
        Type("hello");
        await Shown(" world again.");
        using (HoldUiCallbacks())
        {
            Hook.Hit(Keys.Char(' '));
            Engine.Completion = _ => "";
            if (final)
            {
                Engine.Hold.SetResult();
                await Eventually(() => PredictionFinished, "the empty final was posted");
            }
            else Engine.Partial!("");
            if (!delayedAccept) Hook.Hit(Backtick);
        }
        await KeysHandled();
        if (delayedAccept) Hook.Hit(Backtick);
        await HoldEnded();
        await KeysHandled();
        Assert.Empty(Focus.Insertions);
        Assert.Equal("hello \u0060", Focus.Current!.Text);
        Assert.Empty(UiFailures);
    }

    [Fact]
    public async Task EarlyChinesePrefixDoesNotWaitForAClauseOrAcceptTheUnfinishedElement()
    {
        await Start("，我打算去");
        await Shown("，我打算");
        Assert.True(Hook.Press(Backtick));
        await HoldEnded();
        Assert.Equal("，我打算", Assert.Single(Focus.Insertions));
    }

    [Fact]
    public async Task DoNotPreviewATailTheLengthPolicyMayRemove()
    {
        Coordinator.Settings = Coordinator.Settings with { StreamWhileGenerating = true, WordRange = new(4, 12) };
        Engine.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Engine.Completion = _ => "先去公园，然后继续散步";
        Type("明天");
        await Shown("先去公园，");
        Assert.True(Hook.Press(Backtick));
        await HoldEnded();
        Assert.Equal("先去公园，", Assert.Single(Focus.Insertions));
    }

    [Fact]
    public async Task AShortenedPartialRetractsAnAlreadyShownTailBeforeTheDecodeEnds()
    {
        await Start("明天见。祝你顺利。");
        await Shown("明天见。祝你顺利。");
        Engine.Partial!("明天见。");
        await Task.Delay(100);
        await KeysHandled();
        Assert.Empty(Overlay.Text);
        Assert.False(Hook.Press(Backtick));
    }

    [Fact]
    public async Task FinalAlreadyQueuedBeforeAcceptanceDoesNotLeakOldText()
    {
        await Start("明天见。祝你顺利。");
        await Shown("明天见。祝你顺利。");
        using (HoldUiCallbacks())
        {
            Engine.Completion = _ => "。";
            Engine.Hold!.SetResult();
            await Eventually(() => Engine.Parked == 0 && Engine.Running == 0, "the final answer arrived");
            await Task.Delay(40);
            Hook.Hit(Backtick);
        }
        await HoldEnded();
        await Settled();
        Assert.Empty(Focus.Insertions);
        Assert.EndsWith("\u0060", Focus.Current!.Text);
    }
}

public sealed class SuggestionCoordinatorPreviewQueueTests : CoordinatorHarness
{
    private const string First = "明天见。";
    private const string More = "明天见。祝你顺利。";

    private sealed class PreviewClock : TimeProvider
    {
        public TaskCompletionSource<ITimer> Interval { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan due, TimeSpan period)
        {
            if (due != TimeSpan.FromMilliseconds(32)) return System.CreateTimer(callback, state, due, period);
            var timer = System.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, period);
            Interval.TrySetResult(timer);
            return timer;
        }
    }

    private readonly PreviewClock _clock;

    public SuggestionCoordinatorPreviewQueueTests() : this(new PreviewClock()) { }
    private SuggestionCoordinatorPreviewQueueTests(PreviewClock clock) : base(clock: clock) => _clock = clock;

    private async Task Park(string text)
    {
        Coordinator.Settings = Coordinator.Settings with
        {
            StreamWhileGenerating = true, Languages = ["Chinese", "English"], WordRange = new(12, 20),
            ScreenContext = false, ClipboardContext = false, SurfaceContext = false,
        };
        Engine.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Engine.Completion = _ => text;
        Type("明天");
        await Eventually(() => Engine.Parked == 1, "the test engine is holding the final answer");
        await KeysHandled();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAnswerRevisedDuringLayoutCannotPublishTheStaleFrame(bool growing)
    {
        var inLayout = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string target = growing ? More : First;
        Overlay.MeasurePrefix = text =>
        {
            if (text == target)
            {
                Engine.Partial!(growing ? First + "另有安排。" : "");
                inLayout.TrySetResult();
            }
            return text.Length;
        };
        await Park(First);
        if (growing)
        {
            await Shown(First);
            var timer = await _clock.Interval.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Engine.Partial!(More);
            Assert.True(timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan));
        }
        await inLayout.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await KeysHandled();
        Assert.Empty(Overlay.Text);
        Assert.False(Hook.Press(Backtick));
        Assert.Empty(Focus.Insertions);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task FinalAnswerDuringRenderingDoesNotBlankAConfirmedFrame(bool growing, bool extends)
    {
        await Park("。");
        if (growing)
        {
            Engine.Partial!(First);
            await Shown(First);
            var timer = await _clock.Interval.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.True(timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan));
        }
        string preview = growing ? More : First;
        string answer = extends ? preview + "平安。" : preview;
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int hides = 0;
        Overlay.MeasurePrefix = text =>
        {
            if (text == preview && entered.TrySetResult()) Assert.True(release.Wait(TimeSpan.FromSeconds(5)));
            if (text.Length == 0) Interlocked.Increment(ref hides);
            return text.Length;
        };
        try
        {
            Engine.Partial!(preview);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Engine.Completion = _ => answer;
            Engine.Hold!.SetResult();
            await Eventually(() => PredictionFinished, "the final answer was checked during rendering");
        }
        finally { release.Set(); }

        await Shown(answer);
        Assert.Equal(0, Volatile.Read(ref hides));
        Assert.Empty(UiFailures);
    }

    [Fact]
    public async Task SlowDispatcherKeepsOnlyOnePreviewReadAndTheNewestPendingText()
    {
        await Park("。");
        int reads = 0;
        Focus.ReadLayout = field =>
        {
            Interlocked.Increment(ref reads);
            return field;
        };
        using (HoldUiCallbacks())
        {
            long posted = PostedCallbacks;
            Engine.Partial!(First);
            await Eventually(() => Volatile.Read(ref reads) > 0 && PostedCallbacks > posted, "first preview posted");
            Engine.Partial!("明天见。祝你");
            Engine.Partial!(More);
            // The first UI callback is still blocked. No later render may start a layout read.
            await Task.Delay(80);
            Assert.Equal(1, Volatile.Read(ref reads));
        }
        await Shown(First);
        var timer = await _clock.Interval.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan));
        await Shown(More);
        Assert.Empty(UiFailures);
    }

    [Theory]
    [InlineData("accept")]
    [InlineData("escape")]
    [InlineData("retract")]
    [InlineData("conflict")]
    [InlineData("empty")]
    [InlineData("final")]
    [InlineData("focus")]
    public async Task FirstPreviewGivesWayImmediatelyToInputWithdrawalOrFinalAnswer(string action)
    {
        await Park(First);
        await Shown(First);
        var timer = await _clock.Interval.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var report = Engine.Partial!;
        report(More);
        Assert.Equal(First, Overlay.Text);
        switch (action)
        {
            case "accept":
                Assert.True(Hook.Press(Backtick));
                await HoldEnded();
                Assert.Equal(First, Assert.Single(Focus.Insertions));
                break;
            case "escape": Hook.Hit(Keys.Special(KeyKind.Escape, Keys.VkEscape)); break;
            case "focus": Focus.Focus(null); break;
            case "retract": report(""); break;
            case "conflict": report("今天不去。"); break;
            case "empty":
            case "final":
                Engine.Completion = _ => action == "final" ? More : "";
                Engine.Hold!.TrySetResult();
                break;
        }
        string expected = action == "final" ? More : "";
        await Eventually(() => Overlay.Text == expected, "the first-frame interval must not delay this action");
        if (action != "accept") Assert.Empty(Focus.Insertions);
        timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        report("明天见。祝你顺利。明天聊。");
        await KeysHandled();
        await Task.Delay(50);
        await KeysHandled();
        Assert.Equal(expected, Overlay.Text);
        Assert.Empty(UiFailures);
    }
}
