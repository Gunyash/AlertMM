using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace AlertMM;

public sealed partial class MainWindow
{
    private DisplayBrightness? _displayBrightness;
    private DispatcherQueueTimer? _brightnessTimer;
    private int _appliedBrightness;
    private (int Value, bool Restore)? _pendingBrightness;
    private bool _updatingBrightnessSlider;
    private bool _writingBrightness;

    private async Task LoadBrightnessAsync()
    {
        try
        {
            var display = await Task.Run(DisplayBrightness.Find);
            if (_closed) return;
            if (display is null)
            {
                BrightnessNote.Text = "Регулировка недоступна. Для внешнего монитора требуется DDC/CI.";
                return;
            }

            _appliedBrightness = display.InitialBrightness;
            BrightnessSlider.Minimum = display.Minimum;
            BrightnessSlider.Maximum = display.Maximum;
            ShowBrightness(_appliedBrightness);

            _brightnessTimer = DispatcherQueue.CreateTimer();
            _brightnessTimer.Interval = TimeSpan.FromMilliseconds(120);
            _brightnessTimer.IsRepeating = false;
            _brightnessTimer.Tick += ApplyBrightness;
            _displayBrightness = display;
            BrightnessSlider.IsEnabled = true;
            ShowBrightnessNote();
        }
        catch (Exception exception)
        {
            if (_closed) return;
            BrightnessNote.Text = "Не удалось получить яркость экрана. Подробности в журнале диагностики.";
            LogFailure("display.brightness.read", exception);
        }
    }

    private void OnBrightnessValueChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (!_updatingBrightnessSlider && _displayBrightness is not null && !_closed)
        {
            QueueBrightness((int)args.NewValue);
        }
    }

    private void OnBrightnessPresetClick(object sender, RoutedEventArgs args)
    {
        if (_closed || _displayBrightness is not { } display || sender is not Button { Tag: string preset }) return;

        int requested = preset switch
        {
            "min" => display.Minimum,
            "restore" => display.InitialBrightness,
            _ => int.Parse(preset, System.Globalization.CultureInfo.InvariantCulture)
        };
        int value = Math.Clamp(requested, display.Minimum, display.Maximum);
        ShowBrightness(value);
        QueueBrightness(value, restore: preset == "restore");
    }

    private void QueueBrightness(int value, bool restore = false)
    {
        _pendingBrightness = (value, restore);
        BrightnessValueText.Text = $"{value}%";
        _brightnessTimer!.Stop();
        _brightnessTimer.Start();
    }

    private async void ApplyBrightness(DispatcherQueueTimer sender, object args)
    {
        if (_closed || _writingBrightness || _displayBrightness is not { } display || _pendingBrightness is not { } requested)
        {
            return;
        }

        _pendingBrightness = null;
        _writingBrightness = true;
        try
        {
            _appliedBrightness = await Task.Run(() => requested.Restore
                ? display.RestoreBrightness() : display.SetBrightness(requested.Value));
            if (!_closed)
            {
                ShowBrightnessNote();
                Log("INFO", "display.brightness.set", $"Яркость экрана установлена на {_appliedBrightness}%.");
            }
        }
        catch (Exception exception)
        {
            if (!_closed)
            {
                BrightnessNote.Text = "Не удалось изменить яркость. Подробности в журнале диагностики.";
                LogFailure("display.brightness.set", exception);
            }
        }
        finally
        {
            _writingBrightness = false;
            if (!_closed)
            {
                if (_pendingBrightness is null) ShowBrightness(_appliedBrightness);
                else sender.Start();
            }
        }
    }

    private void ShowBrightness(int value)
    {
        _updatingBrightnessSlider = true;
        BrightnessSlider.Value = value;
        _updatingBrightnessSlider = false;
        BrightnessValueText.Text = $"{BrightnessSlider.Value:0}%";
    }

    private void ShowBrightnessNote() => BrightnessNote.Text =
        $"{_displayBrightness!.TargetDescription} · при запуске {_displayBrightness.InitialBrightness}%.";
}
