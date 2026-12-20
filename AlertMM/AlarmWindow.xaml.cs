using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace AlertMM;

public sealed partial class AlarmWindow : Window
{
    private bool _dismissed;

    public AlarmWindow()
    {
        InitializeComponent();
        AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        AppWindow.Closing += (_, args) => args.Cancel = !_dismissed;
    }

    public event Action? Acknowledged;

    public int AlertCount { get; private set; } = 1;

    public void ShowAlarm(string title, string message)
    {
        AlarmTitle.Text = title switch
        {
            "ТРЕВОГА TELEGRAM" => "Тревога Telegram",
            "ТРЕВОГА MATTERMOST" => "Тревога Mattermost",
            _ => title
        };
        AlarmMessage.Text = message;
        AudioStatus.Visibility = Visibility.Collapsed;
        Activate();
        NativeWindow.ShowTopmost(WinRT.Interop.WindowNative.GetWindowHandle(this));
        AcknowledgeButton.Focus(FocusState.Programmatic);
    }

    public void ShowAudioError(string error)
    {
        AudioStatus.Text = error;
        AudioStatus.Visibility = Visibility.Visible;
    }

    public void AddAlert(string source)
    {
        AlertCount++;
        GroupStatus.Text = $"Тревог в группе: {AlertCount}. Последний источник — {source}. Все сообщения в журнале.";
        GroupStatus.Visibility = Visibility.Visible;
        AcknowledgeButton.Content = "Подтвердить все (пробел)";
    }

    public void Dismiss()
    {
        _dismissed = true;
        Close();
    }

    private void OnAcknowledgeClick(object sender, RoutedEventArgs args) => Acknowledged?.Invoke();

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != VirtualKey.Space)
        {
            return;
        }

        args.Handled = true;
        if (!args.KeyStatus.WasKeyDown)
        {
            Acknowledged?.Invoke();
        }
    }
}
