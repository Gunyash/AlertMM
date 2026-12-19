using AlertMM.Core;
using Microsoft.UI.Dispatching;
using System.Runtime.InteropServices;
using System.Xml;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace AlertMM;

internal sealed record NotificationDiagnostic(string Operation, string Message, int? HResult = null, string? Source = null);

internal sealed record MattermostNotification(
    string AppId, string AppName, string Title, string Body, DateTimeOffset CreatedAt, string? WebHost)
{
    public string Text => string.Join('\n', new[] { Title, Body }.Where(part => part.Length > 0));
    public string Source => WebHost is null ? (AppName.Length == 0 ? AppId : AppName) : $"{AppName} · {WebHost}";
}

internal sealed class NotificationMonitor
{
    private readonly DispatcherQueueTimer _timer;
    private UserNotificationListener? _listener;
    private NotificationTracker? _tracker;
    private bool _scanning;
    private bool _readHistory;
    private string? _readError;
    private int _scanFailures;
    private readonly Dictionary<string, DateTimeOffset> _lastDiagnostic = new();
    private readonly HashSet<WebNotificationBrowser> _reportedRecoveredOrigins = [];
    private const int ClassNotRegistered = unchecked((int)0x80040154);

    public NotificationMonitor(DispatcherQueue dispatcher)
    {
        _timer = dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(3);
        _timer.Tick += async (_, _) => await ScanAsync();
    }

    public MonitorConfig? Config { get; set; }
    public bool IsRunning => _tracker is not null;

    public event Action<MattermostNotification>? Received;
    public event Action<MattermostNotification>? HistoryFound;
    public event Action<WebNotificationBrowser>? BrowserAttributionMissing;
    public event Action<string?>? ReadStatusChanged;
    public event Action? AccessLost;
    public event Action<NotificationDiagnostic>? Diagnostic;

    public async Task<UserNotificationListenerAccessStatus> StartAsync(bool requestAccess)
    {
        var listener = _listener ??= UserNotificationListener.Current;
        var status = listener.GetAccessStatus();
        if (requestAccess && status == UserNotificationListenerAccessStatus.Unspecified)
        {
            status = await listener.RequestAccessAsync();
        }

        if (status != UserNotificationListenerAccessStatus.Allowed || IsRunning)
        {
            return status;
        }

        _tracker = new NotificationTracker(DateTimeOffset.UtcNow);
        _readHistory = true;
        _readError = null;
        _scanFailures = 0;
        _timer.Interval = TimeSpan.FromSeconds(3);
        _timer.Start();
        return status;
    }

    public void Stop()
    {
        _timer.Stop();
        _tracker = null;
        _listener = null;
    }

    private async Task ScanAsync()
    {
        if (_scanning || _tracker is not { } tracker)
        {
            return;
        }

        _scanning = true;
        string operation = "notifications.listener";
        try
        {
            var listener = _listener ??= UserNotificationListener.Current;
            operation = "notifications.access";
            if (listener.GetAccessStatus() != UserNotificationListenerAccessStatus.Allowed)
            {
                Stop();
                AccessLost?.Invoke();
                return;
            }

            // Subscribing to NotificationChanged can crash WpnUserService on Windows 11.
            operation = "notifications.snapshot";
            var notifications = await listener.GetNotificationsAsync(NotificationKinds.Toast);
            if (!ReferenceEquals(_tracker, tracker))
            {
                return;
            }

            if (_scanFailures > 0)
            {
                _scanFailures = 0;
                _timer.Interval = TimeSpan.FromSeconds(3);
                Diagnostic?.Invoke(new("notifications.recovered", "Чтение уведомлений Windows восстановлено."));
                SetReadError(null);
            }
            var ordered = notifications
                .Where(item => _readHistory || tracker.ShouldInspect(new(item.Id, item.CreationTime)))
                .OrderBy(item => item.CreationTime).ToArray();
            foreach (var notification in ordered)
            {
                Inspect(notification);
            }

            if (_readHistory && Config is { } config)
            {
                _readHistory = false;
                Diagnostic?.Invoke(new("notifications.snapshot.ready",
                    $"Список уведомлений Windows прочитан. Уведомлений в списке: {ordered.Length}."));
                for (int i = ordered.Length - 1; i >= 0; i--)
                {
                    var notification = ordered[i];
                    if (tracker.IsHistorical(notification.CreationTime) &&
                        TryRead(notification, config, out var message) && message is not null)
                    {
                        HistoryFound?.Invoke(message);
                        break;
                    }
                }
            }
        }
        catch (Exception exception) when (IsWindowsReadError(exception))
        {
            if (ReferenceEquals(_tracker, tracker))
            {
                _scanFailures = Math.Min(_scanFailures + 1, 5);
                _timer.Interval = TimeSpan.FromSeconds(3 * (1 << _scanFailures));
                Report(operation, exception);
                if (exception.HResult == ClassNotRegistered && _scanFailures == 2)
                {
                    _listener = null;
                }

                SetReadError(exception.HResult == ClassNotRegistered
                    ? "Системный компонент уведомлений Windows временно недоступен. AlertMM повторит попытку. Подробности в журнале диагностики."
                    : "Windows временно не отвечает на запрос списка уведомлений. AlertMM повторит попытку. Подробности в журнале диагностики.");
            }
        }
        finally
        {
            _scanning = false;
        }
    }

