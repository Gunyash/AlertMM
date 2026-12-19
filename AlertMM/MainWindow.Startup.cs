using Microsoft.UI.Xaml;
using Windows.ApplicationModel;

namespace AlertMM;

public sealed partial class MainWindow
{
    private const string StartupTaskId = "AlertMMStartup";

    private async Task RefreshStartupAsync()
    {
        try
        {
            var startup = await StartupTask.GetAsync(StartupTaskId);
            if (!_closed) ShowStartupState(startup.State);
        }
        catch (Exception exception)
        {
            LogFailure("startup.load", exception);
            if (!_closed) ShowStartupNote("Автозапуск доступен в установленном приложении, если его разрешает Windows.");
        }
    }

    private async void OnStartupClick(object sender, RoutedEventArgs args)
    {
        bool enabled = StartupBox.IsChecked == true;
        StartupBox.IsEnabled = false;
        try
        {
            var startup = await StartupTask.GetAsync(StartupTaskId);
            var state = startup.State;
            if (enabled && state == StartupTaskState.Disabled)
                state = await startup.RequestEnableAsync();
            else if (!enabled && state == StartupTaskState.Enabled)
            {
                startup.Disable();
                state = startup.State;
            }

            if (!_closed) ShowStartupState(state);
        }
        catch (Exception exception)
        {
            LogFailure("startup.save", exception);
            if (_closed) return;
            await RefreshStartupAsync();
            if (!_closed) ShowStartupNote("Не удалось изменить автозапуск. Проверьте «Параметры Windows → Приложения → Автозагрузка».");
        }
    }

    private void ShowStartupState(StartupTaskState state)
    {
        StartupBox.IsChecked = state is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;
        StartupBox.IsEnabled = state is StartupTaskState.Enabled or StartupTaskState.Disabled;
        ShowStartupNote(state switch
        {
            StartupTaskState.DisabledByUser => "Чтобы включить AlertMM, откройте «Параметры Windows → Приложения → Автозагрузка».",
            StartupTaskState.DisabledByPolicy or StartupTaskState.EnabledByPolicy => "Автозапуск задан политикой Windows.",
            _ => null
        });
    }

    private void ShowStartupNote(string? text)
    {
        StartupNote.Text = text ?? string.Empty;
        StartupNote.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
