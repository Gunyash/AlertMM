using Microsoft.UI.Xaml.Controls;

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
        InfoBar status, string title, string message, InfoBarSeverity severity = InfoBarSeverity.Informational)
    {
        status.Severity = severity;
        status.Title = title;
        status.Message = message;
    }
}
