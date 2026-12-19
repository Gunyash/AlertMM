using AlertMM.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;

namespace AlertMM;

public sealed partial class MainWindow
{
    private const string MattermostMessagesSetting = "MonitorMattermostMessages";
    private const string TelegramMessagesSetting = "MonitorTelegramMessages";
    private const string TelegramConnectionSetting = "MonitorTelegramConnection";
    private const string PendingTelegramProbe = "Ожидаем проверку связи с Telegram.";
    private bool _mattermostEnabled = true;
    private bool _telegramEnabled;
    private bool _telegramConnectionOnAtStartup;
    private bool? _telegramConnectionOverride;
    private bool _sourceSelectionReady;
    private long _telegramMessagesSince;
    private int _telegramMessageRevision;
    private int _telegramProbeRevision;
    private int _telegramSummaryRevision;
    private TaskCompletionSource? _telegramProbeWake;
    private CancellationTokenSource? _telegramCancellation;
    private Task _telegramTask = Task.CompletedTask;
    private TelegramClientService? _telegramClient;
    private string[] _telegramWatchedChats = [];
    private TelegramConnectionMonitorOptions? _activeTelegramOptions;
    private int _telegramGeneration;
    private (string Message, InfoBarSeverity Severity) _telegramMessageState = ("Ожидается подключение…", InfoBarSeverity.Informational);
    private (string Message, InfoBarSeverity Severity) _telegramConnectionState = (PendingTelegramProbe, InfoBarSeverity.Informational);

    private bool UseMattermost => _mattermostEnabled;
    private bool UseTelegram => _telegramEnabled;
    private bool TelegramConnectionEnabled => _telegramConnectionOverride ??
        (_telegramConnectionOnAtStartup && _monitor.Config?.TelegramConnectionMonitor.Enabled == true);

    private void LoadSourceSelection()
    {
        try
        {
            var settings = ApplicationData.Current.LocalSettings.Values;
            int previous = settings.TryGetValue("MonitorSources", out object? old) && old is int mode ? mode : 0;
            _mattermostEnabled = settings.TryGetValue(MattermostMessagesSetting, out object? mm) && mm is bool mmEnabled
                ? mmEnabled : previous != 1;
            _telegramEnabled = settings.TryGetValue(TelegramMessagesSetting, out object? tg) && tg is bool tgEnabled
                ? tgEnabled : previous is 1 or 2;
            if (mm is not bool) settings[MattermostMessagesSetting] = _mattermostEnabled;
            if (tg is not bool) settings[TelegramMessagesSetting] = _telegramEnabled;
            _siteEnabledOverride = settings.TryGetValue(SiteMonitorSetting, out object? site) && site is bool siteEnabled
                ? siteEnabled : null;
            _telegramConnectionOverride = settings.TryGetValue(TelegramConnectionSetting, out object? connection) &&
                connection is bool connectionEnabled ? connectionEnabled : null;
        }
        catch (Exception exception)
        {
            LogFailure("sources.load", exception);
        }

        _telegramConnectionOnAtStartup = _telegramEnabled;
        _telegramMessagesSince = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        _sourceSelectionReady = true;
        UpdateControls();
        _ = RefreshTelegramChatSummaryAsync();
    }

    private void SetMattermostEnabled(bool enabled)
    {
        _mattermostEnabled = enabled;
        SaveSourcePreference(MattermostMessagesSetting, enabled);
    }

    private void SaveSourcePreference(string setting, bool enabled)
    {
        try
        {
            ApplicationData.Current.LocalSettings.Values[setting] = enabled;
        }
        catch (Exception exception)
        {
            LogFailure("sources.save", exception);
            ShowStorageWarning("Не удалось сохранить состояние мониторинга между запусками.");
        }
    }

