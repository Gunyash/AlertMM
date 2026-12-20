using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.Windows.Storage.Pickers;
using TL;
using Windows.Storage;
using Windows.System;

namespace AlertMM;

public sealed partial class MainWindow
{
    private bool _telegramSetupOpen;

    private async void OnTelegramSetupClick(object sender, RoutedEventArgs args)
    {
        if (_closed || _telegramSetupOpen || _activeDialog is not null) return;

        _telegramSetupOpen = true;
        UpdateControls();
        try
        {
            await StopTelegramAsync();
            if (!_closed) await ShowTelegramSetupAsync(new TelegramSettingsStore(GetLocalFolder()));
        }
        catch (Exception exception)
        {
            if (!_closed) DetailText.Text = "Не удалось открыть настройки Telegram. Подробности в журнале диагностики.";
            LogTelegramSetupFailure("telegram.setup", exception);
        }
        finally
        {
            _telegramSetupOpen = false;
            if (!_closed)
            {
                try { await RefreshTelegramAfterSetupAsync(); }
                catch (Exception exception) { LogTelegramSetupFailure("telegram.resume", exception); }
            }
        }
    }

    private async Task ShowTelegramSetupAsync(TelegramSettingsStore store)
    {
        TelegramAccountSettings? previous = null;
        string? loadWarning = null;
        try { previous = await store.LoadAsync(); }
        catch (Exception exception)
        {
            loadWarning = "Не удалось прочитать сохранённый вход. Войдите заново или сбросьте локальную сессию.";
            LogTelegramSetupFailure("telegram.setup.read", exception);
        }
        if (_closed) return;

        var apiId = new TextBox { Header = "API ID", Text = previous?.ApiId.ToString(CultureInfo.InvariantCulture) ?? string.Empty };
        var apiHash = new PasswordBox { Header = "API hash", Password = previous?.ApiHash ?? string.Empty,
            PasswordRevealMode = PasswordRevealMode.Hidden };
        var phone = new TextBox { Header = "Номер телефона", Text = previous?.PhoneNumber ?? string.Empty,
            PlaceholderText = "+79991234567" };
        var import = new Button { Content = "Импортировать secrets.json" };
        var credentials = new StackPanel
        {
            Spacing = 8, Children =
            {
                new HyperlinkButton { Content = "Получить API ID и API hash", NavigateUri = new Uri("https://my.telegram.org/apps") },
                import, apiId, apiHash, phone
            }
        };
        var proxyMode = new ComboBox
        {
            Header = "Прокси для Telegram", HorizontalAlignment = HorizontalAlignment.Stretch,
            Items = { "Без прокси", "SOCKS5", "MTProto (tg-ws-proxy)" },
            SelectedIndex = (int)(previous?.UseMTProxy == true ? TelegramProxyMode.MtProto :
                previous?.UseSocks5Proxy == true ? TelegramProxyMode.Socks5 : TelegramProxyMode.Direct)
        };
        var proxyAddress = new TextBox
        {
            Header = "Адрес и порт прокси", Text = previous?.Socks5ProxyAddress ?? TelegramSocks5Proxy.DefaultAddress,
            PlaceholderText = TelegramSocks5Proxy.DefaultAddress
        };
        var mtProxyLink = new PasswordBox
        {
            Header = "Ссылка MTProto", PlaceholderText = "tg://proxy?…",
            Password = previous?.MTProxyLink ?? string.Empty, PasswordRevealMode = PasswordRevealMode.Peek
        };
        var importProxy = new Button { Content = "Загрузить из tg-ws-proxy" };
        var proxyHint = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var mtProxyFields = new StackPanel { Spacing = 8, Children = { mtProxyLink, importProxy, proxyHint } };
        void ImportProxy()
        {
            string? link = TgWsProxy.ReadLink(Environment.GetEnvironmentVariable("APPDATA"));
            if (TelegramMtProxy.TryParse(link, out var url))
            {
                mtProxyLink.Password = url;
                proxyHint.Text = "Ссылка загружена из настроек tg-ws-proxy";
            }
            else
            {
                proxyHint.Text = "Не удалось получить локальную ссылку. Скопируйте её из меню tg-ws-proxy и вставьте вручную.";
            }
            proxyHint.Visibility = Visibility.Visible;
        }
        mtProxyLink.PasswordChanged += (_, _) => proxyHint.Visibility = Visibility.Collapsed;
        importProxy.Click += (_, _) => ImportProxy();
        TelegramProxyMode SelectedProxyMode() => (TelegramProxyMode)proxyMode.SelectedIndex;
        void UpdateProxyFields()
        {
            proxyAddress.Visibility = SelectedProxyMode() == TelegramProxyMode.Socks5 ? Visibility.Visible : Visibility.Collapsed;
            bool mtProto = SelectedProxyMode() == TelegramProxyMode.MtProto;
            mtProxyFields.Visibility = mtProto ? Visibility.Visible : Visibility.Collapsed;
            if (mtProto && mtProxyLink.Password.Length == 0) ImportProxy();
        }
        proxyMode.SelectionChanged += (_, _) => UpdateProxyFields();
        UpdateProxyFields();
        var saveProxy = new Button
        {
            Content = "Сохранить прокси", Visibility = previous is null ? Visibility.Collapsed : Visibility.Visible
        };
        var proxyPanel = new StackPanel { Spacing = 8, Children = { proxyMode, proxyAddress, mtProxyFields, saveProxy } };
        var connect = new Button { Content = "Подключить и загрузить чаты" };
        var status = new TextBlock { Text = loadWarning ?? string.Empty, TextWrapping = TextWrapping.Wrap };
        var challenge = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var secret = new PasswordBox { PasswordRevealMode = PasswordRevealMode.Hidden };
        var email = new TextBox { PlaceholderText = "Адрес почты" };
        var submit = new Button { Content = "Продолжить" };
        var promptPanel = new StackPanel
        {
            Spacing = 8, Visibility = Visibility.Collapsed, Children = { challenge, secret, email, submit }
        };
        var search = new TextBox { Header = "Чаты и правила", PlaceholderText = "Найти по названию или ID" };
        var selectionStatus = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var chats = new ItemsRepeater
        {
            ItemTemplate = (DataTemplate)XamlReader.Load("""
                <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                    <Grid Padding="0,4,12,4" ColumnSpacing="8">
                        <Grid.ColumnDefinitions>
                            <ColumnDefinition Width="*" />
                            <ColumnDefinition Width="Auto" />
                        </Grid.ColumnDefinitions>
                        <Grid.RowDefinitions>
                            <RowDefinition Height="Auto" />
                            <RowDefinition Height="Auto" />
                        </Grid.RowDefinitions>
                        <CheckBox x:Name="Watch" HorizontalAlignment="Stretch" HorizontalContentAlignment="Stretch"
                                  MinWidth="0" ToolTipService.ToolTip="{Binding Label}">
                            <StackPanel>
                                <TextBlock Text="{Binding Title}" TextWrapping="Wrap" MaxLines="2" TextTrimming="CharacterEllipsis" />
                                <TextBlock Text="{Binding Id}" FontSize="12" Foreground="{ThemeResource TextFillColorSecondaryBrush}"
                                           TextTrimming="CharacterEllipsis" />
                            </StackPanel>
                        </CheckBox>
                        <Grid x:Name="Editor" Grid.Column="1" ColumnSpacing="8" VerticalAlignment="Center">
                            <Grid.ColumnDefinitions>
                                <ColumnDefinition Width="*" />
                                <ColumnDefinition Width="Auto" />
                            </Grid.ColumnDefinitions>
                            <ComboBox x:Name="Mode" MinWidth="0" HorizontalAlignment="Stretch">
                                <ComboBoxItem Content="Общие правила" />
                                <ComboBoxItem Content="Любое сообщение" />
                                <ComboBoxItem Content="Отдельный конфиг" />
                            </ComboBox>
                            <Button x:Name="Open" Grid.Column="1" Width="36" Height="32" Padding="0"
                                    ToolTipService.ToolTip="Открыть правила чата">
                                <FontIcon Glyph="&#xE70F;" FontSize="16" />
                            </Button>
                        </Grid>
                    </Grid>
                </DataTemplate>
                """)
        };
        var chatScroll = new ScrollViewer
        {
            Content = chats, MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var ruleError = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Visibility = Visibility.Collapsed
        };
        var chatPicker = new StackPanel
        {
            Spacing = 8, Visibility = Visibility.Collapsed, Children = { search, selectionStatus, chatScroll, ruleError }
        };
        var dialog = CreateDialog("Настройки Telegram", new StackPanel
        {
            Spacing = 8, Children = { credentials, proxyPanel, connect, promptPanel, status, chatPicker }
        });
        dialog.PrimaryButtonText = "Сохранить";
        dialog.Resources["ContentDialogMaxWidth"] = 760d;
        dialog.IsPrimaryButtonEnabled = false;
        dialog.SecondaryButtonText = previous is not null || loadWarning is not null ? "Сбросить вход" : string.Empty;
        var viewport = (ScrollViewer)dialog.Content;
        var xamlRoot = dialog.XamlRoot;

        // Leave room for the dialog padding and a margin around it on narrow windows.
        void UpdateDialogWidth() => viewport.Width = Math.Clamp(xamlRoot.Size.Width - 80, 0, 688);
        void OnDialogRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => UpdateDialogWidth();

        using var lifetime = new CancellationTokenSource();
        bool closing = false;
        bool confirmingReset = false;
        TelegramAccountSettings? temporary = null;
        TelegramAccountSettings? ready = null;
        Guid? displayedSession = null;
        TelegramChat[] allChats = [];
        TelegramChat[] visibleChats = [];
        var selectedIds = new HashSet<string>(StringComparer.Ordinal);
        var chatRuleModes = new Dictionary<string, TelegramChatRuleMode>(StringComparer.Ordinal);
        (HashSet<string> Ids, bool HasUnmapped)? importedChats = null;
        Task work = Task.CompletedTask;
        Task save = Task.CompletedTask;
        (TelegramLoginPrompt Kind, TaskCompletionSource<string?> Reply)? pending = null;

        Task<string?> RequestLoginInputAsync(TelegramLoginPrompt kind, CancellationToken token)
        {
            var reply = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!DispatcherQueue.TryEnqueue(() =>
            {
                if (closing || token.IsCancellationRequested)
                {
                    reply.TrySetCanceled();
                    return;
                }

                pending = (kind, reply);
                challenge.Text = kind switch
                {
                    TelegramLoginPrompt.Password => "Введите пароль двухэтапной аутентификации Telegram.",
                    TelegramLoginPrompt.Email => "Telegram запросил адрес почты. Можно оставить поле пустым, чтобы пропустить шаг.",
                    TelegramLoginPrompt.EmailVerificationCode => "Введите код, который Telegram отправил на почту.",
                    _ => "Введите код входа, который отправил Telegram."
                };
                bool needsEmail = kind == TelegramLoginPrompt.Email;
                secret.Password = string.Empty;
                secret.PlaceholderText = kind == TelegramLoginPrompt.Password ? "Пароль Telegram" : "Код Telegram";
                secret.Visibility = needsEmail ? Visibility.Collapsed : Visibility.Visible;
                email.Text = string.Empty;
                email.Visibility = needsEmail ? Visibility.Visible : Visibility.Collapsed;
                promptPanel.Visibility = Visibility.Visible;
                status.Text = string.Empty;
                if (needsEmail) email.Focus(FocusState.Programmatic);
                else secret.Focus(FocusState.Programmatic);
            })) return Task.FromResult<string?>(null);

            return reply.Task.WaitAsync(token);
        }

