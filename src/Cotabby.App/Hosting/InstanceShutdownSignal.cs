namespace Cotabby.App.Hosting;

/// <summary>Graceful shutdown for an explicitly selected isolated profile in this Windows session.</summary>
internal sealed class InstanceShutdownSignal : IDisposable
{
    private readonly EventWaitHandle _event;
    private readonly RegisteredWaitHandle _wait;

    public InstanceShutdownSignal(LaunchProfile profile, Action shutdown)
    {
        if (profile.DataDirectory is null) throw new ArgumentException("An explicit profile is required.");
        _event = new EventWaitHandle(false, EventResetMode.AutoReset, profile.MutexName + ".Quit");
        _wait = ThreadPool.RegisterWaitForSingleObject(_event, (_, _) => shutdown(), null, Timeout.Infinite, executeOnlyOnce: true);
    }

    public static bool Request(LaunchProfile profile)
    {
        if (profile.DataDirectory is null) return false;
        try
        {
            using var signal = EventWaitHandle.OpenExisting(profile.MutexName + ".Quit");
            return signal.Set();
        }
        catch (WaitHandleCannotBeOpenedException) { return false; }
    }

    public void Dispose()
    {
        _wait.Unregister(null);
        _event.Dispose();
    }
}
