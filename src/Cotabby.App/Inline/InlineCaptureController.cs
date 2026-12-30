using System.Diagnostics;
using Cotabby.Core.Focus;
using Cotabby.Core.Input;
using Cotabby.Core.Insertion;
using Microsoft.Extensions.Logging;

namespace Cotabby.App.Inline;

/// <summary>
/// What the inline features that capture typed text, the emoji picker and slash macros, share:
/// the key and focus subscriptions, the commit key, reading the caret once a key has landed and
/// background work that logs its failures. Each feature keeps its own lock, since each guards
/// different state.
/// </summary>
public abstract class InlineCaptureController : IDisposable
{
    /// <summary>Time for the host to apply a key before the caret is read.</summary>
    private const int CaretSettleMs = 30;

    private readonly IKeyboardHook _hook;
    private CommitPhase? _pending;
    private volatile bool _disposed;

    protected InlineCaptureController(IKeyboardHook hook, IFocusTracker focus, ITextInserter inserter, ILogger logger)
    {
        _hook = hook;
        Focus = focus;
        Inserter = inserter;
        Logger = logger;
    }

    protected IFocusTracker Focus { get; }

    protected ITextInserter Inserter { get; }

    protected ILogger Logger { get; }

    /// <summary>The key that commits in an app. It follows the accept-word shortcut.</summary>
    public Func<string?, KeyBinding> CommitKeyFor { get; set; } = _ => KeyBinding.Tab;

    /// <summary>The key as the capture sees it, with the focused app's commit key standing in for Tab.</summary>
    protected KeyboardEvent WithCommitKey(KeyboardEvent ev) =>
        InlineCommitKey.Normalize(ev, CommitKeyFor(Focus.Current?.ProcessName));

    /// <summary>Starts receiving keys and focus changes. Called last in the constructor, once the state they touch exists.</summary>
    protected void Subscribe()
    {
        _hook.KeyEvent += OnKeyEvent;
        Focus.FocusChanged += ObserveFocus;
    }

    private void ObserveFocus(object? sender, FocusedField? field)
    {
        // A redundant notification for the same continuous visit is not a departure.
        // Invalidate before waiting on a feature's capture lock, even on a round trip.
        var pending = Volatile.Read(ref _pending);
        if (pending is not null && (field is null || field.IsOffscreen || field.HasSelection
            || field.HostIsPredicting || field.Capabilities.Composing || !FieldSafetyPolicy.SameTarget(pending.Source, field)))
            Interlocked.CompareExchange(ref _pending, null, pending);
        OnFocusChanged(sender, field);
    }

    protected abstract void OnKeyEvent(object? sender, KeyEventArgs args);

    protected abstract void OnFocusChanged(object? sender, FocusedField? field);

    /// <summary>Releases what the feature holds, once it no longer receives keys or focus changes.</summary>
    protected abstract void OnDispose();

    /// <summary>Reads the field after the host has had time to apply the key just seen. Call it off the hook thread.</summary>
    protected async Task<FocusedField?> ReadSettledFieldAsync()
    {
        await Task.Delay(CaretSettleMs).ConfigureAwait(false);
        return Focus.Refresh();
    }

