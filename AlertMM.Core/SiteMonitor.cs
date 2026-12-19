using System.Net;

namespace AlertMM.Core;

public sealed record SiteMonitorOptions(
    bool Enabled = false,
    string Url = "",
    int IntervalSeconds = 30,
    int TimeoutSeconds = 8,
    int FailureThreshold = 3,
    bool AlertOnOutage = true)
{
    public void Validate()
    {
        if ((Enabled || Url != "") && (!Uri.TryCreate(Url, UriKind.Absolute, out var address) ||
            address.Scheme is not ("http" or "https") || string.IsNullOrEmpty(address.Host) ||
            !address.IsWellFormedOriginalString() || address.UserInfo.Length > 0 || address.Fragment.Length > 0))
        {
            throw new InvalidDataException("site_monitor.url должен содержать полный адрес HTTP или HTTPS без логина, пароля и фрагмента.");
        }

        if (IntervalSeconds is < 5 or > 3600)
        {
            throw new InvalidDataException("site_monitor.interval_seconds должен быть целым числом от 5 до 3600.");
        }

        if (TimeoutSeconds is < 1 or > 60)
        {
            throw new InvalidDataException("site_monitor.timeout_seconds должен быть целым числом от 1 до 60.");
        }

        if (FailureThreshold is < 1 or > 10)
        {
            throw new InvalidDataException("site_monitor.failure_threshold должен быть целым числом от 1 до 10.");
        }
    }
}

public enum SiteMonitorState
{
    Disabled,
    Available,
    Reached,
    Degraded,
    Unavailable
}

public sealed record SiteMonitorUpdate(
    SiteMonitorState State,
    DateTimeOffset CheckedAt,
    int? StatusCode,
    int ConsecutiveFailures,
    string Detail,
    bool ShouldAlert,
    bool Recovered);

public sealed class SiteMonitor : IDisposable
{
    private readonly SiteMonitorOptions _options;
    private readonly Uri? _address;
    private readonly HttpClient _client;
    private readonly CancellationTokenSource _stopSource = new();
    private readonly CancellationToken _stopToken;
    private int _running;
    private int _disposed;

    public SiteMonitor(SiteMonitorOptions options, HttpMessageHandler? handler = null)
    {
        options.Validate();
        _options = options;
        _address = options.Enabled ? new Uri(options.Url) : null;
        _stopToken = _stopSource.Token;
        _client = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(options.TimeoutSeconds),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        })
        {
            Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds)
        };
    }

    public event Action<SiteMonitorUpdate>? Updated;

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (Interlocked.Exchange(ref _running, 1) != 0)
        {
            throw new InvalidOperationException("Проверка сайта уже запущена.");
        }

        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stopToken);
            var token = linked.Token;
            token.ThrowIfCancellationRequested();
            if (!_options.Enabled)
            {
                Updated?.Invoke(new SiteMonitorUpdate(SiteMonitorState.Disabled, DateTimeOffset.UtcNow, null, 0,
                    "Проверка доступности сайта выключена в конфиге.", false, false));
                return;
            }

            int failures = 0;
            bool outage = false;
            while (!token.IsCancellationRequested)
            {
                var result = await ProbeAsync(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                failures = result.Failed ? Math.Min(failures + 1, _options.FailureThreshold) : 0;
                bool outageNow = failures >= _options.FailureThreshold;
                var state = outageNow ? SiteMonitorState.Unavailable : result.State;
                Updated?.Invoke(new SiteMonitorUpdate(state, DateTimeOffset.UtcNow, result.StatusCode, failures,
                    result.Detail, _options.AlertOnOutage && outageNow && !outage, outage && !outageNow));
                outage = outageNow;
                await Task.Delay(TimeSpan.FromSeconds(_options.IntervalSeconds), token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || _stopToken.IsCancellationRequested)
        {
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref _disposed) != 0)
        {
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    private async Task<ProbeResult> ProbeAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _client.GetAsync(_address, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            int code = (int)response.StatusCode;
            if (response.IsSuccessStatusCode)
            {
                return new ProbeResult(SiteMonitorState.Available, code, $"Сайт отвечает (HTTP {code}).");
            }

            return response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new ProbeResult(SiteMonitorState.Reached, code,
                    $"Сайт отвечает (HTTP {code}). Возможно, требуется вход или доступ ограничен."),
                HttpStatusCode.ProxyAuthenticationRequired => new ProbeResult(SiteMonitorState.Degraded, code,
                    "Прокси требует авторизацию (HTTP 407). Доступность сайта не подтверждена."),
                _ when code >= 500 => new ProbeResult(SiteMonitorState.Degraded, code, $"Сервер вернул ошибку HTTP {code}."),
                _ when code is >= 300 and < 400 => new ProbeResult(SiteMonitorState.Reached, code,
                    $"Сайт ответил перенаправлением HTTP {code}."),
                _ => new ProbeResult(SiteMonitorState.Reached, code, $"Сайт ответил HTTP {code}.")
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ProbeResult(SiteMonitorState.Degraded, null, $"Сайт не ответил за {_options.TimeoutSeconds} сек.");
        }
        catch (HttpRequestException exception)
        {
            string detail = exception.HttpRequestError switch
            {
                HttpRequestError.NameResolutionError => "Не удалось разрешить имя сайта через DNS.",
                HttpRequestError.ConnectionError => "Не удалось установить соединение с сайтом.",
                HttpRequestError.SecureConnectionError => "Не удалось установить защищённое соединение TLS.",
                HttpRequestError.ProxyTunnelError => "Прокси не смог подключиться к сайту.",
                _ => $"Ошибка HTTP-соединения: {exception.HttpRequestError} (0x{exception.HResult:X8})."
            };
            return new ProbeResult(SiteMonitorState.Degraded, null, detail);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _stopSource.Cancel();
            _client.Dispose();
            _stopSource.Dispose();
        }
    }

    private readonly record struct ProbeResult(SiteMonitorState State, int? StatusCode, string Detail)
    {
        public bool Failed => State == SiteMonitorState.Degraded;
    }
}
