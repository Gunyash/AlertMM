using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AlertMM.Core;

public enum RuleDecisionKind { Alert, Ignored, TitleMismatch, NoMatch, Empty }

public sealed record RuleDecision(RuleDecisionKind Kind, string? Pattern = null, string? Host = null)
{
    public bool IsAlert => Kind == RuleDecisionKind.Alert;
}

public sealed partial class MonitorConfig
{
    private const string HostPrefix = @"(?=[\s\S]*Host: #";
    private const string RuleSeparator = @"\b)(?=[\s\S]*";
    private static readonly JsonSerializerOptions ConfigJson = new()
    {
        WriteIndented = true,
        IndentSize = 2,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly Regex EscapedHost = new(
        @"(?<label>\bHost:)[\t ]*\\?#(?<tag>(?:[\p{L}\p{N}_.-]|\\_)+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, RegexTimeout);
    private static readonly Regex InvisibleIpSeparator = new(
        @"(?<=[0-9]\.)\u200B(?=[0-9])", RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex LegacyIpPatternSeparator = new(
        @"(?<=[0-9]\\\.)\u200B(?=[0-9])", RegexOptions.CultureInvariant, RegexTimeout);

    public RuleDecision EvaluateNotification(string title, string body)
    {
        if (!MatchesNotificationTitle(title))
        {
            return new(RuleDecisionKind.TitleMismatch);
        }

        return EvaluateText(_mattermostRules, title.Length == 0 ? body : body.Length == 0 ? title : $"{title}\n{body}");
    }

    public RuleDecision EvaluateTelegramNotification(string title, string body) => MatchesTitle(_telegramRules, title)
        ? EvaluateText(_telegramRules, body)
        : new(RuleDecisionKind.TitleMismatch);

    public RuleDecision EvaluatePastedAlert(string text)
    {
        text = text.TrimStart();
        if (string.IsNullOrWhiteSpace(text))
        {
            return new(RuleDecisionKind.Empty);
        }

        if (_mattermostRules.TitlePatterns.Length == 0) return EvaluateText(_mattermostRules, text);

        int lineEnd = text.AsSpan().IndexOfAny('\r', '\n');
        if (lineEnd < 0) lineEnd = text.Length;
        return MatchesNotificationTitle(text[..lineEnd].TrimEnd())
            ? EvaluateText(_mattermostRules, text)
            : new(RuleDecisionKind.TitleMismatch);
    }

    public RuleDecision EvaluateTelegramPastedAlert(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new(RuleDecisionKind.Empty);
        if (_telegramRules.TitlePatterns.Length == 0) return EvaluateText(_telegramRules, text);

        using var input = new StringReader(text.TrimStart());
        return EvaluateTelegramNotification(input.ReadLine()!.TrimEnd(), input.ReadToEnd());
    }

    private static bool MatchesTitle(NotificationRules rules, string title) =>
        rules.TitlePatterns.Length == 0 || rules.TitlePatterns.Any(pattern => pattern.IsMatch(title));

    private static RuleDecision EvaluateText(NotificationRules rules, string text)
    {
        if (text.Length == 0)
        {
            return new(RuleDecisionKind.Empty);
        }

        text = InvisibleIpSeparator.Replace(text, string.Empty);
        text = EscapedHost.Replace(text, match =>
            $"{match.Groups["label"].Value} #{match.Groups["tag"].Value.Replace(@"\_", "_", StringComparison.Ordinal)}");
        var ignored = rules.IgnorePatterns.FirstOrDefault(rule => rule.IsMatch(text));
        if (ignored is not null)
        {
            string pattern = ignored.ToString();
            string? hostTag = ReadHostExpression(pattern)?.Replace(@"\.", ".", StringComparison.Ordinal);
            return new(RuleDecisionKind.Ignored, pattern, hostTag is not null && IsHostTag(hostTag) ? hostTag : null);
        }

        var host = rules.HostRules.FirstOrDefault(rule => rule.Match.IsMatch(text));
        if (host is not null)
        {
            return new(RuleDecisionKind.Ignored, host.Pattern, host.Host);
        }

        var alert = rules.AlertPatterns.FirstOrDefault(rule => rule.IsMatch(text));
        return alert is null ? new(RuleDecisionKind.NoMatch) : new(RuleDecisionKind.Alert, alert.ToString());
    }

    private static string NormalizeLegacyIpPattern(string pattern) => LegacyIpPatternSeparator.Replace(pattern, string.Empty);

    private static JsonObject ReadRules(string configPath, string? externalRulesPath, out string original)
    {
        string path = externalRulesPath ?? configPath;
        original = File.ReadAllText(path);
        var root = ReadConfigObject(original, path);
        if (externalRulesPath is null) return root;

        // A shared rules file must not change this computer's trusted hosts, connection settings or sound.
        if (root.TryGetPropertyValue("rules", out var rules))
            return new JsonObject { ["rules"] = rules?.DeepClone() };
        foreach (string key in root.Select(field => field.Key).ToArray())
        {
            if (key is not ("alert_patterns" or "ignore_patterns" or "ignore_by_host")) root.Remove(key);
        }
        return root;
    }

    // null inherits the site host; an explicit empty list disables browser notifications.
    public static MonitorConfig SaveMattermost(string configPath, string address, string[]? hosts,
        string? bundledSoundDirectory = null, string? externalRulesPath = null)
    {
        string url = address.Trim();
        if (url.Length > 0)
        {
            if (!url.Contains("://")) url = "https://" + url;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
                || !uri.IsWellFormedOriginalString() || uri.UserInfo.Length > 0 || uri.Fragment.Length > 0
                || uri.Port == 0 || uri.Host.Length == 0)
                throw new InvalidDataException("Укажите домен или адрес HTTP/HTTPS без логина, пароля и фрагмента.");
            if (hosts is null && NormalizeHost(uri.IdnHost) is null)
                throw new InvalidDataException("Для уведомлений нужен домен вида chat.example.org. Для проверки по IP выберите отдельные домены или отключите уведомления браузера.");
        }

        string fullPath = Path.GetFullPath(configPath);
        var rules = ReadRules(fullPath, externalRulesPath, out _);
        if (rules.ContainsKey("site_monitor") || rules.ContainsKey("sources") || rules.ContainsKey("mattermost_web_hosts"))
            throw new InvalidDataException("Перечитайте стандартный конфиг для переноса технических настроек.");
        string settingsPath = GetSettingsPath(fullPath);
        var settings = ReadSettings(settingsPath, out string? original);
        var site = (JsonObject)(settings["site_monitor"] ??= new JsonObject());
        site["url"] = url;
        if (url.Length == 0) site["enabled"] = false;
        var sources = settings["sources"] as JsonObject ?? settings;
        if (hosts is null) sources.Remove("mattermost_web_hosts");
        else sources["mattermost_web_hosts"] = JsonSerializer.SerializeToNode(hosts);

        var config = CreateConfig(rules, settings, fullPath, bundledSoundDirectory);
        WriteConfig(settingsPath, original, FormatConfig(settings));
        return config;
    }

    public static MonitorConfig SaveSoundPath(string configPath, string soundPath, string? bundledSoundDirectory = null,
        string? externalRulesPath = null)
    {
        string fullPath = Path.GetFullPath(configPath);
        var root = ReadRules(fullPath, externalRulesPath, out string original);
        string settingsPath = GetSettingsPath(fullPath);
        var settings = ReadSettings(settingsPath, out string? originalSettings);
        bool separate = externalRulesPath is not null || HasOnlyRuleLists(root);
        var target = separate ? settings : root;
        bool nested = target["sound"] is JsonObject;
        if (target["sound"] is JsonObject sound)
        {
            sound["path"] = soundPath;
        }
        else
        {
            target["sound_path"] = soundPath;
        }

        var config = CreateConfig(root, settings, fullPath, bundledSoundDirectory);
        if (!config.SoundFileExists)
        {
            throw new FileNotFoundException("Выбранный звуковой файл отсутствует.", config.SoundPath);
        }

        string? targetOriginal = separate ? originalSettings : original;
        string? updated = targetOriginal is null ? null : ReplaceSoundValue(targetOriginal, soundPath, nested);
        WriteConfig(separate ? settingsPath : fullPath, targetOriginal, updated ?? FormatConfig(target));
        return config;
    }

    public static bool MigrateToRuleLists(string configPath, string? bundledSoundDirectory = null)
    {
        string fullPath = Path.GetFullPath(configPath);
        string original = File.ReadAllText(fullPath);
        var root = ReadConfigObject(original, fullPath);
        if (HasOnlyRuleLists(root)) return false;

        string settingsPath = GetSettingsPath(fullPath);
        var settings = MergeConfig(root, ReadSettings(settingsPath, out string? originalSettings));
        _ = new MonitorConfig(JsonSerializer.SerializeToElement(settings), fullPath, bundledSoundDirectory);
        FlattenConfigSections(settings);

        // Telegram can override the ignore list and host rules independently.
        if (settings["telegram"] is not JsonObject telegram ||
            (!telegram.ContainsKey("ignore_patterns") && !telegram.ContainsKey("ignore_by_host")))
        {
            FlattenHostRules(settings);
        }

        var rules = new JsonObject
        {
            ["alert_patterns"] = settings["alert_patterns"]!.DeepClone(),
            ["ignore_patterns"] = settings["ignore_patterns"]!.DeepClone()
        };
        settings.Remove("alert_patterns");
        settings.Remove("ignore_patterns");
        _ = CreateConfig(rules, settings, fullPath, bundledSoundDirectory);

        // Inline legacy settings take precedence until the rules file is replaced.
        string updatedSettings = FormatConfig(settings);
        if ((settings.Count > 0 || originalSettings is not null) && originalSettings != updatedSettings)
        {
            WriteConfig(settingsPath, originalSettings, updatedSettings);
        }
        WriteConfig(fullPath, original, FormatConfig(rules));
        return true;
    }

    public static void ConvertToFlatFormat(
        string configPath, string? bundledSoundDirectory = null, bool? alertOnOutage = null)
    {
        string fullPath = Path.GetFullPath(configPath);
        string original = File.ReadAllText(fullPath);
        var root = ReadConfigObject(original, fullPath);
        string settingsPath = GetSettingsPath(fullPath);
        var settings = ReadSettings(settingsPath, out string? originalSettings);
        _ = CreateConfig(root, settings, fullPath, bundledSoundDirectory);
        bool separate = HasOnlyRuleLists(root);
        FlattenConfigSections(root);
        FlattenHostRules(root);

        var ignored = (JsonArray)root["ignore_patterns"]!;
        for (int index = 0; index < ignored.Count; index++)
        {
            string pattern = ignored[index]!.GetValue<string>();
            string normalized = NormalizeLegacyIpPattern(pattern);
            if (normalized != pattern) ignored[index] = normalized;
        }

        if (alertOnOutage is { } enabled)
        {
            var target = separate ? settings : root;
            if (target["site_monitor"] is not JsonObject site)
            {
                site = new JsonObject();
                target["site_monitor"] = site;
            }
            site["alert_on_outage"] = enabled;
        }

        _ = CreateConfig(root, settings, fullPath, bundledSoundDirectory);
        if (separate && alertOnOutage.HasValue)
        {
            WriteConfig(settingsPath, originalSettings, FormatConfig(settings));
        }
        string formatted = FormatConfig(root);
        if (original != formatted)
        {
            WriteConfig(fullPath, original, formatted);
        }
    }

    private static HostRule[] ReadHostRules(JsonElement rules, string path = "rules.ignore_by_host")
    {
        if (!rules.TryGetProperty("ignore_by_host", out var groups)) return [];
        if (groups.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"{path} должен быть объектом с именами хостов и массивами выражений.");
        }

        var result = new List<HostRule>();
        foreach (var group in groups.EnumerateObject())
        {
            if (!IsHostTag(group.Name))
            {
                throw new InvalidDataException($"Некорректное имя хоста в {path}: «{group.Name}» (укажите без #).");
            }

            var patterns = ReadStrings(groups, group.Name, null, $"{path}.{group.Name}");
            for (int index = 0; index < patterns.Length; index++)
            {
                string field = $"{path}.{group.Name}[{index}]";
                string pattern = patterns[index];
                _ = CompilePattern(pattern, field);
                var match = CompilePattern(MakeHostPattern(group.Name, pattern), field);
                result.Add(new HostRule(group.Name, pattern, match));
            }
        }

        return [.. result];
    }

    private static bool IsHostTag(string value) => value.Length > 0 &&
        (char.IsLetterOrDigit(value[^1]) || value[^1] == '_') &&
        value.All(character => char.IsLetterOrDigit(character) || character is '_' or '-' or '.');

    private static JsonElement ReadSection(JsonElement root, string key, string? path = null)
    {
        if (!root.TryGetProperty(key, out var section)) return root;
        if (section.ValueKind != JsonValueKind.Object) throw new InvalidDataException($"Раздел {path ?? key} должен быть JSON-объектом.");
        return section;
    }

    private static (NotificationRules Rules, TelegramConnectionMonitorOptions ConnectionMonitor) ReadTelegramOptions(
        JsonElement root, NotificationRules defaults)
    {
        var connection = new TelegramConnectionMonitorOptions();
        defaults = defaults with { TitlePatterns = [] };
        if (!root.TryGetProperty("telegram", out _)) return (defaults, connection);

        var telegram = ReadSection(root, "telegram");
        CheckKeys(telegram, "telegram", "alert_patterns", "ignore_patterns", "ignore_by_host", "notification_title_patterns", "connection_monitor");
        Regex[] ReadOverrides(string field, Regex[] fallback) => telegram.TryGetProperty(field, out _)
            ? ReadPatterns(telegram, field, path: $"telegram.{field}")
            : fallback;
        var rules = new NotificationRules(
            ReadOverrides("alert_patterns", defaults.AlertPatterns),
            ReadOverrides("ignore_patterns", defaults.IgnorePatterns),
            telegram.TryGetProperty("ignore_by_host", out _) ? ReadHostRules(telegram, "telegram.ignore_by_host") : defaults.HostRules,
            ReadOverrides("notification_title_patterns", defaults.TitlePatterns));

        if (!telegram.TryGetProperty("connection_monitor", out _)) return (rules, connection);
        const string path = "telegram.connection_monitor";
        var section = ReadSection(telegram, "connection_monitor", path);
        CheckKeys(section, path, "enabled", "check_interval_sec", "check_timeout_sec", "fail_threshold", "realert_interval_sec");
        connection = new TelegramConnectionMonitorOptions(
            ReadSetting(section, path, "enabled", connection.Enabled),
            ReadSetting(section, path, "check_interval_sec", connection.CheckIntervalSeconds),
            ReadSetting(section, path, "check_timeout_sec", connection.CheckTimeoutSeconds),
            ReadSetting(section, path, "fail_threshold", connection.FailureThreshold),
            ReadSetting(section, path, "realert_interval_sec", connection.RealertIntervalSeconds));

        ValidateRange(path, "check_interval_sec", connection.CheckIntervalSeconds, 1, 86400);
        ValidateRange(path, "check_timeout_sec", connection.CheckTimeoutSeconds, 1, 86400);
        ValidateRange(path, "fail_threshold", connection.FailureThreshold, 1, 1000);
        ValidateRange(path, "realert_interval_sec", connection.RealertIntervalSeconds, 0, int.MaxValue);
        return (rules, connection);
    }

    private static void ValidateRange(string path, string key, int value, int minimum, int maximum)
    {
        if (value < minimum || value > maximum)
            throw new InvalidDataException($"{path}.{key} должен содержать целое число от {minimum} до {maximum}.");
    }

    private static SiteMonitorOptions ReadSiteMonitor(JsonElement root)
    {
        var defaults = new SiteMonitorOptions();
        if (!root.TryGetProperty("site_monitor", out _)) return defaults;
        var section = ReadSection(root, "site_monitor");
        CheckKeys(section, "site_monitor", "enabled", "url", "interval_seconds", "timeout_seconds", "failure_threshold", "alert_on_outage");
        T Read<T>(string key, T fallback) => ReadSetting(section, "site_monitor", key, fallback);

        var options = new SiteMonitorOptions(Read("enabled", defaults.Enabled), Read("url", defaults.Url),
            Read("interval_seconds", defaults.IntervalSeconds), Read("timeout_seconds", defaults.TimeoutSeconds),
            Read("failure_threshold", defaults.FailureThreshold), Read("alert_on_outage", defaults.AlertOnOutage));
        options.Validate();
        return options;
    }

    private static T ReadSetting<T>(JsonElement section, string path, string key, T fallback)
    {
        if (!section.TryGetProperty(key, out var field)) return fallback;
        try { return field.Deserialize<T>() ?? throw new JsonException(); }
        catch (JsonException) { throw new InvalidDataException($"Некорректное значение {path}.{key}."); }
    }

    private static void CheckKeys(JsonElement section, string name, params string[] known)
    {
        foreach (var field in section.EnumerateObject())
        {
            if (!field.Name.StartsWith('_') && !known.Contains(field.Name, StringComparer.Ordinal))
            {
                throw new InvalidDataException($"Неизвестное поле {name}.{field.Name}.");
            }
        }
    }

    private static void RejectDuplicateFields(JsonElement section, string path)
    {
        if (section.ValueKind != JsonValueKind.Object) return;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in section.EnumerateObject())
        {
            string fieldPath = $"{path}.{field.Name}";
            if (!names.Add(field.Name)) throw new InvalidDataException($"Поле {fieldPath} задано дважды.");
            RejectDuplicateFields(field.Value, fieldPath);
        }
    }

