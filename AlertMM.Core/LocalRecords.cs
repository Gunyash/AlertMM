using System.Text.Json;
using System.Text.RegularExpressions;

namespace AlertMM.Core;

public sealed class DiagnosticLog(string localFolder)
{
    private const long RotateAfterBytes = 512 * 1024;
    private readonly object _gate = new();
    public string FilePath { get; } = Path.Combine(localFolder, "logs", "alertmm.log");

    public bool Write(string level, string eventName, string detail)
    {
        try
        {
            lock (_gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                if (File.Exists(FilePath) && new FileInfo(FilePath).Length >= RotateAfterBytes)
                {
                    File.Move(FilePath, FilePath + ".1", overwrite: true);
                }

                string safe = detail.Replace('\r', ' ').Replace('\n', ' ');
                if (safe.Length > 2048) safe = safe[..2048];
                File.AppendAllText(FilePath, $"{DateTimeOffset.Now:O} [{level}] {eventName}: {safe}{Environment.NewLine}");
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public IReadOnlyList<string> ReadRecent(int limit = 200)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        lock (_gate)
        {
            var lines = ReadTail(FilePath, limit).ToList();
            if (lines.Count < limit)
            {
                lines.AddRange(ReadTail(FilePath + ".1", limit - lines.Count));
            }

            return lines;
        }
    }

    private static IEnumerable<string> ReadTail(string path, int limit) => File.Exists(path)
        ? File.ReadLines(path).TakeLast(limit).Reverse()
        : [];
}

public sealed record AlertEventDetails(string? EventId, string? Host, string? Trigger)
{
    private const RegexOptions FieldOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex EventIdField = new(@"\bEvent[ \t]+ID[ \t]*:[ \t]*#?(\d{1,64})\b", FieldOptions);
    private static readonly Regex HostField = new(@"\bHost[ \t]*:[ \t]*\\?#([\p{L}\p{N}_.\\-]+)", FieldOptions);
    private static readonly Regex TriggerField = new(@"\bTrigger[ \t]*:[ \t]*([^\r\n]+)", FieldOptions);
    private static readonly Regex AlertHeading = new(@"(?:🔴|🟢)\s*([^\r\n]+)", FieldOptions);
    private static readonly Regex EventStatus = new(@"\bStatus[ \t]*:[ \t]*\\?#?(PROBLEM|RESOLVED|OK)\b", FieldOptions);
    private static readonly Regex EventStatusHint = new(@"(🟢|\bProblem has been resolved\b)|🔴|\bProblem started\b", FieldOptions);
    private static readonly Regex FollowingField = new(
        @"\s+(?:Problem (?:started|has been resolved)\b|(?:Host|Status|Severity|Event ID|Description|Proxy|Operational data)[ \t]*:)",
        FieldOptions);

    public string Summary => string.Join(" · ", new[]
    {
        EventId is null ? null : $"Event ID {EventId}",
        Host is null ? null : $"Хост {Host}",
        Trigger
    }.Where(value => value is not null));

    public static AlertEventDetails FromNotification(string title, string body)
    {
        var text = $"{title}\n{body}";
        var trigger = ValueOf(TriggerField, text) ?? ValueOf(AlertHeading, text);
        if (trigger is not null)
        {
            trigger = FollowingField.Split(trigger, count: 2)[0].Trim(' ', '\t', '*');
        }

        return new AlertEventDetails(ReadEventId(text), ValueOf(HostField, text)?.Replace("\\", ""),
            string.IsNullOrWhiteSpace(trigger) ? null : trigger);
    }

    public static bool IsRecovery(string text)
    {
        var status = EventStatus.Match(text);
        return status.Success
            ? !status.Groups[1].ValueSpan.Equals("PROBLEM", StringComparison.OrdinalIgnoreCase)
            : EventStatusHint.Match(text).Groups[1].Success;
    }

    private static string? ReadEventId(string text)
    {
        string? eventId = null;
        foreach (Match match in EventIdField.Matches(text))
        {
            string id = match.Groups[1].Value;
            var following = text.AsSpan(match.Index + match.Length).TrimStart();
            if (following.StartsWith("…", StringComparison.Ordinal) || following.StartsWith("...", StringComparison.Ordinal) ||
                (eventId is not null && eventId != id))
                return null;
            eventId = id;
        }
        return eventId;
    }

    private static string? ValueOf(Regex field, string text)
    {
        var match = field.Match(text);
        return match.Success ? match.Groups[1].Value : null;
    }
}

public enum JournalEntryKind
{
    Notification,
    AlarmQueued, // Preserve numeric values in existing journals.
    AlarmStarted,
    AlarmJoined
}

public sealed record JournalEntry(DateTimeOffset Time, string Source, string Title, string Body, string Result,
    AlertEventDetails? Details = null, JournalEntryKind Kind = JournalEntryKind.Notification, bool? Recovery = null)
{
    public AlertEventDetails GetAlarmDetails() => Details ?? AlertEventDetails.FromNotification(string.Empty, Body);
}

public sealed class NotificationJournal(string localFolder)
{
    public const int Limit = 200;
    private readonly object _gate = new();
    private int _writesSinceCompaction;
    public string FilePath { get; } = Path.Combine(localFolder, "notifications.jsonl");

    public void Append(JournalEntry entry)
    {
        lock (_gate)
        {
            var clipped = entry with { Title = LimitText(entry.Title, 300), Body = LimitText(entry.Body, 4000) };
            if (entry.Kind is JournalEntryKind.AlarmStarted or JournalEntryKind.AlarmJoined && clipped.Body != entry.Body)
            {
                clipped = clipped with { Recovery = AlertEventDetails.IsRecovery(entry.Body) };
            }
            if (clipped.Details is { Trigger: { } trigger } details)
            {
                clipped = clipped with { Details = details with { Trigger = LimitText(trigger, 300) } };
            }

            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.AppendAllText(FilePath, JsonSerializer.Serialize(clipped) + Environment.NewLine);
            if (++_writesSinceCompaction >= 20) Compact();
        }
    }

    public IReadOnlyList<JournalEntry> ReadRecent()
    {
        lock (_gate)
        {
            if (!File.Exists(FilePath)) return [];
            var entries = new List<JournalEntry>();
            foreach (string line in File.ReadLines(FilePath).TakeLast(Limit).Reverse())
            {
                try
                {
                    if (JsonSerializer.Deserialize<JournalEntry>(line) is
                        { Source: not null, Title: not null, Body: not null, Result: not null } entry && entry.Time != default)
                    {
                        entries.Add(entry);
                    }
                }
                catch (JsonException)
                {
                    // Preserve the readable entries after a partial write or a manual edit.
                }
            }
            return entries;
        }
    }

    private void Compact()
    {
        _writesSinceCompaction = 0;
        string temp = $"{FilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            var recent = File.ReadLines(FilePath).TakeLast(Limit + 1).ToArray();
            if (recent.Length <= Limit) return;
            File.WriteAllLines(temp, recent[1..]);
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The new entry is already recorded. A later append will retry maintenance.
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
    }

    private static string LimitText(string value, int length) => value.Length <= length ? value : value[..length] + "…";
}
