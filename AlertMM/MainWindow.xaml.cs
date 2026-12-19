using System.Text.RegularExpressions;
using AlertMM.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel;
using Windows.Storage;
using Windows.System;
using Windows.UI.Notifications.Management;

namespace AlertMM;

public sealed partial class MainWindow : Window
{
    private readonly NotificationMonitor _monitor;
    private readonly AlarmSound _sound = new();
    private readonly Queue<AlarmItem> _pendingAlarms = new();
    private readonly CrossSourceAlarmTracker _crossSourceAlarms = new();
    private readonly string _configPath;
    private readonly DiagnosticLog _log;
    private readonly NotificationJournal _journal;
    private AlarmWindow? _alarmWindow;
    private bool _loaded;
    private bool _starting;
    private bool _closed;
    private bool _keepingAwake;
    private DateTimeOffset? _latestMattermostAt;
    private DateTimeOffset? _latestTelegramAt;

    public MainWindow()
    {
        InitializeComponent();
        SizeForDisplay();
        string localFolder = GetLocalFolder();
        _configPath = Path.Combine(localFolder, "config.json");
        _log = new DiagnosticLog(localFolder);
        _journal = new NotificationJournal(localFolder);
        try
        {
            string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AlertMM.ico");
            if (File.Exists(iconPath)) AppWindow.SetIcon(iconPath);
        }
        catch (Exception exception)
        {
            LogFailure("window.icon", exception);
        }
        ConfigPathText.Text = _configPath;
        string? version = GetPackageVersion();
        if (version is not null)
        {
            AppVersionText.Text = $"Версия {version}";
            Title = $"{Title} · {AppVersionText.Text}";
        }
        ConfigureTitleBar();
        Log("INFO", "app.start", version is null ? "AlertMM запущен." : $"AlertMM {version} запущен.");

        _monitor = new NotificationMonitor(DispatcherQueue);
        _monitor.Received += OnNotification;
        _monitor.HistoryFound += notification => ShowLatest(notification, "получено до начала мониторинга");
        _monitor.Diagnostic += item => Log(item.HResult is null ? "INFO" : "WARN", item.Operation,
            $"{item.Message} {(item.HResult is { } code ? $"HRESULT=0x{code:X8}" : string.Empty)} {item.Source}".Trim());
        _monitor.BrowserAttributionMissing += browser =>
        {
            var label = browser == WebNotificationBrowser.Edge ? "Microsoft Edge" : browser.ToString();
            SourceNote.Text = $"{label} прислал уведомление без отдельного адреса сайта. AlertMM пропустил его.";
            SourceNote.Visibility = Visibility.Visible;
        };
        _monitor.ReadStatusChanged += error =>
        {
            if (error is null)
            {
                ShowRunning();
            }
            else
            {
                ShowStatus(MonitoringIssue, error, InfoBarSeverity.Warning);
            }
        };
        _monitor.AccessLost += () =>
        {
            Log("WARN", "notifications.access", "Разрешение на чтение уведомлений отозвано.");
            UpdateControls();
            ShowStatus("Доступ отозван", "Разрешите AlertMM читать уведомления в параметрах Windows и возобновите мониторинг.", InfoBarSeverity.Error);
        };

        _sound.PlaybackFailed += error => DispatcherQueue.TryEnqueue(() =>
        {
            Log("WARN", "audio.playback", error);
            DetailText.Text = error;
            _alarmWindow?.ShowAudioError(error);
        });

        KeepAwakeBox.IsChecked = true;
        AppWindow.Closing += OnWindowClosing;
        Closed += OnClosed;
    }

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        LoadSourceSelection();
        _ = RefreshStartupAsync();
        RestoreRecentNotifications();
        _ = LoadBrightnessAsync();
        StartSoundWatch();
        if (ReloadConfig(out _) && UseMattermost)
        {
            await StartMonitorAsync(requestAccess: false);
        }
        else if (_monitor.Config is not null)
        {
            ShowMattermostPaused();
        }
    }

    private void OnDashboardSizeChanged(object sender, SizeChangedEventArgs args) => UpdateDashboardLayout(args.NewSize.Width);

    private async void OnMonitorToggled(object sender, RoutedEventArgs args)
    {
        if (!_loaded || _closed || _starting || _monitor.Config is null || MonitorSwitch.IsOn == _monitor.IsRunning)
        {
            return;
        }

        SetMattermostEnabled(MonitorSwitch.IsOn);
        if (!UseMattermost)
        {
            _monitor.Stop();
            Log("INFO", "notifications.pause", "Мониторинг уведомлений приостановлен.");
            UpdateControls();
            ShowMattermostPaused();
        }
        else
        {
            await StartMonitorAsync(requestAccess: true);
        }
    }

    private async Task StartMonitorAsync(bool requestAccess)
    {
        if (_starting || _closed || !UseMattermost || _monitor.Config is null)
        {
            return;
        }

        _starting = true;
        UpdateControls();
        try
        {
            var status = await _monitor.StartAsync(requestAccess);
            if (_closed)
            {
                _monitor.Stop();
                return;
            }

            Log("INFO", "notifications.access", $"Статус доступа Windows: {status}.");

            switch (status)
            {
                case UserNotificationListenerAccessStatus.Allowed:
                    ShowRunning();
                    break;
                case UserNotificationListenerAccessStatus.Denied:
                    ShowStatus("Mattermost · Windows запретила доступ", "Разрешите AlertMM читать уведомления в параметрах Windows, затем включите мониторинг заново.", InfoBarSeverity.Error);
                    break;
                default:
                    ShowStatus("Mattermost · Требуется разрешение Windows", "Включите мониторинг и подтвердите доступ к уведомлениям в системном запросе.");
                    break;
            }
        }
        catch (Exception exception)
        {
            _monitor.Stop();
            LogFailure("notifications.start", exception);
            if (!_closed)
            {
                ShowStatus("Не удалось начать мониторинг", $"Запустите установленное приложение AlertMM. {exception.Message}", InfoBarSeverity.Error);
            }
        }
        finally
        {
            _starting = false;
            if (!_closed)
            {
                UpdateControls();
            }
        }
    }

    private void OnNotification(MattermostNotification notification)
    {
        if (!UseMattermost) return;
        ProcessIncoming(notification.Title, notification.Body, notification.Text, notification.Source, notification.CreatedAt);
        if (notification.WebHost is not null) SourceNote.Visibility = Visibility.Collapsed;
    }

    private void ProcessIncoming(string title, string body, string text, string source, DateTimeOffset createdAt,
        TelegramMessage? telegramMessage = null, TelegramChatRuleMode telegramMode = TelegramChatRuleMode.Shared)
    {
        if (_monitor.Config is not { } config)
        {
            return;
        }

        bool telegram = telegramMessage is not null;
        var details = AlertEventDetails.FromNotification(telegram ? string.Empty : title, body);
        string result;
        bool shouldAlarm = false;
        try
        {
            var decision = telegramMessage is null ? config.EvaluateNotification(title, body)
                : EvaluateTelegramIncoming(config, telegramMessage, telegramMode);
            shouldAlarm = decision.IsAlert;
            result = "без тревоги";
            if (shouldAlarm)
            {
                result = telegramMode == TelegramChatRuleMode.AnyMessage
                    ? "тревога на любое сообщение в чате" : "совпало правило тревоги";
            }
        }
        catch (RegexMatchTimeoutException exception)
        {
            result = "превышено время проверки регулярного выражения";
            DetailText.Text = $"Проверка выражения заняла слишком много времени. Источник: {source}.";
            Log("WARN", "rules.timeout", $"{exception.GetType().Name}. Проверка правила превысила лимит.");
        }
        catch (Exception exception) when (telegramMode == TelegramChatRuleMode.CustomRules && IsConfigError(exception))
        {
            result = "ошибка правил чата";
            DetailText.Text = $"{source}. {exception.Message}";
            LogFailure("telegram.rules", exception);
        }

        if (shouldAlarm && details.EventId is { } eventId &&
            TrackSourceAlarm(eventId, AlertEventDetails.IsRecovery(text), telegram, source) is { } firstSource)
        {
            shouldAlarm = false;
            result = $"дубликат тревоги из {firstSource}";
        }

        AppendJournal(new JournalEntry(createdAt, source, title, body, result, details));
        if (shouldAlarm)
        {
            EnqueueAlarm(new AlarmItem(telegram ? "ТРЕВОГА TELEGRAM" : "ТРЕВОГА MATTERMOST", text, source, details));
            result = _pendingAlarms.Count == 0 ? "тревога запущена" : "тревога в очереди";
        }
        ShowLatest(createdAt, source, text, result, telegram);
    }

    private void ShowLatest(MattermostNotification notification, string result)
    {
        if (!UseMattermost) return;
        ShowLatest(notification.CreatedAt, notification.Source, notification.Text, result, telegram: false);
        if (notification.WebHost is not null)
        {
            SourceNote.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowLatest(DateTimeOffset createdAt, string source, string text, string result, bool telegram)
    {
        ref var latest = ref (telegram ? ref _latestTelegramAt : ref _latestMattermostAt);
        if (latest is { } previous && createdAt < previous) return;
        latest = createdAt;
        var target = telegram ? TelegramLatestText : LatestText;
        target.Text = $"{createdAt.LocalDateTime:g} · {source} · {result}\n{text}";
    }

    private string? TrackSourceAlarm(string eventId, bool recovery, bool telegram, string source) =>
        _crossSourceAlarms.Register(eventId, recovery, telegram, telegram ? source : $"Mattermost · {source}");

    private void RestoreRecentNotifications()
    {
        try
        {
            var recent = _journal.ReadRecent();
            foreach (var alarm in recent.Reverse())
            {
                if (alarm.Kind == JournalEntryKind.AlarmStarted && (alarm.Title is "ТРЕВОГА TELEGRAM" or "ТРЕВОГА MATTERMOST") &&
                    alarm.GetAlarmDetails().EventId is { } id)
                {
                    TrackSourceAlarm(id, alarm.Recovery ?? AlertEventDetails.IsRecovery(alarm.Body),
                        alarm.Title == "ТРЕВОГА TELEGRAM", alarm.Source);
                }
            }

            var entry = recent.FirstOrDefault(item => item.Kind == JournalEntryKind.Notification &&
                item.Source.StartsWith("Telegram · ", StringComparison.Ordinal));
            if (entry is not null) ShowLatest(entry.Time, entry.Source, entry.Body, entry.Result, telegram: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogFailure("journal.restore", exception);
        }
    }

    private void OnTestClick(object sender, RoutedEventArgs args) =>
        EnqueueAlarm(new AlarmItem("ПРОВЕРКА ТРЕВОГИ", "Если вы слышите сигнал и видите этот экран, тревога работает.", "Тест AlertMM"));

    private void EnqueueAlarm(AlarmItem alarm)
    {
        _pendingAlarms.Enqueue(alarm);
        if (_alarmWindow is null)
        {
            ShowNextAlarm();
        }
        else
        {
            RecordAlarmEvent(alarm, JournalEntryKind.AlarmQueued);
            _alarmWindow.SetQueueCount(_pendingAlarms.Count);
        }
    }

    private void ShowNextAlarm()
    {
        _sound.Stop();
        if (!_pendingAlarms.TryDequeue(out var alarm))
        {
            _alarmWindow?.Dismiss();
            _alarmWindow = null;
            return;
        }

        if (_alarmWindow is null)
        {
            _alarmWindow = new AlarmWindow();
            _alarmWindow.Acknowledged += () =>
            {
                Log("INFO", "alarm.ack", "Тревога подтверждена.");
                ShowNextAlarm();
            };
        }

        _alarmWindow.ShowAlarm(alarm.Title, alarm.Message, _pendingAlarms.Count);
        UpdateSoundState();
        _sound.Start(_monitor.Config!.SoundPath);
        RecordAlarmEvent(alarm, JournalEntryKind.AlarmStarted);
    }

    private bool ReloadConfig(out string? warning)
    {
        warning = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_configPath)!);
            if (!File.Exists(_configPath))
            {
                File.Copy(Path.Combine(AppContext.BaseDirectory, "config.json"), _configPath);
            }

            try
            {
                if (MonitorConfig.MigrateToRuleLists(_configPath, AppContext.BaseDirectory))
                    Log("INFO", "config.migrate", "Общие правила перенесены в два списка. Технические настройки сохранены отдельно.");
            }
            catch (Exception exception) when (IsConfigError(exception))
            {
                warning = $"Не удалось перенести технические параметры из прежнего конфига. {exception.Message}";
                LogFailure("config.migrate", exception);
            }

            var config = MonitorConfig.Load(_configPath, AppContext.BaseDirectory);
            string? chatWarning = ReloadSelectedTelegramChatRules();
            warning ??= chatWarning;
            ApplyConfig(config);
            if (warning is not null) DetailText.Text = warning;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or InvalidDataException)
        {
            var hint = _monitor.Config is null ? string.Empty : " Применяются предыдущие правила.";
            DetailText.Text = $"Ошибка конфига. {exception.Message}{hint}";
            LogFailure("config.reload", exception);
            if (_monitor.Config is null)
            {
                ShowStatus("Не удалось загрузить правила", "Исправьте config.json и нажмите «Перечитать конфиг».", InfoBarSeverity.Error);
            }

            return false;
        }
    }

    private async void OnReloadConfigClick(object sender, RoutedEventArgs args)
    {
        bool hadConfig = _monitor.Config is not null;
        bool reloaded = ReloadConfig(out string? warning);
        ShowConfigReloadFeedback(reloaded, warning);
        if (reloaded && !hadConfig)
        {
            if (UseMattermost) await StartMonitorAsync(requestAccess: false);
            else ShowMattermostPaused();
        }
    }

    private async void OnOpenConfigClick(object sender, RoutedEventArgs args)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(_configPath);
            if (!await Launcher.LaunchFileAsync(file))
            {
                DetailText.Text = "Откройте config.json в текстовом редакторе по указанному пути.";
            }
        }
        catch (Exception exception)
        {
            DetailText.Text = $"Не удалось открыть config.json. {exception.Message}";
            LogFailure("config.open", exception);
        }
    }

    private async void OnSettingsClick(object sender, RoutedEventArgs args)
    {
        try
        {
            if (await Launcher.LaunchUriAsync(new Uri("ms-settings:privacy-notifications")))
            {
                return;
            }
        }
        catch (Exception exception)
        {
            LogFailure("windows.settings", exception);
        }

        DetailText.Text = "Откройте «Параметры Windows → Конфиденциальность → Уведомления».";
    }

    private void OnKeepAwakeChanged(object sender, RoutedEventArgs args) => UpdateKeepAwake();

    private void UpdateControls()
    {
        bool hasConfig = _monitor.Config is not null;
        MonitorSwitch.IsEnabled = !_starting && hasConfig;
        if (!_starting) MonitorSwitch.IsOn = _monitor.IsRunning;
        TelegramSwitch.IsEnabled = hasConfig && !_telegramSetupOpen;
        TelegramSwitch.IsOn = UseTelegram;
        TelegramConnectionSwitch.IsEnabled = hasConfig && !_telegramSetupOpen;
        TelegramConnectionSwitch.IsOn = TelegramConnectionEnabled;
        TelegramSetupButton.IsEnabled = !_telegramSetupOpen;
        LatestNotificationCard.Visibility = _monitor.IsRunning ? Visibility.Visible : Visibility.Collapsed;
        TelegramLatestCard.Visibility = UseTelegram ? Visibility.Visible : Visibility.Collapsed;
        UpdateLatestCardsLayout();
        TestButton.IsEnabled = _monitor.Config is not null;
        UpdateKeepAwake();
    }

    private void UpdateKeepAwake()
    {
        bool siteArmed = _siteOptions is { Enabled: true, AlertOnOutage: true } && UseMattermost;
        bool keepAwake = !_closed && (_monitor.IsRunning || UseTelegram && _monitor.Config is not null || siteArmed) &&
            KeepAwakeBox.IsChecked == true;
        if (keepAwake != _keepingAwake)
        {
            _keepingAwake = NativeWindow.SetKeepAwake(keepAwake) ? keepAwake : _keepingAwake;
            if (keepAwake != _keepingAwake)
            {
                DetailText.Text = "Windows не приняла запрос на предотвращение автоматического сна.";
            }
        }
    }

    private void ShowRunning() => ShowStatus(MonitoringOn, "Ожидаем сообщения Mattermost.", InfoBarSeverity.Success);

    private void ShowMattermostPaused() => ShowStatus(MonitoringOff, "Чтение сообщений Mattermost на паузе.");

    private void ShowStatus(string title, string message, InfoBarSeverity severity = InfoBarSeverity.Informational) =>
        SetTileStatus(MonitorStatus, title, message, severity);

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _closed = true;
        _trayIcon?.Dispose();
        _configReloadNoticeTimer?.Stop();
        _brightnessTimer?.Stop();
        StopSiteMonitor();
        _ = StopTelegramAsync();
        _soundWatch?.Stop();
        _monitor.Stop();
        UpdateKeepAwake();
        _sound.Dispose();
        _alarmWindow?.Dismiss();
        Log("INFO", "app.stop", "AlertMM закрыт.");
    }

    private static string? GetPackageVersion()
    {
        try
        {
            var version = Package.Current.Id.Version;
            return $"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}";
        }
        catch (Exception exception) when (exception.HResult == unchecked((int)0x80073D54))
        {
            // Development launches without package identity have no MSIX version.
            return null;
        }
    }

    internal static string GetLocalFolder()
    {
        try
        {
            return ApplicationData.Current.LocalFolder.Path;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AlertMM");
        }
    }

    private sealed record AlarmItem(string Title, string Message, string Source = "AlertMM", AlertEventDetails? Details = null);
}
