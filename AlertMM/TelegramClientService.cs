using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Web;
using TL;
using WTelegram;

namespace AlertMM;

internal sealed record TelegramCredentials(int ApiId, string ApiHash, string PhoneNumber, string SessionPath,
    string? SessionKey = null, TelegramSocks5Proxy? Proxy = null, string? MTProxyUrl = null)
{
    public string? ProxyType => MTProxyUrl is not null ? "MTProto" : Proxy is not null ? "SOCKS5" : null;

    public override string ToString() => nameof(TelegramCredentials);
}

internal enum TelegramProxyMode { Direct, Socks5, MtProto }

internal static class TelegramMtProxy
{
    public static bool TryParse(string? link, [NotNullWhen(true)] out string? url)
    {
        url = null;
        if (!Uri.TryCreate(link?.Trim(), UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0 ||
            uri.Fragment.Length != 0 || !uri.IsDefaultPort)
            return false;

        bool telegramLink = uri.Scheme == "tg" && uri.Host == "proxy" && uri.AbsolutePath is "" or "/";
        bool webLink = uri.Scheme == Uri.UriSchemeHttps && uri.Host == "t.me" && uri.AbsolutePath == "/proxy";
        if (!telegramLink && !webLink) return false;

        var query = HttpUtility.ParseQueryString(uri.Query);
        if (query.GetValues("server") is not [var host] || query.GetValues("port") is not [var portText] ||
            query.GetValues("secret") is not [var secret])
            return false;

        if (IPAddress.TryParse(host, out var address)) host = address.ToString();
        else if (Uri.CheckHostName(host) != UriHostNameType.Dns) return false;

        if (portText.AsSpan().ContainsAnyExceptInRange('0', '9') ||
            !int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out int port) ||
            port is < 1 or > 65535)
            return false;

        // The standard 16-byte secret and the padded transport secret emitted by TG WS Proxy are hex encoded.
        bool paddedSecret = secret.Length == 34 && secret.StartsWith("dd", StringComparison.OrdinalIgnoreCase);
        if (!(paddedSecret || secret.Length == 32) || !secret.All(char.IsAsciiHexDigit)) return false;

        url = FormattableString.Invariant($"tg://proxy?server={Uri.EscapeDataString(host)}&port={port}&secret={secret.ToLowerInvariant()}");
        return true;
    }
}

internal enum TelegramLoginPrompt { VerificationCode, Password, Email, EmailVerificationCode }

internal sealed record TelegramChat(string Id, string Title)
{
    public string Label => Title == Id ? Title : $"{Title} · {Id}";
}

internal sealed record TelegramMessage(string ChatId, string ChatTitle, int MessageId, string Text, DateTimeOffset CreatedAt);

internal sealed class TelegramAuthenticationRequiredException() : InvalidOperationException(
    "Войдите в аккаунт в настройках Telegram, чтобы возобновить мониторинг.");

internal sealed class TelegramClientService : IAsyncDisposable
{
    private readonly SemaphoreSlim _lifecycle = new(1);
    private HashSet<string> _watchedChats = new(StringComparer.Ordinal);
    private Connection? _connection;
    private bool _disposed;

    // The SDK can log login and account details. AlertMM reports its own diagnostic events.
    static TelegramClientService() => Helpers.Log = static (_, _) => { };

    public bool IsConnected => Volatile.Read(ref _connection) is { Client.Disconnected: false };

    public event Action<TelegramMessage>? MessageReceived;

    public void SetWatchedChats(IReadOnlyCollection<string> chatIds) =>
        Volatile.Write(ref _watchedChats, new HashSet<string>(chatIds, StringComparer.Ordinal));

    public async Task LoginAsync(TelegramCredentials credentials,
        Func<TelegramLoginPrompt, CancellationToken, Task<string?>>? prompt = null,
        CancellationToken cancellationToken = default)
    {
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_connection is not null) throw new InvalidOperationException("Сначала отключите текущее подключение к Telegram.");
            ValidateCredentials(credentials);
            string? mtProxyUrl = null;
            if (credentials.MTProxyUrl is not null &&
                (credentials.Proxy is not null || !TelegramMtProxy.TryParse(credentials.MTProxyUrl, out mtProxyUrl)))
                throw new ArgumentException("Проверьте настройки MTProto-прокси для Telegram.");
            if (prompt is null && !File.Exists(credentials.SessionPath)) throw new TelegramAuthenticationRequiredException();
            Directory.CreateDirectory(Path.GetDirectoryName(credentials.SessionPath)!);