        submit.Click += (_, _) =>
        {
            if (pending is not { } request) return;
            string value = request.Kind switch
            {
                TelegramLoginPrompt.Email => email.Text.Trim(),
                TelegramLoginPrompt.Password => secret.Password,
                _ => secret.Password.Trim()
            };
            if (value.Length == 0 && request.Kind != TelegramLoginPrompt.Email)
            {
                status.Text = "Заполните поле для входа.";
                return;
            }

            pending = null;
            secret.Password = string.Empty;
            email.Text = string.Empty;
            promptPanel.Visibility = Visibility.Collapsed;
            status.Text = "Проверяем данные входа…";
            request.Reply.TrySetResult(value);
        };

        void UpdateChatSelection()
        {
            selectionStatus.Text = $"Выбрано {selectedIds.Count} из {allChats.Length}";
            if (visibleChats.Length != allChats.Length)
                selectionStatus.Text += visibleChats.Length == 0 ? " · Совпадений нет" : $" · Найдено {visibleChats.Length}";
            dialog.IsPrimaryButtonEnabled = ready is not null && selectedIds.Count > 0;
        }

        void ShowRuleError(string? error)
        {
            ruleError.Text = error ?? string.Empty;
            ruleError.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
            if (error is not null) ruleError.StartBringIntoView();
        }

