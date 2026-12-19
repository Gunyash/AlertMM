using System.Security.Cryptography;
using System.Text.Json;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.DataProtection;

namespace AlertMM;

internal enum TelegramChatRuleMode { Shared, AnyMessage, CustomRules }

internal sealed record TelegramAccountSettings(int ApiId, string ApiHash, string PhoneNumber, string SessionKey,
    Guid SessionId, string[] ChatIds)
{
    public Dictionary<string, string>? ChatTitles { get; init; }
    public Dictionary<string, TelegramChatRuleMode>? ChatRuleModes { get; init; }
    public bool UseSocks5Proxy { get; init; }
    public string Socks5ProxyAddress { get; init; } = TelegramSocks5Proxy.DefaultAddress;
    public bool UseMTProxy { get; init; }
    public string? MTProxyLink { get; init; }

    public TelegramChatRuleMode GetChatRuleMode(string chatId) =>
        ChatRuleModes?.GetValueOrDefault(chatId) ?? TelegramChatRuleMode.Shared;

    public override string ToString() => nameof(TelegramAccountSettings);

    public static TelegramAccountSettings Create(int apiId, string apiHash, string phoneNumber) =>
        new(apiId, apiHash, phoneNumber, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), Guid.NewGuid(), []);

    public static bool IsApiHash(string? value) => value is { Length: 32 } && value.All(char.IsAsciiHexDigit);

    public static bool IsPhoneNumber(string? value) => value is { Length: >= 8 and <= 16 } && value[0] == '+' &&
        value[1] is >= '1' and <= '9' && value.Skip(2).All(char.IsAsciiDigit);

    public static string? NormalizePhoneNumber(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string number = new(value.Where(character => !char.IsWhiteSpace(character) && character is not ('(' or ')' or '-')).ToArray());
        if (!number.StartsWith('+')) number = "+" + number;
        return IsPhoneNumber(number) ? number : null;
    }
}

internal sealed class TelegramSettingsStore(string localFolder)
{
    private readonly string _path = Path.Combine(localFolder, "telegram.account");
    private readonly string _sessions = Path.Combine(localFolder, "telegram-sessions");

    public async Task<TelegramAccountSettings?> LoadAsync()
    {
        byte[] encrypted;
        try
        {
            encrypted = await File.ReadAllBytesAsync(_path).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        var buffer = await new DataProtectionProvider().UnprotectAsync(CryptographicBuffer.CreateFromByteArray(encrypted));
        CryptographicBuffer.CopyToByteArray(buffer, out byte[] plain);
        try
        {
            var account = JsonSerializer.Deserialize<TelegramAccountSettings>(plain);
            if (account is null || !IsValid(account)) throw new InvalidDataException("Настройки входа Telegram повреждены.");
            return account;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public async Task SaveAsync(TelegramAccountSettings settings)
    {
        if (!IsValid(settings)) throw new ArgumentException("Некорректные настройки входа Telegram.", nameof(settings));

        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(settings);
        byte[] encrypted;
        try
        {
            var provider = new DataProtectionProvider("LOCAL=user");
            var buffer = await provider.ProtectAsync(CryptographicBuffer.CreateFromByteArray(plain));
            CryptographicBuffer.CopyToByteArray(buffer, out encrypted);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }

        Directory.CreateDirectory(localFolder);
        string temp = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, encrypted).ConfigureAwait(false);
            File.Move(temp, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    public TelegramCredentials GetCredentials(TelegramAccountSettings settings)
    {
        if (settings.UseSocks5Proxy && settings.UseMTProxy)
            throw new InvalidDataException("Выберите один тип прокси для Telegram.");
        TelegramSocks5Proxy? proxy = null;
        if (settings.UseSocks5Proxy && !TelegramSocks5Proxy.TryParse(settings.Socks5ProxyAddress, out proxy))
            throw new InvalidDataException("Проверьте адрес прокси SOCKS5 для Telegram.");
        string? mtProxyUrl = null;
        if (settings.UseMTProxy && !TelegramMtProxy.TryParse(settings.MTProxyLink, out mtProxyUrl))
            throw new InvalidDataException("Проверьте ссылку на MTProto-прокси для Telegram.");
        Directory.CreateDirectory(_sessions);
        return new TelegramCredentials(settings.ApiId, settings.ApiHash, settings.PhoneNumber,
            GetSessionPath(settings), settings.SessionKey, proxy, mtProxyUrl);
    }

    public void Forget(TelegramAccountSettings? settings)
    {
        File.Delete(_path);
        if (settings is not null) DeleteSession(settings);
    }

    public void DeleteSession(TelegramAccountSettings settings)
    {
        if (Directory.Exists(_sessions)) File.Delete(GetSessionPath(settings));
    }

    private string GetSessionPath(TelegramAccountSettings settings) => Path.Combine(_sessions, $"{settings.SessionId:N}.session");

    private static bool IsValid(TelegramAccountSettings settings) => settings.ApiId > 0 &&
        TelegramAccountSettings.IsApiHash(settings.ApiHash) && TelegramAccountSettings.IsPhoneNumber(settings.PhoneNumber) &&
        settings.SessionId != Guid.Empty && settings.SessionKey is { Length: 64 } && settings.SessionKey.All(char.IsAsciiHexDigit) &&
        settings.ChatIds is { Length: > 0 } && settings.ChatIds.All(id => !string.IsNullOrWhiteSpace(id)) &&
        !(settings.UseSocks5Proxy && settings.UseMTProxy) &&
        (!settings.UseSocks5Proxy || TelegramSocks5Proxy.TryParse(settings.Socks5ProxyAddress, out _)) &&
        (!settings.UseMTProxy || TelegramMtProxy.TryParse(settings.MTProxyLink, out _)) &&
        (settings.ChatRuleModes is null || settings.ChatRuleModes.Values.All(mode => Enum.IsDefined(mode)));
}
