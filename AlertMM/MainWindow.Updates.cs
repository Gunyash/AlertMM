using AlertMM.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Windows.ApplicationModel;
using Windows.Management.Deployment;
using Windows.Storage;

namespace AlertMM;

public sealed partial class MainWindow
{
    private readonly CancellationTokenSource _updateLifetime = new();
    private readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromHours(12) };
    private ReleaseUpdate? _available;
    private Version? _installed;
    private bool _updating;

    private void StartUpdateChecks()
    {
        if (!Version.TryParse(GetPackageVersion(), out _installed))
        {
            UpdateStatus.Text = "Для обновления установите пакет AlertMM.";
            CheckUpdateButton.IsEnabled = false;
            return;
        }
        _updateTimer.Tick += async (_, _) => await CheckUpdateAsync(false);
        _updateTimer.Start();
        _ = CheckUpdateAsync(false);
    }

    private async void OnCheckUpdateClick(object sender, RoutedEventArgs args) => await CheckUpdateAsync(true);
    private async void OnUpdateDetailsClick(object sender, RoutedEventArgs args) => await OfferUpdateAsync();

    private async Task CheckUpdateAsync(bool manual)
    {
        if (_closed || _installed is null || _updating || !CheckUpdateButton.IsEnabled) return;
        CheckUpdateButton.IsEnabled = false;
        UpdateStatus.Text = $"AlertMM {_installed} · Проверяем GitHub…";
        try
        {
            var update = await ReleaseUpdate.CheckAsync(_installed, _updateLifetime.Token);
            if (_closed) return;
            bool changed = update?.Version != _available?.Version;
            _available = update;
            if (update is null)
            {
                UpdateNotice.IsOpen = false;
                UpdateStatus.Text = $"Установлена последняя версия · {_installed}";
                return;
            }
            UpdateStatus.Text = $"Установлена {_installed} · Доступна {update.Version}";
            UpdateNotice.Title = $"Доступна версия AlertMM {update.Version}";
            if (manual || changed) UpdateNotice.IsOpen = true;
            if (manual) await OfferUpdateAsync();
        }
        catch (Exception e)
        {
            if (!_closed)
            {
                UpdateStatus.Text = e is CryptographicException or InvalidDataException
                    ? "Не удалось подтвердить подлинность обновления."
                    : $"AlertMM {_installed} · Не удалось проверить GitHub. Повторите позже.";
                Log("WARN", "update.check", e.GetType().Name);
            }
        }
        finally
        {
            if (!_closed) CheckUpdateButton.IsEnabled = true;
        }
    }

    private bool CanRestart => !_closed && _alarmWindow is null && !_writingBrightness && !_telegramSetupOpen &&
        _activeDialog is null && !_closePromptOpen && AppWindow.IsVisible;

    private async Task OfferUpdateAsync()
    {
        if (_available is not { } update || _updating || !CanRestart) return;
        _updating = true;
        string? folder = null;
        bool paused = false;
        try
        {
            var dialog = CreateDialog($"Обновление до {update.Version}", new TextBlock
            {
                Text = $"{update.Notes}\n\nПри установке мониторинг ненадолго прервётся. AlertMM перезапустится автоматически.",
                TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true
            });
            dialog.PrimaryButtonText = "Обновить";
            dialog.CloseButtonText = "Позже";
            dialog.DefaultButton = ContentDialogButton.Close;
            if (await ShowMainDialogAsync(dialog) != ContentDialogResult.Primary || _closed) return;
            UpdateDetails.Visibility = Visibility.Collapsed;
            CheckUpdateButton.IsEnabled = false;
            UpdateNotice.IsClosable = false;
            UpdateNotice.Title = $"Загрузка и проверка AlertMM {update.Version}…";
            var token = _updateLifetime.Token;
            folder = Path.Combine(ApplicationData.Current.TemporaryFolder.Path, $"update-{Guid.NewGuid():N}");
            Directory.CreateDirectory(folder);
            await Task.Run(() => update.DownloadAsync(folder, token), token);

            // Windows Restart Manager requires at least 60 seconds of process uptime.
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            var remaining = TimeSpan.FromSeconds(62) - (DateTime.UtcNow - process.StartTime.ToUniversalTime());
            if (remaining > TimeSpan.Zero)
            {
                UpdateNotice.Title = $"Подготовка перезапуска AlertMM · до {Math.Ceiling(remaining.TotalSeconds)} с";
                await Task.Delay(remaining, token);
            }
            if (!CanRestart) { PostponeUpdate(); return; }
            UpdateNotice.Title = "Установка обновления AlertMM…";
            var package = Path.Combine(folder, "AlertMM.msix");
            bool development = Package.Current.IsDevelopmentMode;
            if (development)
            {
                var parent = Directory.GetParent(Package.Current.InstalledLocation.Path)!.FullName;
                var path = Path.Combine(parent, $"AlertMM-{update.Version}-{Guid.NewGuid():N}");
                await Task.Run(() =>
                {
                    using var input = File.OpenRead(package);
                    if (Convert.ToHexString(SHA256.HashData(input)) != update.PackageSha256)
                        throw new CryptographicException();
                    input.Position = 0;
                    ZipFile.ExtractToDirectory(input, path);
                }, token);
                package = Path.Combine(path, "AppxManifest.xml");
            }
            if (!CanRestart) { PostponeUpdate(); return; }
            paused = true;
            await StopTelegramAsync();
            if (!CanRestart) { PostponeUpdate(); return; }
            Marshal.ThrowExceptionForHR(RegisterApplicationRestart(null, 1 | 2 | 8));
            var manager = new PackageManager();
            var uri = new Uri(package);
            const DeploymentOptions flags = DeploymentOptions.ForceTargetApplicationShutdown;
            var result = await (development
                ? manager.RegisterPackageAsync(uri, Array.Empty<Uri>(), flags)
                : manager.AddPackageAsync(uri, Array.Empty<Uri>(), flags));
            if (result.ExtendedErrorCode is { } error) throw error;
            // Usually Windows has already restarted us by this point.
            if (!_closed)
            {
                UpdateNotice.Title = "Обновление установлено. Откройте AlertMM из меню «Пуск».";
                _available = null;
            }
        }
        catch (Exception e)
        {
            if (!_closed)
            {
                Log("WARN", "update.install", $"{e.GetType().Name} (0x{e.HResult:X8})");
                UpdateNotice.Title = e is CryptographicException or InvalidDataException
                    ? "Проверка пакета не пройдена. Установка отменена."
                    : "Не удалось обновить AlertMM. Повторите попытку или установите ZIP из GitHub.";
            }
        }
        finally
        {
            _updating = false;
            if (!_closed)
            {
                UpdateNotice.IsClosable = true;
                CheckUpdateButton.IsEnabled = true;
                if (_available != null) UpdateDetails.Visibility = Visibility.Visible;
                if (paused) UpdateTelegramMonitoring();
            }
            if (folder != null)
            {
                try
                {
                    File.Delete(Path.Combine(folder, "AlertMM.msix"));
                    Directory.Delete(folder);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private void PostponeUpdate()
    {
        if (!_closed) UpdateNotice.Title = "Установка отложена. Закройте диалоги и подтвердите активные тревоги.";
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegisterApplicationRestart(string? commandLine, uint flags);
}
