using AlertMM.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;
using Launcher = Windows.System.Launcher;
using Windows.UI;
using Windows.Graphics;

namespace AlertMM;

public sealed partial class MainWindow
{
    private const string SiteMonitorSetting = "MonitorMattermostSite";
    private DispatcherQueueTimer? _soundWatch;
    private string? _soundWarning;
    private SiteMonitor? _siteMonitor;
    private SiteMonitorOptions? _siteOptions;
    private bool? _siteEnabledOverride;
    private (SiteMonitorState State, string Detail)? _lastSiteStatus;
    private bool _siteOutageReported;

    private void SizeForDisplay()
    {
        var dpi = NativeWindow.GetWindowDpi(WinRT.Interop.WindowNative.GetWindowHandle(this));
        double scale = dpi == 0 ? 1 : dpi / 96.0;
        int width = (int)Math.Round(1200 * scale);
        int height = (int)Math.Round(896 * scale);
        if (DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest) is { } display)
        {
            int margin = (int)Math.Round(24 * scale);
            var work = display.WorkArea;
            width = Math.Min(width, Math.Max(1, work.Width - margin));
            height = Math.Min(height, Math.Max(1, work.Height - margin));
            AppWindow.MoveAndResize(new RectInt32(work.X + (work.Width - width) / 2,
                work.Y + (work.Height - height) / 2, width, height), display);
            return;
        }

