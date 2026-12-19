using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;

namespace AlertMM;

public sealed partial class MainWindow
{
    private DispatcherQueueTimer? _configReloadNoticeTimer;

    private void ShowConfigReloadFeedback(bool reloaded, string? warning)
    {
        _configReloadNoticeTimer?.Stop();
        ConfigReloadNotice.IsOpen = false;

        warning ??= _monitor.Config?.SoundWarning;
        if (!reloaded)
        {
            ConfigReloadNotice.Severity = InfoBarSeverity.Error;
            ConfigReloadNotice.Title = "Конфиг не перечитан";
            ConfigReloadNotice.Message = MakeReloadNoticePreview(DetailText.Text);
        }
        else if (warning is not null)
        {
            ConfigReloadNotice.Severity = InfoBarSeverity.Warning;
            ConfigReloadNotice.Title = "Конфиг перечитан с предупреждением";
            ConfigReloadNotice.Message = MakeReloadNoticePreview(warning);
        }
        else
        {
            ConfigReloadNotice.Severity = InfoBarSeverity.Success;
            ConfigReloadNotice.Title = "Конфиг перечитан";
            ConfigReloadNotice.Message = "Ошибок нет. Правила обновлены.";
        }

        ConfigReloadNotice.IsOpen = true;
        if (ConfigReloadNotice.Severity == InfoBarSeverity.Success)
        {
            if (_configReloadNoticeTimer is null)
            {
                _configReloadNoticeTimer = DispatcherQueue.CreateTimer();
                _configReloadNoticeTimer.Interval = TimeSpan.FromSeconds(4);
                _configReloadNoticeTimer.IsRepeating = false;
                _configReloadNoticeTimer.Tick += (_, _) =>
                {
                    if (!_closed) ConfigReloadNotice.IsOpen = false;
                };
            }

            _configReloadNoticeTimer.Start();
        }
    }

    private static string MakeReloadNoticePreview(string message)
    {
        const int previewLength = 220;
        return message.Length <= previewLength ? message :
            $"{message[..previewLength]}… Подробности в разделе «Настройки и диагностика».";
    }
}