    private void Inspect(UserNotification notification)
    {
        if (_tracker is not { } tracker || Config is not { } config)
        {
            return;
        }

        var key = new NotificationKey(notification.Id, notification.CreationTime);
        if (tracker.ShouldInspect(key) && TryRead(notification, config, out var message, reportMissingOrigin: true))
        {
            tracker.MarkInspected(key);
            if (message is not null)
            {
                Received?.Invoke(message);
            }
        }
    }

    private bool TryRead(UserNotification notification, MonitorConfig config, out MattermostNotification? message,
        bool reportMissingOrigin = false)
    {
        message = null;
        string operation = "notifications.toast.app";
        try
        {
            var info = notification.AppInfo;
            var appId = info?.AppUserModelId ?? string.Empty;
            var browser = MonitorConfig.GetBrowser(appId, string.Empty);
            operation = "notifications.toast.display_name";
            var appName = browser is not null || config.IsMattermost(appId, string.Empty)
                ? string.Empty : info?.DisplayInfo?.DisplayName ?? string.Empty;
            browser ??= MonitorConfig.GetBrowser(appId, appName);
            if (browser is null ? !config.IsMattermost(appId, appName) : !config.HasWebHosts)
            {
                return true;
            }

            operation = "notifications.toast.read";
            var visual = notification.Notification.Visual;
            var binding = visual.GetBinding(KnownNotificationBindings.ToastGeneric) ?? visual.Bindings.FirstOrDefault();
            var lines = binding?.GetTextElements().Select(element => element.Text ?? string.Empty).ToArray() ?? [];
            var title = lines.FirstOrDefault() ?? string.Empty;
            var body = string.Join('\n', lines.Skip(1));
            string? webHost = null;
            if (browser is { } sourceBrowser)
            {
                if (sourceBrowser == WebNotificationBrowser.Edge && MonitorConfig.GetEdgeSiteHost(appId) is not null)
                {
                    webHost = config.GetAllowedEdgeSiteHost(appId);
                    if (webHost is null) return true;
                }
                else
                {
                    webHost = config.GetMattermostWebHost(lines, sourceBrowser);
                }
                bool missingOrigin = lines.Length != 3 || string.IsNullOrWhiteSpace(lines[2]);
                // Edge can show the browser in the attribution line and the website in
                // the notification header, which GetTextElements does not include.
                if (webHost is null && (missingOrigin || sourceBrowser == WebNotificationBrowser.Edge))
                {
                    // The notification permission also gates the fallback. Do not scan the
                    // store or use fields from any other toast, even when Windows omits data.
                    var payload = TryReadOriginalPayload(notification, appId, title, sourceBrowser);
                    if (payload is not null)
                    {
                        webHost = config.GetMattermostWebHost([payload.Title, payload.Body, payload.Attribution], sourceBrowser);
                        title = payload.Title;
                        body = payload.Body;
                        if (webHost is not null && _reportedRecoveredOrigins.Add(sourceBrowser))
                        {
                            Diagnostic?.Invoke(new("notifications.browser.origin", "Адрес сайта прочитан из исходного уведомления Windows.", Source: appId));
                        }
                    }
                    else if (missingOrigin && reportMissingOrigin)
                    {
                        BrowserAttributionMissing?.Invoke(sourceBrowser);
                    }
                }
                else if (webHost is not null && lines.Length >= 2)
                {
                    body = lines[1];
                }

                if (webHost is null)
                {
                    return true;
                }
            }

            string sourceName = browser == WebNotificationBrowser.Edge ? "Microsoft Edge" : browser?.ToString() ?? appName;
            message = new MattermostNotification(appId, sourceName, title, body,
                notification.CreationTime, webHost);
            return true;
        }
        catch (NotImplementedException exception)
        {
            // Some Windows toasts lack a supported AppInfo projection. Skip only that toast.
            Report(operation, exception);
            return true;
        }
        catch (Exception exception) when (IsWindowsReadError(exception) || exception is ArgumentException)
        {
            Report(operation, exception);
            return false;
        }
    }

    private BrowserToastPayload? TryReadOriginalPayload(UserNotification notification, string appId, string title,
        WebNotificationBrowser browser)
    {
        if (_listener?.GetAccessStatus() != UserNotificationListenerAccessStatus.Allowed) return null;

        try
        {
            return BrowserToastStore.Read(notification.Id, appId, notification.CreationTime, title, browser);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or XmlException
            or DllNotFoundException or EntryPointNotFoundException)
        {
            Report("notifications.browser.store", exception);
            return null;
        }
    }

    private static bool IsWindowsReadError(Exception exception) => exception is COMException or UnauthorizedAccessException
        || exception.HResult == ClassNotRegistered;

    private void Report(string operation, Exception exception)
    {
        var now = DateTimeOffset.UtcNow;
        var key = $"{operation}:{exception.HResult}";
        if (_lastDiagnostic.TryGetValue(key, out var last) && now - last < TimeSpan.FromMinutes(1)) return;
        _lastDiagnostic[key] = now;
        Diagnostic?.Invoke(new NotificationDiagnostic(operation, exception.Message, exception.HResult));
    }

    private void SetReadError(string? error)
    {
        if (_readError != error)
        {
            _readError = error;
            ReadStatusChanged?.Invoke(error);
        }
    }
}