    private void OnTelegramToggled(object sender, RoutedEventArgs args)
    {
        if (!_sourceSelectionReady || _closed || _monitor.Config is null || TelegramSwitch.IsOn == UseTelegram) return;

        _telegramEnabled = TelegramSwitch.IsOn;
        _telegramMessagesSince = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Interlocked.Increment(ref _telegramMessageRevision);
        SaveSourcePreference(TelegramMessagesSetting, UseTelegram);
        Log("INFO", "telegram.messages.toggle", UseTelegram ? "Мониторинг сообщений включён." : "Мониторинг сообщений выключен.");
        UpdateControls();
        UpdateTelegramMonitoring();
    }

    private void OnTelegramConnectionToggled(object sender, RoutedEventArgs args)
    {
        if (!_sourceSelectionReady || _closed || _monitor.Config is null || TelegramConnectionSwitch.IsOn == TelegramConnectionEnabled) return;

        _telegramConnectionOverride = TelegramConnectionSwitch.IsOn;
        SaveSourcePreference(TelegramConnectionSetting, TelegramConnectionSwitch.IsOn);
        ++_telegramProbeRevision;
        _telegramConnectionState = (PendingTelegramProbe, InfoBarSeverity.Informational);
        _telegramProbeWake?.TrySetResult();
        Log("INFO", "telegram.check.toggle", TelegramConnectionEnabled ? "Проверка связи включена." : "Проверка связи выключена.");
        UpdateControls();
        UpdateTelegramMonitoring();
    }

    private void UpdateTelegramMonitoring()
    {
        if (_closed || _telegramSetupOpen || (!UseTelegram && !TelegramConnectionEnabled) || _monitor.Config is not { } config)
        {
            _ = StopTelegramAsync();
            SetTelegramSessionState(_telegramSetupOpen ? "Открыты настройки подключения." : "Ожидается подключение…");
            return;
        }

        var options = config.TelegramConnectionMonitor;
        if (options != _activeTelegramOptions || _telegramTask.IsCompleted) _ = StartTelegramAsync(options);
        else
        {
            _telegramClient?.SetWatchedChats(UseTelegram ? _telegramWatchedChats : []);
            RenderTelegramStates();
        }
    }

    private Task StopTelegramAsync()
    {
        ++_telegramGeneration;
        _activeTelegramOptions = null;
        var cancellation = _telegramCancellation;
        _telegramCancellation = null;
        cancellation?.Cancel();
        if (_telegramSetupOpen) SetTelegramSessionState("Открыты настройки подключения.");
        return _telegramTask;
    }

    private async Task RefreshTelegramAfterSetupAsync()
    {
        if (_closed) return;
        UpdateControls();
        await RefreshTelegramChatSummaryAsync();
        if (!_closed) UpdateTelegramMonitoring();
    }

    private async Task RefreshTelegramChatSummaryAsync()
    {
        int revision = ++_telegramSummaryRevision;
        try
        {
            var account = await new TelegramSettingsStore(GetLocalFolder()).LoadAsync();
            if (!_closed && revision == _telegramSummaryRevision) SetTelegramChatSummary(account);
        }
        catch (Exception exception)
        {
            if (!_closed && revision == _telegramSummaryRevision)
            {
                SetTelegramChatSummary(null);
                Log("WARN", "telegram.settings.summary", $"{exception.GetType().Name} (0x{exception.HResult:X8}).");
            }
        }
    }

    private void SetTelegramChatSummary(TelegramAccountSettings? account)
    {
        _telegramRuleAccount = account;
        if (account is null || account.ChatIds.Length == 0)
        {
            TelegramChatsText.Text = string.Empty;
            TelegramChatsText.Visibility = Visibility.Collapsed;
            return;
        }

        string[] titles = account.ChatIds.Select(id => account.ChatTitles?.GetValueOrDefault(id))
            .Where(title => !string.IsNullOrWhiteSpace(title)).Select(title => title!).ToArray();
        string text = $"Telegram настроен · выбрано чатов: {account.ChatIds.Length}.";
        if (titles.Length != 0) text += $" {string.Join(", ", titles)}";
        TelegramChatsText.Text = text;
        ToolTipService.SetToolTip(TelegramChatsText, text);
        TelegramChatsText.Visibility = Visibility.Visible;
    }

