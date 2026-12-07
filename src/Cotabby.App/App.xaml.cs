using System.IO;
using System.Windows;
using System.Windows.Threading;
using Cotabby.App.Emoji;
using Cotabby.App.Hosting;
using Cotabby.App.Overlay;
using Cotabby.App.Tray;
using Cotabby.App.UI;
using static Cotabby.App.UI.Localization.UiText;

namespace Cotabby.App;

/// <summary>
/// Application entry point. The app normally starts in the system tray.
/// </summary>
public partial class App : Application
{
    /// <summary>
    /// Longest wait for the host to shut down. Exit blocks the UI thread for it, so a step stuck on
    /// in-flight work cannot keep the process alive forever.
    /// </summary>
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(8);

    private Mutex? _singleInstance;
    private AppHost? _host;
    private TrayController? _tray;
    private string? _startupLogPath;
    private InstanceShutdownSignal? _shutdownSignal;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        LaunchProfile profile;
        try
        {
            profile = LaunchProfile.Parse(e.Args);
        }
        catch (ArgumentException ex)
        {
            // No profile was selected: do not send an invalid isolated launch to the user's log.
            if (!e.Args.Contains("--quit", StringComparer.OrdinalIgnoreCase))
                MessageBox.Show(ex.Message, "Cotabby", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(2);
            return;
        }
        if (profile.QuitRequested)
        {
            // No host, model path, log, or settings are opened by a shutdown request.
            Shutdown(InstanceShutdownSignal.Request(profile) ? 0 : 2);
            return;
        }
        _startupLogPath = profile.LogPath;

        // Attached first, so a failure while the host is built is logged too.
        DispatcherUnhandledException += OnUiException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        _singleInstance = new Mutex(initiallyOwned: true, profile.MutexName, out bool createdNew);
        if (!createdNew)
        {
            _singleInstance.Dispose();
            _singleInstance = null;
            MessageBox.Show(T("Cotabby is already running. Check the system tray."),
                "Cotabby", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        try
        {
            if (profile.DataDirectory is not null)
                _shutdownSignal = new InstanceShutdownSignal(profile, () => Dispatcher.BeginInvoke(() => Shutdown()));
            if (profile.DataDirectory is { } directory)
            {
                Directory.CreateDirectory(directory);
                Environment.SetEnvironmentVariable("COTABBY_MODELS_DIR", profile.ModelsDirectory);
                Environment.SetEnvironmentVariable("COTABBY_DEBUG_LOG", "0");
            }
            // Realizing the windows now makes the first suggestion and the first popup instant.
            var overlay = Realized(new GhostOverlayWindow());
            var macroPreview = Realized(new GhostOverlayWindow());
            var emojiPopup = Realized(new EmojiPopupWindow());

            _host = new AppHost(SynchronizationContext.Current!, overlay, macroPreview, emojiPopup, profile.DataDirectory);
            try { _tray = new TrayController(_host); }
            catch (Exception ex)
            {
                Log(ex, "The system tray is unavailable; closing the settings window will exit Promptverse.");
            }
            _host.Coordinator.Start();
        }
        catch (Exception ex)
        {
            // Without a host there is no tray icon to quit from, so the process must not linger.
            string? logged = Log(ex, "Cotabby failed to start.");
            MessageBox.Show(
                F("Cotabby could not start: {0}", ex.Message) + (logged is null ? "" : F("\n\nDetails are in {0}", logged)),
                "Cotabby", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        _ = _host.LoadCachedModelAsync();

        if (_tray is null)
        {
            Dispatcher.BeginInvoke(() =>
            {
                var control = SettingsWindow.ShowOrFocus(_host);
                control.Closed += (_, _) => Shutdown();
            }, DispatcherPriority.Background);
        }
        else if (e.Args.Contains("--settings", StringComparer.OrdinalIgnoreCase))
        {
            Dispatcher.BeginInvoke(() => SettingsWindow.ShowOrFocus(_host), DispatcherPriority.Background);
        }
        else if (_host.Settings.ShowFirstRunWelcome)
        {
            Dispatcher.BeginInvoke(() => WelcomeWindow.ShowFor(_host), DispatcherPriority.Background);
        }
    }

    private static T Realized<T>(T window) where T : Window
    {
        window.Show();
        window.Hide();
        return window;
    }

    /// <summary>
    /// Shuts down synchronously. An async exit would return to WPF at its first await, and the
    /// dispatcher stops before the rest runs, so typing history, the model and the mutex were
    /// never released. The host is disposed on the thread pool, so steps that post back to the
    /// UI thread cannot deadlock against this wait.
    /// </summary>
    protected override void OnExit(ExitEventArgs e)
    {
        _shutdownSignal?.Dispose();
        _shutdownSignal = null;
        try
        {
            _tray?.Dispose();
        }
        catch (Exception ex)
        {
            Log(ex, "Disposing the tray icon failed.");
        }

        if (_host is { } host)
        {
            try
            {
                var disposal = Task.Run(async () => await host.DisposeAsync().ConfigureAwait(false));
                if (!disposal.Wait(ShutdownTimeout))
                {
                    Log(new TimeoutException($"Shutdown did not finish within {ShutdownTimeout.TotalSeconds:0} s."),
                        "Shutdown timed out.");
                }
            }
            catch (Exception ex)
            {
                Log(ex, "Shutdown failed.");
            }
        }

        if (_singleInstance is not null)
        {
            try
            {
                _singleInstance.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Not owned by this thread. Windows releases it when the process exits.
            }
            _singleInstance.Dispose();
            _singleInstance = null;
        }
        base.OnExit(e);
    }

    private void OnUiException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // A failed settings click must not take down the keyboard hook with it.
        e.Handled = true;
        Log(e.Exception, "Unhandled UI exception.");
    }

    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e) =>
        Log(e.ExceptionObject as Exception,
            e.IsTerminating ? "Unhandled exception. Cotabby is closing." : "Unhandled exception.");

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Log(e.Exception, "Unobserved task exception.");
        e.SetObserved();
    }

    /// <summary>
    /// Logs through the host when there is one, and straight to the log file otherwise, such as
    /// when the host failed to build or has already shut its logger down. Returns the file the
    /// line went to, or null when it could not be written.
    /// </summary>
    private string? Log(Exception? ex, string message)
    {
        try
        {
            if (_host is { } host && ex is not null)
            {
                host.LogError(ex, message);
                return host.ActiveLogPath;
            }
            string line = $"{DateTime.Now:HH:mm:ss.fff} fail: Cotabby.App[0] {message}{(ex is null ? "" : $" :: {ex}")}{Environment.NewLine}";
            if (_startupLogPath is null) return null;
            Directory.CreateDirectory(Path.GetDirectoryName(_startupLogPath)!);
            try
            {
                File.AppendAllText(_startupLogPath, line);
                return _startupLogPath;
            }
            catch (IOException)
            {
                // A half-built host may still hold the log open for writing.
                string crashLog = Path.ChangeExtension(_startupLogPath, ".crash.log");
                File.AppendAllText(crashLog, line);
                return crashLog;
            }
        }
        catch (Exception)
        {
            // The log itself is unavailable. There is nowhere left to report to.
            return null;
        }
    }
}