    private static string MakeHostPattern(string host, string pattern) =>
        $"{HostPrefix}{Regex.Escape(host)}{RuleSeparator}{pattern})";

    private static string? ReadHostExpression(string pattern)
    {
        int split = pattern.IndexOf(RuleSeparator, StringComparison.Ordinal);
        return pattern.StartsWith(HostPrefix, StringComparison.Ordinal) && split > HostPrefix.Length
            ? pattern[HostPrefix.Length..split] : null;
    }

    private static bool HasOnlyRuleLists(JsonObject root) =>
        root.All(field => field.Key is "alert_patterns" or "ignore_patterns");

    private static string GetSettingsPath(string fullPath) =>
        Path.Combine(Path.GetDirectoryName(fullPath)!, SettingsFileName);

    private static JsonObject ReadSettings(string settingsPath, out string? original)
    {
        original = ReadOptionalText(settingsPath);
        if (original is null) return new JsonObject();

        var settings = ReadConfigObject(original, settingsPath);
        if (settings.ContainsKey("rules") || settings.ContainsKey("alert_patterns") || settings.ContainsKey("ignore_patterns"))
        {
            throw new InvalidDataException($"Общие списки правил должны находиться в config.json, а технические настройки в {SettingsFileName}.");
        }
        return settings;
    }