    private async Task StartTelegramAsync(TelegramConnectionMonitorOptions options)
    {
        var previous = StopTelegramAsync();
        int generation = _telegramGeneration;
        _activeTelegramOptions = options;
        SetTelegramSessionState("Проверяем сохранённое подключение…");
        await previous;
        if (_closed || _telegramGeneration != generation) return;

        var cancellation = new CancellationTokenSource();
        _telegramCancellation = cancellation;
        _telegramTask = RunTelegramAsync(options, cancellation);
    }

    private async Task RunTelegramAsync(TelegramConnectionMonitorOptions options, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        try
        {
            var store = new TelegramSettingsStore(GetLocalFolder());
            var account = await store.LoadAsync();
            token.ThrowIfCancellationRequested();
            ++_telegramSummaryRevision;
            SetTelegramChatSummary(account);
            if (account is null || account.ChatIds.Length == 0)
            {
                SetTelegramSessionState("Войдите в Telegram и выберите чаты в настройках.", InfoBarSeverity.Warning);
                return;
            }

            var credentials = store.GetCredentials(account);
            string viaProxy = credentials.ProxyType is { } proxyType ? $" через {proxyType}" : string.Empty;
            var seen = new HashSet<(string ChatId, int MessageId)>();
            var seenOrder = new Queue<(string ChatId, int MessageId)>();
            int failures = 0;
            int probeRevision = _telegramProbeRevision;
            DateTimeOffset? lastAlarm = null;
            var interval = TimeSpan.FromSeconds(options.CheckIntervalSeconds);
            bool needsChatTitles = account.ChatIds.Any(id => string.IsNullOrWhiteSpace(account.ChatTitles?.GetValueOrDefault(id)));

            void SyncProbeRevision()
            {
                if (probeRevision == _telegramProbeRevision) return;
                probeRevision = _telegramProbeRevision;
                failures = 0;
                lastAlarm = null;
            }

            void ConfirmConnection()
            {
                failures = 0;
                lastAlarm = null;
                SetTelegramMessageReady();
                if (TelegramConnectionEnabled)
                {
                    _telegramConnectionState = ($"Telegram доступен{viaProxy}.",
                        InfoBarSeverity.Success);
                    RenderTelegramStates();
                }
            }

            void ReportConnectionFailure(Exception exception, bool sessionStillActive = false)
            {
                SyncProbeRevision();
                failures = Math.Min(failures + 1, options.FailureThreshold);
                bool outage = failures >= options.FailureThreshold;
                string connectionError = exception switch
                {
                    TelegramSocks5ProxyException proxyError => proxyError.Message,
                    _ when credentials.ProxyType is not null => $"Нет связи с Telegram{viaProxy}.",
                    _ => "Нет связи."
                };
                string detail = $"{connectionError} Неудачных попыток подряд: {failures}.";
                _telegramConnectionState = (detail, outage ? InfoBarSeverity.Error : InfoBarSeverity.Warning);
                if (!sessionStillActive) _telegramMessageState = _telegramConnectionState;
                RenderTelegramStates();
                Log("WARN", "telegram.connection", $"{exception.GetType().Name} (0x{exception.HResult:X8}). {detail}");

                var now = DateTimeOffset.UtcNow;
                if (UseTelegram && TelegramConnectionEnabled && outage && _alarmWindow is null &&
                    (lastAlarm is null || options.RealertIntervalSeconds > 0 &&
                        now - lastAlarm >= TimeSpan.FromSeconds(options.RealertIntervalSeconds)))
                {
                    lastAlarm = now;
                    EnqueueAlarm(new AlarmItem("НЕТ СВЯЗИ С TELEGRAM", detail, "Проверка Telegram"));
                }
            }

            while (!token.IsCancellationRequested)
            {
                try
                {
                    await using var client = new TelegramClientService();
                    _telegramClient = client;
                    _telegramWatchedChats = account.ChatIds;
                    client.SetWatchedChats(UseTelegram ? _telegramWatchedChats : []);
                    client.MessageReceived += message =>
                    {
                        int messageRevision = Volatile.Read(ref _telegramMessageRevision);
                        DispatcherQueue.TryEnqueue(() =>
                        {
                            if (_closed || token.IsCancellationRequested || !UseTelegram || messageRevision != _telegramMessageRevision ||
                                message.CreatedAt.ToUnixTimeSeconds() < _telegramMessagesSince) return;
                            var key = (message.ChatId, message.MessageId);
                            if (!seen.Add(key)) return;
                            seenOrder.Enqueue(key);
                            if (seenOrder.Count > 4096) seen.Remove(seenOrder.Dequeue());
                            var mode = account.GetChatRuleMode(message.ChatId);
                            string text = string.IsNullOrWhiteSpace(message.Text) ? "Сообщение без текста (например, вложение или стикер)." : message.Text;
                            ProcessIncoming(message.ChatTitle, text, text, $"Telegram · {message.ChatTitle}", message.CreatedAt,
                                telegramMessage: message, telegramMode: mode);
                        });
                    };

                    using var chatTitlesCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                    Task chatTitlesTask = Task.CompletedTask;
                    try
                    {
                        using (var login = CancellationTokenSource.CreateLinkedTokenSource(token))
                        {
                            login.CancelAfter(TimeSpan.FromSeconds(Math.Max(20, options.CheckTimeoutSeconds)));
                            await client.LoginAsync(credentials, cancellationToken: login.Token);
                        }
                        token.ThrowIfCancellationRequested();
                        string connected = $"Telegram подключён{viaProxy}.";
                        Log("INFO", "telegram.connected", $"{connected} Выбрано чатов: {account.ChatIds.Length}.");
                        SetTelegramMessageReady();
                        if (needsChatTitles)
                        {
                            needsChatTitles = false;
                            chatTitlesTask = ResolveTelegramChatTitlesAsync(client, store, account, chatTitlesCancellation.Token);
                        }

                        while (!token.IsCancellationRequested)
                        {
                            SyncProbeRevision();
                            int revision = probeRevision;
                            if (TelegramConnectionEnabled || !client.IsConnected)
                            {
                                try
                                {
                                    await CheckConnectionAsync(client, options, token);
                                    if (revision != _telegramProbeRevision) continue;
                                    ConfirmConnection();
                                }
                                catch (Exception exception) when (exception is not TelegramAuthenticationRequiredException &&
                                    !token.IsCancellationRequested && client.IsConnected && revision != _telegramProbeRevision)
                                {
                                    continue;
                                }
                                catch (Exception exception) when (exception is not TelegramAuthenticationRequiredException &&
                                    !token.IsCancellationRequested && client.IsConnected && failures < options.FailureThreshold - 1)
                                {
                                    ReportConnectionFailure(exception, sessionStillActive: true);
                                }
                            }
                            await WaitForTelegramProbeAsync(interval, token);
                        }
                    }
                    finally
                    {
                        _telegramClient = null;
                        chatTitlesCancellation.Cancel();
                        await chatTitlesTask;
                    }
                }
                catch (TelegramAuthenticationRequiredException)
                {
                    if (token.IsCancellationRequested) return;
                    SetTelegramSessionState("Сессия Telegram требует входа. Откройте настройки.", InfoBarSeverity.Warning);
                    Log("WARN", "telegram.auth", "Сессия Telegram требует повторного входа.");
                    return;
                }
                catch (Exception exception) when (!token.IsCancellationRequested)
                {
                    ReportConnectionFailure(exception);
                    await WaitForTelegramProbeAsync(interval, token);
                }
            }
        }
        catch (Exception exception)
        {
            if (!token.IsCancellationRequested && !_closed)
            {
                SetTelegramSessionState("Не удалось прочитать настройки Telegram.", InfoBarSeverity.Error);
                Log("WARN", "telegram.settings", $"{exception.GetType().Name} (0x{exception.HResult:X8}).");
            }
        }
        finally
        {
            if (ReferenceEquals(_telegramCancellation, cancellation)) _telegramCancellation = null;
            cancellation.Dispose();
        }
    }

