using AlertMM.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AlertMM;

public sealed record JournalRow(string Time, string Caption, string Body, string ColorKey)
{
    public Brush Ink => (Brush)Application.Current.Resources[ColorKey];
}

public sealed partial class MainWindow
{
    private int _journalRevision;

    private void AppendJournal(JournalEntry entry)
    {
        try
        {
            _journal.Append(entry);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogFailure("journal.write", exception);
            ShowStorageWarning("Не удалось сохранить запись в журнале.");
        }
    }

    private string RecordAlarmEvent(AlarmItem alarm, JournalEntryKind kind)
    {
        bool joined = kind == JournalEntryKind.AlarmJoined;
        string result = joined ? "добавлено к текущей тревоге" : "тревога запущена";
        var details = alarm.Details ?? AlertEventDetails.FromNotification(alarm.Title, alarm.Message);
        AppendJournal(new JournalEntry(DateTimeOffset.Now, alarm.Source, alarm.Title, alarm.Message, result, details, kind));

        var metadata = string.Join(" · ", new[]
        {
            alarm.Title,
            alarm.Source,
            details.EventId is null ? null : $"Event ID {details.EventId}",
            details.Host is null ? null : $"Хост {details.Host}"
        }.Where(value => value is not null));
        Log("INFO", joined ? "alarm.joined" : "alarm.start", metadata);
        return result;
    }

    private async void OnRefreshJournalClick(object sender, RoutedEventArgs args) => await LoadJournalAsync();

    private async void OnOpenLogFolderClick(object sender, RoutedEventArgs args) =>
        await OpenLocalPathAsync(Path.GetDirectoryName(_log.FilePath)!);

    private async Task LoadJournalAsync()
    {
        if (_closed || MainTabs.SelectedItem != JournalTab) return;
        int revision = ++_journalRevision;
        bool diagnostics = JournalFilter.SelectedIndex == 1;
        JournalList.ItemsSource = null;
        JournalNotice.Text = "Загрузка…";
        JournalCount.Text = string.Empty;
        RefreshJournalButton.IsEnabled = false;
        try
        {
            var rows = await Task.Run(() => diagnostics
                ? _log.ReadRecent().Select(DiagnosticRow).ToArray()
                : _journal.ReadRecent().Select(NotificationRow).ToArray());
            if (_closed || revision != _journalRevision || MainTabs.SelectedItem != JournalTab) return;
            JournalList.ItemsSource = rows;
            JournalNotice.Text = rows.Length == 0 ? "Здесь пока нет записей" : string.Empty;
            JournalCount.Text = $"Записей: {rows.Length}";
            if (rows.Length > 0) JournalList.ScrollIntoView(rows[0], ScrollIntoViewAlignment.Leading);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogFailure(diagnostics ? "diagnostics.read" : "journal.read", exception);
            if (!_closed && revision == _journalRevision)
                JournalNotice.Text = $"Не удалось прочитать записи. {exception.Message}";
        }
        finally
        {
            if (!_closed && revision == _journalRevision) RefreshJournalButton.IsEnabled = true;
        }
    }

    private static JournalRow DiagnosticRow(string line)
    {
        int space = line.IndexOf(' ');
        if (space < 1 || !DateTimeOffset.TryParse(line.AsSpan(0, space), out var time))
            return new("", "Диагностика", line, "DashboardMuted");

        var body = line[(space + 1)..];
        var (label, ink) = body switch
        {
            _ when body.StartsWith("[ERROR]") => ("Ошибка", "AlarmAccent"),
            _ when body.StartsWith("[WARN]") => ("Предупреждение", "WarningAccent"),
            _ when body.StartsWith("[INFO] alarm.ack:") => ("Подтверждено", "SuccessAccent"),
            _ when body.StartsWith("[INFO] alarm.") => ("Тревога", "AlarmAccent"),
            _ when body.StartsWith("[INFO] notifications.recovered:") => ("Связь восстановлена", "SuccessAccent"),
            _ => ("Служба", "DashboardMuted")
        };
        return new(time.LocalDateTime.ToString("dd.MM HH:mm:ss"), label, body, ink);
    }

    private static JournalRow NotificationRow(JournalEntry entry)
    {
        var details = entry.Details ?? AlertEventDetails.FromNotification(entry.Title, entry.Body);
        string label = $"{entry.Source} · {entry.Result}";
        if (details.EventId is { } id) label += $" · Event ID {id}";
        var ink = entry.Kind switch
        {
            JournalEntryKind.AlarmStarted or JournalEntryKind.AlarmJoined or JournalEntryKind.AlarmQueued => "AlarmAccent",
            _ when entry.Result.Contains("ошибка") || entry.Result.Contains("превышено") => "WarningAccent",
            _ when entry.Recovery ?? AlertEventDetails.IsRecovery(entry.Body) => "SuccessAccent",
            _ => "DashboardMuted"
        };
        if (ink == "SuccessAccent") label = "Восстановление · " + label;
        string body = entry.Kind != JournalEntryKind.Notification && entry.Title is "ТРЕВОГА TELEGRAM" or "ТРЕВОГА MATTERMOST"
            ? entry.Body
            : string.Join(Environment.NewLine, new[] { entry.Title, entry.Body }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return new(entry.Time.LocalDateTime.ToString("dd.MM HH:mm:ss"), label, body, ink);
    }
}
