using Cotabby.Core.Input;

namespace Cotabby.Core.Tests.Suggestions;

public sealed class SuggestionCoordinatorFollowUpTests : CoordinatorHarness
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyAnUncoveredWordPressCanFollowTheExhaustedRequest(bool obscured)
    {
        await ShowFirst();
        Hook.HostKeys.Clear();
        using (HoldUiCallbacks())
        {
            Assert.True(Hook.Hit(Keys.Tab()));
            Overlay.IsObscured = obscured;
            Assert.True(Hook.Hit(Keys.Tab()));
            Overlay.IsObscured = false;
        }
        await HoldEnded();
        await KeysHandled();
        Assert.Equal(obscured ? "hello there\t" : "hello there second", Focus.Current!.Text);
        Assert.Equal(obscured ? 1 : 0, Hook.HostKeys.Count(k => k.IsKeyDown && k.Kind == KeyKind.Tab));
        Assert.Empty(UiFailures);
    }

    private async Task ShowFirst()
    {
        Focus.Focus(Fields.Text("") with { FieldId = "composer", WindowTitle = "Draft Alpha", HelpText = "reply" });
        Engine.Completion = request => request.Prefix == "hello" ? " there" : " second";
        Type("hello");
        await Shown(" there");
    }

    [Theory]
    [InlineData("title")]
    [InlineData("help")]
    [InlineData("field")]
    [InlineData("body")]
    [InlineData("suffix")]
    [InlineData("same")]
    [InlineData("unread")]
    public async Task FollowUpBelongsOnlyToTheExpectedPostEditTarget(string change)
    {
        await ShowFirst();
        Focus.InsertGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(Hook.Hit(Keys.Tab()));
        await Eventually(() => Focus.EditsInFlight == 1, "the first edit has started");
        using (HoldUiCallbacks())
        {
            Focus.InsertGate.SetResult();
            await HoldEnded();
            var field = Focus.Current!;
            Assert.Equal("hello there", field.Text);
            Focus.Replace(change switch
            {
                "title" => field with { WindowTitle = "Draft Beta" },
                "help" => field with { HelpText = "other" },
                "field" => field with { FieldId = "another" },
                "body" => field with { Text = "hello cloud" },
                "suffix" => field with { Text = "hello there\nother" },
                "unread" => field with { WindowTitle = "(5) Draft Alpha" },
                _ => field,
            });
            Hook.Hit(Keys.Tab());
            Hook.Hit(Keys.Char('z'));
        }
        await HoldEnded();
        await KeysHandled();
        if (change is "same" or "unread")
        {
            Assert.Equal([" there", " second"], Focus.Insertions);
            Assert.Equal("hello there secondz", Focus.Current!.Text);
        }
        else
        {
            Assert.Equal(" there", Assert.Single(Focus.Insertions));
            Assert.EndsWith("\tz", Focus.Current!.Text);
        }
        Assert.Empty(UiFailures);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ContinuationPublishedWhileTheHookIsStartingItsHold(bool changed)
    {
        Engine.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Engine.Holds = request => request.Prefix != "hello";
        await ShowFirst();
        Assert.True(Hook.Hit(Keys.Tab()));
        await HoldEnded();
        await Eventually(() => Engine.Parked > 0, "the continuation is pending");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        Hook.BeforeBeginHold = () =>
        {
            entered.TrySetResult();
            release.Wait(TimeSpan.FromSeconds(5));
        };
        var pressed = Task.Run(() => Hook.Hit(Keys.Tab()));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Engine.Hold.SetResult();
            await Shown(" second");
            if (changed) Focus.Replace(Focus.Current! with { HelpText = "new receiver" });
        }
        finally
        {
            release.Set();
        }
        Assert.True(await pressed);
        Hook.Hit(Keys.Char('z'));
        await HoldEnded();
        Assert.Equal(changed ? "hello there\tz" : "hello there secondz", Focus.Current!.Text);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("timeout")]
    [InlineData("lost")]
    [InlineData("paused")]
    [InlineData("cancelled")]
    public async Task UnconsumedFollowUpIsReturnedOnceAheadOfLaterKeys(string scenario)
    {
        Engine.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Engine.Holds = request => request.Prefix != "hello";
        await ShowFirst();
        Assert.True(Hook.Hit(Keys.Tab()));
        await HoldEnded();
        await Eventually(() => Engine.Parked > 0, "the continuation is pending");
        Hook.HostKeys.Clear();
        Hook.HostReceives = null;
        Assert.True(Hook.Hit(Keys.Tab()));
        Hook.Hit(Keys.Char('z'));
        if (scenario == "empty")
        {
            Engine.Completion = _ => "";
            Engine.Hold.SetResult();
        }
        if (scenario == "lost") Focus.Focus(null);
        if (scenario == "paused") Coordinator.Settings = Coordinator.Settings with { Enabled = false };
        if (scenario == "cancelled") Focus.Focus(Fields.Text("elsewhere") with { FieldId = "another" });
        await HoldEnded();
        await KeysHandled();
        Assert.Equal([KeyKind.Tab, KeyKind.Character], Hook.HostKeys.Where(key => key.IsKeyDown).Select(key => key.Kind));
        Assert.Equal(" there", Assert.Single(Focus.Insertions));
        Assert.False(Hook.IsHolding);
        Assert.Empty(UiFailures);
    }
}
