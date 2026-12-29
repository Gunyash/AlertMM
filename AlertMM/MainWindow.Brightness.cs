using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Storage;

namespace AlertMM;

public sealed partial class MainWindow
{
    private DisplayBrightness? _displayBrightness;
    private DispatcherQueueTimer? _brightnessTimer;
    private int _appliedBrightness;
    private (int Value, bool Restore)? _pendingBrightness;
    private bool _updatingBrightnessSlider;
    private bool _writingBrightness;
    private int? _pendingAlarmBrightness;
    private enum BrightnessChange { Manual, Quick, Alarm }

    private void InitializeAlarmBrightness()
    {
        AlarmBrightnessBox.IsEnabled = AlarmBrightnessSlider.IsEnabled = false;
        try
        {
            var values = ApplicationData.Current.LocalSettings.Values;
            values.TryGetValue("AlarmBrightnessEnabled", out var enabled);
            values.TryGetValue("AlarmBrightnessPercent", out var percent);
            AlarmBrightnessBox.IsChecked = enabled is true;
            AlarmBrightnessSlider.Value = percent is int value and >= 1 and <= 100 ? value : 80;
        }
        catch (Exception e) { LogFailure("display.alarm.load", e); }
        AlarmBrightnessValue.Text = $"{AlarmBrightnessSlider.Value:0}%";
        AlarmBrightnessBox.Checked += SaveAlarmBrightness;
        AlarmBrightnessBox.Unchecked += SaveAlarmBrightness;
        AlarmBrightnessSlider.ValueChanged += (_, _) => SaveAlarmBrightness();
    }

    private void SaveAlarmBrightness(object? sender = null, RoutedEventArgs? args = null)
    {
        if (_closed) return;
        bool enabled = AlarmBrightnessBox.IsChecked == true;
        int percent = (int)AlarmBrightnessSlider.Value;
        AlarmBrightnessValue.Text = $"{percent}%";
        AlarmBrightnessSlider.IsEnabled = enabled && AlarmBrightnessBox.IsEnabled;
        try
        {
            var values = ApplicationData.Current.LocalSettings.Values;
            values["AlarmBrightnessEnabled"] = enabled;
            values["AlarmBrightnessPercent"] = percent;
        }
        catch (Exception e)
        {
            LogFailure("display.alarm.save", e);
            ShowStorageWarning("Не удалось сохранить настройку яркости при тревоге.");
        }
    }

    private void RaiseAlarmBrightness()
    {
        if (AlarmBrightnessBox.IsChecked != true) return;
        _pendingAlarmBrightness = (int)AlarmBrightnessSlider.Value;
        ApplyAlarmBrightness();
    }

    private void ApplyAlarmBrightness()
    {
        if (_closed || _displayBrightness is not { } display || _writingBrightness ||
            _pendingBrightness != null || _pendingAlarmBrightness is not int target) return;

        // An alarm can arrive while Windows is still detecting the display or applying a manual change.
        _pendingAlarmBrightness = null;
        _ = WriteBrightnessAsync(display, () => display.Quick.RaiseForAlarm(target, display.SetBrightness),
            BrightnessChange.Alarm);
    }

    private async Task LoadBrightnessAsync()
    {
        InitializeAlarmBrightness();
        try
        {
            var display = await Task.Run(DisplayBrightness.Find);
            if (_closed) return;
            if (display is null)
            {
                BrightnessNote.Text = "Регулировка недоступна. Для внешнего монитора требуется DDC/CI.";
                ToolTipService.SetToolTip(QuickBrightnessButton, BrightnessNote.Text);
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
            BrightnessSlider.IsEnabled = AlarmBrightnessBox.IsEnabled = true;
            AlarmBrightnessSlider.IsEnabled = AlarmBrightnessBox.IsChecked == true;
            UpdateQuickBrightnessButton(display);
            ShowBrightnessNote();
            ApplyAlarmBrightness();
        }
        catch (Exception exception)
        {
            if (_closed) return;
            BrightnessNote.Text = "Не удалось получить яркость экрана. Подробности в журнале диагностики.";
            ToolTipService.SetToolTip(QuickBrightnessButton, BrightnessNote.Text);
            LogFailure("display.brightness.read", exception);
        }
    }

    private void OnBrightnessValueChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (!_updatingBrightnessSlider && BrightnessSlider.IsEnabled && _displayBrightness is not null && !_closed)
        {
            QueueBrightness((int)args.NewValue);
        }
    }