    private static string? ReadOptionalText(string path)
    {
        try { return File.ReadAllText(path); }
        catch (FileNotFoundException) { return null; }
    }

    private static MonitorConfig CreateConfig(JsonObject rules, JsonObject settings, string fullPath, string? bundledSoundDirectory) =>
        new(JsonSerializer.SerializeToElement(MergeConfig(rules, settings)), fullPath, bundledSoundDirectory);

    private static JsonObject MergeConfig(JsonObject rules, JsonObject settings)
    {
        var effective = (JsonObject)settings.DeepClone();
        // A legacy section still owns its corresponding settings after an interrupted migration.
        if (rules.ContainsKey("rules")) effective.Remove("ignore_by_host");
        if (rules.ContainsKey("sources"))
        {
            effective.Remove("mattermost_app_ids");
            effective.Remove("mattermost_display_names");
            effective.Remove("mattermost_web_hosts");
            effective.Remove("notification_title_patterns");
        }
        if (rules.ContainsKey("sound")) effective.Remove("sound_path");
        foreach (var field in rules)
        {
            effective[field.Key] = field.Value?.DeepClone();
        }
        return effective;
    }

    private static JsonObject ReadConfigObject(string json, string fullPath)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException($"В {Path.GetFileName(fullPath)} должен быть JSON-объект.");
            }
            RejectDuplicateFields(document.RootElement, Path.GetFileName(fullPath));
            return JsonObject.Create(document.RootElement.Clone())!;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"Не удалось прочитать JSON в {fullPath}. {exception.Message}", exception);
        }
    }

    private static void FlattenConfigSections(JsonObject root)
    {
        FlattenSection(root, "rules", ("alert_patterns", "alert_patterns"), ("ignore_patterns", "ignore_patterns"),
            ("ignore_by_host", "ignore_by_host"));
        FlattenSection(root, "sources", ("mattermost_app_ids", "mattermost_app_ids"),
            ("mattermost_display_names", "mattermost_display_names"), ("mattermost_web_hosts", "mattermost_web_hosts"),
            ("notification_title_patterns", "notification_title_patterns"));
        FlattenSection(root, "sound", ("path", "sound_path"));
    }

    private static void FlattenHostRules(JsonObject root)
    {
        if (root["ignore_by_host"] is not JsonObject groups) return;
        var exclusions = (JsonArray)root["ignore_patterns"]!;
        foreach (var group in groups)
        {
            foreach (var pattern in (JsonArray)group.Value!)
            {
                exclusions.Add(MakeHostPattern(group.Key, pattern!.GetValue<string>()));
            }
        }
        root.Remove("ignore_by_host");
    }

    private static void FlattenSection(JsonObject root, string key, params (string Nested, string Flat)[] fields)
    {
        if (root[key] is not JsonObject section) return;
        foreach (var (nested, flat) in fields)
        {
            if (!section.TryGetPropertyValue(nested, out var value)) continue;
            if (root.TryGetPropertyValue(flat, out var existing) && !JsonNode.DeepEquals(value, existing))
            {
                throw new InvalidDataException($"Разные значения в полях {flat} и {key}.{nested}. Уточните нужное значение перед преобразованием.");
            }

            root[flat] = value?.DeepClone();
        }

        foreach (var field in section.Where(field => field.Key.StartsWith('_')))
        {
            string metadata = $"{field.Key}_{key}";
            int suffix = 2;
            while (root.ContainsKey(metadata)) metadata = $"{field.Key}_{key}_{suffix++}";
            root[metadata] = field.Value?.DeepClone();
        }
        root.Remove(key);
    }

    private static string? ReplaceSoundValue(string json, string soundPath, bool nested)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(json);
        var reader = new Utf8JsonReader(utf8);
        bool inSoundSection = false;
        while (reader.Read())
        {
            if (reader.TokenType != JsonTokenType.PropertyName) continue;
            if (reader.CurrentDepth == 1) inSoundSection = reader.ValueTextEquals("sound"u8);
            bool isSoundPath = nested
                ? inSoundSection && reader.CurrentDepth == 2 && reader.ValueTextEquals("path"u8)
                : reader.CurrentDepth == 1 && reader.ValueTextEquals("sound_path"u8);
            if (!isSoundPath) continue;

            reader.Read();
            int start = (int)reader.TokenStartIndex;
            reader.Skip();
            int end = (int)reader.BytesConsumed;
            return Encoding.UTF8.GetString(utf8.AsSpan(0, start)) + JsonSerializer.Serialize(soundPath, ConfigJson)
                + Encoding.UTF8.GetString(utf8.AsSpan(end));
        }
        return null;
    }

    private static string FormatConfig(JsonObject root)
    {
        // Keep flat keys and spacing like the original config, including the host groups.
        var ordered = new JsonObject();
        string[] preferred =
        [
            "_comment", "_comment_rules", "alert_patterns", "_comment_ignore", "ignore_patterns",
            "_comment_sources", "_comment_mattermost", "mattermost_app_ids", "mattermost_display_names",
            "_comment_web", "mattermost_web_hosts", "_comment_title", "notification_title_patterns",
            "_comment_telegram", "telegram", "_comment_site", "site_monitor", "_comment_sound", "sound_path"
        ];
        foreach (string key in preferred)
        {
            if (root.TryGetPropertyValue(key, out var value)) ordered[key] = value?.DeepClone();
        }
        foreach (var field in root)
        {
            if (!ordered.ContainsKey(field.Key)) ordered[field.Key] = field.Value?.DeepClone();
        }

        var output = new StringBuilder();
        var exclusions = ordered["ignore_patterns"] as JsonArray;
        int patternIndex = -1;
        string? lastGroup = null;
        foreach (string serializedLine in ordered.ToJsonString(ConfigJson).Split('\n'))
        {
            string line = serializedLine.TrimEnd('\r');
            if (line.StartsWith("  \"", StringComparison.Ordinal) && output.Length > 2)
            {
                output.AppendLine();
            }
            if (line.StartsWith("  \"ignore_patterns\": [", StringComparison.Ordinal))
            {
                patternIndex = 0;
            }
            else if (patternIndex >= 0 && exclusions is not null && line.StartsWith("    \"", StringComparison.Ordinal))
            {
                string pattern = exclusions[patternIndex++]!.GetValue<string>();
                string group = ReadHostExpression(pattern) ?? pattern;
                if (lastGroup is not null && group != lastGroup) output.AppendLine();
                lastGroup = group;
            }
            else if (patternIndex >= 0)
            {
                patternIndex = -1;
            }
            if (line == "  \"site_monitor\": {")
            {
                output.AppendLine("  \"site_monitor\":");
                output.AppendLine("  {");
            }
            else
            {
                output.AppendLine(line);
            }
        }
        return output.ToString();
    }

    private static void WriteConfig(string fullPath, string? original, string json)
    {
        string temp = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, json);
            if (ReadOptionalText(fullPath) != original)
            {
                throw new IOException($"Файл {Path.GetFileName(fullPath)} изменился во время операции. Повторите после завершения редактирования.");
            }
            File.Move(temp, fullPath, overwrite: original is not null);
        }
        finally { File.Delete(temp); }
    }

    private sealed record HostRule(string Host, string Pattern, Regex Match);
    private sealed record NotificationRules(Regex[] AlertPatterns, Regex[] IgnorePatterns, HostRule[] HostRules, Regex[] TitlePatterns);
}
