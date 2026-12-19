using AlertMM.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AlertMM;

public sealed partial class MainWindow
{
    private sealed record JournalRow(string Label, string Preview);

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

    private void RecordAlarmEvent(AlarmItem alarm, JournalEntryKind kind)
    {
        bool queued = kind == JournalEntryKind.AlarmQueued;
        string result = queued ? "тревога в очереди" : "тревога запущена";
        var details = alarm.Details ?? AlertEventDetails.FromNotification(alarm.Title, alarm.Message);
        AppendJournal(new JournalEntry(DateTimeOffset.Now, alarm.Source, alarm.Title, alarm.Message, result, details, kind));

        var metadata = string.Join(" · ", new[]
        {
            alarm.Title,
            alarm.Source,
            details.EventId is null ? null : $"Event ID {details.EventId}",
            details.Host is null ? null : $"Хост {details.Host}"
        }.Where(value => value is not null));
        Log("INFO", queued ? "alarm.queued" : "alarm.start", metadata);
    }

    private async void OnJournalClick(object sender, RoutedEventArgs args)
    {
        if (_closed || _activeDialog is not null) return;

        var sections = new RadioButtons
        {
            MaxColumns = 2,
            Items = { "Уведомления и тревоги", "Технические логи" },
            SelectedIndex = 0
        };
        var list = new ListView { DisplayMemberPath = nameof(JournalRow.Label), SelectionMode = ListViewSelectionMode.Single };
        var preview = new TextBox
        {
            AcceptsReturn = true,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Stretch,
            Text = "Загрузка…"
        };
        ScrollViewer.SetVerticalScrollBarVisibility(preview, ScrollBarVisibility.Auto);
        var open = new Button { Content = "Открыть папку логов" };
        var refresh = new Button { Content = "Обновить" };
        var results = new Grid
        {
            Height = Math.Clamp(Root.XamlRoot.Size.Height - 240, 120, 330),
            RowSpacing = 8,
            RowDefinitions =
            {
                new RowDefinition { Height = new GridLength(2, GridUnitType.Star) },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }
            },
            Children = { list, preview }
        };
        Grid.SetRow(preview, 1);

        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = "Журналирование",
            CloseButtonText = "Закрыть",
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    sections, results,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { refresh, open } }
                }
            }
        };

        bool opened = false;
        int loadRevision = 0;
        async Task LoadAsync()
        {
            if (!opened || _closed) return;
            int revision = ++loadRevision;
            bool diagnostics = sections.SelectedIndex == 1;
            list.ItemsSource = null;
            preview.Text = "Загрузка…";
            refresh.IsEnabled = false;
            try
            {
                var rows = await Task.Run(() => diagnostics ? ReadDiagnosticRows() : ReadNotificationRows());
                if (!opened || _closed || revision != loadRevision) return;
                list.ItemsSource = rows;
                if (rows.Length == 0)
                {
                    preview.Text = diagnostics ? "Технических записей пока нет." : "Журнал пока пуст.";
                }
                else
                {
                    list.SelectedIndex = 0;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                LogFailure(diagnostics ? "diagnostics.read" : "journal.read", exception);
                if (opened && !_closed && revision == loadRevision)
                    preview.Text = $"Не удалось прочитать записи. {exception.Message}";
            }
            finally
            {
                if (opened && !_closed && revision == loadRevision) refresh.IsEnabled = true;
            }
        }

        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is JournalRow row) preview.Text = row.Preview;
        };
        dialog.Opened += async (_, _) => { opened = true; await LoadAsync(); };
        dialog.Closing += (_, _) => opened = false;
        sections.SelectionChanged += async (_, _) => await LoadAsync();
        refresh.Click += async (_, _) => await LoadAsync();
        open.Click += async (_, _) => await OpenLocalPathAsync(Path.GetDirectoryName(_log.FilePath)!);

        try
        {
            await ShowMainDialogAsync(dialog);
        }
        catch (Exception exception)
        {
            LogFailure("journal.open", exception);
            if (!_closed) ShowStorageWarning("Не удалось открыть журналирование. Подробности в технических логах.");
        }
    }

    private JournalRow[] ReadDiagnosticRows() => _log.ReadRecent().Select(line => new JournalRow(line, line)).ToArray();

    private JournalRow[] ReadNotificationRows() => _journal.ReadRecent().Select(entry =>
    {
        var details = entry.Details ?? AlertEventDetails.FromNotification(entry.Title, entry.Body);
        string subject = details.EventId is { } id ? $"Event ID {id}" : details.Trigger ?? details.Host ?? entry.Title;
        if (subject.Length > 80) subject = subject[..80] + "…";

        string label = $"{entry.Time.LocalDateTime:g} · {entry.Source} · {entry.Result} · {subject}";
        string preview = string.Join(Environment.NewLine, new[]
        {
            $"{entry.Source} · {entry.Result}", details.Summary, entry.Title, entry.Body
        }.Where(line => !string.IsNullOrWhiteSpace(line)));
        return new JournalRow(label, preview);
    }).ToArray();
}