    private async Task ResolveTelegramChatTitlesAsync(TelegramClientService client, TelegramSettingsStore store,
        TelegramAccountSettings account, CancellationToken token)
    {
        try
        {
            var chats = await client.GetChatsAsync(token);
            token.ThrowIfCancellationRequested();
            var titles = account.ChatIds.Where(id => !string.IsNullOrWhiteSpace(account.ChatTitles?.GetValueOrDefault(id)))
                .ToDictionary(id => id, id => account.ChatTitles![id], StringComparer.Ordinal);
            var selected = new HashSet<string>(account.ChatIds, StringComparer.Ordinal);
            int knownTitles = titles.Count;
            foreach (var chat in chats)
            {
                if (selected.Contains(chat.Id) && chat.Title != chat.Id && !string.IsNullOrWhiteSpace(chat.Title))
                    titles.TryAdd(chat.Id, chat.Title);
            }
            if (titles.Count == knownTitles) return;

            var updated = account with { ChatTitles = titles };
            await store.SaveAsync(updated);
            if (!token.IsCancellationRequested && !_closed)
            {
                ++_telegramSummaryRevision;
                SetTelegramChatSummary(updated);
            }
        }
        catch (Exception exception)
        {
            if (!token.IsCancellationRequested && !_closed)
                Log("WARN", "telegram.chat-titles", $"{exception.GetType().Name} (0x{exception.HResult:X8}).");
        }
    }

