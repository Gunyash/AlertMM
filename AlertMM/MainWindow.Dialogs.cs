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
        static TextBlock Hint(string text) => new()
        {
            Text = text, TextWrapping = TextWrapping.Wrap,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DashboardMuted"]
        };
        static RadioButton Option(string title, string explanation, bool selected)
        {
            var option = new RadioButton
            {
                GroupName = "MattermostWeb", IsChecked = selected, HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = new StackPanel
                {
                    Spacing = 4, Children =
                    {
                        new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap },
                        Hint(explanation)
                    }
                }
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(option, title);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(option, explanation);
            return option;
        }

        var automatic = Option("Домен из адреса сервера",
            "Только уведомления с домена сервера. Измените адрес выше, и фильтр обновится. Без адреса уведомления браузеров отключены.",
            config.UsesSiteHost);
        var separate = Option("Отдельный список доменов",
            "Укажите один или несколько сайтов. Список работает даже без адреса сервера и не меняется при его смене.",
            !config.UsesSiteHost && config.HasWebHosts);
        var disabled = Option("Не принимать из браузеров",
            "Из источников Mattermost останется только приложение для Windows. Проверка сайта продолжит работать, если она включена.",
            !config.UsesSiteHost && !config.HasWebHosts);
        var hosts = new TextBox
        {
            Header = "Домены через запятую, без https://, порта и пути", PlaceholderText = "chat.example.org, team.example.org",
            Text = string.Join(", ", config.WebHosts), IsSpellCheckEnabled = false, Margin = new Thickness(28, 0, 0, 0),
            Visibility = separate.IsChecked == true ? Visibility.Visible : Visibility.Collapsed
        };
        var error = new TextBlock
        {
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["WarningAccent"],
            Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap
        };
        separate.Checked += (_, _) => hosts.Visibility = Visibility.Visible;
        separate.Unchecked += (_, _) => hosts.Visibility = Visibility.Collapsed;
        foreach (var option in new[] { automatic, separate, disabled })
            option.Checked += (_, _) => error.Visibility = Visibility.Collapsed;
        address.TextChanged += (_, _) => error.Visibility = Visibility.Collapsed;
        hosts.TextChanged += (_, _) => error.Visibility = Visibility.Collapsed;

        var dialog = CreateDialog("Настройки Mattermost", new StackPanel
        {
            Spacing = 12, Children =
            {
                address,
                Hint("Адрес нужен для проверки доступности сайта. Для домена без протокола используем HTTPS. Для Mattermost Desktop поле можно оставить пустым."),
                new TextBlock { Text = "Уведомления Firefox, Chrome и Edge", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap },
                automatic, separate, hosts, disabled,
                Hint("На вкладке «Обзор» переключатель «Сообщения Mattermost» отвечает за уведомления, а «Доступность Mattermost» — за проверку сайта."),
                error
            }
        });
        dialog.PrimaryButtonText = "Сохранить";
        dialog.CloseButtonText = "Отмена";
        dialog.PrimaryButtonClick += (_, click) =>
        {
            try
            {
                string[]? domains = automatic.IsChecked == true ? null : separate.IsChecked == true
                    ? hosts.Text.Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    : [];
                if (separate.IsChecked == true && domains is { Length: 0 })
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
