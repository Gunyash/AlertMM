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

    public void ShowAlarm(string title, string message, int queued)
    {
        AlarmTitle.Text = title;
        AlarmMessage.Text = message;
        SetQueueCount(queued);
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

    public void SetQueueCount(int queued)
    {
        QueueStatus.Text = $"В очереди ещё {queued}";
        QueueStatus.Visibility = queued > 0 ? Visibility.Visible : Visibility.Collapsed;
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
