namespace Cotabby.Core.Tests.Input;

/// <summary>A clock whose timers fire when the test moves it past their time.</summary>
internal sealed class ManualTime : TimeProvider
{
    private readonly List<ManualTimer> _timers = [];
    private readonly object _gate = new();
    private long _now = 1_000_000;

    public override long TimestampFrequency => 1000;

    public override long GetTimestamp() => Interlocked.Read(ref _now);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, () => callback(state));
        timer.Change(dueTime, period);
        lock (_gate) _timers.Add(timer);
        return timer;
    }

    public void Advance(TimeSpan by, bool dispatchTimers = true)
    {
        Interlocked.Add(ref _now, (long)by.TotalMilliseconds);
        if (!dispatchTimers) return;
        List<ManualTimer> dueTimers = [];
        lock (_gate)
        {
            foreach (var timer in _timers)
            {
                if (timer.DueAt is { } due && due <= _now)
                {
                    timer.DueAt = null;
                    dueTimers.Add(timer);
                }
            }
        }
        foreach (var timer in dueTimers) timer.Fire();
    }

    private sealed class ManualTimer(ManualTime time, Action fire) : ITimer
    {
        public long? DueAt { get; set; }

        public void Fire() => fire();

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (time._gate) DueAt = dueTime == Timeout.InfiniteTimeSpan ? null : time.GetTimestamp() + (long)dueTime.TotalMilliseconds;
            return true;
        }

        public void Dispose() { lock (time._gate) DueAt = null; }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
