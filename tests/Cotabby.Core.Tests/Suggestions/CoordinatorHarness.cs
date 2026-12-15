using System.Diagnostics;
using Cotabby.Core.Context;
using Cotabby.Core.Input;
using Cotabby.Core.Spelling;
using Cotabby.Core.Suggestions;

namespace Cotabby.Core.Tests.Suggestions;

/// <summary>A coordinator wired to fakes, with helpers that type like a user and wait for the overlay.</summary>
public abstract class CoordinatorHarness : IAsyncDisposable
{
    protected static readonly KeyboardEvent Backtick =
        Keys.Special(KeyKind.Character, KeyBinding.VkBacktick) with { Character = '`' };

    private readonly PumpContext _pump = new();
    private readonly SuggestionWorkController _work = new(TimeSpan.FromMilliseconds(5));

    private protected FakeHook Hook { get; }
    private protected FakeFocus Focus { get; } = new();
    private protected ScriptedEngine Engine { get; } = new();
    private protected RecordingOverlay Overlay { get; } = new();
    private protected RecordingLogger<SuggestionCoordinator> Log { get; } = new();
    protected SuggestionCoordinator Coordinator { get; }
    protected bool BatterySaver { get; set; }

    protected CoordinatorHarness(
        TypoCorrectionAdvisor? typos = null, IClipboardReader? clipboard = null, TimeProvider? clock = null,
        TimeProvider? keyClock = null)
    {
        Hook = new FakeHook(keyClock);
        Coordinator = new SuggestionCoordinator(
            Hook, Focus, Engine, Overlay, Focus,
            _work,
            Log, _pump,
            batterySaverOn: () => BatterySaver,
            clock: clock,
            typos: typos,
            clipboard: clipboard);
        Coordinator.Start();
        Focus.Focus(Fields.Text(""));
        Hook.HostReceives = ApplyKey;
    }

    /// <summary>What the host does with a key it receives.</summary>
    private void ApplyKey(KeyboardEvent ev)
    {
        if (!ev.IsKeyDown || ev.HasNonShiftModifier) return;
        switch (ev.Kind)
        {
            case KeyKind.Character:
                Focus.Append(ev.Character.ToString());
                break;
            case KeyKind.Tab:
                Focus.Append("\t");
                break;
            case KeyKind.Enter:
                Focus.Append("\n");
                break;
            case KeyKind.Backspace:
                Focus.DeleteBack();
                break;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Coordinator.DisposeAsync();
        _pump.Dispose();
        GC.SuppressFinalize(this);
    }

    protected void Type(string text)
    {
        // The hook sees each key before the host applies it, and a key held behind an accept is
        // applied when it is sent again.
        foreach (char c in text) Hook.Hit(Keys.Char(c));
    }

    protected static async Task Eventually(Func<bool> condition, string because)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(clock.ElapsedMilliseconds < 5000, "Timed out waiting until " + because);
            await Task.Delay(5);
        }
    }

    /// <summary>Waits until the hook holds no keys behind an accept and has none on their way back.</summary>
    protected Task HoldEnded() => Eventually(() => !Hook.IsHolding, "the hook holds no keys");

    protected async Task Shown(string text)
    {
        try
        {
            await Eventually(() => Overlay.Text == text, $"the overlay shows \"{text}\"");
        }
        catch (Xunit.Sdk.XunitException ex)
        {
            throw new Xunit.Sdk.XunitException(ex.Message + "\nSynthetic coordinator trace:\n"
                + string.Join('\n', Log.Entries.TakeLast(25).Select(entry => entry.Message)));
        }
        // Show updates the fake before Present publishes its accept-key offer. A real WPF
        // frame is painted after that dispatcher callback returns; wait for that boundary too.
        await _pump.Drained();
    }

    protected IDisposable HoldUiCallbacks()
    {
        var entered = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        _pump.Post(_ => { entered.Set(); release.Wait(); }, null);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        return new ReleaseCallback(release);
    }

    private sealed class ReleaseCallback(ManualResetEventSlim release) : IDisposable
    {
        public void Dispose() => release.Set();
    }

    /// <summary>Asserts that nothing shows once the coordinator has finished everything it started.</summary>
    protected async Task StaysHidden()
    {
        await Settled();
        Assert.Equal("", Overlay.Text);
    }

    /// <summary>Exceptions that escaped work posted to the UI context.</summary>
    protected IReadOnlyCollection<Exception> UiFailures => _pump.Failures;

    /// <summary>Completes once the UI context has handled every key pressed and everything posted so far.</summary>
    protected Task KeysHandled() => _pump.Drained();

    // These can be observed while the dispatcher is deliberately held for a race test.
    protected long PostedCallbacks => _pump.Posted;
    protected bool PredictionFinished => _work.IsIdle;

    /// <summary>
    /// Waits until the coordinator has nothing left that could change what shows or what lands in
    /// the field: the UI context has run everything posted to it, no request waits or generates
    /// except one parked on the engine's hold, no insertion is under way, and nothing was read,
    /// generated or posted over several looks in a row.
    /// </summary>
    protected async Task Settled()
    {
        var clock = Stopwatch.StartNew();
        (long Posted, int Reads, int Requests)? last = null;
        int quietLooks = 0;
        while (quietLooks < 3)
        {
            Assert.True(clock.ElapsedMilliseconds < 5000, "Timed out waiting for the coordinator to settle");
            await _pump.Drained();
            // Work queued to the thread pool before this has at least started once this runs.
            await Task.Factory.StartNew(
                static () => { }, CancellationToken.None, TaskCreationOptions.PreferFairness, TaskScheduler.Default);
            var stamp = (_pump.Posted, Focus.Refreshes, Engine.Requests.Count);
            bool idle = Engine.Running == 0 && Focus.EditsInFlight == 0 && (_work.IsIdle || Engine.Parked > 0);
            quietLooks = idle && stamp == last ? quietLooks + 1 : 0;
            last = stamp;
            await Task.Delay(10);
        }
    }
}