    private async Task WaitForTelegramProbeAsync(TimeSpan interval, CancellationToken token)
    {
        var wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _telegramProbeWake = wake;
        try { await wake.Task.WaitAsync(interval, token); }
        catch (TimeoutException) { }
        finally { if (ReferenceEquals(_telegramProbeWake, wake)) _telegramProbeWake = null; }
    }

    private static async Task CheckConnectionAsync(TelegramClientService client, TelegramConnectionMonitorOptions options,
        CancellationToken token)
    {
        using var probe = CancellationTokenSource.CreateLinkedTokenSource(token);
        probe.CancelAfter(TimeSpan.FromSeconds(options.CheckTimeoutSeconds));
        await client.CheckConnectionAsync(probe.Token);
        token.ThrowIfCancellationRequested();
    }

    private void SetTelegramMessageReady()
    {
        _telegramMessageState = ("Ожидаем сообщения Telegram.", InfoBarSeverity.Success);
        RenderTelegramStates();
    }

    private void SetTelegramSessionState(string message, InfoBarSeverity severity = InfoBarSeverity.Informational)
    {
        _telegramMessageState = _telegramConnectionState = (message, severity);
        RenderTelegramStates();
    }

    private void RenderTelegramStates()
    {
        if (_closed) return;
        if (UseTelegram)
        {
            string title = _telegramMessageState.Severity switch
            {
                InfoBarSeverity.Success => MonitoringOn,
                InfoBarSeverity.Warning or InfoBarSeverity.Error => MonitoringIssue,
                _ => "Подключение"
            };
            SetTileStatus(TelegramStatus, title, _telegramMessageState.Message, _telegramMessageState.Severity);
        }
        else
        {
            SetTileStatus(TelegramStatus, MonitoringOff, "Чтение сообщений Telegram на паузе.");
        }

        if (TelegramConnectionEnabled)
        {
            SetTileStatus(TelegramConnectionStatus, AvailabilityTitle(_telegramConnectionState.Severity),
                _telegramConnectionState.Message, _telegramConnectionState.Severity);
        }
        else
        {
            SetTileStatus(TelegramConnectionStatus, AvailabilityOff, "Проверка связи с Telegram на паузе.");
        }
    }
}
