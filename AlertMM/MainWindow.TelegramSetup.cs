using System.Globalization;
using Microsoft.UI.Xaml;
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
            Header = "Ссылка из трея tg-ws-proxy", PlaceholderText = "tg://proxy?…",
            Password = previous?.MTProxyLink ?? string.Empty, PasswordRevealMode = PasswordRevealMode.Peek
        };
        TelegramProxyMode SelectedProxyMode() => (TelegramProxyMode)proxyMode.SelectedIndex;
        void UpdateProxyFields()
        {
            proxyAddress.Visibility = SelectedProxyMode() == TelegramProxyMode.Socks5 ? Visibility.Visible : Visibility.Collapsed;
            mtProxyLink.Visibility = SelectedProxyMode() == TelegramProxyMode.MtProto ? Visibility.Visible : Visibility.Collapsed;
        }
        proxyMode.SelectionChanged += (_, _) => UpdateProxyFields();
        UpdateProxyFields();
        var saveProxy = new Button
        {
            Content = "Сохранить прокси", Visibility = previous is null ? Visibility.Collapsed : Visibility.Visible
        };
        var proxyPanel = new StackPanel { Spacing = 6, Children = { proxyMode, proxyAddress, mtProxyLink, saveProxy } };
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
        var search = new TextBox { Header = "Поиск чата", PlaceholderText = "Название или ID" };
        var selectionStatus = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var chatLabelTemplate = (DataTemplate)XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                <TextBlock Text="{Binding Label}" TextTrimming="CharacterEllipsis"
                           ToolTipService.ToolTip="{Binding Label}" />
            </DataTemplate>
            """);
        var chats = new ListView
        {
            SelectionMode = ListViewSelectionMode.Multiple, ItemTemplate = chatLabelTemplate, MaxHeight = 180
        };
        var ruleChat = new ComboBox
        {
            Header = "Чат для настройки правил", ItemTemplate = chatLabelTemplate,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var ruleMode = new ComboBox
        {
            Header = "Правила чата", HorizontalAlignment = HorizontalAlignment.Stretch,
            Items =
            {
                new ComboBoxItem { Content = "Общие правила", Tag = TelegramChatRuleMode.Shared },
                new ComboBoxItem { Content = "Любое сообщение", Tag = TelegramChatRuleMode.AnyMessage },
                new ComboBoxItem { Content = "Отдельный конфиг", Tag = TelegramChatRuleMode.CustomRules }
            }
        };
        var ruleHint = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var ruleError = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Visibility = Visibility.Collapsed
        };
        var openChatRules = new Button { Content = "Открыть правила чата" };
        var ruleEditor = new StackPanel
        {
            Spacing = 6, Visibility = Visibility.Collapsed,
            Children = { ruleChat, ruleMode, ruleHint, openChatRules, ruleError }
        };
        var chatPicker = new StackPanel
        {
            Spacing = 6, Visibility = Visibility.Collapsed, Children = { search, selectionStatus, chats, ruleEditor }
        };
        var dialog = CreateDialog("Настройки Telegram", new StackPanel
        {
            Spacing = 9, Children = { credentials, proxyPanel, connect, promptPanel, status, chatPicker }
        });
        dialog.PrimaryButtonText = "Сохранить чаты";
        dialog.IsPrimaryButtonEnabled = false;
        dialog.SecondaryButtonText = previous is not null || loadWarning is not null ? "Сбросить вход" : string.Empty;
        var viewport = (ScrollViewer)dialog.Content;
        var xamlRoot = dialog.XamlRoot;

        // Leave room for the dialog padding and a margin around it on narrow windows.
        void UpdateDialogWidth() => viewport.Width = Math.Clamp(xamlRoot.Size.Width - 80, 0, 464);
        void OnDialogRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => UpdateDialogWidth();

        using var lifetime = new CancellationTokenSource();
        bool closing = false;
        bool confirmingReset = false;
        TelegramAccountSettings? temporary = null;
        TelegramAccountSettings? ready = null;
        Guid? displayedSession = null;
        TelegramChat[] allChats = [];
        var selectedIds = new HashSet<string>(StringComparer.Ordinal);
        var chatRuleModes = new Dictionary<string, TelegramChatRuleMode>(StringComparer.Ordinal);
        bool updatingChatList = false;
        bool updatingRuleEditor = false;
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
            int visibleCount = chats.Items.Count;
            selectionStatus.Text = visibleCount == 0
                ? $"Совпадений нет. Выбрано чатов: {selectedIds.Count}."
                : $"Найдено чатов: {visibleCount}. Выбрано: {selectedIds.Count}.";
            dialog.IsPrimaryButtonEnabled = ready is not null && selectedIds.Count > 0;
        }

        void ShowRuleError(string? error)
        {
            ruleError.Text = error ?? string.Empty;
            ruleError.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
            if (error is not null) ruleError.StartBringIntoView();
        }

        void RenderRuleEditor()
        {
            ShowRuleError(null);
            if (ready is null || ruleChat.SelectedItem is not TelegramChat chat)
            {
                ruleEditor.Visibility = Visibility.Collapsed;
                return;
            }

            TelegramChatRuleMode mode = chatRuleModes.GetValueOrDefault(chat.Id);
            updatingRuleEditor = true;
            try { ruleMode.SelectedItem = ruleMode.Items.OfType<ComboBoxItem>().First(item => Equals(item.Tag, mode)); }
            finally { updatingRuleEditor = false; }

            ruleEditor.Visibility = Visibility.Visible;
            openChatRules.Visibility = mode == TelegramChatRuleMode.CustomRules ? Visibility.Visible : Visibility.Collapsed;
            ruleHint.Text = mode switch
            {
                TelegramChatRuleMode.AnyMessage => "Каждое входящее сообщение из этого чата вызывает тревогу.",
                TelegramChatRuleMode.CustomRules => "Для этого чата AlertMM использует отдельный файл правил.",
                _ => "AlertMM использует общий config.json для этого чата и Mattermost."
            };
        }

        void RefreshRuleChatList(string? preferredId = null)
        {
            string? currentId = (ruleChat.SelectedItem as TelegramChat)?.Id;
            var selectedChats = allChats.Where(chat => selectedIds.Contains(chat.Id)).ToArray();
            updatingRuleEditor = true;
            try
            {
                ruleChat.ItemsSource = selectedChats;
                ruleChat.SelectedItem = selectedChats.FirstOrDefault(chat => chat.Id == (preferredId ?? currentId))
                    ?? selectedChats.FirstOrDefault();
            }
            finally { updatingRuleEditor = false; }
            RenderRuleEditor();
        }

        void FilterChats()
        {
            string query = search.Text.Trim();
            var visible = query.Length == 0 ? allChats : allChats.Where(chat =>
                chat.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                chat.Id.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();

            updatingChatList = true;
            try
            {
                chats.ItemsSource = visible;
                chats.SelectedItems.Clear();
                foreach (var chat in visible)
                {
                    if (selectedIds.Contains(chat.Id)) chats.SelectedItems.Add(chat);
                }
            }
            finally { updatingChatList = false; }
            UpdateChatSelection();
        }

        search.TextChanged += (_, _) => FilterChats();
        chats.SelectionChanged += (_, change) =>
        {
            if (updatingChatList) return;
            string? addedId = null;
            foreach (var chat in change.RemovedItems.OfType<TelegramChat>()) selectedIds.Remove(chat.Id);
            foreach (var chat in change.AddedItems.OfType<TelegramChat>())
            {
                selectedIds.Add(chat.Id);
                addedId = chat.Id;
            }
            UpdateChatSelection();
            RefreshRuleChatList(addedId);
        };
        ruleChat.SelectionChanged += (_, _) => { if (!updatingRuleEditor) RenderRuleEditor(); };
        ruleMode.SelectionChanged += (_, _) =>
        {
            if (updatingRuleEditor || ruleChat.SelectedItem is not TelegramChat chat ||
                ruleMode.SelectedItem is not ComboBoxItem { Tag: TelegramChatRuleMode mode }) return;

            if (mode == TelegramChatRuleMode.Shared) chatRuleModes.Remove(chat.Id);
            else chatRuleModes[chat.Id] = mode;
            RenderRuleEditor();
        };
        openChatRules.Click += async (_, _) =>
        {
            if (ready is null || ruleChat.SelectedItem is not TelegramChat chat ||
                chatRuleModes.GetValueOrDefault(chat.Id) != TelegramChatRuleMode.CustomRules) return;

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
        };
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
            string link = mtProxyLink.Password.Trim();
            bool validLink = TelegramMtProxy.TryParse(link, out _);
            settings = (mode, validAddress ? address : previous?.Socks5ProxyAddress ?? TelegramSocks5Proxy.DefaultAddress,
                validLink ? link : previous?.MTProxyLink);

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
            if (previous is null || !TryReadProxy(out var proxy)) return;

            proxyMode.IsEnabled = proxyAddress.IsEnabled = mtProxyLink.IsEnabled = saveProxy.IsEnabled = false;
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
                if (!closing) proxyMode.IsEnabled = proxyAddress.IsEnabled = mtProxyLink.IsEnabled = saveProxy.IsEnabled = true;
            }
        }

        async Task LoadChatsAsync()
        {
            if (!TryReadProxy(out var proxy)) return;
            ready = null;
            UpdateChatSelection();
            RenderRuleEditor();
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

                allChats = available.OrderBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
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
                selectedIds.IntersectWith(allChats.Select(chat => chat.Id));
                int importedMatches = 0;
                if (importedChats is { } imported)
                {
                    var matches = allChats.Where(chat => imported.Ids.Contains(chat.Id)).Select(chat => chat.Id).ToArray();
                    importedMatches = matches.Length;
                    selectedIds.UnionWith(matches);
                }

                chatPicker.Visibility = Visibility.Visible;
                credentials.Visibility = Visibility.Collapsed;
                connect.Content = "Обновить список чатов";
                ready = account;
                status.Text = allChats.Length == 0 ? "В аккаунте нет доступных чатов." : "Отметьте чаты, которые нужно отслеживать.";
                if (allChats.Length > 0 && importedChats is { } legacy)
                {
                    status.Text = legacy.HasUnmapped || legacy.Ids.Count == 0 || importedMatches < legacy.Ids.Count
                        ? "Часть чатов из secrets.json не удалось определить. Проверьте список и отметьте нужные чаты."
                        : "Чаты из secrets.json предварительно отмечены. Проверьте выбор и нажмите «Сохранить чаты».";
                }
                importedChats = null;
                FilterChats();
                RefreshRuleChatList();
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
                            ruleChat.SelectedItem = chat;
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