        void FilterChats()
        {
            string query = search.Text.Trim();
            visibleChats = query.Length == 0 ? allChats : allChats.Where(chat =>
                chat.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                chat.Id.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            chats.ItemsSource = visibleChats;
            chatScroll.ChangeView(null, 0, null, true);
            UpdateChatSelection();
        }

        search.TextChanged += (_, _) => FilterChats();
        chats.ElementPrepared += (_, args) =>
        {
            var row = (Grid)args.Element;
            var watch = (CheckBox)row.FindName("Watch");
            var editor = (Grid)row.FindName("Editor");
            var mode = (ComboBox)row.FindName("Mode");
            var open = (Button)row.FindName("Open");

            void ShowControls()
            {
                editor.Visibility = watch.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                open.Visibility = mode.SelectedIndex == (int)TelegramChatRuleMode.CustomRules
                    ? Visibility.Visible : Visibility.Collapsed;
            }

            // A recycled row keeps its handlers but can represent a different chat after a search.
            if (row.Tag is null)
            {
                row.SizeChanged += (_, size) =>
                {
                    bool narrow = size.NewSize.Width < 424;
                    Grid.SetRow(editor, narrow ? 1 : 0);
                    Grid.SetColumn(editor, narrow ? 0 : 1);
                    Grid.SetColumnSpan(editor, narrow ? 2 : 1);
                    editor.Width = narrow ? double.NaN : 240;
                };
                watch.Click += (_, _) =>
                {
                    if (row.Tag is not TelegramChat current) return;
                    if (watch.IsChecked == true) selectedIds.Add(current.Id);
                    else selectedIds.Remove(current.Id);
                    ShowRuleError(null);
                    ShowControls();
                    UpdateChatSelection();
                };
                mode.SelectionChanged += (_, _) =>
                {
                    if (row.Tag is not TelegramChat current || mode.SelectedIndex < 0) return;
                    var selected = (TelegramChatRuleMode)mode.SelectedIndex;
                    if (selected == TelegramChatRuleMode.Shared) chatRuleModes.Remove(current.Id);
                    else chatRuleModes[current.Id] = selected;
                    ShowRuleError(null);
                    ShowControls();
                };
                open.Click += async (_, _) =>
                {
                    if (row.Tag is TelegramChat current) await OpenRulesAsync(current);
                };
            }

            var chat = visibleChats[args.Index];
            row.Tag = null;
            watch.IsChecked = selectedIds.Contains(chat.Id);
            mode.SelectedIndex = (int)chatRuleModes.GetValueOrDefault(chat.Id);
            row.Tag = chat;
            AutomationProperties.SetName(watch, $"Отслеживать {chat.Label}");
            AutomationProperties.SetName(mode, $"Правила чата {chat.Label}");
            AutomationProperties.SetName(open, $"Открыть правила чата {chat.Label}");
            ShowControls();
        };

        async Task OpenRulesAsync(TelegramChat chat)
        {
            if (ready is null || chatRuleModes.GetValueOrDefault(chat.Id) != TelegramChatRuleMode.CustomRules) return;

            ShowRuleError(null);
            try
            {
                string path = EnsureTelegramChatRulesFile(chat.Id);
                var file = await StorageFile.GetFileFromPathAsync(path);
                if (!await Launcher.LaunchFileAsync(file) && !closing)
                    ShowRuleError($"Откройте файл в Проводнике. {path}");
            }
            catch (Exception exception)
            {
                if (!closing) ShowRuleError($"Не удалось открыть правила чата «{chat.Title}». {exception.Message}");
                LogTelegramSetupFailure("telegram.setup.rules.open", exception);
            }
        }
        import.Click += (_, _) => { if (work.IsCompleted && save.IsCompleted) work = ImportLegacyAsync(); };
        connect.Click += (_, _) => { if (work.IsCompleted && save.IsCompleted) work = LoadChatsAsync(); };
        saveProxy.Click += (_, _) => { if (save.IsCompleted) save = SaveProxyAsync(); };
        dialog.Opened += (_, _) => { if (previous is not null) work = LoadChatsAsync(); };
        dialog.Closing += (_, _) => { closing = true; lifetime.Cancel(); };
        dialog.PrimaryButtonClick += (_, click) =>
        {
            if (save.IsCompleted) save = SaveAsync(click);
            else click.Cancel = true;
        };
        dialog.SecondaryButtonClick += (_, click) =>
        {
            click.Cancel = true;
            if (!save.IsCompleted) return;
            if (!confirmingReset)
            {
                confirmingReset = true;
                dialog.SecondaryButtonText = "Подтвердить сброс";
                status.Text = "AlertMM удалит данные входа на этом компьютере. Для отзыва сессии откройте «Настройки → Устройства» в Telegram.";
                return;
            }

            try
            {
                store.Forget(previous);
                previous = null;
                DetailText.Text = "Локальный вход Telegram сброшен.";
                dialog.Hide();
            }
            catch (Exception exception)
            {
                status.Text = "Не удалось сбросить локальный вход Telegram. Подробности в журнале диагностики.";
                LogTelegramSetupFailure("telegram.setup.reset", exception);
            }
        };

        UpdateDialogWidth();
        xamlRoot.Changed += OnDialogRootChanged;
        try { await ShowMainDialogAsync(dialog); }
        finally
        {
            xamlRoot.Changed -= OnDialogRootChanged;
            closing = true;
            lifetime.Cancel();
            await work;
            await save;
            apiHash.Password = string.Empty;
            mtProxyLink.Password = string.Empty;
            secret.Password = string.Empty;
            if (temporary is not null) TryDeleteTemporarySession(store, temporary);
        }

        async Task ImportLegacyAsync()
        {
            import.IsEnabled = connect.IsEnabled = saveProxy.IsEnabled = dialog.IsSecondaryButtonEnabled = false;
            try
            {
                var picker = new FileOpenPicker(AppWindow.Id);
                picker.FileTypeFilter.Add(".json");
                var file = await picker.PickSingleFileAsync();
                if (closing || file is null) return;

                var legacy = await LegacyTelegramSecrets.ReadAsync(file.Path, lifetime.Token);
                if (closing) return;
                apiId.Text = legacy.ApiId.ToString(CultureInfo.InvariantCulture);
                apiHash.Password = legacy.ApiHash;
                if (legacy.PhoneNumber is { } number) phone.Text = number;
                importedChats = (legacy.ChatIds, legacy.HasUnmappedChats);
                status.Text = "Данные загружены. Проверьте номер телефона, подключитесь и подтвердите выбор чатов.";
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception exception)
            {
                if (!closing) status.Text = "Не удалось прочитать secrets.json. Проверьте формат файла, API ID и API hash.";
                LogTelegramSetupFailure("telegram.setup.import", exception);
            }
            finally
            {
                if (!closing) import.IsEnabled = connect.IsEnabled = saveProxy.IsEnabled = dialog.IsSecondaryButtonEnabled = true;
            }
        }

        bool TryReadProxy(out (TelegramProxyMode Mode, string Socks5Address, string? MTProxyLink) settings)
        {
            var mode = SelectedProxyMode();
            string address = proxyAddress.Text.Trim();
            bool validAddress = TelegramSocks5Proxy.TryParse(address, out _);
            bool validLink = TelegramMtProxy.TryParse(mtProxyLink.Password, out string? link);
            settings = (mode, validAddress ? address : previous?.Socks5ProxyAddress ?? TelegramSocks5Proxy.DefaultAddress,
                mode == TelegramProxyMode.MtProto && validLink ? link : previous?.MTProxyLink);

            string? error = mode switch
            {
                TelegramProxyMode.Socks5 when !validAddress => $"Укажите адрес и порт SOCKS5 в формате {TelegramSocks5Proxy.DefaultAddress}.",
                TelegramProxyMode.MtProto when !validLink => "Вставьте ссылку MTProto из пункта «Скопировать ссылку» в трее tg-ws-proxy.",
                _ => null
            };
            if (error is null) return true;
            status.Text = error;
            status.StartBringIntoView();
            return false;
        }

        static TelegramAccountSettings WithProxy(TelegramAccountSettings account,
            (TelegramProxyMode Mode, string Socks5Address, string? MTProxyLink) settings) => account with
        {
            UseSocks5Proxy = settings.Mode == TelegramProxyMode.Socks5,
            UseMTProxy = settings.Mode == TelegramProxyMode.MtProto,
            Socks5ProxyAddress = settings.Socks5Address,
            MTProxyLink = settings.MTProxyLink
        };

        async Task SaveProxyAsync()
        {
            if (previous is null || ready is not null || !TryReadProxy(out var proxy)) return;

            proxyMode.IsEnabled = proxyAddress.IsEnabled = mtProxyLink.IsEnabled = importProxy.IsEnabled = saveProxy.IsEnabled = false;
            try
            {
                await store.SaveAsync(WithProxy(previous, proxy));
                if (!closing && !_closed)
                {
                    DetailText.Text = "Настройки прокси Telegram сохранены.";
                    dialog.Hide();
                }
            }
            catch (Exception exception)
            {
                if (!closing) status.Text = "Не удалось сохранить настройки прокси Telegram. Подробности в журнале диагностики.";
                LogTelegramSetupFailure("telegram.setup.proxy.save", exception);
            }
            finally
            {
                if (!closing) proxyMode.IsEnabled = proxyAddress.IsEnabled = mtProxyLink.IsEnabled = importProxy.IsEnabled = saveProxy.IsEnabled = true;
            }
        }

        async Task LoadChatsAsync()
        {
            if (!TryReadProxy(out var proxy)) return;
            ready = null;
            UpdateChatSelection();
            ShowRuleError(null);
            saveProxy.Visibility = previous is null ? Visibility.Collapsed : Visibility.Visible;
            string hash = apiHash.Password.Trim();
            string? number = TelegramAccountSettings.NormalizePhoneNumber(phone.Text);
            if (!int.TryParse(apiId.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int id) || id <= 0 ||
                !TelegramAccountSettings.IsApiHash(hash) || number is null)
            {
                status.Text = "Укажите числовой API ID, API hash из 32 шестнадцатеричных знаков и номер с кодом страны.";
                return;
            }

            import.IsEnabled = connect.IsEnabled = false;
            dialog.IsSecondaryButtonEnabled = false;
            apiId.IsEnabled = apiHash.IsEnabled = phone.IsEnabled = false;
            chatPicker.Visibility = Visibility.Collapsed;
            status.Text = proxy.Mode switch
            {
                TelegramProxyMode.Socks5 => "Подключаемся к Telegram через SOCKS5…",
                TelegramProxyMode.MtProto => "Подключаемся к Telegram через MTProto…",
                _ => "Подключаемся к Telegram…"
            };
            try
            {
                TelegramAccountSettings account;
                if (MatchesCredentials(previous)) account = previous!;
                else if (MatchesCredentials(temporary)) account = temporary!;
                else
                {
                    if (temporary is not null) TryDeleteTemporarySession(store, temporary);
                    account = temporary = TelegramAccountSettings.Create(id, hash, number);
                }

                TelegramCredentials connection = store.GetCredentials(WithProxy(account, proxy));
                IReadOnlyList<TelegramChat> available;
                await using (var client = new TelegramClientService())
                {
                    await client.LoginAsync(connection, RequestLoginInputAsync, lifetime.Token);
                    available = await client.GetChatsAsync(lifetime.Token);
                }
                if (closing) return;
                if (!File.Exists(connection.SessionPath) || new FileInfo(connection.SessionPath).Length == 0)
                    throw new IOException("Локальная сессия Telegram не сохранена.");

                if (displayedSession != account.SessionId)
                {
                    selectedIds.Clear();
                    selectedIds.UnionWith(account.ChatIds);
                    chatRuleModes.Clear();
                    if (account.ChatRuleModes is { } savedModes)
                    {
                        foreach (var (chatId, mode) in savedModes) chatRuleModes.Add(chatId, mode);
                    }
                    search.Text = string.Empty;
                }
                displayedSession = account.SessionId;
                // A partial Telegram response must not silently drop saved chats when the proxy changes.
                var missingIds = selectedIds.Except(available.Select(chat => chat.Id)).ToArray();
                int importedMatches = 0;
                if (importedChats is { } imported)
                {
                    var matches = available.Where(chat => imported.Ids.Contains(chat.Id)).Select(chat => chat.Id).ToArray();
                    importedMatches = matches.Length;
                    selectedIds.UnionWith(matches);
                }

                var cached = missingIds.Select(id => new TelegramChat(id, account.ChatTitles?.GetValueOrDefault(id) ?? id));
                allChats = available.Concat(cached).OrderByDescending(chat => selectedIds.Contains(chat.Id)).ToArray();
                saveProxy.Visibility = Visibility.Collapsed;
                chatPicker.Visibility = Visibility.Visible;
                credentials.Visibility = Visibility.Collapsed;
                connect.Content = "Обновить список чатов";
                ready = account;
                status.Text = allChats.Length == 0 ? "В аккаунте нет доступных чатов" : "Отметьте чаты и выберите правила для каждого";
                if (allChats.Length > 0 && importedChats is { } legacy)
                {
                    status.Text = legacy.HasUnmapped || legacy.Ids.Count == 0 || importedMatches < legacy.Ids.Count
                        ? "Часть чатов из secrets.json не удалось определить. Проверьте список и отметьте нужные чаты."
                        : "Чаты из secrets.json предварительно отмечены. Проверьте выбор и нажмите «Сохранить».";
                }
                if (missingIds.Length > 0)
                    status.Text = $"Telegram не вернул {missingIds.Length} из выбранных чатов. Они остались отмечены.";
                importedChats = null;
                FilterChats();
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception exception)
            {
                if (!closing)
                {
                    status.Text = TelegramSetupError(exception, proxy.Mode);
                    credentials.Visibility = Visibility.Visible;
                }
                LogTelegramSetupFailure("telegram.setup.connect", exception);
            }
            finally
            {
                if (!closing)
                {
                    promptPanel.Visibility = Visibility.Collapsed;
                    secret.Password = string.Empty;
                    apiId.IsEnabled = apiHash.IsEnabled = phone.IsEnabled = true;
                    import.IsEnabled = connect.IsEnabled = true;
                    dialog.IsSecondaryButtonEnabled = true;
                }
            }

            bool MatchesCredentials(TelegramAccountSettings? account) => account is not null && account.ApiId == id &&
                string.Equals(account.ApiHash, hash, StringComparison.OrdinalIgnoreCase) && account.PhoneNumber == number;
        }

        async Task SaveAsync(ContentDialogButtonClickEventArgs click)
        {
            var selection = allChats.Where(chat => selectedIds.Contains(chat.Id)).ToArray();
            if (ready is not { } account || selection.Length == 0 || !TryReadProxy(out var proxy))
            {
                click.Cancel = true;
                return;
            }

            var deferral = click.GetDeferral();
            try
            {
                var selectedModes = new Dictionary<string, TelegramChatRuleMode>(StringComparer.Ordinal);
                foreach (var chat in selection)
                {
                    TelegramChatRuleMode mode = chatRuleModes.GetValueOrDefault(chat.Id);
                    if (mode == TelegramChatRuleMode.Shared) continue;
                    if (mode == TelegramChatRuleMode.CustomRules)
                    {
                        try
                        {
                            EnsureTelegramChatRulesFile(chat.Id);
                            ReadTelegramChatRules(chat.Id);
                        }
                        catch (Exception exception)
                        {
                            click.Cancel = true;
                            search.Text = chat.Id;
                            ShowRuleError($"Проверьте файл правил чата «{chat.Title}». {exception.Message}");
                            LogTelegramSetupFailure("telegram.setup.rules.save", exception);
                            return;
                        }
                    }
                    selectedModes.Add(chat.Id, mode);
                }

                await store.SaveAsync(WithProxy(account with
                {
                    ChatIds = selection.Select(chat => chat.Id).ToArray(),
                    ChatTitles = selection.ToDictionary(chat => chat.Id, chat => chat.Title, StringComparer.Ordinal),
                    ChatRuleModes = selectedModes
                }, proxy));
                _telegramChatRules.Clear();
                if (temporary?.SessionId == account.SessionId) temporary = null;
                if (previous is not null && previous.SessionId != account.SessionId) TryDeleteTemporarySession(store, previous);
                if (!_closed) DetailText.Text = "Настройки Telegram сохранены.";
            }
            catch (Exception exception)
            {
                click.Cancel = true;
                status.Text = "Не удалось сохранить выбранные чаты. Подробности в журнале диагностики.";
                LogTelegramSetupFailure("telegram.setup.save", exception);
            }
            finally { deferral.Complete(); }
        }
    }