    /// <summary>Capture the original key and visit synchronously. All provider calls run off the hook.</summary>
    protected Task QueueReplacement(FocusedField source, string run, string text, string feature,
        Func<FocusedField, bool> canCapture)
    {
        // Publish the target and its unique ownership together, before either
        // validation or BeginHold can race a focus notification. Returning to
        // an old field cannot bring a retired operation back.
        var phase = new CommitPhase(source);
        Interlocked.Exchange(ref _pending, phase);
        FocusedField field;
        IKeyHold hold;
        long started;
        try
        {
            if (_disposed || Focus.IsChanging || Focus.Current is not { } current
                || !FieldSafetyPolicy.SameTarget(source, current) || !canCapture(current))
            {
                Retire();
                return Task.CompletedTask;
            }
            field = current;
            started = Stopwatch.GetTimestamp();
            hold = _hook.BeginHold();
        }
        catch
        {
            Retire();
            throw;
        }

        void Retire() => Interlocked.CompareExchange(ref _pending, null, phase);
        var reserve = TimeSpan.FromMilliseconds(350);
        TimeSpan Remaining() => hold.Remaining ?? KeyHold.MaxHold - Stopwatch.GetElapsedTime(started);
        bool OwnsTarget() => !_disposed && !Focus.IsChanging && Focus.Current is { } active
            && FieldSafetyPolicy.SameContext(field, active) && ReferenceEquals(Volatile.Read(ref _pending), phase);
        bool SameVisit() => !phase.Cancelled && OwnsTarget() && Remaining() > TimeSpan.Zero;
        bool TryStart() => OwnsTarget() && Remaining() > reserve && phase.Begin();
        bool Eligible(FocusedField live) => SameVisit() && canCapture(live)
            && EditRepair.ConfirmsTypedRun(field, live, run);

        async Task<SuggestionEdit> ApplyAsync()
        {
            if (Remaining() <= reserve) return SuggestionEdit.Stale;
            // A browser can still be publishing the last characters when Tab arrives.
            for (int poll = 0; poll <= 8 && SameVisit(); poll++)
            {
                if (poll != 0) await Task.Delay(TimeSpan.FromMilliseconds(20)).ConfigureAwait(false);
                if (!SameVisit() || Focus.Refresh() is not { } live || !SameVisit()
                    || !FieldSafetyPolicy.SameTarget(field, live) || !canCapture(live)
                    || live.HasSelection || live.Capabilities.Composing) break;
                if (!Eligible(live)) continue;
                if (!Focus.ConfirmsSafety(live) || !SameVisit()) break;
                // The inserter re-reads after the edit lock and again after paste preparation.
                return await Inserter.ApplyTriggerAsync(live, run.Length, text, SameVisit,
                    current => Eligible(current) && current.Text == live.Text && current.CaretOffset == live.CaretOffset,
                    TryStart).ConfigureAwait(false);
            }
            return SuggestionEdit.Stale;
        }

        return RunInBackground(feature + " commit", async () =>
        {
            try
            {
                // A synchronous provider read can stall. The deadline decision must
                // be able to run independently of it, including while waiting for the edit lock.
                var result = SuggestionEdit.Stale;
                var wait = Remaining() - reserve;
                if (wait > TimeSpan.Zero)
                {
                    using var deadline = new CancellationTokenSource();
                    var timeout = Task.Delay(wait, deadline.Token);
                    var operation = Task.Run(ApplyAsync);
                    if (await Task.WhenAny(operation, timeout).ConfigureAwait(false) == timeout && phase.Cancel())
                    {
                        // No send can begin after cancellation wins the race.
                        _ = operation.ContinueWith(t => Logger.LogDebug(t.Exception, "Cancelled replacement ended."),
                            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                    }
                    else
                    {
                        await deadline.CancelAsync().ConfigureAwait(false);
                        result = await operation.ConfigureAwait(false);
                    }
                }
                // Only a proven no-op may return the key, while the queue is still ordered.
                if (result == SuggestionEdit.Stale && OwnsTarget() && Remaining() > TimeSpan.Zero
                    && Focus.Current is { } live && !live.HasSelection && !live.Capabilities.Composing
                    && canCapture(live) && Focus.ConfirmsSafety(live) && OwnsTarget() && Remaining() > TimeSpan.Zero)
                    hold.TryReturnInOrder();
                Logger.LogInformation("{Feature} replacement: {Result}", feature, result);
            }
            finally
            {
                phase.Cancel();
                Retire();
                hold.Release();
            }
        });
    }

    // Cancellation and the first send compete for a single irreversible transition.
    private sealed class CommitPhase(FocusedField source)
    {
        public FocusedField Source { get; } = source;
        private int _state;
        public bool Cancelled => Volatile.Read(ref _state) == 2;
        public bool Begin() => Interlocked.CompareExchange(ref _state, 1, 0) == 0;
        public bool Cancel() => Interlocked.CompareExchange(ref _state, 2, 0) == 0;
    }

    /// <summary>
    /// Runs work on the thread pool, so it never runs inside the hook callback, and logs a failure
    /// that would otherwise go unobserved.
    /// </summary>
    protected Task RunInBackground(string operation, Func<Task> work) => Task.Run(async () =>
    {
        try
        {
            await work().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "{Operation} failed.", operation);
        }
    });

    /// <inheritdoc cref="RunInBackground(string, Func{Task})"/>
    protected Task RunInBackground(string operation, Action work) => RunInBackground(operation, () =>
    {
        work();
        return Task.CompletedTask;
    });

    public void Dispose()
    {
        _hook.KeyEvent -= OnKeyEvent;
        _disposed = true;
        Interlocked.Exchange(ref _pending, null);
        Focus.FocusChanged -= ObserveFocus;
        OnDispose();
    }
}
