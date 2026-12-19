using System.Globalization;
using System.Text.Json;

namespace AlertMM;

internal sealed record LegacyTelegramSecrets(int ApiId, string ApiHash, string? PhoneNumber,
    HashSet<string> ChatIds, bool HasUnmappedChats)
{
    private const long ChannelMark = 1_000_000_000_000;

    public override string ToString() => nameof(LegacyTelegramSecrets);

    public static async Task<LegacyTelegramSecrets> ReadAsync(string path, CancellationToken cancellationToken)
    {
        await using var file = File.OpenRead(path);
        if (file.Length > 64 * 1024) throw new InvalidDataException("Файл настроек слишком большой.");
        using var reader = new StreamReader(file);
        using var document = JsonDocument.Parse(await reader.ReadToEndAsync(cancellationToken));
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("api_id", out var apiId) ||
            !TryReadInteger(apiId, out long id) || id is <= 0 or > int.MaxValue ||
            ReadText(root, "api_hash") is not { } hash || !TelegramAccountSettings.IsApiHash(hash))
        {
            throw new InvalidDataException("В файле должны быть корректные api_id и api_hash.");
        }

        string? phone = TelegramAccountSettings.NormalizePhoneNumber(ReadText(root, "phone_number")) ??
            TelegramAccountSettings.NormalizePhoneNumber(ReadText(root, "phone"));
        var chatIds = new HashSet<string>(StringComparer.Ordinal);
        bool hasUnmappedChats = !root.TryGetProperty("target_chat", out var target);
        if (!hasUnmappedChats)
        {
            IEnumerable<JsonElement> entries = target.ValueKind == JsonValueKind.Array ? target.EnumerateArray() : [target];
            foreach (var entry in entries)
            {
                if (TryReadInteger(entry, out long markedId) && GetPeerId(markedId) is { } chatId) chatIds.Add(chatId);
                else hasUnmappedChats = true;
            }
        }

        return new LegacyTelegramSecrets((int)id, hash, phone, chatIds, hasUnmappedChats);
    }

    private static string? ReadText(JsonElement root, string key) =>
        root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() : null;

    private static bool TryReadInteger(JsonElement value, out long number)
    {
        if (value.ValueKind == JsonValueKind.Number) return value.TryGetInt64(out number);
        return long.TryParse(value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() : null,
            NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out number);
    }

    private static string? GetPeerId(long markedId) => markedId switch
    {
        0 or long.MinValue or -ChannelMark => null,
        > 0 => FormattableString.Invariant($"user:{markedId}"),
        < -ChannelMark => FormattableString.Invariant($"channel:{-markedId - ChannelMark}"),
        _ => FormattableString.Invariant($"chat:{-markedId}")
    };
}
