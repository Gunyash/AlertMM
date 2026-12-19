using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AlertMM;

public sealed partial class MainWindow
{
    private TrayIcon? _trayIcon;
    private ContentDialog? _activeDialog;
    private bool _closeAfterDialog;
    private bool _closePromptOpen;
    private bool _allowClose;

    private async Task<ContentDialogResult> ShowMainDialogAsync(ContentDialog dialog)
    {
        _activeDialog = dialog;
        try
        {
            return await dialog.ShowAsync();
        }
        finally
        {
            _activeDialog = null;
            if (_closeAfterDialog)
            {
                _closeAfterDialog = false;
                QueueClosePrompt();
            }
        }
    }

    private void OnWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_allowClose) return;

        args.Cancel = true;
        if (_closed || _closePromptOpen || _closeAfterDialog) return;
        if (_activeDialog is { } dialog)
        {
            _closeAfterDialog = true;
            dialog.Hide();
            return;
        }

        QueueClosePrompt();
    }

    private void QueueClosePrompt()
    {
        if (_closed || _closePromptOpen) return;
        _closePromptOpen = true;
        if (!DispatcherQueue.TryEnqueue(PromptForClose)) _closePromptOpen = false;
    }

    private async void PromptForClose()
    {
        try
        {
            if (_closed) return;
            var dialog = CreateDialog("Закрыть окно AlertMM?", new TextBlock
            {
                Text = "В трее AlertMM продолжит работать с текущими настройками. Выход остановит мониторинг.",
                TextWrapping = TextWrapping.Wrap
            });
            dialog.PrimaryButtonText = "Свернуть в трей";
            dialog.SecondaryButtonText = "Закрыть приложение";
            dialog.CloseButtonText = "Отмена";
            dialog.DefaultButton = ContentDialogButton.Primary;

            var choice = await ShowMainDialogAsync(dialog);
            if (choice == ContentDialogResult.Primary) MoveToTray();
            if (choice == ContentDialogResult.Secondary) ExitApplication();
        }
        catch (Exception exception)
        {
            DetailText.Text = "Не удалось открыть выбор способа закрытия. Подробности в логах.";
            LogFailure("app.close.prompt", exception);
        }
        finally
        {
            _closePromptOpen = false;
        }
    }

    private void MoveToTray()
    {
        try
        {
            _trayIcon ??= new TrayIcon(WinRT.Interop.WindowNative.GetWindowHandle(this), RestoreMainWindow, ExitApplication);
            if (!_trayIcon.TryShow())
            {
                DetailText.Text = "Windows не добавила значок AlertMM в трей. Окно осталось открытым.";
                Log("WARN", "app.tray.hide", "Windows отклонила регистрацию значка.");
                return;
            }

            AppWindow.Hide();
            Log("INFO", "app.tray.hide", "AlertMM свёрнут в трей.");
        }
        catch (Exception exception)
        {
            if (AppWindow.IsVisible) _trayIcon?.Hide();
            DetailText.Text = "Не удалось свернуть AlertMM в трей. Подробности в логах.";
            LogFailure("app.tray.hide", exception);
        }
    }

    internal void RestoreMainWindow()
    {
        if (_closed) return;
        try
        {
            bool wasHidden = !AppWindow.IsVisible;
            AppWindow.Show(activateWindow: true);
            if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            {
                presenter.Restore();
            }

            Activate();
            _trayIcon?.Hide();
            if (wasHidden) Log("INFO", "app.tray.show", "Окно AlertMM открыто из трея.");
        }
        catch (Exception exception)
        {
            LogFailure("app.tray.show", exception);
        }
    }

    private void ExitApplication()
    {
        if (_closed) return;
        _allowClose = true;
        Close();
    }
}
