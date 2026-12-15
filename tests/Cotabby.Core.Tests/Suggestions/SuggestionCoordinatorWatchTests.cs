using Cotabby.Core.Input;

namespace Cotabby.Core.Tests.Suggestions;

/// <summary>How often a visible suggestion is checked against the field, by the waits it asks of the clock.</summary>
public sealed class SuggestionCoordinatorWatchTests : CoordinatorHarness
{
    private static readonly TimeSpan Often = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan Seldom = TimeSpan.FromSeconds(1);

    private readonly ManualClock _clock;

    public SuggestionCoordinatorWatchTests() : this(new ManualClock())
    {
    }

    private SuggestionCoordinatorWatchTests(ManualClock clock) : base(clock: clock) => _clock = clock;

    private int WatchesAsked(TimeSpan every) => _clock.Timers.Count(t => t == every);

    [Theory]
    [InlineData("publishing", true)]
    [InlineData("stuck", true)]
    [InlineData("old", true)]
    [InlineData("published", true)]
    [InlineData("otherPrefix", false)]
    [InlineData("otherEdit", false)]
    [InlineData("tail", false)]
    [InlineData("wrongOffset", false)]
    [InlineData("title", false)]
    [InlineData("document", false)]
    [InlineData("editor", false)]
    [InlineData("window", false)]
    [InlineData("process", false)]
    [InlineData("unidentified", false)]
    [InlineData("estimated", false)]
    [InlineData("otherHost", false)]
    [InlineData("label", false)]
    [InlineData("selection", false)]
    [InlineData("secure", false)]
    [InlineData("offscreen", false)]
    [InlineData("host", false)]
    [InlineData("expired", false)]
    [InlineData("missing", false)]
    public async Task APartialEditCanPublishItsBodyBeforeItsCaret(string state, bool keep)
    {
        Coordinator.Settings = Coordinator.Settings with { AcceptPunctuationWithWord = false };
        Engine.Completion = _ => "，我打算去公园";
        Focus.Focus(Fields.Text("天", "chrome", singleLine: true) with
        {
            FieldId = "input", BrowserDocumentKey = "one", Label = "message", AutomationId = "entry",
        });
        Type("气");
        await Shown("，我打算去公园");
        var old = Focus.Current!;
        var written = old with { Text = "天气，", CaretOffset = 3 };
        var lag = written with { CaretOffset = 2 };
        var transient = state switch
        {
            "old" => old,
            "published" => written,
            "otherPrefix" => lag with { Text = "晴天，" },
            "otherEdit" => lag with { Text = "天气。" },
            "tail" => lag with { Text = "天气，尾" },
            "wrongOffset" => lag with { CaretOffset = 1 },
            "title" => lag with { WindowTitle = "Changed" },
            "document" => lag with { BrowserDocumentKey = "two" },
            "editor" => lag with { FieldId = "other" },
            "window" => lag with { ForegroundWindowHandle = 42 },
            "process" => lag with { ProcessId = 200 },
            "unidentified" => lag with { BrowserDocumentKey = null },
            "estimated" => lag with { CaretIsEstimated = true },
            "otherHost" => lag with { ProcessName = "other" },
            "label" => lag with { Label = "search" },
            "selection" => lag with { HasSelection = true },
            "secure" => lag with { IsSecure = true },
            "offscreen" => lag with { IsOffscreen = true },
            "host" => lag with { HostIsPredicting = true },
            "missing" => null,
            _ => lag,
        };
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Focus.InsertGate = gate;
        Focus.IgnoresEdits = true;
        try
        {
            Assert.True(Hook.Press(Keys.Tab()));
            await Eventually(() => Focus.EditsInFlight == 1, "the comma is being inserted");
            _clock.Advance(TimeSpan.FromMilliseconds(state == "expired" ? 401 : 14));
            Focus.Replace(written);
            int polls = -1;
            Focus.ReadLayout = live =>
            {
                if (Volatile.Read(ref polls) >= 0) return live;
                Volatile.Write(ref polls, WatchesAsked(Often));
                return transient;
            };
            await Eventually(() => Volatile.Read(ref polls) >= 0
                && (Overlay.Text == "" || WatchesAsked(Often) > Volatile.Read(ref polls)), "watcher processed the pending edit");
            Focus.ReadLayout = null;
            Assert.Equal(keep ? "我打算去公园" : "", Overlay.Text);
            if (state == "stuck") Focus.Replace(lag);
        }
        finally
        {
            Focus.ReadLayout = null;
            gate.TrySetResult();
        }
        await HoldEnded();
        await Settled();
        if (state == "stuck")
        {
            await Eventually(() => Overlay.Text == "", "an offset that never advanced cannot keep the remainder");
            Assert.False(Hook.Press(Keys.Tab()));
        }
        else Assert.Equal(keep ? "我打算去公园" : "", Overlay.Text);
        Assert.Equal("，", Assert.Single(Focus.Insertions));
        Assert.Equal("天气，", Focus.Current!.Text);
    }

    [Fact]
    public async Task ASuggestionLeftAlone_IsCheckedLessOften_UntilTheNextKey()
    {
        Type("hello");
        await Shown(" world again");
        await Eventually(() => WatchesAsked(Often) >= 2, "the suggestion is checked every 250 ms");
        Assert.Equal(0, WatchesAsked(Seldom));

        // No key for a while.
        _clock.Advance(TimeSpan.FromSeconds(4));
        await Eventually(() => WatchesAsked(Seldom) >= 1, "the suggestion is checked every second");

        int often = WatchesAsked(Often);
        Hook.Press(Keys.Special(KeyKind.Other, virtualKey: 0xA0));
        await Eventually(() => WatchesAsked(Often) > often, "a key brings the checks back to every 250 ms");
        Assert.Equal(" world again", Overlay.Text);
    }
}