            using var login = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            login.CancelAfter(prompt is null ? TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(5));
            var loginToken = login.Token;
            Func<TelegramLoginPrompt, CancellationToken, Task<string?>>? loginPrompt = prompt;
            var lifetime = new CancellationTokenSource();
            Client? client = null;
            try
            {
                var telegram = client = new Client(key => key switch
                {
                    "api_id" => credentials.ApiId.ToString(CultureInfo.InvariantCulture),
                    "api_hash" => credentials.ApiHash,
                    "session_pathname" => credentials.SessionPath,
                    "session_key" => credentials.SessionKey!,
                    "phone_number" => credentials.PhoneNumber,
                    "verification_code" => RequestLoginValue(loginPrompt, TelegramLoginPrompt.VerificationCode, loginToken),
                    "password" => RequestLoginValue(loginPrompt, TelegramLoginPrompt.Password, loginToken),
                    "email" => RequestLoginValue(loginPrompt, TelegramLoginPrompt.Email, loginToken),
                    "email_verification_code" => RequestLoginValue(loginPrompt, TelegramLoginPrompt.EmailVerificationCode, loginToken),
                    "first_name" or "last_name" => throw new InvalidOperationException("Для подключения нужен существующий аккаунт Telegram."),
                    _ => null!
                })
                {
                    MTProxyUrl = mtProxyUrl,
                    TcpHandler = (host, port) => ConnectTcpAsync(host, port, credentials.Proxy, lifetime.Token)
                };

                if (prompt is null && telegram.UserId == 0) throw new TelegramAuthenticationRequiredException();
                // Some SDK configuration callbacks are synchronous. Keep them off the WinUI thread.
                var updates = await Task.Run(async () =>
                {
                    var manager = telegram.WithUpdateManager(update => OnUpdate(telegram, update));
                    manager.Log = null;
                    await telegram.LoginUserIfNeeded(reloginOnFailedResume: prompt is not null).ConfigureAwait(false);
                    return manager;
                }, loginToken).WaitAsync(loginToken).ConfigureAwait(false);
                loginToken.ThrowIfCancellationRequested();

                Volatile.Write(ref _connection, new Connection(telegram, updates, lifetime, DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
            }
            catch (Exception exception)
            {
                await StopClientAsync(client, lifetime).ConfigureAwait(false);
                if (client is null && exception is WTException ||
                    prompt is null && (IsAuthorizationError(exception) || exception is CryptographicException or InvalidDataException))
                    throw new TelegramAuthenticationRequiredException();
                if (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested && loginToken.IsCancellationRequested)
                    throw new TimeoutException("Истекло время подключения к Telegram.");
                throw;
            }
            finally
            {
                // Releasing the callback prevents the persistent client from retaining the setup dialog.
                loginPrompt = null;
            }
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public async Task<IReadOnlyList<TelegramChat>> GetChatsAsync(CancellationToken cancellationToken = default)
    {
        var connection = GetConnection();
        var dialogs = await connection.Client.Messages_GetAllDialogs()
            .WaitAsync(TimeSpan.FromSeconds(45), cancellationToken).ConfigureAwait(false);
        dialogs.CollectUsersChats(connection.Updates.Users, connection.Updates.Chats);

        var result = new List<TelegramChat>();
        foreach (var dialog in dialogs.Dialogs.OfType<Dialog>())
        {
            if (GetChatId(dialog.Peer) is not { } id) continue;
            result.Add(new TelegramChat(id, GetTitle(dialogs.UserOrChat(dialog.Peer), id)));
        }
        return result.DistinctBy(chat => chat.Id).OrderBy(chat => chat.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public async Task CheckConnectionAsync(CancellationToken cancellationToken)
    {
        try
        {
            await GetConnection().Client.Updates_GetState().WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (RpcException exception) when (IsAuthorizationError(exception))
        {
            throw new TelegramAuthenticationRequiredException();
        }
    }

    public Task DisconnectAsync() => StopAsync(dispose: false);

    public async ValueTask DisposeAsync() => await StopAsync(dispose: true).ConfigureAwait(false);

    private async Task StopAsync(bool dispose)
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            if (dispose) _disposed = true;
            if (Interlocked.Exchange(ref _connection, null) is { } connection)
                await StopClientAsync(connection.Client, connection.Lifetime).ConfigureAwait(false);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private Connection GetConnection() => Volatile.Read(ref _connection)
        ?? throw new InvalidOperationException("Сначала подключите Telegram.");

    private Task OnUpdate(Client client, Update update)
    {
        if (Volatile.Read(ref _connection) is not { } connection || !ReferenceEquals(connection.Client, client) ||
            update is not UpdateNewMessage { message: Message message } || (message.flags & Message.Flags.out_) != 0 ||
            GetChatId(message.peer_id) is not { } id ||
            !Volatile.Read(ref _watchedChats).Contains(id))
            return Task.CompletedTask;

        var time = new DateTimeOffset(DateTime.SpecifyKind(message.date, DateTimeKind.Utc));
        if (time.ToUnixTimeSeconds() >= connection.StartedAt)
        {
            string title = GetTitle(connection.Updates.UserOrChat(message.peer_id), id);
            MessageReceived?.Invoke(new TelegramMessage(id, title, message.id, message.message ?? string.Empty, time));
        }
        return Task.CompletedTask;
    }

    private static string? GetChatId(Peer? peer) => peer switch
    {
        PeerUser user => FormattableString.Invariant($"user:{user.user_id}"),
        PeerChat chat => FormattableString.Invariant($"chat:{chat.chat_id}"),
        PeerChannel channel => FormattableString.Invariant($"channel:{channel.channel_id}"),
        _ => null
    };

    private static string GetTitle(IPeerInfo? peer, string fallback)
    {
        string? title = peer switch
        {
            ChatBase chat => chat.Title,
            User user => $"{user.first_name} {user.last_name}".Trim(),
            _ => null
        };
        if (!string.IsNullOrWhiteSpace(title)) return title;
        return peer is User { username: { Length: > 0 } username } ? username : fallback;
    }

    private static string RequestLoginValue(Func<TelegramLoginPrompt, CancellationToken, Task<string?>>? prompt,
        TelegramLoginPrompt request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (prompt is null) throw new TelegramAuthenticationRequiredException();
        return prompt(request, cancellationToken).WaitAsync(cancellationToken).GetAwaiter().GetResult()
            ?? throw new OperationCanceledException(cancellationToken);
    }

    private static async Task<TcpClient> ConnectTcpAsync(string host, int port, TelegramSocks5Proxy? proxy,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var socket = new TcpClient();
        try
        {
            await socket.ConnectAsync(proxy?.Host ?? host, proxy?.Port ?? port, timeout.Token).ConfigureAwait(false);
            if (proxy is not null)
                await TelegramSocks5Proxy.OpenTunnelAsync(socket.GetStream(), host, port, timeout.Token).ConfigureAwait(false);
            return socket;
        }
        catch (Exception exception)
        {
            socket.Dispose();
            if (proxy is not null)
            {
                if (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
                    throw new TelegramSocks5ProxyException("Прокси SOCKS5 для Telegram не ответил вовремя.", exception);
                if (exception is SocketException)
                    throw new TelegramSocks5ProxyException("Не удалось подключиться к прокси SOCKS5. Проверьте адрес и включите прокси.", exception);
                if (exception is IOException and not TelegramSocks5ProxyException)
                    throw new TelegramSocks5ProxyException("Прокси SOCKS5 закрыл соединение при подключении к Telegram.", exception);
            }
            throw;
        }
    }

    private static async Task StopClientAsync(Client? client, CancellationTokenSource lifetime)
    {
        using (lifetime)
        {
            lifetime.Cancel();
            if (client is not null) await client.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static bool IsAuthorizationError(Exception exception) => exception is RpcException rpc &&
        (rpc.Code == 401 || rpc.Message is "AUTH_KEY_DUPLICATED" or "SESSION_REVOKED");

    private static void ValidateCredentials(TelegramCredentials credentials)
    {
        if (credentials.ApiId <= 0 || credentials.ApiHash.Length != 32 || !credentials.ApiHash.All(Uri.IsHexDigit) ||
            string.IsNullOrWhiteSpace(credentials.PhoneNumber) || !Path.IsPathFullyQualified(credentials.SessionPath) ||
            credentials.SessionKey is { } key && (key.Length != 64 || !key.All(Uri.IsHexDigit)))
            throw new ArgumentException("Проверьте API ID, API Hash, номер телефона и данные локальной сессии Telegram.");
    }

    private sealed record Connection(Client Client, UpdateManager Updates, CancellationTokenSource Lifetime, long StartedAt);
}