    private void TryDeleteTemporarySession(TelegramSettingsStore store, TelegramAccountSettings account)
    {
        try { store.DeleteSession(account); }
        catch (Exception exception) { LogTelegramSetupFailure("telegram.setup.cleanup", exception); }
    }

    private void LogTelegramSetupFailure(string operation, Exception exception) =>
        Log("WARN", operation, $"{exception.GetType().Name} (0x{exception.HResult:X8}).");

    private static string TelegramSetupError(Exception exception, TelegramProxyMode proxyMode) => exception switch
    {
        TelegramAuthenticationRequiredException => "Telegram требует повторного входа. Проверьте настройки и попробуйте ещё раз.",
        TelegramSocks5ProxyException proxy => proxy.Message,
        RpcException rpc => rpc.Message switch
        {
            "API_ID_INVALID" => "Telegram не принял API ID или API hash. Проверьте данные на my.telegram.org.",
            "PHONE_NUMBER_INVALID" => "Telegram не принял номер телефона. Проверьте код страны и номер.",
            "PHONE_CODE_INVALID" or "PHONE_CODE_EXPIRED" => "Код неверен или истёк. Подключитесь ещё раз и введите новый код.",
            "PASSWORD_HASH_INVALID" => "Telegram не принял пароль двухэтапной аутентификации.",
            _ when rpc.Message.StartsWith("FLOOD_WAIT", StringComparison.Ordinal) => "Telegram ограничил число попыток. Повторите позже.",
            _ when rpc.Code == 401 => "Сессия Telegram больше не действует. Сбросьте вход и подключитесь заново.",
            _ => "Telegram отклонил запрос. Проверьте настройки входа и попробуйте снова."
        },
        _ when proxyMode == TelegramProxyMode.Socks5 => "Не удалось подключиться к Telegram через SOCKS5. Проверьте, что прокси включён и его адрес указан верно.",
        _ when proxyMode == TelegramProxyMode.MtProto => "Не удалось подключиться к Telegram через MTProto. Проверьте, что tg-ws-proxy запущен и ссылка актуальна.",
        TimeoutException => "Telegram не ответил вовремя. Проверьте сеть и попробуйте снова.",
        _ => "Не удалось подключиться к Telegram. Проверьте сеть и настройки входа. Подробности в журнале диагностики."
    };
}
