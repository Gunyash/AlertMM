using AlertMM.Core;

namespace AlertMM;

public sealed partial class MainWindow
{
    private TelegramAccountSettings? _telegramRuleAccount;
    private readonly Dictionary<string, MonitorConfig> _telegramChatRules = new(StringComparer.Ordinal);

    private string GetTelegramChatRulesPath(string chatId)
    {
        string[] parts = chatId.Split(':');
        if (parts.Length != 2 || parts[0] is not ("user" or "chat" or "channel") ||
            parts[1].Length == 0 || !parts[1].All(char.IsAsciiDigit))
        {
            throw new InvalidDataException("Некорректный идентификатор чата Telegram.");
        }

        return Path.Combine(Path.GetDirectoryName(_configPath)!, "telegram-rules", $"{parts[0]}-{parts[1]}.json");
    }

    private string EnsureTelegramChatRulesFile(string chatId)
    {
        string path = GetTelegramChatRulesPath(chatId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path)) return path;

        string temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporaryPath, "{\n  \"alert_patterns\": [],\n  \"ignore_patterns\": []\n}\n");
            File.Move(temporaryPath, path);
        }
        catch (IOException) when (File.Exists(path))
        {
            // The file was created by another caller while this one prepared the template.
        }
        finally
        {
            File.Delete(temporaryPath);
        }

        return path;
    }

    private MonitorConfig ReadTelegramChatRules(string chatId)
    {
        string path = GetTelegramChatRulesPath(chatId);
        try
        {
            return MonitorConfig.Load(path, AppContext.BaseDirectory);
        }
        catch (Exception exception) when (IsConfigError(exception))
        {
            throw new InvalidDataException($"Файл правил Telegram «{Path.GetFileName(path)}». {exception.Message}", exception);
        }
    }

    private string? ReloadSelectedTelegramChatRules()
    {
        if (_telegramRuleAccount is not { } account) return null;

        string? warning = null;
        foreach (string id in account.ChatIds)
        {
            if (account.GetChatRuleMode(id) != TelegramChatRuleMode.CustomRules) continue;
            try
            {
                _telegramChatRules[id] = ReadTelegramChatRules(id);
            }
            catch (Exception exception) when (IsConfigError(exception))
            {
                string title = account.ChatTitles?.GetValueOrDefault(id) ?? id;
                warning ??= $"Правила чата «{title}» не обновлены. {exception.Message}";
                LogFailure("telegram.rules.reload", exception);
            }
        }
        return warning;
    }

    private RuleDecision EvaluateTelegramIncoming(MonitorConfig common, TelegramMessage message, TelegramChatRuleMode mode)
    {
        if (mode == TelegramChatRuleMode.AnyMessage) return new(RuleDecisionKind.Alert);
        if (string.IsNullOrWhiteSpace(message.Text)) return new(RuleDecisionKind.Empty);

        if (mode == TelegramChatRuleMode.CustomRules)
        {
            if (!_telegramChatRules.TryGetValue(message.ChatId, out var rules))
            {
                rules = ReadTelegramChatRules(message.ChatId);
                _telegramChatRules[message.ChatId] = rules;
            }
            return rules.EvaluateTelegramNotification(message.ChatTitle, message.Text);
        }

        return common.EvaluateTelegramNotification(message.ChatTitle, message.Text);
    }
}
