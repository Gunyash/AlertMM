using AlertMM.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Windows.Storage;

namespace AlertMM;

public sealed partial class MainWindow
{
    private const string ConfigPathSetting = "CommonRulesPath";
    private readonly string _defaultConfigPath;
    private string? _externalRulesPath;
    private int _configRevision;

    private void RestoreConfigPath()
    {
        try
        {
            if (ApplicationData.Current.LocalSettings.Values.TryGetValue(ConfigPathSetting, out var path))
                _externalRulesPath = path as string;
        }
        catch (Exception exception)
        {
            LogFailure("config.path.read", exception);
            ShowStorageWarning("Не удалось прочитать путь к правилам. Выбран стандартный файл.");
        }
        UpdateConfigPath();
    }

    private void UpdateConfigPath()
    {
        ConfigPathText.Text = _externalRulesPath ?? _defaultConfigPath;
        DefaultConfigButton.IsEnabled = _externalRulesPath is not null;
    }

    private async void OnChooseConfigClick(object sender, RoutedEventArgs args)
    {
        string? path;
        try
        {
            var picker = new FileOpenPicker(AppWindow.Id);
            picker.FileTypeFilter.Add(".json");
            path = (await picker.PickSingleFileAsync())?.Path;
        }
        catch (Exception exception)
        {
            LogFailure("config.pick", exception);
            DetailText.Text = $"Не удалось выбрать файл. {exception.Message}";
            return;
        }
        if (_closed || path is null) return;
        await ReloadConfigAsync(path.Equals(_defaultConfigPath, StringComparison.OrdinalIgnoreCase) ? null : path);
    }

    private async void OnDefaultConfigClick(object sender, RoutedEventArgs args) => await ReloadConfigAsync(null);

    private async void OnReloadConfigClick(object sender, RoutedEventArgs args) => await ReloadConfigAsync(_externalRulesPath);

    private static bool IsRulesPath(string path) =>
        Path.IsPathFullyQualified(path) && Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase);

    private async void OnOpenConfigClick(object sender, RoutedEventArgs args)
    {
        string path = _externalRulesPath ?? _defaultConfigPath;
        if (IsRulesPath(path)) await OpenLocalPathAsync(path);
        else DetailText.Text = "Выберите файл правил с расширением .json";
    }

    private string? PrepareDefaultConfig()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_defaultConfigPath)!);
        if (!File.Exists(_defaultConfigPath))
            File.Copy(Path.Combine(AppContext.BaseDirectory, "config.json"), _defaultConfigPath);
        try
        {
            if (MonitorConfig.MigrateToRuleLists(_defaultConfigPath, AppContext.BaseDirectory))
                Log("INFO", "config.migrate", "Общие правила перенесены в два списка. Технические настройки сохранены отдельно.");
        }
        catch (Exception exception) when (IsConfigError(exception))
        {
            LogFailure("config.migrate", exception);
            return $"Не удалось перенести технические параметры из прежнего конфига. {exception.Message}";
        }
        return null;
    }

    private Task<MonitorConfig> ReadCommonRulesAsync(string? externalPath)
    {
        if (externalPath is not null && !IsRulesPath(externalPath))
            throw new InvalidDataException("Выберите файл правил с расширением .json");
        return Task.Run(() => MonitorConfig.Load(_defaultConfigPath, AppContext.BaseDirectory, externalPath));
    }

    private async Task ReloadConfigAsync(string? externalPath, bool showNotice = true)
    {
        int revision = ++_configRevision;
        bool hadConfig = _monitor.Config is not null;
        MonitorConfig config;
        string? warning;
        try
        {
            warning = externalPath is null ? PrepareDefaultConfig() : null;
            config = await ReadCommonRulesAsync(externalPath);
            if (_closed || revision != _configRevision) return;
            if (externalPath != _externalRulesPath)
            {
                var settings = ApplicationData.Current.LocalSettings.Values;
                if (externalPath is null) settings.Remove(ConfigPathSetting);
                else settings[ConfigPathSetting] = externalPath;
                _externalRulesPath = externalPath;
                UpdateConfigPath();
            }
        }
        catch (Exception exception)
        {
            if (_closed || revision != _configRevision) return;
            string hint = hadConfig ? "Применяются предыдущие правила." : "Выберите доступный файл правил в настройках.";
            DetailText.Text = $"Ошибка конфига. {exception.Message} {hint}";
            LogFailure("config.reload", exception);
            if (!hadConfig) ShowStatus("Не удалось загрузить правила", hint, InfoBarSeverity.Error);
            ShowConfigReloadFeedback(false, null);
            return;
        }

        string? chatWarning = ReloadSelectedTelegramChatRules();
        warning ??= chatWarning;
        ApplyConfig(config);
        if (warning is not null) DetailText.Text = warning;
        if (showNotice) ShowConfigReloadFeedback(true, warning);
        if (!hadConfig)
        {
            if (UseMattermost) await StartMonitorAsync(requestAccess: false);
            else ShowMattermostPaused();
        }
    }
}
