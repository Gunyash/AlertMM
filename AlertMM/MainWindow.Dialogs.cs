using System.Text.RegularExpressions;
using AlertMM.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace AlertMM;

public sealed partial class MainWindow
{
    private async void OnMattermostSetupClick(object sender, RoutedEventArgs args)
    {
        if (_closed || _activeDialog != null || _monitor.Config is not { } config) return;
        var address = new TextBox
        {
            Header = "Адрес сервера Mattermost", PlaceholderText = "https://chat.example.org",
            Text = config.SiteMonitor.Url, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false
        };
        var mode = new ComboBox
        {
            Header = "Уведомления Firefox, Chrome и Edge", HorizontalAlignment = HorizontalAlignment.Stretch,
            Items = { "Домен из адреса сервера", "Отдельный список доменов", "Не принимать из браузеров" },
            SelectedIndex = config.UsesSiteHost ? 0 : config.HasWebHosts ? 1 : 2
        };
        var hosts = new TextBox
        {
            Header = "Домены через запятую", PlaceholderText = "chat.example.org, team.example.org",
            Text = string.Join(", ", config.WebHosts), IsSpellCheckEnabled = false,
            Visibility = mode.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed
        };
        mode.SelectionChanged += (_, _) => hosts.Visibility = mode.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        var error = new TextBlock
        {
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["WarningAccent"],
            Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap
        };
        var dialog = CreateDialog("Настройки Mattermost", new StackPanel
        {
            Spacing = 12, Children =
            {
                address,
                new TextBlock { Text = "Можно ввести только домен — добавим https://. Для Mattermost Desktop адрес не нужен.",
                    TextWrapping = TextWrapping.Wrap },
                mode, hosts,
                new TextBlock { Text = "На вкладке «Обзор» сообщения и проверка доступности включаются отдельно.",
                    TextWrapping = TextWrapping.Wrap },
                error
            }
        });
        dialog.PrimaryButtonText = "Сохранить";
        dialog.CloseButtonText = "Отмена";
        dialog.PrimaryButtonClick += (_, click) =>
        {
            try
            {
                string[]? domains = mode.SelectedIndex switch
                {
                    0 => null,
                    1 => hosts.Text.Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                    _ => []
                };
                if (mode.SelectedIndex == 1 && domains is { Length: 0 })
                    throw new InvalidDataException("Введите хотя бы один домен без схемы и пути.");
                var updated = MonitorConfig.SaveMattermost(_defaultConfigPath, address.Text, domains,
                    AppContext.BaseDirectory, _externalRulesPath);
                ++_configRevision;
                if (updated.SiteMonitor.Url.Length == 0 && _siteEnabledOverride == true)
                {
                    _siteEnabledOverride = false;
                    SaveSourcePreference(SiteMonitorSetting, false);
                }
                ApplyConfig(updated);
                DetailText.Text = "Настройки Mattermost сохранены.";
            }
            catch (Exception e) when (IsConfigError(e) || e is InvalidCastException)
            {
                click.Cancel = true;
                error.Text = e.Message;
                error.Visibility = Visibility.Visible;
            }
        };
        await ShowMainDialogAsync(dialog);
    }