    private void OnBrightnessPresetClick(object sender, RoutedEventArgs args)
    {
        if (_closed || !BrightnessSlider.IsEnabled || _displayBrightness is not { } display || sender is not Button { Tag: string preset }) return;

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
        QuickBrightnessButton.IsEnabled = false;
        BrightnessValueText.Text = $"{value}%";
        _brightnessTimer!.Stop();
        _brightnessTimer.Start();
    }

    private async void OnQuickBrightnessClick(object sender, RoutedEventArgs args)
    {
        if (_closed || !QuickBrightnessButton.IsEnabled || _writingBrightness || _pendingBrightness is not null || _displayBrightness is not { } display) return;
        await WriteBrightnessAsync(display, display.Quick.Toggle, BrightnessChange.Quick);
    }

    private async void ApplyBrightness(DispatcherQueueTimer sender, object args)
    {
        if (_closed || _writingBrightness || _displayBrightness is not { } display || _pendingBrightness is not { } requested)
        {
            return;
        }

        _pendingBrightness = null;
        await WriteBrightnessAsync(display, () => requested.Restore
            ? display.RestoreBrightness() : display.SetBrightness(requested.Value));
    }

    private async Task WriteBrightnessAsync(DisplayBrightness display, Func<int> apply,
        BrightnessChange change = BrightnessChange.Manual)
    {
        _writingBrightness = true;
        QuickBrightnessButton.IsEnabled = false;
        if (change == BrightnessChange.Alarm) BrightnessSlider.IsEnabled = false;
        try
        {
            int previous = _appliedBrightness;
            _appliedBrightness = await Task.Run(apply);
            if (change == BrightnessChange.Manual) display.Quick.Cancel();
            if (!_closed)
            {
                ShowBrightnessNote();
                if (change == BrightnessChange.Quick || DetailText.Text == $"Яркость экрана · {previous}%")
                    DetailText.Text = $"Яркость экрана · {_appliedBrightness}%";
                Log("INFO", "display.brightness.set", $"Яркость экрана установлена на {_appliedBrightness}%.");
            }
        }
        catch (Exception exception)
        {
            if (!_closed)
            {
                bool alarm = change == BrightnessChange.Alarm;
                BrightnessNote.Text = alarm ? "Не удалось увеличить яркость при тревоге." :
                    "Не удалось изменить яркость. Подробности в журнале диагностики.";
                if (change == BrightnessChange.Quick) DetailText.Text = BrightnessNote.Text;
                LogFailure(alarm ? "display.alarm.set" : "display.brightness.set", exception);
            }
        }
        finally
        {
            _writingBrightness = false;
            if (!_closed)
            {
                if (change == BrightnessChange.Alarm) BrightnessSlider.IsEnabled = true;
                if (_pendingBrightness is null)
                {
                    ShowBrightness(_appliedBrightness);
                    UpdateQuickBrightnessButton(display);
                    ApplyAlarmBrightness();
                }
                else _brightnessTimer!.Start();
            }
        }
    }

    private void UpdateQuickBrightnessButton(DisplayBrightness display)
    {
        int? saved = display.Quick.RestorePercent;
        string action = saved is null ? "Уменьшить яркость до минимума" : $"Вернуть яркость {saved}%";
        QuickBrightnessText.Text = saved is null ? "Затемнить" : $"Вернуть {saved}%";
        QuickBrightnessIcon.Glyph = saved is null ? "\uE706" : "\uE7A7";
        AutomationProperties.SetName(QuickBrightnessButton, action);
        ToolTipService.SetToolTip(QuickBrightnessButton, action);
        QuickBrightnessButton.IsEnabled = true;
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
