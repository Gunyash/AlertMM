using System.Text.Json;

namespace AlertMM;

internal static class TgWsProxy
{
    public static string? ReadLink(string? appData)
    {
        if (string.IsNullOrWhiteSpace(appData) || !Path.IsPathFullyQualified(appData) ||
            (OperatingSystem.IsWindows() && !char.IsAsciiLetter(appData[0]))) return null;

        try
        {
            string folder = Path.Combine(appData, "TgWsProxy");
            string path = Path.Combine(folder, "config.json");
            if (new DriveInfo(appData).DriveType == DriveType.Network ||
                File.GetAttributes(appData).HasFlag(FileAttributes.ReparsePoint) ||
                File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint) ||
                File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return null;

            using var file = File.OpenRead(path);
            if (file.Length is 0 or > 64 * 1024) return null;
            using var document = JsonDocument.Parse(file, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("host", out var host) || host.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("port", out var port) || port.ValueKind != JsonValueKind.Number ||
                !port.TryGetUInt16(out ushort number) || number == 0 ||
                !root.TryGetProperty("secret", out var key) || key.ValueKind != JsonValueKind.String ||
                key.GetString() is not { Length: 32 } secret || !secret.All(char.IsAsciiHexDigit)) return null;

            // Never let an imported config redirect Telegram to another machine.
            string? server = host.GetString() switch
            {
                "127.0.0.1" or "localhost" or "0.0.0.0" => "127.0.0.1",
                "::1" or "::" => "::1",
                _ => null
            };
            return server is null ? null :
                FormattableString.Invariant($"tg://proxy?server={server}&port={number}&secret=dd{secret}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException
            or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }
}
