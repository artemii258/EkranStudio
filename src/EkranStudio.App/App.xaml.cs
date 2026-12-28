using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using EkranStudio.App.Themes;
using EkranStudio.Core.Models;
using EkranStudio.Core.Recording;
using EkranStudio.Core.Storage;
using EkranStudio.Core.Updates;
using EkranStudio.Core.Utils;
using Microsoft.Win32;
using Sentry;

namespace EkranStudio.App;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\EkranStudio_SingleInstance_v1";
    private const string ShowWindowEventName = @"Local\EkranStudio_ShowWindow_v1";
    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(4);
    private static readonly string DefaultSentryDsn =
        Environment.GetEnvironmentVariable("EKRANSTUDIO_SENTRY_DSN")
        ?? "https://a18fab0442e00c789d52e718a8cb81b7@o4512644650762240.ingest.de.sentry.io/4512679856373840";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showWindowEvent;
    private DispatcherTimer? _initialUpdateTimer;
    private DispatcherTimer? _periodicUpdateTimer;
    private static DateTime _lastUpdateCheckUtc = DateTime.MinValue;
    private static readonly object _updateCheckLock = new();
    private static Task<UpdateCheckResult>? _activeUpdateCheckTask;
    private static int _updateDownloadRunning;
    private static CancellationTokenSource? _bgDownloadCts;
    private static Task? _bgDownloadTask;
    private static string? _autoInstallBlockedVersion;
    private static bool _sentryInitialized;
    private volatile bool _exiting;

    public static AppStore Store { get; private set; } = null!;
    public static AppLogger Logger { get; private set; } = null!;
    public static RecordingOrchestrator Orchestrator { get; private set; } = null!;
    public static UpdateService Updates { get; private set; } = null!;
    public static UpdateInfo? AvailableUpdate { get; private set; }
    public static UpdateCheckResult? LastUpdateCheckResult { get; private set; }
    public static DateTime? LastUpdateCheckCompletedLocal { get; private set; }
    public static string? PendingInstallerPath { get; private set; }
    public static string? PendingInstallerVersion { get; private set; }
    public static bool InstallOnExitRequested { get; set; }
    public static bool IsSentryEnabled => _sentryInitialized;

    /// <summary>Raised when a newer release is available. Second arg indicates whether to show the reminder toast.</summary>
    public static event Action<UpdateInfo, bool>? UpdateAvailable;

    /// <summary>Raised whenever an update check completes (success or error) so UI status always updates.</summary>
    public static event Action<UpdateCheckResult>? UpdateCheckCompleted;

    /// <summary>Raised when a background update installer has been downloaded and SHA-256 verified.</summary>
    public static event Action<UpdateInfo, string>? UpdateReady;

    /// <summary>Raised when idle background auto-update wants the app to quit cleanly after launching the silent installer.</summary>
    public static event Action? SilentRestartRequested;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        bool startMinimized = e.Args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));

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
        InitializeSentry();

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
            CaptureException(ex, "startup");
            MessageBox.Show(ex.Message, "ЭкранСтудио — ошибка запуска", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        Logger.Info(
            "App",
            $"Started v{UpdateService.GetCurrentAppVersion()} | {OsCompat.GetWindowsDisplayName()} | .NET {Environment.Version} | excludeFromCapture={OsCompat.SupportsExcludeFromCapture()} | ffmpeg={Orchestrator.FfmpegPath} | minimized={startMinimized} | sentry={_sentryInitialized}");

        DispatcherUnhandledException += (_, args) =>
        {
            Logger.Error("UnhandledUI", args.Exception.ToString());
            CaptureException(args.Exception, "unhandled_ui");
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                Logger.Error("UnhandledDomain", ex.ToString());
                CaptureException(ex, "unhandled_domain");
                FlushSentry();
            }
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Logger.Error("UnobservedTask", args.Exception.ToString());
            CaptureException(args.Exception, "unobserved_task");
            args.SetObserved();
        };

        var main = new MainWindow();
        MainWindow = main;
        if (!startMinimized)
        {
            main.Show();
        }
        else
        {
            // Keep window handle created for global hotkeys and tray restore, without flashing or stealing focus
            main.ShowActivated = false;
            main.ShowInTaskbar = false;
            main.Opacity = 0;
            main.Show();
            main.Hide();
            main.Opacity = 1;
            main.ShowInTaskbar = true;
            main.ShowActivated = true;
        }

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

    private static void InitializeSentry()
    {
        if (string.IsNullOrWhiteSpace(DefaultSentryDsn)) return;

        try
        {
            SentrySdk.Init(options =>
            {
                options.Dsn = DefaultSentryDsn;
                options.Release = $"ekranstudio@{UpdateService.GetCurrentAppVersion()}";
                options.Environment = Debugger.IsAttached ? "development" : "production";
                options.SendDefaultPii = false;
                options.AutoSessionTracking = true;
                options.TracesSampleRate = 0.0;
                options.IsGlobalModeEnabled = true;
                options.SetBeforeSend((ev, _) =>
                {
                    // Respect the live opt-out toggle immediately without restart
                    if (Store is not null && !Store.GetSettings().SendErrorReports)
                    {
                        return null;
                    }
                    ScrubEventPaths(ev);
                    return ev;
                });
            });

            SentrySdk.ConfigureScope(scope =>
            {
                scope.SetTag("os", OsCompat.GetWindowsDisplayName());
                scope.SetTag("dotnet", Environment.Version.ToString());
            });
            _sentryInitialized = true;
        }
        catch (Exception ex)
        {
            Logger?.Warn("Sentry", $"Failed to initialize Sentry: {ex.Message}");
        }
    }

    public static void CaptureException(Exception ex, string tag)
    {
        if (!_sentryInitialized) return;
        try
        {
            if (Store is not null && !Store.GetSettings().SendErrorReports) return;
            SentrySdk.CaptureException(ex, scope => scope.SetTag("area", tag));
        }
        catch
        {
            // Never crash inside telemetry
        }
    }

    private static void ScrubEventPaths(SentryEvent ev)
    {
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        string Scrub(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            if (!string.IsNullOrEmpty(localAppData)) s = s.Replace(localAppData, "<LOCALAPPDATA>", StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(appData)) s = s.Replace(appData, "<APPDATA>", StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(userProfile)) s = s.Replace(userProfile, "<USER>", StringComparison.OrdinalIgnoreCase);
            return s;
        }

        if (ev.Message?.Message is { } msg)
        {
            ev.Message.Message = Scrub(msg);
        }
        if (ev.SentryExceptions is { } exceptions)
        {
            foreach (var ex in exceptions)
            {
                if (ex.Value is { } val) ex.Value = Scrub(val);
            }
        }
    }

    private static void FlushSentry()
    {
        if (!_sentryInitialized) return;
        try { SentrySdk.FlushAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult(); } catch { /* ignore */ }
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
                _ = CheckForUpdatesNowAsync(manual: false, isStartup: true);
            }
        };
        _initialUpdateTimer.Start();

        // Poll wall-clock every 15 min + on resume from sleep so reminders & 4-hour checks survive sleep/hibernation
        _periodicUpdateTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(15) };
        _periodicUpdateTimer.Tick += (_, _) => MaybeRunScheduledUpdateTick();
        _periodicUpdateTimer.Start();

        SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume && !_exiting)
        {
            Dispatcher.BeginInvoke(MaybeRunScheduledUpdateTick);
        }
    }

    private void MaybeRunScheduledUpdateTick()
    {
        var settings = Store.GetSettings();
        if (!settings.AutoCheckUpdates) return;

        if (DateTime.UtcNow - _lastUpdateCheckUtc >= UpdateCheckInterval)
        {
            _ = CheckForUpdatesNowAsync(manual: false, isStartup: false);
            return;
        }

        if (AvailableUpdate is { IsUpdateAvailable: true } info && Orchestrator.Status == RecordingStatus.Idle)
        {
            if (TrySilentIdleAutoInstall(info)) return;

            if (UpdateService.ShouldShowUpdateReminder(info.LatestVersion, settings, DateTime.UtcNow, isStartup: false))
            {
                RecordReminderShown(info.LatestVersion);
                UpdateAvailable?.Invoke(info, true);
            }
        }
    }

    public static void TryRemindPendingUpdateAfterRecording()
    {
        if (AvailableUpdate is not { IsUpdateAvailable: true } info) return;
        if (Orchestrator.Status != RecordingStatus.Idle) return;

        var settings = Store.GetSettings();
        if (!UpdateService.ShouldShowUpdateReminder(info.LatestVersion, settings, DateTime.UtcNow, isStartup: false))
        {
            return;
        }

        RecordReminderShown(info.LatestVersion);
        UpdateAvailable?.Invoke(info, true);
    }

    public static void SnoozeUpdateReminder(TimeSpan duration)
    {
        Store.UpdateSettings(s => s.UpdateSnoozeUntilUtc = DateTime.UtcNow + duration);
    }

    public static void MarkAutoInstallBlockedForSession(string version)
    {
        _autoInstallBlockedVersion = version;
    }

    private static void RecordReminderShown(string latestVersion)
    {
        Store.UpdateSettings(s =>
        {
            bool isNew = !string.Equals(s.LastNotifiedUpdateVersion, latestVersion, StringComparison.OrdinalIgnoreCase);
            s.LastNotifiedUpdateVersion = latestVersion;
            s.LastUpdateToastUtc = DateTime.UtcNow;
            s.UpdateRemindCount = isNew ? 1 : s.UpdateRemindCount + 1;
            if (isNew)
            {
                s.UpdateSnoozeUntilUtc = null;
            }
        });
    }

    public static Task<UpdateCheckResult> CheckForUpdatesNowAsync(bool manual = false, bool isStartup = false, CancellationToken ct = default)
    {
        lock (_updateCheckLock)
        {
            if (_activeUpdateCheckTask is { IsCompleted: false } existing)
            {
                return existing;
            }
            var task = RunUpdateCheckCoreAsync(manual, isStartup, ct);
            _activeUpdateCheckTask = task;
            return task;
        }
    }

    private static async Task<UpdateCheckResult> RunUpdateCheckCoreAsync(bool manual, bool isStartup, CancellationToken ct)
    {
        try
        {
            var result = await Updates.CheckForUpdateAsync(ct: ct);
            LastUpdateCheckResult = result;
            LastUpdateCheckCompletedLocal = DateTime.Now;

            if (result.Success)
            {
                _lastUpdateCheckUtc = DateTime.UtcNow;

                if (result.Update is { IsUpdateAvailable: true } info)
                {
                    AvailableUpdate = info;
                    var settings = Store.GetSettings();

                    if (settings.AutoInstallUpdates)
                    {
                        _ = PreDownloadUpdateAsync(info);
                    }

                    bool showToast = !manual &&
                                     Orchestrator.Status == RecordingStatus.Idle &&
                                     UpdateService.ShouldShowUpdateReminder(info.LatestVersion, settings, DateTime.UtcNow, isStartup);
                    if (showToast)
                    {
                        RecordReminderShown(info.LatestVersion);
                    }

                    UpdateAvailable?.Invoke(info, showToast);
                }
            }

            UpdateCheckCompleted?.Invoke(result);
            return result;
        }
        finally
        {
            lock (_updateCheckLock)
            {
                _activeUpdateCheckTask = null;
            }
        }
    }

    public static void EnsurePreDownload(UpdateInfo info) => _ = PreDownloadUpdateAsync(info);

    public static async Task CancelBackgroundDownloadAsync()
    {
        CancellationTokenSource? cts;
        Task? task;
        cts = _bgDownloadCts;
        task = _bgDownloadTask;
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { /* ignore */ }
        }
        if (task is not null)
        {
            try { await task; } catch { /* ignore */ }
        }
    }

    private static Task PreDownloadUpdateAsync(UpdateInfo info)
    {
        if (string.Equals(PendingInstallerVersion, info.LatestVersion, StringComparison.OrdinalIgnoreCase) &&
            UpdateService.IsVerifiedInstallerReady(PendingInstallerPath, info.ExpectedSha256))
        {
            UpdateReady?.Invoke(info, PendingInstallerPath!);
            return Task.CompletedTask;
        }

        if (Interlocked.Exchange(ref _updateDownloadRunning, 1) == 1)
        {
            return _bgDownloadTask ?? Task.CompletedTask;
        }

        var cts = new CancellationTokenSource();
        _bgDownloadCts = cts;
        var task = RunPreDownloadCoreAsync(info, cts);
        _bgDownloadTask = task;
        return task;
    }

    private static async Task RunPreDownloadCoreAsync(UpdateInfo info, CancellationTokenSource cts)
    {
        try
        {
            var dl = await Updates.DownloadAndVerifyAsync(info, ct: cts.Token);
            if (dl.Success && !string.IsNullOrEmpty(dl.LocalFilePath))
            {
                PendingInstallerPath = dl.LocalFilePath;
                PendingInstallerVersion = info.LatestVersion;
                UpdateReady?.Invoke(info, dl.LocalFilePath);
                TrySilentIdleAutoInstall(info);
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled cleanly by foreground update click
        }
        catch (Exception ex)
        {
            Logger.Warn("Update", $"Background pre-download failed: {ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(_bgDownloadCts, cts)) _bgDownloadCts = null;
            _bgDownloadTask = null;
            cts.Dispose();
            Interlocked.Exchange(ref _updateDownloadRunning, 0);
        }
    }

    private static bool TrySilentIdleAutoInstall(UpdateInfo info)
    {
        if (!Store.GetSettings().AutoInstallUpdates) return false;
        if (Orchestrator.Status != RecordingStatus.Idle) return false;
        if (string.Equals(_autoInstallBlockedVersion, info.LatestVersion, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.Equals(PendingInstallerVersion, info.LatestVersion, StringComparison.OrdinalIgnoreCase)) return false;
        if (!UpdateService.IsVerifiedInstallerReady(PendingInstallerPath, info.ExpectedSha256)) return false;

        bool hiddenInTray = false;
        Current?.Dispatcher.Invoke(() =>
        {
            hiddenInTray = Current.MainWindow is { IsVisible: false };
        });
        if (!hiddenInTray) return false;

        Logger.Info("Update", $"Launching silent idle background update to v{info.LatestVersion}");
        if (UpdateService.LaunchInstaller(PendingInstallerPath!, silent: true, autoRelaunch: true, startMinimized: true))
        {
            SilentRestartRequested?.Invoke();
            return true;
        }

        _autoInstallBlockedVersion = info.LatestVersion;
        Logger.Warn("Update", $"Silent idle auto-install launch failed/canceled for v{info.LatestVersion}; deferring.");
        return false;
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
        FlushSentry();
        base.OnExit(e);
    }
}
