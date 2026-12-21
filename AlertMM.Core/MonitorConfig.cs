using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AlertMM.Core;

public enum WebNotificationBrowser
{
    Firefox,
    Chrome,
    Edge
}

public sealed record TelegramConnectionMonitorOptions(
    bool Enabled = true,
    int CheckIntervalSeconds = 15,
    int CheckTimeoutSeconds = 10,
    int FailureThreshold = 3,
    int RealertIntervalSeconds = 600);

public sealed partial class MonitorConfig
{
    public const string EdgeWebNotificationPrefix = "Microsoft.MicrosoftEdge.Stable_8wekyb3d8bbwe!";
    public const string SettingsFileName = "monitor-settings.json";
    private static readonly string[] DefaultAppIds = ["Mattermost.Desktop", "com.Mattermost.Desktop"];
    private static readonly string[] DefaultDisplayNames = ["Mattermost"];
    private static TimeSpan RegexTimeout => TimeSpan.FromMilliseconds(250);
    private static readonly Regex AttributionHost = new(
        @"(?<![\p{L}\p{M}\p{N}._-])[\p{L}\p{M}\p{N}-]+(?:\.[\p{L}\p{M}\p{N}-]+)+\.?(?::[0-9]{1,5})?(?![\p{L}\p{M}\p{N}._:-])",
        RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex ChromeAppId = new(
        @"\AChrome(?:Beta|Dev|Canary)?(?:\.(?:[A-Z2-7]{26}|_crx_[a-p]{32}(?:\.[a-z0-9.]+)?))?\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, RegexTimeout);
    private static readonly HashSet<string> ChromeDisplayNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Google Chrome", "Google Chrome Beta", "Google Chrome Dev", "Google Chrome Canary", "Google Chrome SxS"
    };
    private static readonly Regex EdgeAppId = new(
        @"\A(?:MSEdge(?:Beta|Dev|Canary|SxS)?(?:\.(?:[A-Z2-7]{26}|_crx_[a-p]{32}(?:\.[a-z0-9.]+)?))?|Microsoft\.MicrosoftEdge\.Stable_8wekyb3d8bbwe!(?:App|MSEdge))\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, RegexTimeout);
    private static readonly HashSet<string> EdgeDisplayNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft Edge", "Microsoft Edge Beta", "Microsoft Edge Dev", "Microsoft Edge Canary"
    };

    private readonly NotificationRules _mattermostRules;
    private readonly NotificationRules _telegramRules;
    private readonly HashSet<string> _appIds;
    private readonly HashSet<string> _displayNames;
    private readonly HashSet<string> _webHosts;

    private MonitorConfig(JsonElement root, string configPath, string? bundledSoundDirectory)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("В config.json должен быть JSON-объект.");
        }

        RejectDuplicateFields(root, "config");
        var rules = ReadSection(root, "rules");
        var sources = ReadSection(root, "sources");
        var soundSection = ReadSection(root, "sound");
        if (root.TryGetProperty("rules", out _)) CheckKeys(rules, "rules", "alert_patterns", "ignore_patterns", "ignore_by_host");
        if (root.TryGetProperty("sources", out _)) CheckKeys(sources, "sources", "mattermost_app_ids", "mattermost_display_names",
            "mattermost_web_hosts", "notification_title_patterns");
        if (root.TryGetProperty("sound", out _)) CheckKeys(soundSection, "sound", "path");
        _mattermostRules = new NotificationRules(
            ReadPatterns(rules, "alert_patterns"), ReadPatterns(rules, "ignore_patterns"),
            ReadHostRules(rules), ReadPatterns(sources, "notification_title_patterns", []));
        (_telegramRules, TelegramConnectionMonitor) = ReadTelegramOptions(root, _mattermostRules);
        _appIds = new HashSet<string>(ReadStrings(sources, "mattermost_app_ids", DefaultAppIds),
            StringComparer.OrdinalIgnoreCase);
        _displayNames = new HashSet<string>(ReadStrings(sources, "mattermost_display_names", DefaultDisplayNames),
            StringComparer.OrdinalIgnoreCase);
        SiteMonitor = ReadSiteMonitor(root);
        _webHosts = new HashSet<string>(ReadStrings(sources, "mattermost_web_hosts", []).Select(host =>
            NormalizeHost(host.Trim()) ?? throw new InvalidDataException(
                $"В mattermost_web_hosts укажите только имя хоста, например chat.example.org. Недопустимое значение «{host}».")),
            StringComparer.OrdinalIgnoreCase);
        // Older profiles may specify the Mattermost site without a browser allowlist.
        UsesSiteHost = !sources.TryGetProperty("mattermost_web_hosts", out _);
        if (UsesSiteHost && SiteMonitor.Url.Length > 0 &&
            NormalizeHost(new Uri(SiteMonitor.Url).IdnHost) is { } siteHost)
        {
            _webHosts.Add(siteHost);
        }