    private async void OnRuleTesterClick(object sender, RoutedEventArgs args)
    {
        var source = new ComboBox { Header = "Источник", Items = { "Mattermost", "Telegram" } };
        source.SelectedIndex = UseTelegram && !UseMattermost ? 1 : 0;
        var account = _telegramRuleAccount;
        var chat = new ComboBox { Header = "Правила Telegram", Items = { "Общие правила Telegram" }, SelectedIndex = 0 };
        if (account is not null)
        {
            foreach (string id in account.ChatIds)
            {
                string title = account.ChatTitles?.GetValueOrDefault(id) ?? id;
                chat.Items.Add(new ComboBoxItem { Content = new TelegramChat(id, title).Label, Tag = id });
            }
        }
        var alert = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            MinHeight = 160, MaxHeight = 300, PlaceholderText = "Вставьте алерт целиком"
        };
        var hint = new TextBlock
        {
            Text = "Если в конфиге задан фильтр по названию чата Telegram, укажите название первой строкой.",
            TextWrapping = TextWrapping.Wrap
        };
        void UpdateTelegramFields()
        {
            chat.Visibility = source.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            hint.Visibility = source.SelectedIndex == 1 && chat.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        source.SelectionChanged += (_, _) => UpdateTelegramFields();
        chat.SelectionChanged += (_, _) => UpdateTelegramFields();
        UpdateTelegramFields();
        var result = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        var dialog = CreateDialog("Конфиг и проверка тревоги", new StackPanel
        {
            Spacing = 10, Children = { source, chat, hint, alert, result }
        });
        dialog.PrimaryButtonText = "Проверить";
        dialog.SecondaryButtonText = "Проверить конфиг";
        dialog.SecondaryButtonClick += async (_, click) =>
        {
            click.Cancel = true;
            try
            {
                if (source.SelectedIndex == 1 && chat.SelectedItem is ComboBoxItem { Tag: string chatId } &&
                    account?.GetChatRuleMode(chatId) == TelegramChatRuleMode.CustomRules)
                {
                    ReadTelegramChatRules(chatId);
                    result.Text = "Конфиг чата корректен.";
                    return;
                }
                var config = await ReadCommonRulesAsync(_externalRulesPath);
                result.Text = config.SoundWarning is { } warning ? $"Правила корректны. {warning}" : "Конфиг корректен. Звуковой файл доступен.";
            }
            catch (Exception exception) when (IsConfigError(exception))
            {
                result.Text = $"Ошибка конфига. {exception.Message}";
            }
        };
        dialog.PrimaryButtonClick += async (_, click) =>
        {
            click.Cancel = true;
            try
            {
                RuleDecision decision;
                if (string.IsNullOrWhiteSpace(alert.Text))
                {
                    decision = new(RuleDecisionKind.Empty);
                }
                else if (source.SelectedIndex == 1 && chat.SelectedItem is ComboBoxItem { Tag: string chatId } && account is not null)
                {
                    string title = account.ChatTitles?.GetValueOrDefault(chatId) ?? chatId;
                    var mode = account.GetChatRuleMode(chatId);
                    decision = mode switch
                    {
                        TelegramChatRuleMode.AnyMessage => new(RuleDecisionKind.Alert),
                        TelegramChatRuleMode.CustomRules => ReadTelegramChatRules(chatId).EvaluateTelegramNotification(title, alert.Text),
                        _ => (await ReadCommonRulesAsync(_externalRulesPath))
                            .EvaluateTelegramNotification(title, alert.Text)
                    };
                }
                else
                {
                    var config = await ReadCommonRulesAsync(_externalRulesPath);
                    decision = source.SelectedIndex == 1 ? config.EvaluateTelegramPastedAlert(alert.Text) : config.EvaluatePastedAlert(alert.Text);
                }
                result.Text = decision.Kind switch
                {
                    RuleDecisionKind.Alert when decision.Pattern is null => "Сработает тревога. Для этого чата включена тревога на любое сообщение.",
                    RuleDecisionKind.Alert => $"Сработает тревога. Правило: {decision.Pattern}",
                    RuleDecisionKind.Ignored when decision.Host is { } host => $"Без тревоги. Исключение для #{host}: {decision.Pattern}",
                    RuleDecisionKind.Ignored => $"Без тревоги. Совпало исключение: {decision.Pattern}",
                    RuleDecisionKind.TitleMismatch => "Без тревоги. Заголовок не прошёл фильтр источника.",
                    RuleDecisionKind.Empty => "Вставьте текст алерта.",
                    _ => "Без тревоги. Совпадений с правилами тревоги нет."
                };
            }
            catch (RegexMatchTimeoutException exception)
            {
                result.Text = $"Слишком долго выполняется выражение: {exception.Pattern}";
            }
            catch (Exception exception) when (IsConfigError(exception))
            {
                result.Text = $"Ошибка конфига. {exception.Message}";
            }
        };
        await ShowMainDialogAsync(dialog);
    }

    private async void OnSoundSettingsClick(object sender, RoutedEventArgs args)
    {
        var config = _monitor.Config;
        var path = new TextBlock
        {
            Text = config?.SoundPath ?? "Загрузите файл правил, чтобы сменить звук",
            TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true
        };
        var status = new TextBlock
        {
            Text = config?.SoundWarning ?? (config is null ? string.Empty : "Звуковой файл доступен."),
            TextWrapping = TextWrapping.Wrap
        };
        var dialog = CreateDialog("Настройки звука", new StackPanel { Spacing = 8, Children = { path, status } });
        if (config is not null)
        {
            dialog.PrimaryButtonText = "Выбрать файл";
            dialog.SecondaryButtonText = "Штатный звук";
        }

        var choice = await ShowMainDialogAsync(dialog);
        try
        {
            string? soundPath = null;
            if (choice == ContentDialogResult.Secondary) soundPath = "alarm_sound.mp3";
            if (choice == ContentDialogResult.Primary)
            {
                var picker = new FileOpenPicker(AppWindow.Id);
                foreach (string extension in new[] { ".mp3", ".wav", ".m4a", ".aac", ".wma", ".flac", ".ogg" })
                {
                    picker.FileTypeFilter.Add(extension);
                }

                soundPath = (await picker.PickSingleFileAsync())?.Path;
            }

            if (soundPath is not null)
            {
                var updated = MonitorConfig.SaveSoundPath(_defaultConfigPath, soundPath, AppContext.BaseDirectory, _externalRulesPath);
                ++_configRevision;
                ApplyConfig(updated);
                DetailText.Text = "Звук тревоги сохранён. Его можно проверить кнопкой «Проверить тревогу».";
                Log("INFO", "audio.configured", "Звук тревоги изменён.");
            }
        }
        catch (Exception exception)
        {
            DetailText.Text = $"Не удалось сменить звук. {exception.Message}";
            LogFailure("audio.configure", exception);
        }
    }

    private ContentDialog CreateDialog(string title, FrameworkElement content) => new()
    {
        XamlRoot = Root.XamlRoot,
        Title = title,
        Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        CloseButtonText = "Закрыть"
    };

    private static bool IsConfigError(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException or InvalidOperationException;
}
