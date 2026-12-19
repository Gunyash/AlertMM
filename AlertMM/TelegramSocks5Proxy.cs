using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace AlertMM;

internal sealed class TelegramSocks5ProxyException(string message, Exception? innerException = null)
    : IOException(message, innerException);

internal sealed class TelegramSocks5Proxy
{
    public const string DefaultAddress = "127.0.0.1:10808";
    private const byte Version = 5;
    private const byte Connect = 1;
    private const byte IPv4 = 1;
    private const byte Domain = 3;
    private const byte IPv6 = 4;
    private static readonly byte[] NoAuthenticationGreeting = [Version, 1, 0];

    public string Host { get; }
    public int Port { get; }

    private TelegramSocks5Proxy(string host, int port)
    {
        Host = host;
        Port = port;
    }

    public static bool TryParse(string? address, [NotNullWhen(true)] out TelegramSocks5Proxy? proxy)
    {
        proxy = null;
        if (string.IsNullOrWhiteSpace(address)) return false;

        var endpoint = address.AsSpan().Trim();
        int separator = endpoint.LastIndexOf(':');
        if (separator <= 0) return false;

        var portText = endpoint[(separator + 1)..];
        if (portText.ContainsAnyExceptInRange('0', '9') ||
            !int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out int port) ||
            port is < 1 or > 65535)
            return false;

        var host = endpoint[..separator];
        if (host[0] == '[')
        {
            if (host[^1] != ']' || !IPAddress.TryParse(host[1..^1], out var ip) || ip.AddressFamily != AddressFamily.InterNetworkV6)
                return false;
            proxy = new TelegramSocks5Proxy(ip.ToString(), port);
        }
        else
        {
            string name = host.ToString();
            if (Uri.CheckHostName(name) is not (UriHostNameType.Dns or UriHostNameType.IPv4)) return false;
            proxy = new TelegramSocks5Proxy(name, port);
        }
        return true;
    }

    public static async Task OpenTunnelAsync(NetworkStream stream, string host, int port, CancellationToken cancellationToken)
    {
        // The longest SOCKS5 reply address is a 255-byte domain followed by a 2-byte port.
        var reply = new byte[byte.MaxValue + sizeof(ushort)];

        await stream.WriteAsync(NoAuthenticationGreeting, cancellationToken).ConfigureAwait(false);
        await stream.ReadExactlyAsync(reply.AsMemory(0, 2), cancellationToken).ConfigureAwait(false);
        if (reply[0] != Version || reply[1] != 0)
            throw new TelegramSocks5ProxyException("Прокси Telegram не поддерживает SOCKS5 без авторизации.");

        await stream.WriteAsync(CreateConnectRequest(host, port), cancellationToken).ConfigureAwait(false);
        await stream.ReadExactlyAsync(reply.AsMemory(0, 4), cancellationToken).ConfigureAwait(false);
        if (reply[0] != Version || reply[2] != 0)
            throw new TelegramSocks5ProxyException("Прокси Telegram вернул некорректный ответ SOCKS5.");
        if (reply[1] != 0)
            throw new TelegramSocks5ProxyException($"Прокси SOCKS5 отклонил подключение к Telegram (код {reply[1]}).");

        byte addressType = reply[3];
        if (addressType == Domain)
            await stream.ReadExactlyAsync(reply.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
        int addressLength = addressType switch
        {
            IPv4 => 4,
            IPv6 => 16,
            Domain when reply[0] != 0 => reply[0],
            _ => throw new TelegramSocks5ProxyException("Прокси SOCKS5 вернул некорректный адрес.")
        };
        await stream.ReadExactlyAsync(reply.AsMemory(0, addressLength + sizeof(ushort)), cancellationToken).ConfigureAwait(false);
    }

    private static byte[] CreateConnectRequest(string host, int port)
    {
        byte addressType;
        byte[] address;
        if (IPAddress.TryParse(host, out var ip))
        {
            addressType = ip.AddressFamily == AddressFamily.InterNetwork ? IPv4 : IPv6;
            address = ip.GetAddressBytes();
        }
        else
        {
            byte[] domain = Encoding.ASCII.GetBytes(new IdnMapping().GetAscii(host));
            if (domain.Length > byte.MaxValue)
                throw new TelegramSocks5ProxyException("Домен Telegram слишком длинный для SOCKS5.");
            addressType = Domain;
            address = new byte[domain.Length + 1];
            address[0] = (byte)domain.Length;
            domain.CopyTo(address, 1);
        }

        var request = new byte[4 + address.Length + sizeof(ushort)];
        request[0] = Version;
        request[1] = Connect;
        request[3] = addressType;
        address.CopyTo(request, 4);
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(^sizeof(ushort)), (ushort)port);
        return request;
    }
}
