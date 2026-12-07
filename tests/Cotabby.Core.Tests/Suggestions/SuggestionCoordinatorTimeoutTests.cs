using System.Collections.Concurrent;
using Cotabby.Core.Input;
using Cotabby.Core.Suggestions;

namespace Cotabby.Core.Tests.Suggestions;

public sealed class SuggestionCoordinatorTimeoutTests : CoordinatorHarness
{
    private readonly WatchdogClock _clock;

    public SuggestionCoordinatorTimeoutTests() : this(new WatchdogClock()) { }

    private SuggestionCoordinatorTimeoutTests(WatchdogClock clock) : base(clock: clock) => _clock = clock;

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task LocalTimeoutShowsTheCompletedClause(bool stream, bool returnEmpty)
    {
        Coordinator.Settings = SuggestionSettings.Default with { StreamWhileGenerating = stream, PredictAheadWhileTyping = false };
        Engine.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Engine.ReturnEmptyOnCancellation = returnEmpty;
        Engine.Completion = request => CompletionPipeline.Normalize(" 刷 牙 ， 然 后 洗", "", request).Text;

        Focus.Focus(Fields.Text("起床后"));
        Type("先");
        await Eventually(() => Engine.Reached.Contains("起床后先"), "the local engine produced a partial");
        await _clock.ExpireNext();
        await Eventually(() => Engine.Cancelled.Contains("起床后先"), "the engine stopped at the watchdog");
        await Settled();
        Assert.Equal("刷牙，", Overlay.Text);
        Assert.True(Hook.Press(Keys.Tab()));
        await Eventually(() => Focus.Current!.Text == "起床后先刷牙，", "the complete clause is accepted");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EndpointTimeoutOrUserDismissalDoesNotOfferTheOldPartial(bool usesEndpoint)
    {
        Coordinator.Settings = SuggestionSettings.Default with { UsesEndpoint = usesEndpoint, PredictAheadWhileTyping = false };
        Engine.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Engine.ReturnEmptyOnCancellation = true;
        Engine.Completion = _ => "刷牙，然后洗";

        Focus.Focus(Fields.Text("起床后"));
        Type("先");
        await Eventually(() => Engine.Reached.Contains("起床后先"), "the engine produced a partial");
        if (usesEndpoint) await _clock.ExpireNext();
        else Hook.Press(Keys.Special(KeyKind.Escape));
        await Eventually(() => Engine.Cancelled.Contains("起床后先"), "the request was cancelled");
        await StaysHidden();
    }

    private sealed class WatchdogClock : TimeProvider
    {
        private readonly ConcurrentQueue<ITimer> _watchdogs = new();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime != TimeSpan.FromSeconds(10)) return System.CreateTimer(callback, state, dueTime, period);
            var timer = System.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, period);
            _watchdogs.Enqueue(timer);
            return timer;
        }

        public Task ExpireNext() => Eventually(() =>
            _watchdogs.TryDequeue(out var timer) && timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan),
            "the generation watchdog is scheduled");
    }
}
