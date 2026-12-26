using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using EkranStudio.App.Themes;
using EkranStudio.Core.Recording;
using EkranStudio.Core.Storage;
using EkranStudio.Core.Updates;
using EkranStudio.Core.Utils;
using Microsoft.Win32;

namespace EkranStudio.App;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\EkranStudio_SingleInstance_v1";
    private const string ShowWindowEventName = @"Local\EkranStudio_ShowWindow_v1";
    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(12);

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showWindowEvent;
    private DispatcherTimer? _initialUpdateTimer;
    private DispatcherTimer? _periodicUpdateTimer;
    private static DateTime _lastUpdateCheckUtc = DateTime.MinValue;
    private static int _updateCheckRunning;
    private volatile bool _exiting;

    public static AppStore Store { get; private set; } = null!;
    public static AppLogger Logger { get; private set; } = null!;
    public static RecordingOrchestrator Orchestrator { get; private set; } = null!;
    public static UpdateService Updates { get; private set; } = null!;
    public static UpdateInfo? AvailableUpdate { get; private set; }

    /// <summary>Raised when a newer release is available. Second arg indicates whether to show the one-time toast.</summary>
    public static event Action<UpdateInfo, bool>? UpdateAvailable;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            // Wake the already-running instance (e.g. minimized in tray) and exit cleanly
            try
            {
                using var evt = EventWaitHandle.OpenExisting(ShowWindowEventName);
                evt.Set();
            }
            catch
            {
                // ignore if event not ready yet
            }
            Shutdown(0);
            return;
        }

        _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEventName);

        Store = new AppStore();
        Logger = new AppLogger(Store.UserDataDir);
        ThemeManager.Apply(Store.GetSettings().Theme);
        Updates = new UpdateService(Logger);
        UpdateService.CleanupOldDownloads(Logger);

        try
        {
            Orchestrator = new RecordingOrchestrator(Store, Logger);
        }
        catch (Exception ex)
        {
            Logger.Error("Startup", $"Failed to initialize orchestrator: {ex}");
            MessageBox.Show(ex.Message, "ЭкранСтудио — ошибка запуска", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        Logger.Info(
            "App",
            $"Started v{UpdateService.GetCurrentAppVersion()} | {OsCompat.GetWindowsDisplayName()} | .NET {Environment.Version} | excludeFromCapture={OsCompat.SupportsExcludeFromCapture()} | ffmpeg={Orchestrator.FfmpegPath}");

        DispatcherUnhandledException += (_, args) =>
        {
            Logger.Error("UnhandledUI", args.Exception.ToString());
            args.Handled = true;
        };

        var main = new MainWindow();
        MainWindow = main;
        main.Show();

        StartUpdateScheduler();

        var wakeupThread = new Thread(() =>
        {
            while (!_exiting && _showWindowEvent is not null)
            {
                try
                {
                    if (_showWindowEvent.WaitOne(500) && !_exiting)
                    {
                        Dispatcher.BeginInvoke(() => main.RestoreFromSecondInstance());
                    }
                }
                catch
                {
                    break;
                }
            }
        })
        {
            IsBackground = true,
            Name = "EkranStudio-SingleInstanceWake",
        };
        wakeupThread.Start();
    }

    private void StartUpdateScheduler()
    {
        // Initial delayed check shortly after launch so startup stays instant
        _initialUpdateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _initialUpdateTimer.Tick += (_, _) =>
        {
            _initialUpdateTimer?.Stop();
            if (Store.GetSettings().AutoCheckUpdates)
            {
                _ = CheckForUpdatesNowAsync(manual: false);
            }
        };
        _initialUpdateTimer.Start();

        // Poll wall-clock every 30 min + on resume from sleep so the 12-hour interval survives sleep/hibernation
        _periodicUpdateTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
        _periodicUpdateTimer.Tick += (_, _) => MaybeRunScheduledUpdateCheck();
        _periodicUpdateTimer.Start();

        SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume && !_exiting)
        {
            Dispatcher.BeginInvoke(MaybeRunScheduledUpdateCheck);
        }
    }

    private static void MaybeRunScheduledUpdateCheck()
    {
        if (!Store.GetSettings().AutoCheckUpdates) return;
        if (DateTime.UtcNow - _lastUpdateCheckUtc >= UpdateCheckInterval)
        {
            _ = CheckForUpdatesNowAsync(manual: false);
        }
    }

    public static async Task<UpdateCheckResult> CheckForUpdatesNowAsync(bool manual = false, CancellationToken ct = default)
    {
        if (Interlocked.Exchange(ref _updateCheckRunning, 1) == 1)
        {
            return new UpdateCheckResult(Success: false, Update: AvailableUpdate, ErrorMessage: "Проверка уже выполняется...");
        }

        try
        {
            var result = await Updates.CheckForUpdateAsync(ct: ct);
            if (!result.Success)
            {
                // Do NOT stamp _lastUpdateCheckUtc on transient network failure (e.g. Wi-Fi waking after sleep)
                // so the 30-min timer retries cleanly instead of waiting 12 hours!
                return result;
            }

            _lastUpdateCheckUtc = DateTime.UtcNow;

            if (result.Update is { IsUpdateAvailable: true } info)
            {
                AvailableUpdate = info;
                var settings = Store.GetSettings();
                bool firstTimeForVersion = !string.Equals(
                    settings.LastNotifiedUpdateVersion,
                    info.LatestVersion,
                    StringComparison.OrdinalIgnoreCase);

                if (firstTimeForVersion)
                {
                    Store.UpdateSettings(s => s.LastNotifiedUpdateVersion = info.LatestVersion);
                }

                // Persistent banner shows always; toast shows strictly once per new version (and not on manual check)
                bool showToast = !manual && firstTimeForVersion;
                UpdateAvailable?.Invoke(info, showToast);
            }

            return result;
        }
        finally
        {
            Interlocked.Exchange(ref _updateCheckRunning, 0);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _exiting = true;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _initialUpdateTimer?.Stop();
        _periodicUpdateTimer?.Stop();
        try { _showWindowEvent?.Set(); } catch { /* ignore */ }
        try { _showWindowEvent?.Dispose(); } catch { /* ignore */ }
        _showWindowEvent = null;
        try { Updates?.Dispose(); } catch { /* ignore */ }
        try { Orchestrator?.Dispose(); } catch { /* ignore */ }
        try { _singleInstanceMutex?.ReleaseMutex(); } catch { /* ignore */ }
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
