using Cotabby.Core.Input;

namespace Cotabby.Core.Tests.Suggestions;

public sealed class SuggestionCoordinatorHandoffTests : CoordinatorHarness
{
    private readonly ManualClock _time;

    public SuggestionCoordinatorHandoffTests() : this(new ManualClock()) { }
    private SuggestionCoordinatorHandoffTests(ManualClock clock) : base(clock: clock) => _time = clock;

    [Theory]
    [InlineData(false, "move", false)]
    [InlineData(true, "move", false)]
    [InlineData(false, "final", false)]
    [InlineData(true, "final", false)]
    [InlineData(false, "grow", false)]
    [InlineData(true, "grow", false)]
    [InlineData(false, "grow", true)]
    [InlineData(true, "final", true)]
    [InlineData(false, "still", true)]
    [InlineData(true, "still", true)]
    public async Task OriginalDeadlineSurvivesSuccessorUpdates(bool duringHold, string change, bool expired)
    {
        Coordinator.Settings = Coordinator.Settings with { StreamWhileGenerating = true, PredictAheadWhileTyping = false };
        Engine.Completion = r => r.IsContinuationPrefetch ? "" : r.Prefix switch
        {
            "hello" => " there",
            "hello there" => " second.",
            _ => "",
        };
        Engine.Holds = r => !r.IsContinuationPrefetch && r.Prefix == "hello there";
        Engine.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Type("hello");
        await Shown(" there");
        // Let the typing cadence settle before measuring the 800 ms handoff.
        _time.Advance(TimeSpan.FromMilliseconds(300));
        Hook.HostKeys.Clear();
        Focus.InsertGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        bool timedOut = false;
        void PauseReplay()
        {
            entered.TrySetResult();
            if (!resume.Wait(TimeSpan.FromSeconds(3))) timedOut = true;
        }
        var tab = Keys.Tab();
        var up = tab with { IsKeyDown = false };
        try
        {
            Assert.True(Hook.Hit(tab));
            Hook.Hit(up);
            await Eventually(() => Focus.EditsInFlight == 1, "first word pending");
            if (duringHold) Hook.BeforeBeginHold = PauseReplay;
            else Coordinator.InlineCaptureActive = () => { PauseReplay(); return false; };
            _time.Advance(TimeSpan.FromMilliseconds(55));
            Assert.True(Hook.Hit(tab));
            Hook.Hit(up);
            Focus.InsertGate.SetResult();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await Shown(" second.");
            _time.Advance(TimeSpan.FromMilliseconds(600));
            if (change == "move")
            {
                double x = Overlay.Anchor.X + 1;
                Focus.Move(Overlay.Anchor with { X = x });
                await Eventually(() => Overlay.Anchor.X == x, "a real watch callback moved the offer");
            }
            else if (change == "grow")
            {
                Engine.Partial!(" second. More!");
                await Shown(" second. More!");
            }
            else if (change == "final")
            {
                Engine.Hold.SetResult();
                await Eventually(() => PredictionFinished, "the stream was confirmed");
            }
            await KeysHandled();
            _time.Advance(TimeSpan.FromMilliseconds(expired ? 146 : 144));
        }
        finally
        {
            resume.Set();
            Focus.InsertGate.TrySetResult();
        }
        await HoldEnded();
        await KeysHandled();
        Assert.False(timedOut);
        Assert.Equal(expired ? "hello there\t" : "hello there second.", Focus.Current!.Text);
        Assert.Equal(expired ? new[] { true, false } : [], Hook.HostKeys.Where(e => e.VirtualKey == 9).Select(e => e.IsKeyDown));
        Assert.Empty(UiFailures);
    }
}