        if (_appIds.Concat(_displayNames).Any(string.IsNullOrWhiteSpace) ||
            (_appIds.Count == 0 && _displayNames.Count == 0 && _webHosts.Count == 0))
        {
            throw new InvalidDataException(
                "Укажите непустые имена источников и оставьте хотя бы один источник Mattermost.");
        }

        var soundKey = root.TryGetProperty("sound", out _) ? "path" : "sound_path";
        string configuredSoundPath = "alarm_sound.mp3";
        if (soundSection.TryGetProperty(soundKey, out JsonElement sound))
        {
            if (sound.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(sound.GetString()))
            {
                throw new InvalidDataException($"Поле {(soundKey == "path" ? "sound.path" : soundKey)} должно содержать путь к звуковому файлу.");
            }
            configuredSoundPath = sound.GetString()!;
        }
        else if (soundKey == "path")
        {
            throw new InvalidDataException("Поле sound.path должно содержать путь к звуковому файлу.");
        }

        try
        {
            ConfiguredSoundPath = configuredSoundPath;
            SoundPath = ResolveSound(ConfiguredSoundPath, configPath, bundledSoundDirectory);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new InvalidDataException($"Некорректный путь в sound_path. {exception.Message}", exception);
        }
    }

    public string SoundPath { get; }
    public string ConfiguredSoundPath { get; }
    public bool SoundFileExists => File.Exists(SoundPath);
    public string? SoundWarning => SoundFileExists ? null : $"Файл звука отсутствует: {SoundPath}. Будет использован резервный сигнал.";
    public SiteMonitorOptions SiteMonitor { get; }
    public TelegramConnectionMonitorOptions TelegramConnectionMonitor { get; }
    public bool HasWebHosts => _webHosts.Count > 0;
    public bool UsesSiteHost { get; }
    public IEnumerable<string> WebHosts => _webHosts.Order(StringComparer.OrdinalIgnoreCase);

    public static MonitorConfig Load(string configPath, string? bundledSoundDirectory = null, string? externalRulesPath = null)
    {
        string fullPath = Path.GetFullPath(configPath);
        var rules = ReadRules(fullPath, externalRulesPath, out _);
        var settings = ReadSettings(GetSettingsPath(fullPath), out _);
        return CreateConfig(rules, settings, fullPath, bundledSoundDirectory);
    }

    public bool IsMattermost(string appId, string displayName) =>
        _appIds.Contains(appId) || _displayNames.Contains(displayName);

    public static bool IsFirefox(string appId, string displayName) =>
        appId.StartsWith("FirefoxToast-", StringComparison.OrdinalIgnoreCase) ||
        appId.StartsWith("FirefoxPortableToast-", StringComparison.OrdinalIgnoreCase) ||
        appId.StartsWith("Mozilla.Firefox_", StringComparison.OrdinalIgnoreCase) ||
        displayName.Equals("Mozilla Firefox", StringComparison.OrdinalIgnoreCase) ||
        displayName.Equals("Firefox", StringComparison.OrdinalIgnoreCase);

    public static WebNotificationBrowser? GetBrowser(string appId, string displayName)
    {
        if (EdgeAppId.IsMatch(appId) || GetEdgeSiteHost(appId) is not null || EdgeDisplayNames.Contains(displayName))
        {
            return WebNotificationBrowser.Edge;
        }

        if (ChromeAppId.IsMatch(appId) || ChromeDisplayNames.Contains(displayName))
        {
            return WebNotificationBrowser.Chrome;
        }

        return IsFirefox(appId, displayName) ? WebNotificationBrowser.Firefox : null;
    }

    public static string? GetEdgeSiteHost(string appId)
    {
        if (!appId.StartsWith(EdgeWebNotificationPrefix, StringComparison.OrdinalIgnoreCase) ||
            !Uri.TryCreate(appId[EdgeWebNotificationPrefix.Length..], UriKind.Absolute, out var origin) ||
            origin.Scheme is not ("http" or "https") || origin.UserInfo.Length != 0 ||
            origin.AbsolutePath != "/" || origin.Query.Length != 0 || origin.Fragment.Length != 0)
            return null;

        return NormalizeHost(origin.IdnHost);
    }

    public string? GetAllowedEdgeSiteHost(string appId) =>
        GetEdgeSiteHost(appId) is { } host && _webHosts.Contains(host) ? host : null;

    // Browsers supply the site attribution separately from the site-controlled title and body.
    public string? GetMattermostWebHost(IReadOnlyList<string> textElements,
        WebNotificationBrowser browser = WebNotificationBrowser.Firefox)
    {
        if (_webHosts.Count == 0 || textElements.Count != 3)
        {
            return null;
        }

        string attribution = textElements[2].Trim();
        if (attribution.Length > 512 || attribution.AsSpan().IndexOfAny("/\\@?#%") >= 0)
        {
            return null;
        }

        var hosts = AttributionHost.Matches(attribution.Replace('\u3002', '.').Replace('\uff0e', '.').Replace('\uff61', '.'));
        // Chromium sends the hostname and optional port without a localized prefix.
        if (hosts.Count != 1 || (browser != WebNotificationBrowser.Firefox && hosts[0].Length != attribution.Length))
        {
            return null;
        }

        string token = hosts[0].Value;
        int portStart = token.IndexOf(':');
        if (portStart >= 0 && !ushort.TryParse(token.AsSpan(portStart + 1), out _))
        {
            return null;
        }

        string? host = NormalizeHost(portStart < 0 ? token : token[..portStart]);
        return host is not null && _webHosts.Contains(host) ? host : null;
    }

    public bool MatchesNotificationTitle(string title) => MatchesTitle(_mattermostRules, title);

    public bool IsAlert(string text) => EvaluateText(_mattermostRules, text).IsAlert;

    private static string? NormalizeHost(string host)
    {
        try
        {
            string ascii = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(host.TrimEnd('.'));
            return ascii.Contains('.') && Uri.CheckHostName(ascii) == UriHostNameType.Dns ? ascii.ToLowerInvariant() : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static string ResolveSound(string soundPath, string configPath, string? bundledSoundDirectory)
    {
        string fullPath = Path.GetFullPath(soundPath, Path.GetDirectoryName(configPath)!);
        if (File.Exists(fullPath))
        {
            return fullPath;
        }

        if (bundledSoundDirectory is not null && !Path.IsPathFullyQualified(soundPath))
        {
            string bundledPath = Path.GetFullPath(soundPath, Path.GetFullPath(bundledSoundDirectory));
            if (File.Exists(bundledPath))
            {
                return bundledPath;
            }
        }

        return fullPath;
    }

    private static Regex[] ReadPatterns(JsonElement root, string field, string[]? defaults = null, string? path = null) =>
        ReadStrings(root, field, defaults, path).Select((pattern, index) =>
            CompilePattern(pattern, $"{path ?? field}[{index}]")).ToArray();

    private static Regex CompilePattern(string pattern, string field)
    {
        try
        {
            return new Regex(NormalizeLegacyIpPattern(pattern), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException($"Ошибка в регулярном выражении из {field}. {exception.Message}", exception);
        }
    }

    private static string[] ReadStrings(JsonElement root, string field, string[]? defaults, string? path = null)
    {
        if (!root.TryGetProperty(field, out JsonElement value) && defaults is not null)
        {
            return defaults;
        }

        if (value.ValueKind != JsonValueKind.Array || value.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))
        {
            throw new InvalidDataException($"Поле {path ?? field} должно содержать массив строк.");
        }

        return value.EnumerateArray().Select(item => item.GetString()!).ToArray();
    }
}
