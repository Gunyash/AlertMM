using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AlertMM;

public sealed partial class MainWindow
{
    private const string MonitoringOn = "Мониторинг включён";
    private const string MonitoringOff = "Мониторинг выключен";
    private const string MonitoringIssue = "Проблема с мониторингом";
    private const string AvailabilityOff = "Проверка выключена";

    private static string AvailabilityTitle(InfoBarSeverity severity) => severity switch
    {
        InfoBarSeverity.Success => "Связь установлена",
        InfoBarSeverity.Warning => "Проблема с проверкой",
        InfoBarSeverity.Error => "Сбой проверки",
        _ => "Проверка включена"
    };

    private static void SetTileStatus(
        TextBlock status, string title, string message, InfoBarSeverity severity = InfoBarSeverity.Informational)
    {
        var key = severity switch
        {
            InfoBarSeverity.Success => "SuccessAccent",
            InfoBarSeverity.Warning => "WarningAccent",
            InfoBarSeverity.Error => "AlarmAccent",
            _ => "DashboardMuted"
        };
        status.Foreground = (Brush)Application.Current.Resources[key];
        status.Text = title is MonitoringOff or AvailabilityOff ? message : $"{title} · {message}";
    }
}
