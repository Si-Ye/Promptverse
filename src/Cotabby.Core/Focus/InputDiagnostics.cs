namespace Cotabby.Core.Focus;

/// <summary>Only finite categories cross the diagnostic boundary. Never pass text, keys or handles.</summary>
public enum InputSignal
{
    NoFocus, UnsupportedControl, WaitingForAccessibility, ReadOnly, Editor,
    Protected, Excluded, Selection, HostSuggestion, Offscreen,
    NoText, NoCaret, Caret, NativeCaret, TextReady,
    Composing, CommitMissing, Committed,
    EngineWaiting, Requested, Response, EmptyResponse, RequestFailed,
    Filtered, TargetChanged, NoLayout, Shown, Obscured,
    AcceptPressed, KeyReturned, Written, WriteFailed, Confirmed, Unconfirmed,
}

/// <summary>A user-started, process-local count of observations, not a keystroke history.</summary>
public sealed class InputDiagnostics(TimeProvider? clock = null)
{
    private sealed class Session(long start)
    {
        public readonly long Start = start;
        public readonly int[] Counts = new int[Enum.GetValues<InputSignal>().Length];
        public volatile bool Stopped;
    }

    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(60);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private volatile Session? _session;

    public bool Recording => _session is { } s && Active(s);
    public void Start() => _session = new Session(_clock.GetTimestamp());
    public void Clear() => _session = null;

    public void Stop()
    {
        if (_session is { } s) s.Stopped = true;
    }

    public void Record(InputSignal signal)
    {
        var s = _session;
        if (s is not null && (uint)signal < s.Counts.Length && Active(s))
            Interlocked.Increment(ref s.Counts[(int)signal]);
    }

    private bool Active(Session s) => !s.Stopped && _clock.GetElapsedTime(s.Start) < Duration;

    public IReadOnlyList<(InputSignal Signal, int Count)> Snapshot()
    {
        var s = _session;
        if (s is null) return [];
        List<(InputSignal, int)> counts = [];
        for (int i = 0; i < s.Counts.Length; i++)
        {
            int count = Volatile.Read(ref s.Counts[i]);
            if (count > 0) counts.Add(((InputSignal)i, count));
        }
        return counts;
    }
}
