using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using EkranStudio.App.Services;
using EkranStudio.App.Themes;
using EkranStudio.App.Windows;
using EkranStudio.Core.Capture;
using EkranStudio.Core.Encoding;
using EkranStudio.Core.Models;
using EkranStudio.Core.Updates;
using EkranStudio.Core.Utils;
using CaptureMode = EkranStudio.Core.Models.CaptureMode;
using WinForms = System.Windows.Forms;
using WpfClipboard = System.Windows.Clipboard;

namespace EkranStudio.App;

public partial class MainWindow : Window
{
    private AppSettings _settings;
    private List<MonitorInfoItem> _monitors = [];
    private List<WindowInfoItem> _windows = [];
    private List<AudioDeviceItem> _mics = [];
    private readonly GlobalHotkeyService _hotkeys = new();
    private readonly TrayManager _tray = new();
    private readonly MicLevelMonitor _micMonitor = new();
    private readonly InputActivityMonitor _inputMonitor = new();
    private readonly DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromSeconds(2.5) };

    private readonly Action<UpdateInfo, bool> _onUpdateAvailableHandler;
    private readonly Action<UpdateCheckResult> _onUpdateCheckCompletedHandler;
    private readonly Action<UpdateInfo, string> _onUpdateReadyHandler;
    private readonly Action _onSilentRestartRequestedHandler;
    private readonly Action<RecordingStateSnapshot> _onStateChangedHandler;
    private readonly Action<RecordingItem, IReadOnlyList<string>> _onRecordingSavedHandler;
    private readonly Action<string> _onUnexpectedStopHandler;
    private DispatcherTimer? _postRecordReminderTimer;

    private RegionBorderWindow? _borderWindow;
    private CountdownWindow? _countdownWindow;
    private FloatingBarWindow? _floatingBar;
    private KeystrokeHudWindow? _keystrokeHud;
    private PostRecordToastWindow? _postToast;
    private UpdateToastWindow? _updateToast;
    private CancellationTokenSource? _updateCts;
    private bool _isUpdating;
    private readonly List<RegionSelectorWindow> _selectors = [];

    private CancellationTokenSource? _countdownCts;
    private bool _isInitializing = true;
    private bool _isTransitioning;
    private bool _isQuitting;
    private HotkeyAction? _capturingAction;
    private Button? _capturingButton;
    private TextBlock? _capturingError;

    public MainWindow()
    {
        InitializeComponent();
        _settings = App.Store.GetSettings();

        _tray.ShowRequested += () => Dispatcher.Invoke(ShowAndActivate);
        _tray.UpdateRequested += () => Dispatcher.Invoke(() =>
        {
            ShowAndActivate();
            if (App.AvailableUpdate is { IsUpdateAvailable: true } upd)
            {
                _ = StartUpdateInstallAsync(upd);
            }
        });
        _tray.ToggleRecordingRequested += () => Dispatcher.Invoke(() => _ = ToggleRecordingAsync());
        _tray.TogglePauseRequested += () => Dispatcher.Invoke(() => App.Orchestrator.TogglePause());
        _tray.SelectRegionRequested += () => Dispatcher.Invoke(() => OpenRegionSelectors(false));
        _tray.ToggleMicRequested += () => Dispatcher.Invoke(() => App.Orchestrator.ToggleMicMute());
        _tray.OpenFolderRequested += () => Dispatcher.Invoke(OpenOutputFolder);
        _tray.QuitRequested += () => Dispatcher.Invoke(QuitApplication);

        _hotkeys.HotkeyPressed += action => Dispatcher.Invoke(() => HandleHotkey(action));
        _inputMonitor.MouseClicked += (x, y, isRight) => App.Orchestrator.NotifyMouseClick(x, y, isRight);
        _inputMonitor.KeystrokeFormatted += label => Dispatcher.BeginInvoke(() => _keystrokeHud?.ShowKeystroke(label));

        _onUpdateAvailableHandler = (info, showToast) => Dispatcher.BeginInvoke(() => OnUpdateAvailable(info, showToast));
        _onUpdateCheckCompletedHandler = res => Dispatcher.BeginInvoke(() => ApplyUpdateCheckResultToStatus(res));
        _onUpdateReadyHandler = (info, _) => Dispatcher.BeginInvoke(() => OnUpdateReady(info));
        _onSilentRestartRequestedHandler = () => Dispatcher.BeginInvoke(() =>
        {
            if (_isQuitting) return;
            _isQuitting = true;
            CleanupAll();
            Application.Current.Shutdown();
        });
        _onStateChangedHandler = state => Dispatcher.BeginInvoke(() => ApplyRecordingState(state));
        _onRecordingSavedHandler = (item, warnings) => Dispatcher.BeginInvoke(() => OnRecordingSaved(item, warnings));
        _onUnexpectedStopHandler = msg => Dispatcher.BeginInvoke(() => _ = HandleUnexpectedStopAsync(msg));

        App.UpdateAvailable += _onUpdateAvailableHandler;
        App.UpdateCheckCompleted += _onUpdateCheckCompletedHandler;
        App.UpdateReady += _onUpdateReadyHandler;
        App.SilentRestartRequested += _onSilentRestartRequestedHandler;
        App.Orchestrator.StateChanged += _onStateChangedHandler;
        App.Orchestrator.RecordingSaved += _onRecordingSavedHandler;
        App.Orchestrator.UnexpectedStop += _onUnexpectedStopHandler;

        _micMonitor.LevelChanged += level => Dispatcher.BeginInvoke(() =>
        {
            double maxW = 120.0;
            MicVuFill.Width = Math.Clamp(level, 0.0, 1.0) * maxW;
            MicVuFill.Fill = level > 0.85
                ? (Brush)Application.Current.Resources["RecBrush"]
                : level > 0.6
                    ? (Brush)Application.Current.Resources["WarnBrush"]
                    : (Brush)Application.Current.Resources["OkBrush"];
        });

        _previewTimer.Tick += (_, _) =>
        {
            if (IsActive && IsVisible && WindowState != WindowState.Minimized &&
                RecorderView.Visibility == Visibility.Visible &&
                App.Orchestrator.Status == RecordingStatus.Idle)
            {
                _ = RefreshPreviewAsync();
            }
        };

        Loaded += OnLoaded;
        Deactivated += (_, _) => { if (_capturingAction is not null) CancelHotkeyCapture(); };
        Activated += (_, _) =>
        {
            if (!_isInitializing && IsLoaded &&
                RecorderView.Visibility == Visibility.Visible &&
                App.Orchestrator.Status == RecordingStatus.Idle)
            {
                _ = RefreshPreviewAsync();
            }
        };
        StateChanged += (_, _) => SyncWindowChromeState();
        PreviewKeyDown += OnMainPreviewKeyDown;
    }

    private void SyncWindowChromeState()
    {
        bool maximized = WindowState == WindowState.Maximized;
        MaxBtn.Content = maximized ? "❐" : "□";
        RootChromeBorder.Padding = maximized ? new Thickness(7) : new Thickness(0);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _hotkeys.Attach(this);
        _hotkeys.Apply(_settings.Hotkeys);
        SyncWindowChromeState();

        PopulateStaticControls();
        RefreshSourcesAndMics();
        SyncUiFromSettings();
        RebuildThemeCards();
        RebuildHotkeysPanel();
        RefreshLibrary();
        UpdateDiagnosticsText();
        UpdateMicMonitor();
        if (App.LastUpdateCheckResult is { } lastCheck)
        {
            ApplyUpdateCheckResultToStatus(lastCheck);
        }

        _isInitializing = false;
        _previewTimer.Start();
        _ = RefreshPreviewAsync();
        // Warm hardware encoder probe once in the background so recording starts with 0 probe lag
        _ = FfmpegPipeEncoder.WarmupHardwareProbeAsync(App.Orchestrator.FfmpegPath, App.Logger)
            .ContinueWith(_ => Dispatcher.BeginInvoke(UpdateDiagnosticsText));
    }

    private void PopulateStaticControls()
    {
        QuickThemeCombo.Items.Clear();
        foreach (var theme in ThemeDefinition.All)
        {
            QuickThemeCombo.Items.Add(new ComboBoxItem { Content = theme.Name, Tag = theme.Id });
        }
    }

    private void SyncUiFromSettings()
    {
        bool wasInit = _isInitializing;
        _isInitializing = true;

        SelectComboByTag(QuickThemeCombo, _settings.Theme);
        ModeScreen.IsChecked = _settings.Mode == CaptureMode.Screen;
        ModeRegion.IsChecked = _settings.Mode == CaptureMode.Region;
        ModeWindow.IsChecked = _settings.Mode == CaptureMode.Window;

        SysAudioToggle.IsChecked = _settings.RecordSystemAudio;
        MicToggle.IsChecked = _settings.RecordMic;
        MicCombo.IsEnabled = _settings.RecordMic;

        SelectComboByTag(FormatCombo, _settings.Format.ToString());
        SelectComboByTag(FpsCombo, _settings.Fps.ToString());
        SelectComboByTag(CountdownCombo, _settings.CountdownSeconds.ToString());
        SelectComboByTag(QualityCombo, _settings.Quality.ToString());
        SelectComboByTag(BackendCombo, _settings.CaptureBackend.ToString());
        SelectComboByTag(EncoderCombo, _settings.EncoderMode.ToString());

        OptSoundCue.IsChecked = _settings.PlaySoundCue;
        OptHideMain.IsChecked = _settings.HideMainWindowOnRecord;
        OptFloatingBar.IsChecked = _settings.ShowFloatingBar;
        OptHideBarFromCapture.IsChecked = _settings.HideFloatingBarFromCapture;
        OptRegionBorder.IsChecked = _settings.ShowRegionBorder;
        OptTrayClose.IsChecked = _settings.MinimizeToTrayOnClose;
        OptOpenFolder.IsChecked = _settings.OpenFolderAfterSave;
        OptAutoCopy.IsChecked = _settings.AutoCopyToClipboard;
        OptPostToast.IsChecked = _settings.ShowPostRecordToast;
        OptHighlightClicks.IsChecked = _settings.HighlightClicks;
        OptKeystrokeHud.IsChecked = _settings.ShowKeystrokeHud;
        OptMicNoiseGate.IsChecked = _settings.MicNoiseGate;
        OptAutoCheckUpdates.IsChecked = _settings.AutoCheckUpdates;
        OptAutoInstallUpdates.IsChecked = _settings.AutoInstallUpdates;
        OptSendErrorReports.IsChecked = _settings.SendErrorReports;

        OutputDirText.Text = _settings.OutputDir;
        RecHotkeyHint.Text = HotkeyUtils.FormatDisplay(_settings.Hotkeys.ToggleRecording);

        UpdateSourceVisibility();
        _isInitializing = wasInit;
    }

    private void RefreshSourcesAndMics()
    {
        bool wasInit = _isInitializing;
        _isInitializing = true;

        _monitors = SourceEnumerator.GetMonitors();
        _windows = SourceEnumerator.GetWindows();
        _mics = WasapiAudioMixer.GetMicrophones();

        MicCombo.Items.Clear();
        foreach (var mic in _mics)
        {
            MicCombo.Items.Add(new ComboBoxItem { Content = mic.Name, Tag = mic.Id });
        }
        SelectComboByTag(MicCombo, _settings.MicDeviceId);
        if (MicCombo.SelectedIndex < 0 && MicCombo.Items.Count > 0) MicCombo.SelectedIndex = 0;

        RebuildSourceCombo();
        _isInitializing = wasInit;
    }

    private void RebuildSourceCombo()
    {
        SourceCombo.Items.Clear();
        if (_settings.Mode == CaptureMode.Screen)
        {
            foreach (var m in _monitors)
            {
                SourceCombo.Items.Add(new ComboBoxItem { Content = m.DisplayName, Tag = m.DeviceName });
            }
            SelectComboByTag(SourceCombo, _settings.SelectedMonitorId);
            if (SourceCombo.SelectedIndex < 0 && SourceCombo.Items.Count > 0)
            {
                SourceCombo.SelectedIndex = 0;
                _settings.SelectedMonitorId = _monitors[0].DeviceName;
            }
        }
        else if (_settings.Mode == CaptureMode.Window)
        {
            foreach (var w in _windows)
            {
                string label = string.IsNullOrEmpty(w.ProcessName) ? w.Title : $"{w.Title}  —  {w.ProcessName}";
                SourceCombo.Items.Add(new ComboBoxItem { Content = label, Tag = w.Handle.ToString() });
            }
            SelectComboByTag(SourceCombo, _settings.SelectedWindowHandle.ToString());
            if (SourceCombo.SelectedIndex < 0 && SourceCombo.Items.Count > 0)
            {
                SourceCombo.SelectedIndex = 0;
                _settings.SelectedWindowHandle = _windows[0].Handle;
            }
        }
    }

    private void UpdateSourceVisibility()
    {
        bool isRegion = _settings.Mode == CaptureMode.Region;
        SourceCombo.Visibility = isRegion ? Visibility.Collapsed : Visibility.Visible;
        RegionControls.Visibility = isRegion ? Visibility.Visible : Visibility.Collapsed;
        if (isRegion)
        {
            if (_settings.LastRegion is RegionRect r)
            {
                RegionSummaryText.Text = $"{RegionMath.MakeEven(r.Width)} × {RegionMath.MakeEven(r.Height)} px  ({r.X}, {r.Y})";
            }
            else
            {
                RegionSummaryText.Text = "Область не выбрана";
            }
        }
    }

    private bool _previewInFlight;

    private async Task RefreshPreviewAsync()
    {
        if (_previewInFlight) return;
        _previewInFlight = true;

        var mode = _settings.Mode;
        var monitor = GetActiveMonitor();
        var region = _settings.LastRegion;
        IntPtr hwnd = new(_settings.SelectedWindowHandle);
        IntPtr mainHwnd = Win32WindowUtils.GetHandle(this);
        bool temporarilyExclude = mode is CaptureMode.Screen or CaptureMode.Region
                                  && mainHwnd != IntPtr.Zero
                                  && IsVisible
                                  && OsCompat.SupportsExcludeFromCapture()
                                  && App.Orchestrator.Status == RecordingStatus.Idle;

        byte[]? png = null;
        try
        {
            if (temporarilyExclude)
            {
                // Hide EkranStudio itself from screen preview so it sees cleanly behind itself (no hall-of-mirrors!)
                OsCompat.TrySetExcludeFromCapture(mainHwnd, true);
                await Task.Delay(35);
            }

            png = await Task.Run(() => SourceEnumerator.CapturePreviewPng(mode, monitor, region, hwnd, 1280));
        }
        finally
        {
            if (temporarilyExclude)
            {
                OsCompat.TrySetExcludeFromCapture(mainHwnd, false);
            }
            _previewInFlight = false;
        }

        if (png is { Length: > 0 })
        {
            var bmp = new BitmapImage();
            using (var ms = new MemoryStream(png))
            {
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
            }
            bmp.Freeze();
            PreviewImage.Source = bmp;
            PreviewEmptyText.Visibility = Visibility.Collapsed;
        }
        else
        {
            PreviewImage.Source = null;
            PreviewEmptyText.Visibility = Visibility.Visible;
        }

        PreviewInfoText.Text = mode switch
        {
            CaptureMode.Screen when monitor is not null => $"{monitor.Width} × {monitor.Height}  ·  {Math.Round(monitor.ScaleFactor * 100)}%",
            CaptureMode.Region when region is not null => $"{RegionMath.MakeEven(region.Width)} × {RegionMath.MakeEven(region.Height)}",
            CaptureMode.Window => _windows.FirstOrDefault(w => w.Handle == _settings.SelectedWindowHandle) is { } wi
                ? $"{wi.Width} × {wi.Height}"
                : "Окно не выбрано",
            _ => "—",
        };
    }

    private MonitorInfoItem? GetActiveMonitor()
    {
        return _monitors.FirstOrDefault(m => string.Equals(m.DeviceName, _settings.SelectedMonitorId, StringComparison.OrdinalIgnoreCase))
               ?? _monitors.FirstOrDefault();
    }

    private void UpdateMicMonitor()
    {
        if (_settings.RecordMic && App.Orchestrator.Status == RecordingStatus.Idle && IsVisible)
        {
            _micMonitor.Start(_settings.MicDeviceId);
        }
        else
        {
            _micMonitor.Stop();
        }
    }

    private void SaveAndApplySettings()
    {
        _settings = App.Store.SaveSettings(_settings);
        RecHotkeyHint.Text = HotkeyUtils.FormatDisplay(_settings.Hotkeys.ToggleRecording);
        UpdateDiagnosticsText();
    }

    private void OnDismissMessage(object sender, RoutedEventArgs e) => MessageBar.Visibility = Visibility.Collapsed;

    private void ShowMessage(string text, bool isError = false)
    {
        MessageBarText.Text = text;
        MessageBar.Background = (Brush)Application.Current.Resources[isError ? "RecSoftBrush" : "AccentSoftBrush"];
        MessageBar.BorderBrush = (Brush)Application.Current.Resources[isError ? "RecBrush" : "AccentBrush"];
        MessageBar.Visibility = Visibility.Visible;

        if (!isError)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (MessageBarText.Text == text) MessageBar.Visibility = Visibility.Collapsed;
            };
            timer.Start();
        }
    }

    // --- Navigation & Window Chrome ---
    private void OnNavChanged(object sender, RoutedEventArgs e)
    {
        if (RecorderView is null || LibraryView is null || SettingsView is null) return;
        if (_capturingAction is not null && TabSettings.IsChecked != true) CancelHotkeyCapture();
        RecorderView.Visibility = TabRecorder.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        LibraryView.Visibility = TabLibrary.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = TabSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        if (TabLibrary.IsChecked == true) RefreshLibrary();
        if (TabSettings.IsChecked == true) { RebuildHotkeysPanel(); UpdateDiagnosticsText(); }
        if (TabRecorder.IsChecked == true) _ = RefreshPreviewAsync();
    }

    private void OnQuickThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing || QuickThemeCombo.SelectedItem is not ComboBoxItem item) return;
        string themeId = item.Tag?.ToString() ?? "tokyo-night";
        ApplyTheme(themeId);
    }

    private void ApplyTheme(string themeId)
    {
        _settings.Theme = themeId;
        ThemeManager.Apply(themeId);
        SaveAndApplySettings();
        _isInitializing = true;
        SelectComboByTag(QuickThemeCombo, themeId);
        _isInitializing = false;
        RebuildThemeCards();
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        if (_settings.MinimizeToTrayOnClose && !_isQuitting)
        {
            Hide();
            _micMonitor.Stop();
        }
        else
        {
            QuitApplication();
        }
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_settings.MinimizeToTrayOnClose && !_isQuitting)
        {
            e.Cancel = true;
            Hide();
            _micMonitor.Stop();
        }
        else if (!_isQuitting && App.Orchestrator.Status is RecordingStatus.Recording or RecordingStatus.Paused)
        {
            e.Cancel = true;
            QuitApplication();
        }
        else
        {
            CleanupAll();
        }
    }

    public void RestoreFromSecondInstance() => ShowAndActivate();

    private void ShowAndActivate()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        UpdateMicMonitor();
    }

    private void QuitApplication()
    {
        if (_isQuitting) return;
        if (App.Orchestrator.Status is RecordingStatus.Recording or RecordingStatus.Paused)
        {
            _ = FinishRecordingAndQuitAsync();
            return;
        }
        if (App.Orchestrator.Status == RecordingStatus.Countdown)
        {
            CancelCountdown();
        }
        TryLaunchPendingUpdateOnExit();
        _isQuitting = true;
        CleanupAll();
        Application.Current.Shutdown();
    }

    private async Task FinishRecordingAndQuitAsync()
    {
        _isQuitting = true;
        try
        {
            await StopRecordingAsync();
        }
        catch
        {
            // Ignore shutdown save errors
        }
        TryLaunchPendingUpdateOnExit();
        CleanupAll();
        Application.Current.Shutdown();
    }

    private void TryLaunchPendingUpdateOnExit()
    {
        if (App.AvailableUpdate is not { IsUpdateAvailable: true } upd) return;
        if (!_settings.AutoInstallUpdates && !App.InstallOnExitRequested) return;
        if (!string.Equals(App.PendingInstallerVersion, upd.LatestVersion, StringComparison.OrdinalIgnoreCase)) return;
        if (!UpdateService.IsVerifiedInstallerReady(App.PendingInstallerPath, upd.ExpectedSha256)) return;

        App.Logger.Info("Update", $"Applying silent update v{upd.LatestVersion} on exit (no relaunch).");
        UpdateService.LaunchInstaller(App.PendingInstallerPath!, silent: true, autoRelaunch: false, startMinimized: false);
    }

    private void CleanupAll()
    {
        _previewTimer.Stop();
        _postRecordReminderTimer?.Stop();
        _updateCts?.Cancel();
        _updateCts?.Dispose();
        _updateCts = null;
        _countdownCts?.Cancel();
        _countdownCts?.Dispose();
        _countdownCts = null;

        App.UpdateAvailable -= _onUpdateAvailableHandler;
        App.UpdateCheckCompleted -= _onUpdateCheckCompletedHandler;
        App.UpdateReady -= _onUpdateReadyHandler;
        App.SilentRestartRequested -= _onSilentRestartRequestedHandler;
        App.Orchestrator.StateChanged -= _onStateChangedHandler;
        App.Orchestrator.RecordingSaved -= _onRecordingSavedHandler;
        App.Orchestrator.UnexpectedStop -= _onUnexpectedStopHandler;

        _inputMonitor.Dispose();
        _micMonitor.Dispose();
        CloseRegionSelectors();
        _borderWindow?.Close();
        _countdownWindow?.Close();
        _floatingBar?.Close();
        _keystrokeHud?.Close();
        _postToast?.Close();
        _updateToast?.Close();
        _hotkeys.Dispose();
        _tray.Dispose();
    }

    // --- Recording Controls ---
    private void OnModeChanged(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        _settings.Mode = ModeRegion.IsChecked == true ? CaptureMode.Region
            : ModeWindow.IsChecked == true ? CaptureMode.Window
            : CaptureMode.Screen;

        _isInitializing = true;
        RebuildSourceCombo();
        UpdateSourceVisibility();
        _isInitializing = false;

        SaveAndApplySettings();
        _ = RefreshPreviewAsync();
    }

    private void OnSourceSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing || SourceCombo.SelectedItem is not ComboBoxItem item) return;
        string tag = item.Tag?.ToString() ?? string.Empty;
        if (_settings.Mode == CaptureMode.Screen) _settings.SelectedMonitorId = tag;
        else if (_settings.Mode == CaptureMode.Window && long.TryParse(tag, out long h)) _settings.SelectedWindowHandle = h;
        SaveAndApplySettings();
        _ = RefreshPreviewAsync();
    }

    private void OnRefreshSources(object sender, RoutedEventArgs e)
    {
        RefreshSourcesAndMics();
        UpdateSourceVisibility();
        _ = RefreshPreviewAsync();
    }

    private void OnAudioSettingChanged(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        _settings.RecordSystemAudio = SysAudioToggle.IsChecked == true;
        SaveAndApplySettings();
    }

    private void OnMicToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        _settings.RecordMic = MicToggle.IsChecked == true;
        MicCombo.IsEnabled = _settings.RecordMic;
        SaveAndApplySettings();
        UpdateMicMonitor();
    }

    private void OnMicDeviceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing || MicCombo.SelectedItem is not ComboBoxItem item) return;
        _settings.MicDeviceId = item.Tag?.ToString() ?? "default";
        SaveAndApplySettings();
        UpdateMicMonitor();
    }

    private void OnQuickParamChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (FormatCombo.SelectedItem is ComboBoxItem fItem && Enum.TryParse<VideoFormat>(fItem.Tag?.ToString(), out var fmt))
            _settings.Format = fmt;
        if (FpsCombo.SelectedItem is ComboBoxItem fpsItem && int.TryParse(fpsItem.Tag?.ToString(), out int fps))
            _settings.Fps = fps;
        if (CountdownCombo.SelectedItem is ComboBoxItem cdItem && int.TryParse(cdItem.Tag?.ToString(), out int cd))
            _settings.CountdownSeconds = cd;
        SaveAndApplySettings();
    }

    private void OnSelectRegion(object sender, RoutedEventArgs e) => OpenRegionSelectors(false);
    private void OnStartClick(object sender, RoutedEventArgs e) => _ = StartRecordingAsync();
    private void OnPauseClick(object sender, RoutedEventArgs e) => App.Orchestrator.TogglePause();
    private void OnStopClick(object sender, RoutedEventArgs e) => _ = StopRecordingAsync();

    private void HandleHotkey(HotkeyAction action)
    {
        switch (action)
        {
            case HotkeyAction.ToggleRecording:
                _ = ToggleRecordingAsync();
                break;
            case HotkeyAction.TogglePause:
                if (App.Orchestrator.Status is RecordingStatus.Recording or RecordingStatus.Paused)
                    App.Orchestrator.TogglePause();
                break;
            case HotkeyAction.SelectRegion:
                if (App.Orchestrator.Status == RecordingStatus.Idle)
                    OpenRegionSelectors(false);
                break;
            case HotkeyAction.ToggleMic:
                if (App.Orchestrator.Status is RecordingStatus.Recording or RecordingStatus.Paused)
                    App.Orchestrator.ToggleMicMute();
                break;
        }
    }

    private async Task ToggleRecordingAsync()
    {
        var st = App.Orchestrator.Status;
        if (st == RecordingStatus.Idle) await StartRecordingAsync();
        else if (st is RecordingStatus.Countdown) CancelCountdown();
        else if (st is RecordingStatus.Recording or RecordingStatus.Paused) await StopRecordingAsync();
    }

    private void CancelCountdown()
    {
        // Single-owner teardown: cancelling _countdownCts triggers StartRecordingAsync's OperationCanceledException handler
        try { _countdownCts?.Cancel(); } catch { /* ignore */ }
    }

    private async Task StartRecordingAsync(RegionRect? overrideRegion = null)
    {
        if (_isTransitioning || App.Orchestrator.Status != RecordingStatus.Idle) return;
        _isTransitioning = true;
        StartRecBtn.IsEnabled = false;

        try
        {
            MessageBar.Visibility = Visibility.Collapsed;
            // Always refresh monitor list so runtime display/DPI changes never misplace crops or overlays
            _monitors = SourceEnumerator.GetMonitors();

            var mode = overrideRegion is not null ? CaptureMode.Region : _settings.Mode;
            var region = overrideRegion ?? _settings.LastRegion;

            if (mode == CaptureMode.Region && region is null)
            {
                OpenRegionSelectors(true);
                return;
            }

            MonitorInfoItem? monitor = mode == CaptureMode.Region && region is not null
                ? _monitors.FirstOrDefault(m => string.Equals(m.DeviceName, region.MonitorId, StringComparison.OrdinalIgnoreCase)) ?? GetActiveMonitor()
                : GetActiveMonitor();

            IntPtr windowHandle = mode == CaptureMode.Window ? new IntPtr(_settings.SelectedWindowHandle) : IntPtr.Zero;
            if (mode == CaptureMode.Window)
            {
                if (windowHandle == IntPtr.Zero || !SourceEnumerator.IsWindow(windowHandle))
                {
                    ShowMessage("Выбранное окно закрыто или недоступно. Выберите окно заново.", true);
                    RefreshSourcesAndMics();
                    return;
                }
                if (SourceEnumerator.IsIconic(windowHandle))
                {
                    ShowMessage("Выбранное окно свёрнуто. Разверните его перед началом записи.", true);
                    return;
                }
            }

            _micMonitor.Stop();
            _countdownCts = new CancellationTokenSource();
            var ct = _countdownCts.Token;

            // Warm up capture + WASAPI + FFmpeg Named Pipes IN PARALLEL with the countdown!
            // Frame 0 is intentionally refreshed AFTER countdown & window hide inside BeginRecording().
            var prepareTask = Task.Run(() => App.Orchestrator.PrepareAsync(_settings, mode, monitor, region, windowHandle, ct), ct);
            _ = prepareTask.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);

            try
            {
                // Show dashed border preview right away in region mode
                if (mode == CaptureMode.Region && region is not null && _settings.ShowRegionBorder)
                {
                    EnsureBorderWindow();
                    _borderWindow!.ShowForRegion(region, paused: true);
                }

                if (_settings.CountdownSeconds > 0)
                {
                    EnsureCountdownWindow();
                    int areaL = region is not null && mode == CaptureMode.Region ? region.MonitorLeft + region.X : (monitor?.Left ?? 0);
                    int areaT = region is not null && mode == CaptureMode.Region ? region.MonitorTop + region.Y : (monitor?.Top ?? 0);
                    int areaW = region is not null && mode == CaptureMode.Region ? region.Width : (monitor?.Width ?? 1920);
                    int areaH = region is not null && mode == CaptureMode.Region ? region.Height : (monitor?.Height ?? 1080);

                    _countdownWindow!.PositionCenteredIn(areaL, areaT, areaW, areaH);

                    for (int i = _settings.CountdownSeconds; i >= 1; i--)
                    {
                        ct.ThrowIfCancellationRequested();
                        App.Orchestrator.SetCountdownState(i);
                        _countdownWindow.ShowDigit(i, 1000);
                        if (_settings.PlaySoundCue) StudioSoundCue.PlayTick();
                        await Task.Delay(1000, ct);
                    }
                }

                // On slow PCs where FFmpeg/D3D init outlasts the countdown, show "Подготовка..." instead of freezing on "1"
                if (!prepareTask.IsCompleted && _settings.CountdownSeconds > 0 && _countdownWindow is not null)
                {
                    _countdownWindow.ShowPreparing();
                }

                var session = await prepareTask;
                ct.ThrowIfCancellationRequested();

                // ALWAYS hide countdown & main window BEFORE DWM flush and BeginRecording()
                // so neither ever leaks into Frame 0 on ANY Windows 10/11 PC or GDI fallback!
                _countdownWindow?.CloseSafely();
                if (_settings.HideMainWindowOnRecord) Hide();

                if (mode == CaptureMode.Region && region is not null && _settings.ShowRegionBorder)
                {
                    EnsureBorderWindow();
                    _borderWindow!.ShowForRegion(region, paused: false);
                }

                // Play start chime BEFORE BeginRecording() — also gives DWM ~250 ms to finish removing CountdownWindow & MainWindow
                if (_settings.PlaySoundCue)
                {
                    await StudioSoundCue.PlayStartAsync();
                    ct.ThrowIfCancellationRequested();
                }
                else
                {
                    await Task.Delay(80, ct);
                }

                // Instant start at t = 0 with a freshly flushed post-countdown Frame 0
                if (_settings.HighlightClicks || _settings.ShowKeystrokeHud)
                {
                    _inputMonitor.Start(_settings.HighlightClicks, _settings.ShowKeystrokeHud);
                }
                App.Orchestrator.BeginRecording();

                if (_settings.ShowKeystrokeHud)
                {
                    EnsureKeystrokeHud();
                    int hudL, hudT, hudW, hudH;
                    if (mode == CaptureMode.Window && windowHandle != IntPtr.Zero)
                    {
                        (hudL, hudT, hudW, hudH) = Win32WindowUtils.GetExtendedWindowBounds(windowHandle);
                        if (session.Capturer.BackendName.StartsWith("WGC", StringComparison.OrdinalIgnoreCase))
                        {
                            session.Warnings.Add("Индикатор клавиш виден на экране, но в режиме «Окно (GPU)» не попадает внутрь файла.");
                        }
                    }
                    else if (region is not null && mode == CaptureMode.Region)
                    {
                        hudL = region.MonitorLeft + region.X;
                        hudT = region.MonitorTop + region.Y;
                        hudW = region.Width;
                        hudH = region.Height;
                    }
                    else
                    {
                        hudL = monitor?.Left ?? 0;
                        hudT = monitor?.Top ?? 0;
                        hudW = monitor?.Width ?? 1920;
                        hudH = monitor?.Height ?? 1080;
                    }
                    _keystrokeHud!.PositionInArea(hudL, hudT, hudW, hudH);
                }

                if (_settings.ShowFloatingBar)
                {
                    EnsureFloatingBar();
                    _floatingBar!.ShowNearBottom(_settings.HideFloatingBarFromCapture, monitor);
                    _floatingBar.UpdateState(App.Orchestrator.GetCurrentSnapshot());
                }

                if (session.Warnings.Count > 0)
                {
                    ShowMessage(session.Warnings[0], isError: false);
                }
            }
            catch (OperationCanceledException)
            {
                _inputMonitor.Stop();
                _keystrokeHud?.HideHud();
                _countdownWindow?.CloseSafely();
                _borderWindow?.Hide();
                App.Orchestrator.Abort();
                ShowAndActivate();
            }
            catch (Exception ex)
            {
                _inputMonitor.Stop();
                _keystrokeHud?.HideHud();
                _countdownWindow?.CloseSafely();
                _borderWindow?.Hide();
                App.Orchestrator.Abort();
                ShowAndActivate();
                ShowMessage(ex.Message, isError: true);
                App.Logger.Error("StartRecording", ex.ToString());
            }
        }
        finally
        {
            _countdownCts?.Dispose();
            _countdownCts = null;
            _isTransitioning = false;
            if (App.Orchestrator.Status == RecordingStatus.Idle)
            {
                StartRecBtn.IsEnabled = true;
            }
        }
    }

    private async Task StopRecordingAsync()
    {
        if (_isTransitioning) return;
        _isTransitioning = true;
        _inputMonitor.Stop();
        _keystrokeHud?.HideHud();
        _floatingBar?.Hide();
        _borderWindow?.Hide();
        _countdownWindow?.CloseSafely();

        // Keep desktop clean if post-record toast is enabled and main window was hidden
        if (!_isQuitting && (!_settings.ShowPostRecordToast || !_settings.HideMainWindowOnRecord))
        {
            ShowAndActivate();
        }

        try
        {
            await App.Orchestrator.StopAsync();
        }
        catch (Exception ex)
        {
            ShowAndActivate();
            ShowMessage(ex.Message, isError: true);
        }
        finally
        {
            _isTransitioning = false;
            // Play stop chime AFTER WASAPI loopback has stopped so it never leaks into the recording tail
            if (!_isQuitting && _settings.PlaySoundCue) StudioSoundCue.PlayStop();
        }
        UpdateMicMonitor();
        UpdateDiagnosticsText();
    }

    private async Task HandleUnexpectedStopAsync(string message)
    {
        _inputMonitor.Stop();
        _keystrokeHud?.HideHud();
        _floatingBar?.Hide();
        _borderWindow?.Hide();
        _countdownWindow?.CloseSafely();
        ShowAndActivate();
        try { await App.Orchestrator.StopAsync(); } catch { /* ignore */ }
        ShowMessage(message, isError: true);
        UpdateMicMonitor();
    }

    private void OnRecordingSaved(RecordingItem item, IReadOnlyList<string> warnings)
    {
        bool copied = false;
        if (_settings.AutoCopyToClipboard)
        {
            copied = CopyFileToClipboard(item.FilePath);
        }

        if (_isQuitting) return;

        RefreshLibrary();

        if (_settings.ShowPostRecordToast)
        {
            EnsurePostToast();
            _postToast!.ShowForRecording(item, copied);
        }

        string copySuffix = copied ? " · скопировано в буфер" : string.Empty;
        string warnSuffix = warnings.Count > 0 ? $"  ({warnings[0]})" : string.Empty;
        ShowMessage($"Сохранено: {item.FileName} · {FormatUtils.FormatBytes(item.SizeBytes)}{copySuffix}{warnSuffix}", isError: false);
        if (_settings.OpenFolderAfterSave && File.Exists(item.FilePath))
        {
            try { Process.Start("explorer.exe", $"/select,\"{item.FilePath}\""); } catch { /* ignore */ }
        }

        // Gently remind about any pending update after recording completes
        if (App.AvailableUpdate is { IsUpdateAvailable: true })
        {
            _postRecordReminderTimer?.Stop();
            _postRecordReminderTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            _postRecordReminderTimer.Tick += (_, _) =>
            {
                _postRecordReminderTimer?.Stop();
                App.TryRemindPendingUpdateAfterRecording();
            };
            _postRecordReminderTimer.Start();
        }
    }

    private void ApplyRecordingState(RecordingStateSnapshot state)
    {
        _tray.UpdateStatus(state.Status);
        _floatingBar?.UpdateState(state);

        bool active = state.Status is RecordingStatus.Recording or RecordingStatus.Paused;
        bool busy = state.Status is RecordingStatus.Processing or RecordingStatus.Countdown;

        StartRecGroup.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        StartRecBtn.IsEnabled = !busy;
        PauseRecBtn.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        StopRecBtn.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        ActiveTimerText.Visibility = active ? Visibility.Visible : Visibility.Collapsed;

        ActiveTimerText.Text = FormatUtils.FormatDuration(state.ElapsedSec);
        PauseRecBtn.Content = state.Status == RecordingStatus.Paused ? "Продолжить" : "Пауза";

        ModeScreen.IsEnabled = !active && !busy;
        ModeRegion.IsEnabled = !active && !busy;
        ModeWindow.IsEnabled = !active && !busy;
        SourceCombo.IsEnabled = !active && !busy;
        FormatCombo.IsEnabled = !active && !busy;
        FpsCombo.IsEnabled = !active && !busy;
        CountdownCombo.IsEnabled = !active && !busy;
        SysAudioToggle.IsEnabled = !active && !busy;
        MicToggle.IsEnabled = !active && !busy;
        MicCombo.IsEnabled = !active && !busy && _settings.RecordMic;

        if (state.Status is RecordingStatus.Recording or RecordingStatus.Paused)
        {
            _borderWindow?.SetPaused(state.Status == RecordingStatus.Paused);
        }

        if (state.Status == RecordingStatus.Idle)
        {
            HeaderStatusBadge.Visibility = Visibility.Collapsed;
        }
        else
        {
            HeaderStatusBadge.Visibility = Visibility.Visible;
            HeaderStatusText.Text = state.Status switch
            {
                RecordingStatus.Countdown => $"Отсчёт {state.CountdownValue}",
                RecordingStatus.Recording => $"REC {FormatUtils.FormatDuration(state.ElapsedSec)}",
                RecordingStatus.Paused => "Пауза",
                RecordingStatus.Processing => "Сохранение...",
                _ => string.Empty,
            };
        }
    }

    // --- Overlays ---
    private void OpenRegionSelectors(bool autoStart)
    {
        CloseRegionSelectors();
        _monitors = SourceEnumerator.GetMonitors();
        foreach (var mon in _monitors)
        {
            var sel = new RegionSelectorWindow(mon, _settings.LastRegion, autoStart);
            sel.RegionConfirmed += (region, startNow) =>
            {
                CloseRegionSelectors();
                _settings.LastRegion = region;
                _settings.Mode = CaptureMode.Region;
                SyncUiFromSettings();
                SaveAndApplySettings();
                _ = RefreshPreviewAsync();
                if (startNow)
                {
                    _ = StartRecordingAsync(region);
                }
                else
                {
                    ShowAndActivate();
                }
            };
            sel.Cancelled += () =>
            {
                CloseRegionSelectors();
                ShowAndActivate();
            };
            sel.ShowOnMonitor();
            _selectors.Add(sel);
        }
    }

    private void CloseRegionSelectors()
    {
        foreach (var s in _selectors)
        {
            try { s.Close(); } catch { /* ignore */ }
        }
        _selectors.Clear();
    }

    private void EnsureBorderWindow()
    {
        _borderWindow ??= new RegionBorderWindow();
    }

    private void EnsureCountdownWindow()
    {
        _countdownWindow ??= new CountdownWindow();
    }

    private void EnsureFloatingBar()
    {
        if (_floatingBar is not null) return;
        _floatingBar = new FloatingBarWindow();
        _floatingBar.ToggleMicRequested += () => App.Orchestrator.ToggleMicMute();
        _floatingBar.TogglePauseRequested += () => App.Orchestrator.TogglePause();
        _floatingBar.StopRequested += () => _ = StopRecordingAsync();
    }

    private void EnsureKeystrokeHud()
    {
        _keystrokeHud ??= new KeystrokeHudWindow();
    }

    private void EnsurePostToast()
    {
        if (_postToast is not null) return;
        _postToast = new PostRecordToastWindow();
        _postToast.PlayRequested += item =>
        {
            ShowAndActivate();
            OpenPlayer(item, openTrim: false);
        };
        _postToast.TrimRequested += item =>
        {
            ShowAndActivate();
            OpenPlayer(item, openTrim: true);
        };
        _postToast.CopyRequested += item =>
        {
            if (CopyFileToClipboard(item.FilePath))
            {
                _postToast.MarkCopied();
                ShowMessage("Файл скопирован — можно вставить по Ctrl+V", isError: false);
            }
        };
        _postToast.OpenFolderRequested += item =>
        {
            try { Process.Start("explorer.exe", $"/select,\"{item.FilePath}\""); } catch { /* ignore */ }
        };
        _postToast.DeleteRequested += item =>
        {
            App.Store.RemoveRecording(item.Id, deleteFile: true);
            RefreshLibrary();
        };
    }

    private static bool CopyFileToClipboard(string filePath)
    {
        if (!File.Exists(filePath)) return false;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                WpfClipboard.SetFileDropList(new StringCollection { filePath });
                return true;
            }
            catch
            {
                Thread.Sleep(40);
            }
        }
        return false;
    }

    // --- Library View (NO GIF) ---
    private void RefreshLibrary()
    {
        var items = App.Store.GetRecordings();
        LibraryCountText.Text = $"({items.Count})";
        LibraryGrid.Children.Clear();
        LibraryEmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var item in items)
        {
            LibraryGrid.Children.Add(BuildRecordingCard(item));
        }
    }

    private UIElement BuildRecordingCard(RecordingItem item)
    {
        var card = new Border
        {
            Width = 248,
            Margin = new Thickness(0, 0, 8, 10),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
        };
        card.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

        var stack = new StackPanel();

        // Thumbnail (guarded so one corrupt jpg never breaks the Library tab)
        var thumbGrid = new Grid { Height = 136, Background = Brushes.Black, Cursor = Cursors.Hand };
        if (!string.IsNullOrEmpty(item.ThumbnailPath) && File.Exists(item.ThumbnailPath))
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(item.ThumbnailPath);
                bmp.EndInit();
                bmp.Freeze();
                thumbGrid.Children.Add(new Image { Source = bmp, Stretch = Stretch.UniformToFill });
            }
            catch
            {
                // Ignore corrupt thumbnail
            }
        }

        var fmtBadge = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(6),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(5, 1, 5, 1),
            Background = new SolidColorBrush(Color.FromArgb(190, 18, 20, 24)),
            Child = new TextBlock { Text = item.Format.ToString().ToUpperInvariant(), FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White },
        };
        thumbGrid.Children.Add(fmtBadge);

        var durBadge = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(6),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(5, 1, 5, 1),
            Background = new SolidColorBrush(Color.FromArgb(195, 18, 20, 24)),
            Child = new TextBlock { Text = FormatUtils.FormatDuration(item.DurationSec), FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White },
        };
        thumbGrid.Children.Add(durBadge);
        thumbGrid.MouseLeftButtonUp += (_, _) => OpenPlayer(item);
        stack.Children.Add(thumbGrid);

        // Info + buttons (sized cleanly so all 5 actions fit inside 248px card with room to spare)
        var infoPanel = new StackPanel { Margin = new Thickness(8, 7, 8, 7) };
        var titleBlock = new TextBlock
        {
            Text = item.FileName,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = item.FileName,
        };
        titleBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        infoPanel.Children.Add(titleBlock);

        var metaBlock = new TextBlock
        {
            Text = $"{item.Width}×{item.Height} · {FormatUtils.FormatBytes(item.SizeBytes)} · {item.CreatedAt:dd MMM}",
            FontSize = 10.5,
            Margin = new Thickness(0, 2, 0, 7),
        };
        metaBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        infoPanel.Children.Add(metaBlock);

        var actions = new DockPanel();
        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(rightBtns, Dock.Right);

        var delBtn = new Button
        {
            Content = "✕",
            ToolTip = "Удалить в корзину",
            Width = 24,
            Height = 23,
            Padding = new Thickness(0),
            FontSize = 10.5,
            Style = (Style)Application.Current.Resources["FlatButton"],
        };
        delBtn.Click += (_, _) =>
        {
            if (MessageBox.Show($"Удалить файл «{item.FileName}» в корзину?", "Удаление записи", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                App.Store.RemoveRecording(item.Id, deleteFile: true);
                RefreshLibrary();
            }
        };
        rightBtns.Children.Add(delBtn);
        actions.Children.Add(rightBtns);

        var leftBtns = new StackPanel { Orientation = Orientation.Horizontal };
        var playBtn = MakeTinyButton("Открыть", "Воспроизвести / обрезать");
        playBtn.Padding = new Thickness(6, 0, 6, 0);
        playBtn.Margin = new Thickness(0, 0, 3, 0);
        playBtn.Click += (_, _) => OpenPlayer(item);
        var copyBtn = MakeTinyButton("Копия", "Копировать файл в буфер (Ctrl+V)");
        copyBtn.Padding = new Thickness(6, 0, 6, 0);
        copyBtn.Margin = new Thickness(0, 0, 3, 0);
        copyBtn.Click += (_, _) =>
        {
            if (CopyFileToClipboard(item.FilePath))
            {
                ShowMessage($"Скопировано в буфер: {item.FileName}", isError: false);
            }
        };
        var folderBtn = MakeTinyButton("Папка", "Показать в Проводнике");
        folderBtn.Padding = new Thickness(6, 0, 6, 0);
        folderBtn.Margin = new Thickness(0, 0, 3, 0);
        folderBtn.Click += (_, _) =>
        {
            try { Process.Start("explorer.exe", $"/select,\"{item.FilePath}\""); } catch { /* ignore */ }
        };
        var renameBtn = MakeTinyButton("Имя", "Переименовать");
        renameBtn.Padding = new Thickness(6, 0, 6, 0);
        renameBtn.Click += (_, _) => PromptRename(item);
        leftBtns.Children.Add(playBtn);
        leftBtns.Children.Add(copyBtn);
        leftBtns.Children.Add(folderBtn);
        leftBtns.Children.Add(renameBtn);
        actions.Children.Add(leftBtns);

        infoPanel.Children.Add(actions);
        stack.Children.Add(infoPanel);
        card.Child = stack;
        return card;
    }

    private Button MakeTinyButton(string text, string tooltip)
    {
        var btn = new Button
        {
            Content = text,
            ToolTip = tooltip,
            Height = 23,
            Padding = new Thickness(7, 0, 7, 0),
            FontSize = 11,
            Style = (Style)Application.Current.Resources["FlatButton"],
        };
        return btn;
    }

    private void OpenPlayer(RecordingItem item, bool openTrim = false)
    {
        if (!File.Exists(item.FilePath))
        {
            RefreshLibrary();
            return;
        }
        var player = new VideoPlayerWindow(item, openTrim) { Owner = this };
        player.TrimmedClipCreated += _ => RefreshLibrary();
        player.ShowDialog();
    }

    private void PromptRename(RecordingItem item)
    {
        var dlg = new Window
        {
            Title = "Переименовать запись",
            Width = 360,
            Height = 140,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
        };
        dlg.SetResourceReference(BackgroundProperty, "BgBrush");

        var sp = new StackPanel { Margin = new Thickness(14) };
        var box = new TextBox
        {
            Text = Path.GetFileNameWithoutExtension(item.FileName),
            Height = 28,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(6, 0, 6, 0),
            Margin = new Thickness(0, 0, 0, 10),
        };
        sp.Children.Add(box);

        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new Button { Content = "Сохранить", Width = 92, Height = 28, Margin = new Thickness(0, 0, 6, 0), IsDefault = true, Style = (Style)Application.Current.Resources["AccentButton"] };
        var cancel = new Button { Content = "Отмена", Width = 78, Height = 28, IsCancel = true, Style = (Style)Application.Current.Resources["FlatButton"] };
        ok.Click += (_, _) =>
        {
            try
            {
                App.Store.RenameRecording(item.Id, box.Text);
                RefreshLibrary();
                dlg.Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Ошибка", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        row.Children.Add(ok);
        row.Children.Add(cancel);
        sp.Children.Add(row);
        dlg.Content = sp;
        box.Focus();
        box.SelectAll();
        dlg.ShowDialog();
    }

    private void OnOpenOutputFolder(object sender, RoutedEventArgs e) => OpenOutputFolder();

    private void OpenOutputFolder()
    {
        try
        {
            Directory.CreateDirectory(_settings.OutputDir);
            Process.Start("explorer.exe", _settings.OutputDir);
        }
        catch { /* ignore */ }
    }

    // --- Settings View ---
    private void RebuildThemeCards()
    {
        ThemeCardsGrid.Children.Clear();
        for (int i = 0; i < ThemeDefinition.All.Count; i++)
        {
            var theme = ThemeDefinition.All[i];
            bool isLast = i == ThemeDefinition.All.Count - 1;
            bool active = string.Equals(theme.Id, _settings.Theme, StringComparison.OrdinalIgnoreCase);
            var card = new Border
            {
                Margin = isLast ? new Thickness(0) : new Thickness(0, 0, 8, 0),
                Padding = new Thickness(9),
                CornerRadius = new CornerRadius(7),
                BorderThickness = new Thickness(active ? 1.5 : 1),
                Cursor = Cursors.Hand,
            };
            card.SetResourceReference(Border.BackgroundProperty, active ? "AccentSoftBrush" : "SurfaceBrush");
            card.SetResourceReference(Border.BorderBrushProperty, active ? "AccentBrush" : "BorderBrush");

            var sp = new StackPanel();
            var swatchRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            foreach (var hex in new[] { theme.Bg, theme.Surface, theme.Accent })
            {
                swatchRow.Children.Add(new Border
                {
                    Width = 18,
                    Height = 14,
                    CornerRadius = new CornerRadius(3),
                    Margin = new Thickness(0, 0, 4, 0),
                    Background = new SolidColorBrush(ThemeManager.ParseColor(hex)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(60, 128, 128, 128)),
                    BorderThickness = new Thickness(1),
                });
            }
            sp.Children.Add(swatchRow);

            var nameBlock = new TextBlock { Text = theme.Name, FontSize = 12, FontWeight = FontWeights.SemiBold };
            nameBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            sp.Children.Add(nameBlock);

            var descBlock = new TextBlock { Text = theme.Description, FontSize = 10, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) };
            descBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            sp.Children.Add(descBlock);

            card.Child = sp;
            string tid = theme.Id;
            card.MouseLeftButtonUp += (_, _) => ApplyTheme(tid);
            ThemeCardsGrid.Children.Add(card);
        }
    }

    private void RebuildHotkeysPanel()
    {
        HotkeysPanel.Children.Clear();
        foreach (HotkeyAction action in Enum.GetValues<HotkeyAction>())
        {
            string val = _settings.Hotkeys.Get(action);
            bool ok = _hotkeys.Statuses.TryGetValue(action, out bool st) ? st : true;

            var border = new Border
            {
                Margin = new Thickness(0, 0, 0, 6),
                Padding = new Thickness(12, 8, 10, 8),
                CornerRadius = new CornerRadius(7),
                BorderThickness = new Thickness(1),
            };
            border.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
            border.SetResourceReference(Border.BorderBrushProperty, (!string.IsNullOrEmpty(val) && !ok) ? "WarnBrush" : "BorderBrush");

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock { Text = HotkeyUtils.GetActionTitle(action), FontSize = 12, FontWeight = FontWeights.Medium };
            title.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            left.Children.Add(title);

            var errText = new TextBlock
            {
                Text = (!string.IsNullOrEmpty(val) && !ok) ? "Занята другой программой в Windows." : string.Empty,
                FontSize = 10.5,
                Visibility = (!string.IsNullOrEmpty(val) && !ok) ? Visibility.Visible : Visibility.Collapsed,
                Margin = new Thickness(0, 2, 0, 0),
            };
            errText.SetResourceReference(TextBlock.ForegroundProperty, "WarnBrush");
            left.Children.Add(errText);
            Grid.SetColumn(left, 0);
            grid.Children.Add(left);

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var keyBtn = new Button
            {
                Content = HotkeyUtils.FormatDisplay(val),
                MinWidth = 148,
                Height = 28,
                Style = (Style)Application.Current.Resources["FlatButton"],
            };
            var capturedAction = action;
            keyBtn.Click += (_, _) => StartHotkeyCapture(capturedAction, keyBtn, errText);
            right.Children.Add(keyBtn);

            if (!string.IsNullOrEmpty(val))
            {
                var clearBtn = new Button
                {
                    Content = "✕",
                    Width = 28,
                    Height = 28,
                    Padding = new Thickness(0),
                    Margin = new Thickness(5, 0, 0, 0),
                    ToolTip = "Отключить",
                    Style = (Style)Application.Current.Resources["FlatButton"],
                };
                clearBtn.Click += (_, _) =>
                {
                    _settings.Hotkeys.Set(capturedAction, string.Empty);
                    _hotkeys.Apply(_settings.Hotkeys);
                    SaveAndApplySettings();
                    RebuildHotkeysPanel();
                };
                right.Children.Add(clearBtn);
            }

            Grid.SetColumn(right, 1);
            grid.Children.Add(right);
            border.Child = grid;
            HotkeysPanel.Children.Add(border);
        }
    }

    private void StartHotkeyCapture(HotkeyAction action, Button btn, TextBlock errText)
    {
        _capturingAction = action;
        _capturingButton = btn;
        _capturingError = errText;
        btn.Content = "Нажмите клавиши...";
        errText.Visibility = Visibility.Collapsed;
        _hotkeys.Pause();
        Focus();
    }

    private void OnMainPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_capturingAction is not HotkeyAction action || _capturingButton is null) return;

        e.Handled = true;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape)
        {
            CancelHotkeyCapture();
            return;
        }

        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
        {
            return;
        }

        var parts = new List<string>();
        var mods = Keyboard.Modifiers;
        if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");

        string? keyName = KeyToCanonicalName(key);
        if (keyName is null) return;
        parts.Add(keyName);

        string candidate = string.Join("+", parts);
        if (HotkeyUtils.Parse(candidate) is null) return;

        var conflict = HotkeyUtils.FindConflict(_settings.Hotkeys, action, candidate);
        if (conflict is not null)
        {
            if (_capturingError is not null)
            {
                _capturingError.Text = $"Уже занято действием «{HotkeyUtils.GetActionTitle(conflict.Value)}».";
                _capturingError.Visibility = Visibility.Visible;
            }
            return;
        }

        _settings.Hotkeys.Set(action, candidate);
        CancelHotkeyCapture();
        _hotkeys.Apply(_settings.Hotkeys);
        SaveAndApplySettings();
        RebuildHotkeysPanel();
    }

    private void CancelHotkeyCapture()
    {
        _capturingAction = null;
        _capturingButton = null;
        _capturingError = null;
        _hotkeys.Resume();
        RebuildHotkeysPanel();
    }

    private static string? KeyToCanonicalName(Key key)
    {
        if (key is >= Key.A and <= Key.Z) return key.ToString();
        if (key is >= Key.D0 and <= Key.D9) return ((char)('0' + (key - Key.D0))).ToString();
        if (key is >= Key.F1 and <= Key.F24) return key.ToString();
        return key switch
        {
            Key.Space => "Space",
            Key.Enter => "Enter",
            Key.Tab => "Tab",
            Key.Back => "Backspace",
            Key.Delete => "Delete",
            Key.Insert => "Insert",
            Key.Home => "Home",
            Key.End => "End",
            Key.PageUp => "PageUp",
            Key.PageDown => "PageDown",
            Key.Up => "Up",
            Key.Down => "Down",
            Key.Left => "Left",
            Key.Right => "Right",
            Key.OemMinus => "Minus",
            Key.OemPlus => "Equal",
            Key.Add => "NumAdd",
            Key.Subtract => "NumSub",
            Key.Multiply => "NumMul",
            Key.Divide => "NumDiv",
            _ => null,
        };
    }

    private void OnResetHotkeys(object sender, RoutedEventArgs e)
    {
        _settings.Hotkeys = HotkeyConfig.CreateDefault();
        _hotkeys.Apply(_settings.Hotkeys);
        SaveAndApplySettings();
        RebuildHotkeysPanel();
    }

    private void OnChooseOutputDir(object sender, RoutedEventArgs e)
    {
        using var dlg = new WinForms.FolderBrowserDialog
        {
            Description = "Выберите папку для сохранения записей",
            SelectedPath = _settings.OutputDir,
            UseDescriptionForTitle = true,
        };
        if (dlg.ShowDialog() == WinForms.DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
        {
            _settings.OutputDir = dlg.SelectedPath;
            OutputDirText.Text = _settings.OutputDir;
            SaveAndApplySettings();
        }
    }

    private void OnAdvancedSettingChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (QualityCombo.SelectedItem is ComboBoxItem qItem && Enum.TryParse<VideoQuality>(qItem.Tag?.ToString(), out var q))
            _settings.Quality = q;
        if (BackendCombo.SelectedItem is ComboBoxItem bItem && Enum.TryParse<CaptureBackend>(bItem.Tag?.ToString(), out var b))
            _settings.CaptureBackend = b;
        if (EncoderCombo.SelectedItem is ComboBoxItem eItem && Enum.TryParse<EncoderMode>(eItem.Tag?.ToString(), out var enc))
            _settings.EncoderMode = enc;
        SaveAndApplySettings();
    }

    private void OnBehaviorToggle(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        _settings.PlaySoundCue = OptSoundCue.IsChecked == true;
        _settings.HideMainWindowOnRecord = OptHideMain.IsChecked == true;
        _settings.ShowFloatingBar = OptFloatingBar.IsChecked == true;
        _settings.HideFloatingBarFromCapture = OptHideBarFromCapture.IsChecked == true;
        _settings.ShowRegionBorder = OptRegionBorder.IsChecked == true;
        _settings.MinimizeToTrayOnClose = OptTrayClose.IsChecked == true;
        _settings.OpenFolderAfterSave = OptOpenFolder.IsChecked == true;
        _settings.AutoCopyToClipboard = OptAutoCopy.IsChecked == true;
        _settings.ShowPostRecordToast = OptPostToast.IsChecked == true;
        _settings.HighlightClicks = OptHighlightClicks.IsChecked == true;
        _settings.ShowKeystrokeHud = OptKeystrokeHud.IsChecked == true;
        _settings.MicNoiseGate = OptMicNoiseGate.IsChecked == true;
        _settings.AutoCheckUpdates = OptAutoCheckUpdates.IsChecked == true;
        _settings.AutoInstallUpdates = OptAutoInstallUpdates.IsChecked == true;
        _settings.SendErrorReports = OptSendErrorReports.IsChecked == true;
        _floatingBar?.UpdateProtection(_settings.HideFloatingBarFromCapture);
        SaveAndApplySettings();
    }

    private void OnUpdateAvailable(UpdateInfo info, bool showToast)
    {
        bool ready = string.Equals(App.PendingInstallerVersion, info.LatestVersion, StringComparison.OrdinalIgnoreCase) &&
                     !string.IsNullOrEmpty(App.PendingInstallerPath);
        _tray.SetAvailableUpdate(info.LatestVersion);
        UpdateBannerText.Text = ready
            ? $"Обновление v{info.LatestVersion} готово · Установить сейчас →"
            : $"Доступно обновление v{info.LatestVersion} · Обновить →";
        UpdateProgressBar.Visibility = Visibility.Collapsed;
        UpdateBanner.Visibility = Visibility.Visible;
        UpdateStatusText.Text = ready
            ? $"v{info.LatestVersion} загружена и проверена (SHA-256) — готова к тихой установке."
            : $"Версия v{info.CurrentVersion} → доступна v{info.LatestVersion}" + (info.UsedFallback ? " (резервный канал)." : ".");

        if (showToast)
        {
            _updateToast ??= new UpdateToastWindow();
            _updateToast.UpdateClicked -= OnUpdateToastClicked;
            _updateToast.InstallOnExitClicked -= OnUpdateInstallOnExitClicked;
            _updateToast.SnoozeClicked -= OnUpdateSnoozeClicked;
            _updateToast.UpdateClicked += OnUpdateToastClicked;
            _updateToast.InstallOnExitClicked += OnUpdateInstallOnExitClicked;
            _updateToast.SnoozeClicked += OnUpdateSnoozeClicked;
            _updateToast.ShowForUpdate(info, isPreDownloaded: ready);
        }
    }

    private void OnUpdateReady(UpdateInfo info)
    {
        if (!_isUpdating)
        {
            UpdateBannerText.Text = $"Обновление v{info.LatestVersion} готово · Установить сейчас →";
            UpdateBanner.Visibility = Visibility.Visible;
            UpdateStatusText.Text = $"v{info.LatestVersion} загружена и проверена (SHA-256) — готова к тихой установке.";
        }
    }

    private void OnUpdateToastClicked(UpdateInfo info)
    {
        ShowAndActivate();
        _ = StartUpdateInstallAsync(info);
    }

    private void OnUpdateInstallOnExitClicked(UpdateInfo info)
    {
        App.InstallOnExitRequested = true;
        App.EnsurePreDownload(info);
        App.SnoozeUpdateReminder(TimeSpan.FromHours(12));
        UpdateStatusText.Text = $"v{info.LatestVersion} установится тихо при выходе из программы.";
        ShowMessage($"Обновление v{info.LatestVersion} установится тихо при выходе.", isError: false);
    }

    private void OnUpdateSnoozeClicked()
    {
        App.SnoozeUpdateReminder(TimeSpan.FromHours(2));
    }

    private void OnUpdateBannerClick(object sender, MouseButtonEventArgs e)
    {
        if (App.AvailableUpdate is { IsUpdateAvailable: true } upd && !_isUpdating)
        {
            _ = StartUpdateInstallAsync(upd);
        }
    }

    private void ApplyUpdateCheckResultToStatus(UpdateCheckResult result)
    {
        if (!result.Success)
        {
            UpdateStatusText.Text = result.ErrorMessage ?? "Не удалось проверить обновления.";
        }
        else if (result.Update is { IsUpdateAvailable: true } info)
        {
            OnUpdateAvailable(info, showToast: false);
        }
        else
        {
            string ver = UpdateService.GetCurrentAppVersion();
            string via = result.UsedFallback ? " (резервный канал)" : string.Empty;
            string at = (App.LastUpdateCheckCompletedLocal ?? DateTime.Now).ToString("HH:mm");
            UpdateStatusText.Text = $"Установлена последняя версия v{ver}{via} · проверено в {at}.";
        }
    }

    private async void OnCheckUpdatesClick(object sender, RoutedEventArgs e)
    {
        CheckUpdatesBtn.IsEnabled = false;
        UpdateStatusText.Text = "Проверка обновлений...";
        try
        {
            var result = await App.CheckForUpdatesNowAsync(manual: true);
            ApplyUpdateCheckResultToStatus(result);
        }
        finally
        {
            CheckUpdatesBtn.IsEnabled = true;
        }
    }

    private void OnCancelUpdateClick(object sender, RoutedEventArgs e)
    {
        try { _updateCts?.Cancel(); } catch { /* ignore */ }
    }

    private async Task StartUpdateInstallAsync(UpdateInfo info)
    {
        if (_isUpdating) return;
        if (App.Orchestrator.Status != RecordingStatus.Idle)
        {
            ShowMessage("Сначала остановите текущую запись, затем нажмите «Обновить».", isError: false);
            return;
        }

        _isUpdating = true;
        _updateCts = new CancellationTokenSource();
        CheckUpdatesBtn.IsEnabled = false;
        UpdateBanner.Visibility = Visibility.Visible;

        try
        {
            bool alreadyReady = string.Equals(App.PendingInstallerVersion, info.LatestVersion, StringComparison.OrdinalIgnoreCase) &&
                                await Task.Run(() => UpdateService.IsVerifiedInstallerReady(App.PendingInstallerPath, info.ExpectedSha256));

            string? installerPath = null;
            if (alreadyReady)
            {
                installerPath = App.PendingInstallerPath;
            }
            else
            {
                await App.CancelBackgroundDownloadAsync();
                UpdateProgressBar.Visibility = Visibility.Visible;
                CancelUpdateBtn.Visibility = Visibility.Visible;
                UpdateProgressBar.Value = 0;
                UpdateBannerText.Text = $"Загрузка обновления v{info.LatestVersion}... 0%";
                UpdateStatusText.Text = $"Загрузка v{info.LatestVersion}...";

                var progress = new Progress<UpdateDownloadProgress>(p =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        UpdateProgressBar.Value = p.Percent;
                        UpdateBannerText.Text = p.Percent >= 100
                            ? $"Проверка SHA-256 для v{info.LatestVersion}..."
                            : $"Загрузка обновления v{info.LatestVersion}... {p.Percent}%";
                    });
                });

                var dl = await App.Updates.DownloadAndVerifyAsync(info, progress, _updateCts.Token);
                if (!dl.Success || string.IsNullOrEmpty(dl.LocalFilePath))
                {
                    UpdateProgressBar.Visibility = Visibility.Collapsed;
                    CancelUpdateBtn.Visibility = Visibility.Collapsed;
                    UpdateBannerText.Text = $"Доступно обновление v{info.LatestVersion} · Обновить →";
                    UpdateStatusText.Text = dl.ErrorMessage ?? "Ошибка обновления.";
                    if (!_updateCts.IsCancellationRequested)
                    {
                        ShowMessage(dl.ErrorMessage ?? "Не удалось загрузить обновление.", isError: true);
                    }
                    return;
                }
                installerPath = dl.LocalFilePath;
            }

            CancelUpdateBtn.Visibility = Visibility.Collapsed;
            UpdateBannerText.Text = "Тихая установка...";
            UpdateStatusText.Text = $"SHA-256 подтверждён — тихая установка v{info.LatestVersion}...";

            if (UpdateService.LaunchInstaller(installerPath!, silent: true, autoRelaunch: true, startMinimized: false))
            {
                _isQuitting = true;
                CleanupAll();
                Application.Current.Shutdown();
            }
            else
            {
                App.MarkAutoInstallBlockedForSession(info.LatestVersion);
                UpdateProgressBar.Visibility = Visibility.Collapsed;
                UpdateBannerText.Text = $"Доступно обновление v{info.LatestVersion} · Обновить →";
                UpdateStatusText.Text = "Запуск установщика отменён или не удался — нажмите «Обновить», чтобы повторить.";
                ShowMessage("Запуск установщика отменён или не удался.", isError: true);
            }
        }
        catch (Exception ex)
        {
            App.Logger.Error("Update", ex.ToString());
            UpdateProgressBar.Visibility = Visibility.Collapsed;
            UpdateBannerText.Text = $"Доступно обновление v{info.LatestVersion} · Обновить →";
            UpdateStatusText.Text = "Ошибка обновления.";
            ShowMessage($"Ошибка обновления: {ex.Message}", isError: true);
        }
        finally
        {
            _updateCts?.Dispose();
            _updateCts = null;
            CancelUpdateBtn.Visibility = Visibility.Collapsed;
            _isUpdating = false;
            CheckUpdatesBtn.IsEnabled = true;
        }
    }

    private void UpdateDiagnosticsText()
    {
        bool excl = OsCompat.SupportsExcludeFromCapture();
        bool wgcOk = WgcWindowCapturer.IsSupported();
        bool ffOk = File.Exists(App.Orchestrator.FfmpegPath);
        string hwLabel = FfmpegPipeEncoder.IsHardwareProbeCompleted
            ? (FfmpegPipeEncoder.CachedHardwareEncoder ?? "нет (x264)")
            : "проверка...";
        if (_settings.EncoderMode == EncoderMode.Universal && FfmpegPipeEncoder.CachedHardwareEncoder is not null)
        {
            hwLabel += " (в настройках: x264)";
        }
        string sentryLabel = !App.IsSentryEnabled ? "не настроен" : (_settings.SendErrorReports ? "вкл" : "выкл");
        DiagnosticsText.Text =
            $"Версия: v{UpdateService.GetCurrentAppVersion()}   ·   Система: {OsCompat.GetWindowsDisplayName()} (x64)   ·   .NET {Environment.Version}\n" +
            $"WGC (окна на GPU): {(wgcOk ? "да" : "нет")}   ·   Скрытие панели: {(excl ? "да" : "нет")}   ·   GPU-кодер: {hwLabel}\n" +
            $"FFmpeg: {(ffOk ? "готов" : "не найден")}   ·   Захват: {App.Orchestrator.LastCaptureBackend}   ·   Кодер: {App.Orchestrator.LastEncoder}   ·   Sentry: {sentryLabel}";
    }

    private void OnOpenLog(object sender, RoutedEventArgs e)
    {
        try
        {
            if (File.Exists(App.Logger.LogPath))
                Process.Start("explorer.exe", $"/select,\"{App.Logger.LogPath}\"");
            else
                Process.Start("explorer.exe", Path.GetDirectoryName(App.Logger.LogPath)!);
        }
        catch { /* ignore */ }
    }

    private static void SelectComboByTag(ComboBox combo, string tag)
    {
        foreach (var obj in combo.Items)
        {
            if (obj is ComboBoxItem item && string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
    }
}
