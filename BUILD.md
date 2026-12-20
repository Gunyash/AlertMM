# Сборка AlertMM для Windows

Для сборки нужны Windows 10 версии 2004 или новее (включая Windows 11), архитектура x64, .NET 10 SDK и доступ к NuGet для восстановления зависимостей. Проект собирается с MSIX-идентификатором, который нужен для доступа к уведомлениям. Пакет включает среды выполнения .NET и Windows App SDK. [Загрузка .NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

## Запуск из исходников

Включите **Режим разработчика** в параметрах Windows. Страницу можно открыть из PowerShell командой `Start-Process 'ms-settings:developers'`.

Выполните команду запуска из корня проекта.

```powershell
dotnet run --project .\AlertMM\AlertMM.csproj -p:Platform=x64
```

При первом запуске NuGet восстановит инструменты и зависимости. Интеграция WinApp зарегистрирует сборку и запустит её с идентификатором пакета. Открывайте приложение этой командой или из меню «Пуск» после регистрации. При запуске `AlertMM.exe` напрямую из папки сборки Windows может запустить его без идентификатора пакета. [Запуск WinUI с идентификатором пакета](https://learn.microsoft.com/en-us/windows/apps/dev-tools/winapp-cli/guides/winui#build-and-run-with-identity)

Перед очисткой `bin` проверьте путь установки командой `(Get-AppxPackage AlertMM.MattermostMonitor).InstallLocation`. При отладочной регистрации Windows запускает приложение прямо из этого каталога. Сохраните его при очистке.

Для сборки без запуска используйте `dotnet build`.

```powershell
dotnet build .\AlertMM\AlertMM.csproj -c Release -p:Platform=x64
```

Для создания неподписанного MSIX используйте следующую команду.

```powershell
dotnet build .\AlertMM\AlertMM.csproj -c Release -p:Platform=x64 -p:GenerateAppxPackageOnBuild=true
```

Пакет появится в `AlertMM\AppPackages`. Если при сборке не найден `mspdbcmf.exe`, MSIX всё равно будет создан. Этот инструмент нужен для отдельного пакета отладочных символов.

## Архив для коллег

Скрипт запускает [автоматические проверки](#проверка) перед сборкой и останавливается при ошибке. Для первого выпуска откройте PowerShell в корне проекта и создайте архив с новым сертификатом подписи.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\New-Release.ps1 -CreateSigningCertificate
```

Скрипт соберёт и подпишет MSIX, проверит подпись и создаст `AlertMM\AppPackages\AlertMM-<версия>-x64.zip`. Для релиза публикуйте этот ZIP целиком. В архив входят установщик, подписанный пакет и открытый сертификат. Закрытый ключ остаётся в личном хранилище сертификатов Windows. В MSIX входят правила из `AlertMM/config.json`. Храните свои правила и адреса серверов в папке данных приложения.

Для следующих выпусков увеличивайте `Identity Version` в `AlertMM/Package.appxmanifest` и повторяйте команду без параметра `-CreateSigningCertificate`. Используйте тот же сертификат для обновлений. Получателю достаточно распаковать архив и открыть `Install.cmd`. Права администратора потребуются при первом добавлении открытого сертификата в хранилище «Доверенные лица» компьютера. Дальнейшая установка выполняется для текущего пользователя. На компьютере с политикой запрета установки MSIX обратитесь к системному администратору. [Установка подписанного MSIX](https://learn.microsoft.com/en-us/windows/msix/package/sign-msix-package-guide)

Если отладочная регистрация мешает установке, сначала сохраните в безопасном месте папку с правилами и настройками, включая `config.json`, `monitor-settings.json` и `telegram-rules`. Точный путь указан в окне AlertMM. Удаление приложения может стереть локальные данные. После резервного копирования удалите отладочный AlertMM через «Установленные приложения» и повторите запуск `Install.cmd`.

## Подписанный MSIX для локальной установки

Установите Windows App Development CLI и откройте новый PowerShell. Из корня проекта сгенерируйте сертификат разработчика и соберите подписанный пакет. [Руководство по WinApp CLI](https://learn.microsoft.com/en-us/windows/apps/dev-tools/winapp-cli/)

```powershell
winget install --id Microsoft.WinAppCli --exact --source winget
# В новом окне PowerShell, из корня проекта
winapp cert generate --manifest .\AlertMM\Package.appxmanifest --output .\devcert.pfx
winapp pack .\AlertMM\AlertMM.csproj -c Release --arch x64 --cert .\devcert.pfx
```

На тестовом компьютере один раз выполните `winapp cert install .\devcert.pfx` от имени администратора. Эта команда добавляет сертификат в системное хранилище доверенных сертификатов. Для установки самого приложения откройте созданный файл `.msix` или передайте его путь команде `Add-AppxPackage` из PowerShell под своей учётной записью. Затем запустите AlertMM из меню «Пуск». Храните `devcert.pfx` как закрытый ключ. Для распространения используйте сертификат подписи, которому доверяют целевые компьютеры. [Подпись MSIX](https://learn.microsoft.com/en-us/windows/msix/package/sign-msix-package-guide), [доверие сертификату разработчика](https://learn.microsoft.com/en-us/windows/apps/dev-tools/winapp-cli/security)

## Проверка

Выполните из корня проекта автоматические проверки. Для них достаточно .NET 10 SDK, дополнительные тестовые библиотеки не требуются.

```powershell
dotnet run --project .\tests\AlertMM.Checks.csproj -c Release
```

После установки проверьте работу с Windows.

1. Откройте установленный AlertMM и предоставьте доступ к уведомлениям Windows.
2. Нажмите **Проверить тревогу**, проверьте звук и полноэкранное окно, затем нажмите **Пробел**.
3. Для браузера сначала [укажите домен Mattermost](README.md#mattermost) и нажмите **Настройки → Перечитать конфиг**. Сверните AlertMM и получите в Mattermost Desktop, Firefox, Google Chrome или Microsoft Edge новое уведомление, подходящее под правила. Проверьте, что тревога открылась, после подтверждения мониторинг продолжился, а запись появилась на вкладке **Журнал**.
4. Нажмите **Перечитать конфиг** и убедитесь, что окно показывает результат проверки. Закройте главное окно и выберите **Свернуть в трей**. Откройте AlertMM по значку в трее или из меню «Пуск» и убедитесь, что возвращается прежнее окно. Проверьте выход через **Закрыть приложение**.
5. Перед включением **Доступности Mattermost** укажите полный адрес сайта в `site_monitor.url` файла `monitor-settings.json` и нажмите **Перечитать конфиг**. Включите проверку и убедитесь, что приложение получает ответ вашего сервера.