        AppWindow.Resize(new SizeInt32(width, height));
    }

    private void ConfigureTitleBar()
    {
        if (!AppWindowTitleBar.IsCustomizationSupported())
        {
            DashboardTitleBar.Visibility = Visibility.Collapsed;
            return;
        }

        try
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(DashboardTitleBar);
            if (!new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast)
            {
                var bar = AppWindow.TitleBar;
                bar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
                bar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
                bar.ButtonForegroundColor = Color.FromArgb(255, 235, 239, 244);
                bar.ButtonInactiveForegroundColor = Color.FromArgb(255, 161, 172, 187);
                bar.ButtonHoverBackgroundColor = Color.FromArgb(255, 42, 49, 59);
                bar.ButtonPressedBackgroundColor = Color.FromArgb(255, 54, 62, 74);
            }
        }
        catch (Exception exception)
        {
            LogFailure("window.titlebar", exception);
        }
    }

    private void ApplyConfig(MonitorConfig config)
    {
        _monitor.Config = config;
        MattermostSetupButton.IsEnabled = true;
        string site = config.SiteMonitor.Url.Length == 0 ? "Адрес не задан" : new Uri(config.SiteMonitor.Url).Authority;
        string domains = config.HasWebHosts ? string.Join(", ", config.WebHosts) : "отключены";
        MattermostSummary.Text = $"{site} · Уведомления браузера: {domains}";
        DetailText.Text = "Правила загружены.";
        Log("INFO", "config.loaded", "Конфигурация прошла проверку.");
        UpdateControls();
        UpdateSoundState();
        UpdateSiteMonitor(config.SiteMonitor);
        UpdateTelegramMonitoring();
    }

    private void StartSoundWatch()
    {
        _soundWatch = DispatcherQueue.CreateTimer();
        _soundWatch.Interval = TimeSpan.FromSeconds(10);
        _soundWatch.Tick += (_, _) => UpdateSoundState();
        _soundWatch.Start();
    }

    private void UpdateSoundState()
    {
        string? warning = _monitor.Config?.SoundWarning;
        if (_soundWarning != warning)
        {
            Log(warning is null ? "INFO" : "WARN", "audio.file", warning ?? "Настроенный звуковой файл доступен.");
            _soundWarning = warning;
        }

        SoundStateText.Text = warning ?? string.Empty;
        SoundStateText.Visibility = warning is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnSiteToggled(object sender, RoutedEventArgs args)
    {
        if (!_loaded || _closed || _monitor.Config is not { } config || SiteSwitch.IsOn == (_siteMonitor is not null))
        {
            return;
        }

        _siteEnabledOverride = SiteSwitch.IsOn;
        SaveSourcePreference(SiteMonitorSetting, SiteSwitch.IsOn);
        UpdateSiteMonitor(config.SiteMonitor);
        Log("INFO", "site.toggle", SiteSwitch.IsOn ? "Проверка сайта включена." : "Проверка сайта выключена.");
    }

    private void UpdateSiteMonitor(SiteMonitorOptions configuredOptions)
    {
        var options = configuredOptions with { Enabled = _siteEnabledOverride ?? configuredOptions.Enabled };
        SiteSwitch.IsEnabled = options.Url.Length > 0;
        SetSiteAddress.Visibility = SiteSwitch.IsEnabled ? Visibility.Collapsed : Visibility.Visible;
        SiteStatus.Visibility = SiteSwitch.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        if (_siteOptions == options)
        {
            return;
        }
        StopSiteMonitor();
        _siteOptions = options;
        _lastSiteStatus = null;
        _siteOutageReported = false;
        UpdateKeepAwake();
        if (options.Url.Length == 0)
        {
            SiteSwitch.IsOn = false;
            return;
        }
        string host = new Uri(options.Url).Host;
        if (!options.Enabled)
        {
            SetTileStatus(SiteStatus, AvailabilityOff, $"Проверка сайта {host} на паузе.");
            SiteSwitch.IsOn = false;
            return;
        }

        SetTileStatus(SiteStatus, AvailabilityTitle(InfoBarSeverity.Informational), $"Ожидаем проверку сайта {host}.");
        var monitor = new SiteMonitor(options);
        _siteMonitor = monitor;
        SiteSwitch.IsOn = true;
        monitor.Updated += update => DispatcherQueue.TryEnqueue(() =>
        {
            if (!_closed && ReferenceEquals(_siteMonitor, monitor)) ApplySiteUpdate(update);
        });
        _ = RunSiteMonitorAsync(monitor);
    }

    private async Task RunSiteMonitorAsync(SiteMonitor monitor)
    {
        try
        {
            await monitor.RunAsync();
        }
        catch (Exception exception)
        {
            if (_closed || !ReferenceEquals(_siteMonitor, monitor)) return;
            LogFailure("site.monitor", exception);
            StopSiteMonitor();
            _siteOptions = null;
            SiteSwitch.IsOn = false;
            UpdateKeepAwake();
            SetTileStatus(SiteStatus, AvailabilityTitle(InfoBarSeverity.Error),
                "Проверка остановилась. Подробности в логах. Для повторного запуска включите переключатель.", InfoBarSeverity.Error);
        }
    }

    private void ApplySiteUpdate(SiteMonitorUpdate update)
    {
        var severity = update.State switch
        {
            SiteMonitorState.Available or SiteMonitorState.Reached => InfoBarSeverity.Success,
            SiteMonitorState.Degraded => InfoBarSeverity.Warning,
            SiteMonitorState.Unavailable => InfoBarSeverity.Error,
            _ => InfoBarSeverity.Informational
        };
        string failures = update.ConsecutiveFailures > 0
            ? $" Неудачных проверок подряд: {update.ConsecutiveFailures}." : string.Empty;
        string host = new Uri(_siteOptions!.Url).Host;
        SetTileStatus(SiteStatus, AvailabilityTitle(severity), $"{host} · {update.Detail}{failures} · {update.CheckedAt.LocalDateTime:T}", severity);
        if (_lastSiteStatus != (update.State, update.Detail))
        {
            Log(severity == InfoBarSeverity.Error || severity == InfoBarSeverity.Warning ? "WARN" : "INFO",
                "site.probe", $"{host}: {update.Detail}{failures}");
            _lastSiteStatus = (update.State, update.Detail);
        }

        if (update.State != SiteMonitorState.Unavailable)
        {
            _siteOutageReported = false;
        }
        else if (_siteOptions is { AlertOnOutage: true } && UseMattermost && !_siteOutageReported)
        {
            _siteOutageReported = true;
            RaiseAlarm(new AlarmItem("Сайт недоступен", $"{host}\n{update.Detail}{failures}", "Проверка сайта",
                new AlertEventDetails(null, host, "Подтверждена недоступность сайта")));
        }
    }

    private void StopSiteMonitor()
    {
        var monitor = _siteMonitor;
        _siteMonitor = null;
        monitor?.Dispose();
    }

    private void Log(string level, string operation, string message)
    {
        if (!_log.Write(level, operation, message) && !_closed)
        {
            ShowStorageWarning("Не удалось записать лог AlertMM. Проверьте доступ к папке данных приложения.");
        }
    }

    private void LogFailure(string operation, Exception exception) =>
        Log("WARN", operation, $"{exception.GetType().Name} (0x{exception.HResult:X8}): {exception.Message}");

    private void ShowStorageWarning(string warning)
    {
        StorageNote.Text = warning;
        StorageNote.Visibility = Visibility.Visible;
    }

    private async Task OpenLocalPathAsync(string path)
    {
        try
        {
            bool opened = Directory.Exists(path)
                ? await Launcher.LaunchFolderAsync(await StorageFolder.GetFolderFromPathAsync(path))
                : await Launcher.LaunchFileAsync(await StorageFile.GetFileFromPathAsync(path));
            if (!opened) ShowStorageWarning($"Откройте этот путь в Проводнике: {path}");
        }
        catch (Exception exception)
        {
            LogFailure("files.open", exception);
            ShowStorageWarning($"Не удалось открыть {path}. {exception.Message}");
        }
    }
}
