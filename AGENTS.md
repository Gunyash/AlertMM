# AlertMM для Windows x64

Интерфейс WinUI 3 и интеграция с Windows находятся в `AlertMM`. Правила, журнал и обработка событий находятся в `AlertMM.Core`. Для изменений логики добавляйте проверку в `tests/Program.cs`.

Из корня проекта выполните обе команды.

```powershell
dotnet run --project tests/AlertMM.Checks.csproj -c Release
dotnet build AlertMM/AlertMM.csproj -c Release -p:Platform=x64
```

Перед очисткой проверьте `(Get-AppxPackage AlertMM.MattermostMonitor).InstallLocation`. Windows может запускать зарегистрированное приложение прямо из `AlertMM/bin`. Сохраните каталог установки и все его родительские папки.

`AlertMM/config.json` входит в MSIX. Держите рабочие правила, имена серверов, сессии и ключи вне Git и дистрибутива. Личные файлы в `local/` исключены из Git.

Для выпуска обновите версию в `AlertMM/Package.appxmanifest` и запись в `CHANGELOG.md`. Соберите подписанный ZIP по [инструкции](BUILD.md#архив-для-коллег). Подписывайте локально тем же сертификатом. В GitHub Actions собирается неподписанный пакет.
