using Cotabby.Core.Input;
using Cotabby.Core.Suggestions;

namespace Cotabby.Core.Tests.Suggestions;

public sealed class SuggestionCoordinatorModelReadyTests : CoordinatorHarness
{
    private readonly ManualClock _clock;
    public SuggestionCoordinatorModelReadyTests() : this(new ManualClock()) { }
    private SuggestionCoordinatorModelReadyTests(ManualClock clock) : base(clock: clock)
    {
        _clock = clock;
        Engine.IsReady = false;
        Engine.Completion = _ => "可以继续。";
    }

    private void Ready()
    {
        Engine.IsReady = true;
        Coordinator.LocalModelLoadCompleted(true);
    }

    [Fact]
    public async Task SuccessfulLoadRechecksOnlyTheLastInputOnce()
    {
        Type("明天");
        await StaysHidden();
        Type("早晨");
        await StaysHidden();
        Assert.Empty(Engine.Requests);
        int reads = Focus.HostTextReads;
        Ready();
        Ready();
        await Settled();
        Assert.Equal("可以继续。", Overlay.Text);
        Assert.Equal("明天早晨", Assert.Single(Engine.Requests).Prefix);
        Assert.True(Focus.HostTextReads > reads);
    }

    [Theory]
    [InlineData("escape")]
    [InlineData("pause")]
    [InlineData("password")]
    [InlineData("selection")]
    [InlineData("offscreen")]
    [InlineData("owner")]
    [InlineData("changed")]
    [InlineData("offset")]
    [InlineData("focus")]
    [InlineData("title")]
    [InlineData("placeholder")]
    [InlineData("expired")]
    [InlineData("failure")]
    [InlineData("endpoint")]
    [InlineData("anchor")]
    public async Task AStaleOrCancelledInputIsNotRetried(string scenario)
    {
        Type("明天早晨");
        await StaysHidden();
        var field = Focus.Current!;
        switch (scenario)
        {
            case "escape": Hook.Press(Keys.Special(KeyKind.Escape)); break;
            case "pause": Coordinator.Settings = Coordinator.Settings with { Enabled = false }; break;
            case "password": Focus.Replace(field with { IsSecure = true }); break;
            case "selection": Focus.Replace(field with { HasSelection = true }); break;
            case "offscreen": Focus.Replace(field with { IsOffscreen = true }); break;
            case "owner": Focus.Replace(field with { HostIsPredicting = true }); break;
            case "changed": Focus.Replace(field with { Text = "明天晚上" }); break;
            case "offset": Focus.Replace(field with { CaretOffset = 3 }); break;
            case "focus": Focus.Focus(null); Focus.Focus(field); break;
            case "title": Focus.Replace(field with { WindowTitle = "other" }); break;
            case "placeholder": Focus.Replace(field with { HelpText = "other" }); break;
            case "expired": _clock.Advance(TimeSpan.FromMinutes(1)); break;
            case "failure": Coordinator.LocalModelLoadCompleted(false); break;
            case "endpoint": Coordinator.Settings = Coordinator.Settings with { UsesEndpoint = true }; break;
            case "anchor": Focus.Replace(field with { CaretIsEstimated = true }); break;
        }
        await KeysHandled();
        Ready();
        await StaysHidden();
        Assert.Empty(Engine.Requests);
    }

    [Fact]
    public async Task AReadyNotificationCannotReuseTheFirstReadAfterTheDebounce()
    {
        Coordinator.Settings = Coordinator.Settings with { DebounceMs = 100 };
        Type("明天早晨");
        await StaysHidden();
        Ready();
        await KeysHandled();
        await Task.Delay(35);
        Focus.Replace(Focus.Current! with { HelpText = "other" });
        await StaysHidden();
        Assert.Empty(Engine.Requests);
    }

    [Fact]
    public async Task AnEndpointNeverWaitsForALocalLoad()
    {
        Coordinator.Settings = Coordinator.Settings with { UsesEndpoint = true };
        Type("明天早晨");
        await StaysHidden();
        Ready();
        await StaysHidden();
        Assert.Empty(Engine.Requests);
    }
}
